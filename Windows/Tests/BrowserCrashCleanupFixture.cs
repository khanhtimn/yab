using System.Diagnostics;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace YabWindows;

// Runs only in the disposable extension prototype. Private tabs keep their usual Swift identities.
internal sealed class BrowserCrashCleanupFixture(string evidence, string origin, string packageIndex)
{
    private const string Storage = """
        ({
            cookie: document.cookie,
            storage: localStorage.getItem("identity"),
            extension: document.documentElement.dataset.yabTrialExtension ?? null,
        })
        """;
    private string SessionFile => Path.Combine(evidence, "windows-session.json");
    private string Expectations => Path.Combine(evidence, "crash-cleanup-ready.json");
    private string TemporaryRoot => Path.Combine(evidence, "temporary-sessions");
    private string Url(string mode) => $"{origin}/private.html?mode={mode}";
    private FileStream? ownerLease;
    private Guid? ownerID;
    private Task<CoreWebView2Environment>? temporaryEnvironment;

    private sealed record Case(Guid Window, Guid Regular, Guid Private, Guid Related, Guid PrivateSession, Guid Split);
    private sealed record BrowserProcess(int Id, long StartTimeUtcTicks);

    internal MainWindow Start()
    {
        var session = BrowserBridge.Session.Open(SessionFile);
        var browser = session.ForWindow(session.WindowIDs.Single());
        var window = new MainWindow(PageEngine.WebView2, Path.Combine(evidence, "profile"), browser, origin);
        window.UseFixtureTemporaryProfile(OpenTemporaryProfile);
        window.Closed += (_, _) =>
        {
            ownerLease?.Dispose();
            session.Dispose();
        };
        window.Activate();
        _ = RunAsync(window, browser);
        return window;
    }

