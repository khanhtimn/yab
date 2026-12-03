using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace YabWindows;

// Disposable WebView2-only probe. The host itself remains on its regular runtime configuration.
internal sealed partial class BrowserFixture
{
    private const string ReadPrototypeInput = """
        ({username: document.querySelector("#username").value,
          hasFixturePassword: document.querySelector("#password").value === "yab-disposable-value"})
        """;
    private const string ReadPrivatePrototypeState = """
        ({
            marker: document.documentElement.dataset.yabTrialExtension ?? null,
            cookie: document.cookie,
            storage: localStorage.getItem("yab-trial"),
        })
        """;
    private static readonly JsonSerializerOptions ExtensionPrototypeJson = new(JsonSerializerDefaults.Web);

    private sealed record PrototypePackage(string Id, string Name, string Folder, string Version, string[] Permissions,
                                          string? Popup, string Sha256, bool StoreProof);

    private sealed record PrototypePackages(PrototypePackage StoreOld, PrototypePackage StoreNew,
                                           PrototypePackage Bitwarden, PrototypePackage FixtureOld,
                                           PrototypePackage FixtureNew);

    private async Task RunExtensionPrototypeAsync(MainWindow window, string packageIndex)
    {
        try
        {
            var packages = JsonSerializer.Deserialize<PrototypePackages>(File.ReadAllText(packageIndex), ExtensionPrototypeJson)!;
            await WaitForAsync(() => window.AddressReady, "the extension prototype window");
            var first = await VisitPrototypePageAsync(window, "first");
            var firstTab = window.Selection.Surface.TabID;
            var regular = first.Profile;
            WriteRuntimeEvidence(window.Page!);
            await first.ExecuteScriptAsync("document.cookie = 'yab-trial=regular; Path=/'; localStorage.setItem('yab-trial','regular');");

            await TryPrototypeStageAsync("genuine-store-replacement", async () =>
            {
                var previous = await AddPrototypePackageAsync(regular, packages.StoreOld);
                using (var oldPopup = await PrototypePopup.OpenAsync(first, packages.StoreOld with { Name = previous.Name }))
                {
                    await oldPopup.ReadVersionAsync(packages.StoreOld.Version);
                    await oldPopup.Core.ExecuteScriptAsync("""
                        chrome.storage.local.set({yabTrialReceipt: "genuine-update"}).then(() =>
                            document.documentElement.dataset.saved = "yes");
                        """);
                    await oldPopup.ReadAsync("document.documentElement.dataset.saved ?? null", value => value.GetString() == "yes");
                }
                var replacement = await AddPrototypePackageAsync(regular, packages.StoreNew);
                using var newPopup = await PrototypePopup.OpenAsync(first, packages.StoreNew with { Name = replacement.Name });
                await newPopup.ReadVersionAsync(packages.StoreNew.Version);
                await newPopup.Core.ExecuteScriptAsync("""
                    chrome.storage.local.get("yabTrialReceipt").then(state =>
                        document.documentElement.dataset.saved = state.yabTrialReceipt ?? "missing");
                    """);
                var storage = await newPopup.ReadAsync("document.documentElement.dataset.saved ?? null", _ => true);
                RecordPrototype("genuine-store-replacement", new
                {
                    before = packages.StoreOld.Version,
                    after = packages.StoreNew.Version,
                    storeProof = packages.StoreOld.StoreProof && packages.StoreNew.StoreProof,
                    sameId = previous.Id == replacement.Id,
                    enabled = replacement.IsEnabled,
                    storage,
                    instances = (await regular.GetBrowserExtensionsAsync()).Count(item => item.Id == replacement.Id),
                    addedPermissions = packages.StoreNew.Permissions.Except(packages.StoreOld.Permissions).ToArray(),
                    profile = regular.ProfileName,
                });
                await replacement.RemoveAsync();
            });

            await window.RunFixtureCommand(bridge => bridge.NewTab());
            var second = await VisitPrototypePageAsync(window, "second");
            var secondTab = window.Selection.Surface.TabID;
            var oldExtension = await AddPrototypePackageAsync(regular, packages.FixtureOld);
            await TryPrototypeStageAsync("hosted-popup-active-tab", async () =>
            {
                using var popup = await PrototypePopup.OpenAsync(second, packages.FixtureOld, second.Source);
                await popup.Core.ExecuteScriptAsync("""
                    chrome.storage.local.set({receipt: "before-update"}).then(() =>
                        document.documentElement.dataset.saved = "yes");
                    """);
                await popup.ReadAsync("document.documentElement.dataset.saved ?? null", result => result.GetString() == "yes");
                var initial = await popup.ReadResultAsync(result => result.TryGetProperty("version", out _));
                var action = await ClickPrototypePopupAsync("hosted-popup-active-tab", popup);
                RecordPrototype("hosted-popup-active-tab", new
                {
                    initial,
                    action,
                    selectedPage = await ReadPrototypeAsync(second, ReadPrototypeInput),
                    otherPage = await ReadPrototypeAsync(first, ReadPrototypeInput),
                });
            });

            var added = packages.FixtureNew.Permissions.Except(packages.FixtureOld.Permissions).ToArray();
            var refused = await ApplyFixtureUpdateAsync(regular, packages.FixtureNew, approved: false);
            Require(refused is null && oldExtension.IsEnabled, "Refusal must leave the installed fixture enabled.");
            await VisitPrototypePageAsync(window, "update-refused");
            var beforeUpdate = await ReadPrototypeAsync(second, ReadPrivatePrototypeState);
            using (var refusedPopup = await PrototypePopup.OpenAsync(second, packages.FixtureOld, second.Source))
            {
                var held = await refusedPopup.ReadResultAsync(result => result.TryGetProperty("version", out _));
                RecordPrototype("fixture-update-refused", new { addedPermissions = added, page = beforeUpdate, held });
            }
            var approved = await ApplyFixtureUpdateAsync(regular, packages.FixtureNew, approved: true);
            Require(approved is { IsEnabled: true }, "Approved update must enable the replacement.");
            await VisitPrototypePageAsync(window, "update-approved");
            await ReadFocusAsync(window, "document.documentElement.dataset.yabTrialExtension ?? null",
                result => result.GetString() == packages.FixtureNew.Version, "the updated content script");
            await TryPrototypeStageAsync("hosted-popup-with-grant", async () =>
            {
                using (var popup = await PrototypePopup.OpenAsync(second, packages.FixtureNew, second.Source))
                {
                    var action = await ClickPrototypePopupAsync("hosted-popup-with-grant", popup);
                    RecordPrototype("fixture-update-approved", new
                    {
                        localFixtureProof = true,
                        storeProof = packages.FixtureNew.StoreProof,
                        addedPermissions = added,
                        action,
                        selectedPage = await ReadPrototypeAsync(second, ReadPrototypeInput),
                        otherPage = await ReadPrototypeAsync(first, ReadPrototypeInput),
                    });
                }
                await second.ExecuteScriptAsync("document.querySelectorAll('input').forEach(input => input.value = '');");
                await window.RunFixtureCommand(bridge => bridge.SelectTab(firstTab));
                using var other = await PrototypePopup.OpenAsync(first, packages.FixtureNew, first.Source);
                var switched = await ClickPrototypePopupAsync("hosted-popup-after-tab-switch", other);
                RecordPrototype("hosted-popup-after-tab-switch", new
                {
                    action = switched,
                    selectedPage = await ReadPrototypeAsync(first, ReadPrototypeInput),
                    otherPage = await ReadPrototypeAsync(second, ReadPrototypeInput),
                });
            });

            await TryPrototypeStageAsync("bitwarden-popup", async () =>
            {
                var installed = await AddPrototypePackageAsync(regular, packages.Bitwarden);
                try
                {
                    using var popup = await PrototypePopup.OpenAsync(first, packages.Bitwarden with { Name = installed.Name });
                    var screen = await popup.ReadAsync("""
                        ({
                            app: document.title,
                            textVisible: Boolean(document.body?.innerText.trim()),
                            signInControls: Boolean(document.querySelector("input, button, form")),
                        })
                        """, state => state.GetProperty("textVisible").GetBoolean() &&
                                      state.GetProperty("signInControls").GetBoolean());
                    RecordPrototype("bitwarden-popup", new
                    {
                        version = packages.Bitwarden.Version,
                        packagedStoreProof = packages.Bitwarden.StoreProof,
                        installedId = installed.Id,
                        rendered = screen,
                        signedIn = false,
                    });
                    Signal("bitwarden-popup.hwnd", WinRT.Interop.WindowNative.GetWindowHandle(popup.Window).ToInt64().ToString());
                    await PauseForScreenshotAsync("bitwarden-popup");
                }
                finally
                {
                    await installed.RemoveAsync();
                }
            });

            await window.RunFixtureCommand(bridge => bridge.SelectTab(secondTab));
            await TryPrototypeStageAsync("private-opt-in", () => ProbePrototypePrivateAsync(window, regular, packages.FixtureNew));
            await TryPrototypeStageAsync("temporary-profile", () => ProbeTemporaryProfileAsync(first, packages.FixtureNew));
            Signal("store-pass.txt", "WebView2-only extension prototype completed. Inspect extension-prototype.jsonl for outcomes.");
        }
        catch (Exception error)
        {
            Signal("failure.txt", error.ToString());
        }
    }

