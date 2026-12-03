using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace YabWindows;

internal sealed partial class BrowserFixture(string evidence, string origin, PageEngine candidate)
{
    private const string SearchText = "C++ local fixture";
    private readonly Guid workID = Guid.NewGuid();
    private readonly Guid sharedID = Guid.NewGuid();
    private readonly Guid separateID = Guid.NewGuid();
    private string Url(string mode) => $"{origin}/profile.html?mode={mode}";

    internal static MainWindow? Launch()
    {
        var evidence = Environment.GetEnvironmentVariable("YAB_WINDOWS_FIXTURE");
        if (evidence is null)
            return null;
        var origin = Environment.GetEnvironmentVariable("YAB_WINDOWS_FIXTURE_ORIGIN");
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme != "http" || uri.Host != "127.0.0.1")
            throw new InvalidOperationException("The Windows fixture requires a local HTTP server.");
        origin = uri.GetLeftPart(UriPartial.Authority);
        var candidate = Environment.GetEnvironmentVariable("YAB_WINDOWS_ENGINE") switch
        {
            null or "" or "webview2" => PageEngine.WebView2,
            "cef" => PageEngine.Cef,
            var engine => throw new InvalidOperationException($"Unknown fixture engine: {engine}."),
        };
        if (Environment.GetEnvironmentVariable("YAB_WINDOWS_VERIFY_PRIVATE") == "1")
            return new BrowserPrivateFixture(evidence, origin, candidate).Start();
        var fixture = new BrowserFixture(evidence, origin, candidate);
        var storePackage = Environment.GetEnvironmentVariable("YAB_WINDOWS_WEBVIEW2_CRX");
        if (storePackage is not null && candidate != PageEngine.WebView2)
            throw new InvalidOperationException("The CRX path probe uses WebView2's public profile API.");
        var searchTemplate = Environment.GetEnvironmentVariable("YAB_WINDOWS_VERIFY_FIELD") == "1"
            ? fixture.Url("search") + "&q=%s"
            : null;
        var window = new MainWindow(candidate, Path.Combine(evidence, "profile"), [
            new(fixture.workID, true, Name: "Work"),
            new(fixture.sharedID, true, fixture.workID, "Shared"),
            new(fixture.separateID, true, Name: "Separate"),
        ], origin, searchTemplate, enableBrowserExtensions: storePackage is not null);
        window.Activate();
        _ = storePackage is not null ? fixture.RunStoreAsync(window, storePackage) :
            Environment.GetEnvironmentVariable("YAB_WINDOWS_VERIFY_HOSTING") == "1" ? fixture.RunHostingAsync(window) :
            Environment.GetEnvironmentVariable("YAB_WINDOWS_VERIFY_RECOVERY") == "1" ? fixture.RunRecoveryAsync(window) :
            fixture.RunAsync(window);
        return window;
    }

    private async Task RunAsync(MainWindow window)
    {
        try
        {
            var work = await WaitForPageAsync(window, "write", "Work website profile");
            Require(work.SpaceID == workID, "The typed navigation should commit in Work.");
            var persisted = new[] { "fixture=fixture-user", "fixture-user" };
            var workProfile = window.Page!.FixtureProfile;
            await CheckStorageAsync(window, persisted, "Work");
            WriteRuntimeEvidence(window.Page);
            if (window.Page is WebView2Page webView)
            {
                var enabled = webView.FixtureDevToolsEnabled;
                try
                {
                    Require(enabled && window.FixtureOffersDevTools, "The committed document should offer Developer Tools.");
                    webView.FixtureDevToolsEnabled = false;
                    Require(!window.FixtureOffersDevTools && !await window.OpenDevToolsAsync(work.Document!),
                        "The address field and command must honor unavailable WebView2 Developer Tools.");
                    Log("Developer Tools disappeared from the field and the command was refused when WebView2 disabled it.");
                }
                finally { webView.FixtureDevToolsEnabled = enabled; }
                Require(window.FixtureOffersDevTools, "Re-enabling Developer Tools should restore its field offer.");
            }
            await SignalPagePointAsync(window, "#paint", "paint.ready");
            await PauseForScreenshotAsync("work");

            await window.SelectSpaceAsync(sharedID);
            window.SubmitAddress(Url("read"));
            var shared = await WaitForPageAsync(window, "read", "Shared website profile");
            Require(shared.SpaceID == sharedID && shared.Surface.TabID != work.Surface.TabID,
                    "Shared should have its own selected tab.");
            Require(shared.ProfileID == work.ProfileID && window.Page!.FixtureProfile == workProfile,
                    "Work and Shared should use the same engine profile.");
            await CheckStorageAsync(window, persisted, "Shared");
            await PauseForScreenshotAsync("shared");
            Log($"Work tab {work.Surface.TabID}, Shared tab {shared.Surface.TabID}, website profile {shared.ProfileID}.");

            var delayed = new TaskCompletionSource<PageObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
            window.HoldObservation = observation =>
            {
                if (observation.Kind != "completed" || observation.Url != Url("retired"))
                    return false;
                delayed.TrySetResult(observation);
                return true;
            };
            window.SubmitAddress(Url("retired"));
            var retired = await delayed.Task.WaitAsync(TimeSpan.FromSeconds(15));
            window.HoldObservation = null;
            Require(retired.Title == "Retired page" && retired.Surface == shared.Surface,
                    "The delayed observation should carry a real completion from the retired engine surface.");

            await window.ReplaceSurfaceAsync();
            window.SubmitAddress(Url("current"));
            var current = await WaitForPageAsync(window, "current", "Replacement page");
            Require(current.Surface.TabID == retired.Surface.TabID && current.Surface.Generation != retired.Surface.Generation,
                    "Replacing the surface should keep the tab identity and advance the generation.");
            var reply = window.DeliverDelayed(retired);
            Log($"Delayed completion tab={retired.Surface.TabID} generation={retired.Surface.Generation} " +
                $"navigation={retired.NavigationID} accepted={reply.Accepted}, selected generation={current.Surface.Generation} " +
                $"selected URL={reply.Selection.Url}, selected title={reply.Selection.Title}.");
            Require(!reply.Accepted && reply.Selection == current && window.AddressText == current.Url,
                    "The retired observation should leave the replacement URL and title in place.");
            await CheckStorageAsync(window, persisted, "Replacement");
            await PauseForScreenshotAsync("replacement");

            await window.SelectSpaceAsync(separateID);
            window.SubmitAddress(Url("separate"));
            var separate = await WaitForPageAsync(window, "separate", "Separate website profile");
            Require(separate.ProfileID != work.ProfileID && window.Page!.FixtureProfile != workProfile,
                    "Separate should have an independent engine profile.");
            await CheckStorageAsync(window, ["(empty)", "(empty)"], "Separate");
            await SignalPagePointAsync(window, "#next-page", "link.ready");
            var linked = await WaitForPageAsync(window, "linked", "Linked page");
            Require(linked.Surface == separate.Surface && linked.ProfileID == separate.ProfileID &&
                    window.AddressText == linked.Url, "An ordinary page link should update the address in the same surface and profile.");
            Log($"Real link committed in {linked.SpaceID}, website profile {linked.ProfileID}, URL={linked.Url}.");
            File.WriteAllText(Path.Combine(evidence, "navigation-pass.txt"),
                "PASS: typed address and page link, shared website state, isolated profile, retired completion rejection, Swift runtime and ABI.");
            var shortcutWorked = await CheckFocusAsync(window);
            Require(shortcutWorked, $"{candidate} Ctrl+L did not move focus from the webpage input to Address.");
            if (Environment.GetEnvironmentVariable("YAB_WINDOWS_VERIFY_FIELD") == "1")
            {
                await CheckAddressFieldAsync(window);
                Signal("field-pass.txt", "Address offers, keyboard and mouse commands, search, drive file, and UNC routing passed.");
            }
            if (Environment.GetEnvironmentVariable("YAB_WINDOWS_VERIFY_SPACES") == "1")
            {
                await CheckSpaceMovesAsync(window, linked.Surface);
                Signal("spaces-pass.txt", "Live split moves, profile isolation, undo, and removal of the originating Space passed.");
            }
            Signal("result.txt", $"{candidate}: navigation, profiles, stale observation, Ctrl+L, and Escape passed.");
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(evidence, "failure.txt"), error.ToString());
        }
    }

    private async Task CheckAddressFieldAsync(MainWindow window)
    {
        window.SubmitAddress(Url("history"));
        await WaitForPageAsync(window, "history", "Full screen shortcuts");
        Signal("field.ready");
        await WaitForAsync(() => window.OfferTitles.FirstOrDefault() == "Enter Full Screen",
                           "exact full screen command in the native offer list");
        var titles = window.OfferTitles;
        Require(titles.Count >= 3 && titles[1] == "Full screen shortcuts" && titles[2].Contains("full screen"),
                $"Expected the exact command before history and web search, got {string.Join(", ", titles)}.");
        Log($"Composed offers for full screen: {string.Join(", ", titles)}.");
        await PauseForScreenshotAsync("field-offers");

        await WaitForAsync(() => window.InFullScreen, "keyboard activation of Enter Full Screen");
        Signal("entered-full-screen.ready");
        await WaitForAsync(() => window.OfferTitles.FirstOrDefault() == "Exit Full Screen",
                           "updated full screen toggle in the native offer list");
        Signal("exit-offer.ready");
        await WaitForAsync(() => !window.InFullScreen, "F11 exiting full screen");
        Log("Enter Full Screen ran from the offer list. The state changed to Exit Full Screen, and F11 exited.");
        Signal("reload-ready.txt");

        await ReadFocusAsync(window, "Number(sessionStorage.getItem('fixtureReloads'))",
                             result => result.GetInt32() >= 2, "Ctrl+R to reload the current page");
        Log("Ctrl+R reloaded the page.");
        Signal("reload-alias.ready");
        await WaitForAsync(() => window.OfferTitles.FirstOrDefault() == "Reload Page", "refresh alias in the native offer list");
        Signal("reload-offer.ready");
        await ReadFocusAsync(window, "Number(sessionStorage.getItem('fixtureReloads'))",
                             result => result.GetInt32() >= 3, "clicking the Reload Page offer");
        Log("Clicking the Reload Page offer matched by refresh reloaded the page.");
        Signal("search-ready.txt");
        var searchUrl = Url("search") + "&q=C%2B%2B%20local%20fixture";
        await WaitForAsync(() => window.Selection.Url == searchUrl, "selected search route");
        var words = await window.Page!.ReadFixtureAsync("new URLSearchParams(location.search).get('q')");
        Require(JsonSerializer.Deserialize<string>(words) == SearchText, "The selected route must receive the exact search text.");
        Log($"The selected local search route received {SearchText}.");
        var local = Path.Combine(evidence, "Local address fixture.html");
        File.WriteAllText(local, "<!doctype html><title>Local address fixture</title><h1>Local address fixture</h1>");
        Signal("file-ready.txt", local);
        await WaitForAsync(() => window.Selection.Title == "Local address fixture", "opening a drive path");
        Require(window.Selection.Url?.StartsWith("file:", StringComparison.Ordinal) == true,
                "A drive path must navigate using the file scheme.");
        Log($"Drive path rendered from {window.Selection.Url}.");

        Signal("unc.ready");
        await WaitForAsync(() => window.FirstOffer is { Kind: "file", Url: "file://localhost/fixture%20share/local.html" },
                           "UNC path offered as a local file URL");
        Log("UNC path offered as file://localhost/fixture%20share/local.html without a search offer.");
        Signal("unc-offer.ready");
        await WaitForAsync(() => window.FirstOffer is null, "dismissal of the UNC offer");
    }

    private async Task<bool> CheckFocusAsync(MainWindow window)
    {
        await SignalPagePointAsync(window, "#focus-input", "focus.ready");
        const string state = """
            (() => {
                const input = document.querySelector('#focus-input');
                return [document.hasFocus() && document.activeElement === input, input.value, shortcutCount];
            })()
            """;
        var before = await ReadFocusAsync(window, state, result =>
            result[0].GetBoolean() && result[1].GetString() == "x", "real input before Ctrl+L");
        Log($"Focused original webpage input and typed x: {before}.");
        Signal("page-focus.ready");
        var shortcutWorked = true;
        try
        {
            await WaitForAsync(() => window.AddressFocused, "Ctrl+L to focus Address from the original web input", 5);
            Log("PASS Ctrl+L: native Address field focused.");
            Signal("address-focus.ready");
        }
        catch (TimeoutException)
        {
            shortcutWorked = false;
            var missed = JsonSerializer.Deserialize<JsonElement>(await window.Page!.ReadFixtureAsync(state));
            Log($"FAIL Ctrl+L: Address was not focused. Page state {missed}.");
            Require(missed[2].GetInt32() == 1, "The Ctrl+L miss should be observed by the webpage.");
            Signal("click-address.ready");
        }

        try
        {
            await ReadFocusAsync(window, state, result =>
                result[0].GetBoolean() && result[1].GetString() == "x", "Escape to return focus to the original web input");
            Signal("page-return.ready");
            var after = await ReadFocusAsync(window, state, result =>
                result[0].GetBoolean() && result[1].GetString() == "xy", "typing after Escape");
            var entry = shortcutWorked ? "Ctrl+L" : "a separate native Address click";
            Log($"PASS Escape after {entry}: original webpage input received y: {after}.");
            if (shortcutWorked)
                Require(after[2].GetInt32() == 0, "Ctrl+L should be consumed before it reaches the page.");
        }
        catch (Exception error)
        {
            Log($"FAIL Escape: {error.Message}");
            throw;
        }
        return shortcutWorked;
    }

    private async Task SignalPagePointAsync(MainWindow window, string selector, string stage)
    {
        var (x, y) = await PagePointAsync(window.Page!, selector);
        Signal(stage, $"{x}\n{y}");
    }

    internal static async Task<(int X, int Y)> PagePointAsync(ILivePage page, string selector)
    {
        var offset = page.View.TransformToVisual(null).TransformPoint(new(0, 0));
        var center = await page.ReadFixtureAsync($$"""
            (() => {
                const rect = document.querySelector({{JsonSerializer.Serialize(selector)}}).getBoundingClientRect();
                return [rect.x + rect.width / 2, rect.y + rect.height / 2];
            })()
            """);
        var point = JsonSerializer.Deserialize<double[]>(center)!;
        var scale = page.View.XamlRoot.RasterizationScale;
        return ((int)Math.Round((offset.X + point[0]) * scale), (int)Math.Round((offset.Y + point[1]) * scale));
    }

    private static async Task<JsonElement> ReadFocusAsync(MainWindow window, string script,
                                                         Func<JsonElement, bool> check, string stage)
    {
        var time = Stopwatch.StartNew();
        JsonElement result = default;
        while (time.Elapsed < TimeSpan.FromSeconds(8))
        {
            result = JsonSerializer.Deserialize<JsonElement>(await window.Page!.ReadFixtureAsync(script));
            if (check(result))
                return result;
            await Task.Delay(50);
        }
        throw new TimeoutException($"Timed out waiting for {stage}. Last page state: {result}.");
    }

    private async Task<BrowserSelection> WaitForPageAsync(MainWindow window, string mode, string title)
    {
        await WaitForAsync(() => window.Selection.Url == Url(mode), $"navigation to {mode}");
        var selection = window.Selection;
        Require(selection.Title == title, $"Expected Swift to observe the title {title}, got {selection.Title}.");
        var heading = await window.Page!.ReadFixtureAsync("document.querySelector('h1').textContent");
        Require(JsonSerializer.Deserialize<string>(heading) == title, $"The live page should render {title}.");
        return selection;
    }

    private async Task PauseForScreenshotAsync(string stage)
    {
        Signal(stage + ".ready");
        await WaitForAsync(() => File.Exists(Path.Combine(evidence, stage + ".continue")), stage + " screenshot");
    }

    private async Task CheckStorageAsync(MainWindow window, string[] expected, string stage)
    {
        var json = await window.Page!.ReadFixtureAsync("[document.querySelector('#cookie').textContent, " +
                                                        "document.querySelector('#storage').textContent]");
        var values = JsonSerializer.Deserialize<string[]>(json);
        Require(values is not null && values.SequenceEqual(expected), $"{stage} website state was {json}.");
        Log($"{stage} website state {json}.");
    }

    private void WriteRuntimeEvidence(ILivePage page)
    {
        using var host = Process.GetCurrentProcess();
        var modules = host.Modules.Cast<ProcessModule>().ToArray();
        var cef = modules.SingleOrDefault(module => module.ModuleName.Equals("libcef.dll", StringComparison.OrdinalIgnoreCase));
        Require(candidate == PageEngine.Cef
                    ? page.FixtureRuntime.StartsWith("CEF ") && cef is not null
                    : page.FixtureRuntime.StartsWith("WebView2 ") && cef is null,
                $"Expected {candidate} with its actual runtime. Got {page.FixtureRuntime}.");
        var bridge = modules.Single(module => module.ModuleName.Equals("YabBrowserBridge.dll", StringComparison.OrdinalIgnoreCase));
        Require(Path.GetDirectoryName(bridge.FileName) == Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
                "The Swift bridge should be loaded from the app directory.");
        var swiftRoot = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "swift-runtime.txt")).Trim();
        foreach (var module in new[] { "swiftCore.dll", "Foundation.dll" })
            Require(modules.Any(item => item.ModuleName.Equals(module, StringComparison.OrdinalIgnoreCase) &&
                                       Path.GetDirectoryName(item.FileName)?.Equals(swiftRoot, StringComparison.OrdinalIgnoreCase) == true),
                    $"Expected {module} in the running host from {swiftRoot}.");

        var lines = new List<string> {
            $"Windows {Environment.OSVersion.Version} {RuntimeInformation.ProcessArchitecture} host pid={host.Id}",
            page.FixtureRuntime,
            $"Work engine profile {page.FixtureProfile}",
            $"C ABI version {BrowserBridge.AbiVersion()}",
        };
        var dll = NativeLibrary.Load(bridge.FileName);
        try
        {
            foreach (var symbol in new[] { "yab_browser_abi_version", "yab_browser_create_v1", "yab_browser_destroy_v1",
                                           "yab_browser_apply_v1", "yab_browser_read_v1", "yab_browser_session_read_v1" })
            {
                Require(NativeLibrary.TryGetExport(dll, symbol, out _), $"Missing named C ABI export {symbol}.");
                lines.Add($"export {symbol}");
            }
        }
        finally
        {
            NativeLibrary.Free(dll);
        }
        lines.AddRange(modules.OrderBy(module => module.ModuleName).Select(module => module.FileName));
        File.WriteAllLines(Path.Combine(evidence, "runtime.txt"), lines);
    }

    private void Log(string text) => File.AppendAllText(Path.Combine(evidence, "observations.txt"), text + Environment.NewLine);

    private void Signal(string name, string contents = "")
    {
        File.WriteAllText(Path.Combine(evidence, name + ".pending"), contents);
        File.Move(Path.Combine(evidence, name + ".pending"), Path.Combine(evidence, name));
    }

    private static void Require(bool met, string message)
    {
        if (!met)
            throw new InvalidOperationException(message);
    }

    private static async Task WaitForAsync(Func<bool> condition, string stage, int seconds = 25)
    {
        var time = Stopwatch.StartNew();
        while (!condition())
        {
            if (time.Elapsed > TimeSpan.FromSeconds(seconds))
                throw new TimeoutException($"Timed out waiting for {stage}.");
            await Task.Delay(50);
        }
    }
}