    private async Task RunAsync(MainWindow window, BrowserBridge browser)
    {
        try
        {
            await WaitAsync(() => window.AddressReady, "the WinUI window");
            if (File.Exists(Expectations))
                await VerifyRestoredAsync(window, JsonSerializer.Deserialize<Case>(File.ReadAllText(Expectations))!);
            else
                await SeedAsync(window, browser);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(evidence, "failure.txt"), error.ToString());
        }
    }

    private async Task SeedAsync(MainWindow window, BrowserBridge browser)
    {
        await VisitAsync(window, "regular");
        var regular = await VisitAsync(window, "regular-read");
        var regularTab = window.Selection;
        await WaitForStateAsync(regular, state => state.GetProperty("storage").GetString() == "regular" &&
            state.GetProperty("cookie").GetString() == "identity=regular");

        await window.RunFixtureCommand(bridge => bridge.NewPrivateTab());
        var temporary = await VisitAsync(window, "private-marker");
        var firstPrivate = window.Selection;
        var id = firstPrivate.PrivateSessionID!.Value;
        Require(!temporary.Profile.IsInPrivateModeEnabled && temporary.BrowserProcessId != regular.BrowserProcessId,
            "The private tab must use a dedicated regular WebView2 profile.");
        using (var proc = Process.GetProcessById(checked((int)temporary.BrowserProcessId)))
        {
            var receipt = new BrowserProcess(proc.Id, proc.StartTime.ToUniversalTime().Ticks);
            File.WriteAllText(Path.Combine(OwnerDirectory(id), "browser.json"), JsonSerializer.Serialize(receipt));
        }

        using var index = JsonDocument.Parse(File.ReadAllText(packageIndex));
        var package = index.RootElement.GetProperty("fixtureNew");
        var extension = await temporary.Profile.AddBrowserExtensionAsync(package.GetProperty("folder").GetString()!);
        Require(extension.Id == package.GetProperty("id").GetString() && extension.IsEnabled,
            "The expected test extension must be enabled.");
        await window.RunFixtureCommand(bridge => bridge.OpenRelatedPrivateTab(firstPrivate.Surface));
        var related = await VisitAsync(window, "related");
        await WaitForStateAsync(related, state => state.GetProperty("storage").GetString() == "private-marker" &&
            state.GetProperty("cookie").GetString() == "identity=private-marker" &&
            state.GetProperty("extension").GetString() == package.GetProperty("version").GetString());
        var child = window.Selection;
        Require(child.PrivateSessionID == id && related.BrowserProcessId == temporary.BrowserProcessId,
            "The two private tabs must share their temporary browser process.");

        await window.RunFixtureCommand(bridge => bridge.SelectTab(regularTab.Surface.TabID));
        var offers = browser.Offers("private marker", regularTab.Surface, new());
        Require(offers.Field is { } field && field.Offers.All(offer => offer.Kind != "history"),
            "Private visits must not be offered from regular browsing history.");
        await window.RunFixtureCommand(bridge => bridge.SelectTab(child.Surface.TabID));
        await window.RunFixtureCommand(bridge => bridge.SplitTabs(regularTab.Surface.TabID, child.Surface.TabID));
        var split = window.Snapshot.Rows.Single().Splits.Single();
        Require(window.Snapshot.VisibleSurfaces.Length == 2 && window.Selection.Surface == child.Surface,
            "There must be a visible mixed split with the private tab selected when the host is terminated.");

        var test = new Case(window.Selection.WindowID, regularTab.Surface.TabID, firstPrivate.Surface.TabID,
            child.Surface.TabID, id, split.ID);
        await WaitAsync(() => SavedRegularOnly(test), "the on-disk session to omit private state");
        Require(!await ReclaimAsync(id) && Directory.Exists(DataDirectory(id)),
            "Startup cleanup must leave a temporary profile owned by a running host alone.");
        Record(new { phase = "running", mixedSplit = true, privateSelected = true, savedRegularOnly = true,
            ownerLeaseProtectedProfile = true, privateHistoryExcluded = true, runtime = related.Environment.BrowserVersionString });
        Signal(Expectations, JsonSerializer.Serialize(test));
    }

    private async Task VerifyRestoredAsync(MainWindow window, Case test)
    {
        Require(Directory.Exists(DataDirectory(test.PrivateSession)), "The terminated host must leave an orphan for this check.");
        var reclaimed = await ReclaimStartupProfilesAsync();
        Require(reclaimed.SequenceEqual([test.PrivateSession]) && !Directory.Exists(DataDirectory(test.PrivateSession)),
            "The orphaned WebView2 data folder must be removed on restart.");
        Require((await ReclaimStartupProfilesAsync()).Count == 0, "An already reclaimed profile must stay absent.");

        var row = window.Snapshot.Rows.Single();
        var onlyTab = row.Tabs.Single();
        Require(window.Selection.WindowID == test.Window && onlyTab.Surface.TabID == test.Regular &&
            row.SelectedTabID is null && row.Splits.Length == 0 && window.Snapshot.VisibleSurfaces.Length == 0,
            "Restore must keep the regular tab ID and omit private tabs, the mixed split and its selection.");
        Require(SavedRegularOnly(test), "The session file must still exclude private addresses and IDs.");
        await window.RunFixtureCommand(bridge => bridge.SelectTab(test.Regular));
        await WaitAsync(() => window.Selection.Url == Url("regular-read") && window.Selection.Document is not null,
            "the restored regular document");
        var core = ((WebView2Page)window.Page!).FixtureExtensionCore;
        await WaitForStateAsync(core, state => state.GetProperty("storage").GetString() == "regular" &&
            state.GetProperty("cookie").GetString() == "identity=regular" &&
            state.GetProperty("extension").ValueKind == JsonValueKind.Null);
        Record(new { phase = "restored", temporaryDataRemoved = true, repeatCleanupSafe = true, restoredRegularTab = true,
            emptyInitialSelection = true, normalCookieAndStorage = true, privateExtensionAbsent = true });
        Signal(Path.Combine(evidence, "crash-cleanup-pass.txt"),
            "Reclaimed the orphaned temporary WebView2 profile and restored the regular session after forced termination.");
    }

    private Task<CoreWebView2Environment> OpenTemporaryProfile(Guid id)
    {
        if (temporaryEnvironment is not null)
        {
            Require(ownerID == id, "This fixture supports one temporary session at a time.");
            return temporaryEnvironment;
        }
        var directory = Directory.CreateDirectory(OwnerDirectory(id));
        ownerLease = new FileStream(Path.Combine(directory.FullName, "owner.lock"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        ownerID = id;
        temporaryEnvironment = CoreWebView2Environment.CreateWithOptionsAsync(null, DataDirectory(id),
            new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = true }).AsTask();
        return temporaryEnvironment;
    }

    private async Task<bool> ReclaimAsync(Guid id)
    {
        var owner = new DirectoryInfo(OwnerDirectory(id));
        var target = new DirectoryInfo(DataDirectory(id));
        var root = new DirectoryInfo(TemporaryRoot);
        if (owner.Parent?.FullName != root.FullName || target.Parent?.FullName != owner.FullName ||
            (root.Attributes & FileAttributes.ReparsePoint) != 0 ||
            (owner.Attributes & FileAttributes.ReparsePoint) != 0 || (target.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("The fixture only reclaims the owned WebView2 directory inside its scratch root.");
        FileStream lease;
        try { lease = new FileStream(Path.Combine(owner.FullName, "owner.lock"), FileMode.Open, FileAccess.Write, FileShare.None); }
        catch (IOException error) when ((error.HResult & 0xffff) == 32) { return false; }
        using (lease)
        {
            var receipt = JsonSerializer.Deserialize<BrowserProcess>(
                File.ReadAllText(Path.Combine(owner.FullName, "browser.json")))!;
            try
            {
                using var proc = Process.GetProcessById(receipt.Id);
                if (proc.StartTime.ToUniversalTime().Ticks == receipt.StartTimeUtcTicks)
                    await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(12));
            }
            catch (ArgumentException) { /* The browser process has already exited. */ }
            target.Delete(recursive: true);
        }
        return true;
    }

    private async Task<List<Guid>> ReclaimStartupProfilesAsync()
    {
        var reclaimed = new List<Guid>();
        foreach (var directory in Directory.EnumerateDirectories(TemporaryRoot))
        {
            if (Guid.TryParseExact(Path.GetFileName(directory), "N", out var id) &&
                File.Exists(Path.Combine(directory, "browser.json")) && Directory.Exists(DataDirectory(id)) &&
                await ReclaimAsync(id))
                reclaimed.Add(id);
        }
        return reclaimed;
    }

    private bool SavedRegularOnly(Case test)
    {
        if (!File.Exists(SessionFile))
            return false;
        using var stream = new FileStream(SessionFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var document = JsonDocument.Parse(stream);
        var window = document.RootElement.GetProperty("windows").EnumerateArray().Single();
        var row = window.GetProperty("rows").EnumerateArray().Single();
        var tabs = row.GetProperty("tabs").EnumerateArray().ToArray();
        var json = document.RootElement.GetRawText();
        return window.GetProperty("id").GetGuid() == test.Window && tabs.Length == 1 &&
            tabs[0].GetProperty("id").GetGuid() == test.Regular && tabs[0].GetProperty("address").GetString() == Url("regular-read") &&
            (!row.TryGetProperty("selectedTabID", out var selected) || selected.ValueKind == JsonValueKind.Null) &&
            row.GetProperty("splits").GetArrayLength() == 0 &&
            !new[] { test.Private, test.Related, test.PrivateSession, test.Split }.Any(id => json.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase)) &&
            !json.Contains("private-marker", StringComparison.Ordinal) && !json.Contains("mode=related", StringComparison.Ordinal);
    }

    private string OwnerDirectory(Guid id) => Path.Combine(TemporaryRoot, id.ToString("N"));
    private string DataDirectory(Guid id) => Path.Combine(OwnerDirectory(id), "webview");

    private async Task<CoreWebView2> VisitAsync(MainWindow window, string mode)
    {
        var url = Url(mode);
        await window.RunFixtureCommand(bridge => bridge.Submit(url));
        await WaitAsync(() => window.Selection.Url == url && window.Selection.Document is not null, mode);
        return ((WebView2Page)window.Page!).FixtureExtensionCore;
    }

    private static async Task WaitForStateAsync(CoreWebView2 core, Func<JsonElement, bool> check)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (!check(JsonSerializer.Deserialize<JsonElement>(await core.ExecuteScriptAsync(Storage))))
            await Task.Delay(100, deadline.Token);
    }

    private static async Task WaitAsync(Func<bool> condition, string state)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition())
        {
            if (deadline.IsCancellationRequested)
                throw new TimeoutException($"Timed out waiting for {state}.");
            await Task.Delay(80);
        }
    }

    private void Record(object value) => File.AppendAllText(Path.Combine(evidence, "crash-cleanup.jsonl"),
        JsonSerializer.Serialize(value) + Environment.NewLine);

    private static void Signal(string path, string value)
    {
        File.WriteAllText(path + ".pending", value);
        File.Move(path + ".pending", path);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