    private async Task ProbePrototypePrivateAsync(MainWindow window, CoreWebView2Profile regular, PrototypePackage package)
    {
        await window.RunFixtureCommand(bridge => bridge.NewPrivateTab());
        var page = await VisitPrototypePageAsync(window, "private-before");
        var source = window.Selection.Surface;
        Require(page.Profile.IsInPrivateModeEnabled && page.Profile.ProfileName != regular.ProfileName,
            "The trial requires a genuine, independent InPrivate controller.");
        var before = await ReadPrototypeAsync(page, ReadPrivatePrototypeState);
        await page.ExecuteScriptAsync("document.cookie = 'yab-trial=private; Path=/'; localStorage.setItem('yab-trial','private');");

        CoreWebView2BrowserExtension? direct = null;
        string? errorCode = null;
        try
        {
            direct = await page.Profile.AddBrowserExtensionAsync(package.Folder);
        }
        catch (Exception error)
        {
            errorCode = $"0x{error.HResult:X8}";
        }
        await VisitPrototypePageAsync(window, "private-after");
        var relatedPage = await OpenPrototypeRelatedPrivateAsync(window, source);
        RecordPrototype("private-opt-in", new
        {
            realInPrivate = page.Profile.IsInPrivateModeEnabled,
            before,
            directId = direct?.Id,
            directEnabled = direct?.IsEnabled,
            errorCode,
            listed = (await page.Profile.GetBrowserExtensionsAsync()).Any(item => item.Id == package.Id),
            after = await ReadPrototypeAsync(page, ReadPrivatePrototypeState),
            relatedUsesSameProfile = relatedPage.Profile.ProfileName == page.Profile.ProfileName,
            related = await ReadPrototypeAsync(relatedPage, ReadPrivatePrototypeState),
        });
        var related = window.Selection.Surface;
        await window.RunFixtureCommand(bridge => bridge.NewPrivateTab());
        var independentPage = await VisitPrototypePageAsync(window, "private-independent");
        Require(independentPage.Profile.ProfileName != page.Profile.ProfileName, "Independent private session reused its profile.");
        RecordPrototype("private-independent", await ReadPrototypeAsync(independentPage, ReadPrivatePrototypeState));
        var independent = window.Selection.Surface;
        if (direct is not null)
        {
            await direct.RemoveAsync();
            await window.RunFixtureCommand(bridge => bridge.SelectTab(source.TabID));
            await VisitPrototypePageAsync(window, "private-revoked");
            RecordPrototype("private-revoked", await ReadPrototypeAsync(page, ReadPrivatePrototypeState));
        }
        foreach (var tab in new[] { independent, related, source })
            await window.RunFixtureCommand(bridge => bridge.CloseTab(tab.TabID));
        Require((await regular.GetBrowserExtensionsAsync()).Any(item => item.Id == package.Id && item.IsEnabled),
            "Testing private opt-in affected the regular-profile installation.");
    }

    private async Task<CoreWebView2> OpenPrototypeRelatedPrivateAsync(MainWindow window, PageSurface source)
    {
        await window.RunFixtureCommand(bridge => bridge.OpenRelatedPrivateTab(source));
        return await VisitPrototypePageAsync(window, "private-related");
    }

    private async Task ProbeTemporaryProfileAsync(CoreWebView2 regular, PrototypePackage package)
    {
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(evidence));
        var root = Path.Combine(parent, $"temporary-profile-{Guid.NewGuid():N}");
        var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, root,
            new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = true });
        Require(string.Equals(Path.GetFullPath(environment.UserDataFolder), root, StringComparison.OrdinalIgnoreCase),
            "The temporary controller must use the trial's own data folder.");
        var exited = new TaskCompletionSource();
        environment.BrowserProcessExited += (_, _) => exited.TrySetResult();

        var first = new WebView2();
        var second = new WebView2();
        var windows = new[] {
            new Window { Title = "Temporary WebView2 profile", Content = first },
            new Window { Title = "Related temporary WebView2 profile", Content = second },
        };
        try
        {
            foreach (var (view, window) in new[] { (first, windows[0]), (second, windows[1]) })
            {
                window.Activate();
                await view.EnsureCoreWebView2Async(environment, environment.CreateCoreWebView2ControllerOptions());
            }
            var firstCore = first.CoreWebView2;
            var secondCore = second.CoreWebView2;
            Require(firstCore.BrowserProcessId != regular.BrowserProcessId, "The temporary session must have its own browser process.");
            var initial = await ReadTemporaryPageAsync(firstCore, "before-opt-in");
            await firstCore.ExecuteScriptAsync("document.cookie = 'yab-trial=temporary; Path=/'; localStorage.setItem('yab-trial','temporary');");
            var extension = await AddPrototypePackageAsync(firstCore.Profile, package);
            var installed = await ReadTemporaryPageAsync(firstCore, "after-opt-in");
            var related = await ReadTemporaryPageAsync(secondCore, "related");
            var usesInPrivate = firstCore.Profile.IsInPrivateModeEnabled;
            Require(!usesInPrivate && installed.GetProperty("marker").GetString() == package.Version &&
                related.GetProperty("marker").GetString() == package.Version &&
                related.GetProperty("storage").GetString() == "temporary", "The controlled extension and temporary state must reach both controllers.");
            await extension.RemoveAsync();
            var revoked = await ReadTemporaryPageAsync(secondCore, "after-revocation");
            Require(revoked.GetProperty("marker").ValueKind == JsonValueKind.Null, "Removal must stop injection on the next document.");
            RecordPrototype("temporary-profile", new { initial, installed, related, revoked, usesInPrivate,
                regular = await ReadPrototypeAsync(regular, ReadPrivatePrototypeState) });
        }
        finally
        {
            second.Close();
            first.Close();
            foreach (var window in windows)
                window.Close();
        }
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var ownFolder = new DirectoryInfo(root);
        Require(ownFolder.Parent?.FullName.Equals(parent, StringComparison.OrdinalIgnoreCase) == true &&
            ownFolder.Exists && (ownFolder.Attributes & FileAttributes.ReparsePoint) == 0,
            "The probe can only remove the temporary directory it created inside its evidence folder.");
        ownFolder.Delete(recursive: true);
        RecordPrototype("temporary-profile-cleanup", new { browserExited = true, dataFolderRemoved = !Directory.Exists(root) });
    }

    private async Task<JsonElement> ReadTemporaryPageAsync(CoreWebView2 core, string stage)
    {
        var response = new TaskCompletionSource<bool>();
        void Complete(CoreWebView2 _, CoreWebView2NavigationCompletedEventArgs args) => response.TrySetResult(args.IsSuccess);
        core.NavigationCompleted += Complete;
        try
        {
            core.Navigate($"{origin}/extension-login.html?temporary={stage}");
            Require(await response.Task.WaitAsync(TimeSpan.FromSeconds(8)), "The temporary profile must reach the loopback form.");
            return await ReadPrototypeAsync(core, ReadPrivatePrototypeState);
        }
        finally
        {
            core.NavigationCompleted -= Complete;
        }
    }

    private async Task<CoreWebView2> VisitPrototypePageAsync(MainWindow window, string stage)
    {
        var url = $"{origin}/extension-login.html?stage={stage}";
        await window.RunFixtureCommand(bridge => bridge.Submit(url));
        await WaitForAsync(() => window.Selection.Url == url && window.Selection.Document is not null,
            $"extension prototype navigation {stage}");
        return ((WebView2Page)window.Page!).FixtureExtensionCore;
    }

    private static async Task<CoreWebView2BrowserExtension> AddPrototypePackageAsync(
        CoreWebView2Profile profile, PrototypePackage package)
    {
        var extension = await profile.AddBrowserExtensionAsync(package.Folder);
        Require(extension.Id == package.Id && extension.IsEnabled, "WebView2 must report the verified package's ID as enabled.");
        return extension;
    }

    private static async Task<CoreWebView2BrowserExtension?> ApplyFixtureUpdateAsync(
        CoreWebView2Profile profile, PrototypePackage package, bool approved) =>
        approved ? await AddPrototypePackageAsync(profile, package) : null;

    private async Task TryPrototypeStageAsync(string stage, Func<Task> run)
    {
        try { await run(); }
        catch (Exception error)
        {
            RecordPrototype(stage, new { error = error.GetType().Name, error.Message, hresult = $"0x{error.HResult:X8}" });
            Signal($"{stage}.skipped");
        }
    }

    private async Task<JsonElement> ClickPrototypePopupAsync(string stage, PrototypePopup popup)
    {
        var point = await popup.FillButtonPointAsync();
        Signal($"{stage}.ready", string.Join(Environment.NewLine,
            WinRT.Interop.WindowNative.GetWindowHandle(popup.Window).ToInt64(), point.X, point.Y));
        try
        {
            var result = await popup.ReadResultAsync(value => value.TryGetProperty("trusted", out _));
            await PauseForScreenshotAsync($"{stage}-result");
            return result;
        }
        catch (OperationCanceledException)
        {
            var trace = await ReadPrototypeAsync(popup.Core, "({...document.documentElement.dataset})");
            throw new TimeoutException($"The popup returned no fill observation. Input trace {trace}.");
        }
    }

    private void RecordPrototype(string stage, object result) =>
        File.AppendAllText(Path.Combine(evidence, "extension-prototype.jsonl"),
            JsonSerializer.Serialize(new { stage, result }, ExtensionPrototypeJson) + Environment.NewLine);

    private static async Task<JsonElement> ReadPrototypeAsync(CoreWebView2 core, string expression) =>
        JsonSerializer.Deserialize<JsonElement>(await core.ExecuteScriptAsync(expression));

    private sealed class PrototypePopup(Window window, WebView2 view) : IDisposable
    {
        internal Window Window => window;
        internal CoreWebView2 Core => view.CoreWebView2;

        internal static async Task<PrototypePopup> OpenAsync(CoreWebView2 owner, PrototypePackage package, string? target = null)
        {
            var view = new WebView2();
            var window = new Window { Title = $"{package.Name} in WebView2", Content = view };
            var popup = new PrototypePopup(window, view);
            try
            {
                window.AppWindow.Resize(new Windows.Graphics.SizeInt32(560, 470));
                window.Activate();
                var options = owner.Environment.CreateCoreWebView2ControllerOptions();
                options.ProfileName = owner.Profile.ProfileName;
                await view.EnsureCoreWebView2Async(owner.Environment, options);
                var extensionOrigin = $"chrome-extension://{package.Id}/";
                popup.Core.NavigationStarting += (_, args) =>
                    args.Cancel = !args.Uri.StartsWith(extensionOrigin, StringComparison.Ordinal);
                var loaded = new TaskCompletionSource<bool>();
                popup.Core.NavigationCompleted += (_, args) => loaded.TrySetResult(args.IsSuccess);
                var query = target is null ? "" : $"?target={Uri.EscapeDataString(target)}";
                popup.Core.Navigate($"{extensionOrigin}{package.Popup ?? throw new InvalidOperationException("No action popup.")}{query}");
                Require(await loaded.Task.WaitAsync(TimeSpan.FromSeconds(8)), "WebView2 did not load the extension popup document.");
                return popup;
            }
            catch
            {
                popup.Dispose();
                throw;
            }
        }

        internal async Task<JsonElement> ReadAsync(string script, Func<JsonElement, bool> until)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            while (true)
            {
                var value = await ReadPrototypeAsync(Core, script);
                if (value.ValueKind != JsonValueKind.Null && until(value))
                    return value;
                await Task.Delay(80, deadline.Token);
            }
        }

        internal Task<JsonElement> ReadResultAsync(Func<JsonElement, bool> until) =>
            ReadAsync("document.querySelector('#result')?.textContent ? JSON.parse(document.querySelector('#result').textContent) : null",
                until);

        internal Task<JsonElement> ReadVersionAsync(string expected) =>
            ReadAsync("chrome.runtime?.getManifest?.().version ?? null", value => value.GetString() == expected);

        internal async Task<(int X, int Y)> FillButtonPointAsync()
        {
            var point = await ReadAsync("""
                (() => {
                    const button = document.querySelector("#fill");
                    if (!button) return null;
                    const bounds = button.getBoundingClientRect();
                    return {
                        x: (bounds.x + bounds.width / 2) * window.devicePixelRatio,
                        y: (bounds.y + bounds.height / 2) * window.devicePixelRatio,
                    };
                })()
                """, value => value.GetProperty("x").GetDouble() > 0);
            return ((int)Math.Round(point.GetProperty("x").GetDouble()),
                    (int)Math.Round(point.GetProperty("y").GetDouble()));
        }

        public void Dispose()
        {
            view.Close();
            window.Close();
        }
    }
}
