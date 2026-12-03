using System.Text.Json;
using WinRT.Interop;

namespace YabWindows;

internal sealed class BrowserPrivateFixture(string evidence, string origin, PageEngine engine)
{
    private const string Storage = "[document.cookie, localStorage.getItem('identity') ?? '']";
    private static readonly string[] Empty = ["", ""];
    private static readonly string[] Regular = ["identity=regular", "regular"];
    private static readonly string[] Private = ["identity=private-marker", "private-marker"];
    private string Expected => Path.Combine(evidence, "private-regular-tab.txt");
    private string Profile => Path.Combine(evidence, "profile");
    private MainWindow? privateWindow;
    private bool privateWindowClosed;
    private string Url(string mode) => $"{origin}/private.html?mode={mode}";

    internal MainWindow Start()
    {
        var session = BrowserBridge.Session.Open(Path.Combine(evidence, "windows-session.json"));
        var browser = session.ForWindow(session.WindowIDs.Single());
        var window = new MainWindow(engine, Profile, browser, origin,
            openPrivateWindow: engine == PageEngine.WebView2 ? OpenPrivateWindow : null);
        window.Activate();
        _ = RunAsync(window, browser, session);
        return window;
    }

    private void OpenPrivateWindow()
    {
        privateWindow = App.CreatePrivateWindow(new WebView2Engine(Profile));
        privateWindow.Closed += (_, _) => privateWindowClosed = true;
        privateWindow.Activate();
    }

    private async Task RunAsync(MainWindow window, BrowserBridge browser, BrowserBridge.Session session)
    {
        var restore = File.Exists(Expected);
        try
        {
            await WaitForAsync(() => window.AddressReady, "the browser window");
            if (restore)
                await CheckRestoreAsync(window);
            else
                await CheckIsolationAsync(window, browser);
            File.WriteAllText(Path.Combine(evidence, restore ? "private-pass.txt" : "private-seeded.txt"), restore
                ? "Restored the regular tab with its own website data, empty selection, and no private tab or split."
                : "Verified private link inheritance, regular and independent private isolation, and last-close teardown.");
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(evidence, "failure.txt"), error.ToString());
            Environment.ExitCode = 1;
        }
        finally
        {
            if (privateWindow is not null && !privateWindowClosed)
                privateWindow.Close();
            session.Dispose();
            await window.CloseFixtureAsync();
        }
    }

    private async Task CheckIsolationAsync(MainWindow window, BrowserBridge browser)
    {
        await window.RunFixtureCommand(command => command.Submit(Url("regular")));
        var regular = await LoadedAsync(window, "regular");
        await CheckStorageAsync(window, regular, Regular);

        Signal("private-open-root", WindowNative.GetWindowHandle(window).ToString());
        await WaitForAsync(() => window.AddressReady && window.Selection.PrivateSessionID.HasValue,
            "a private tab opened through Space options");
        await window.RunFixtureCommand(command => command.Submit(Url("private-marker")));
        var root = await LoadedAsync(window, "private-marker");
        Require(root.PrivateSessionID.HasValue, "A new private tab needs a private session.");
        await CheckStorageAsync(window, root, Private);
        File.WriteAllText(Path.Combine(evidence, "private-runtime.txt"), window.Page!.FixtureRuntime);

        Signal("private-related-control", root.Surface.TabID.ToString());
        await WaitForAsync(() => window.AddressReady && window.Selection.Surface != root.Surface &&
            window.Selection.PrivateSessionID == root.PrivateSessionID, "the related private tab menu action");
        var blank = window.Selection;
        await window.RunFixtureCommand(command => command.CloseTab(blank.Surface.TabID));
        Require(window.Selection.Surface == root.Surface, "Closing the related blank tab must return to the private source.");
        PageObservation? openedLink = null;
        window.HoldObservation = observation =>
        {
            if (observation.Kind == "openLink" && observation.Surface == root.Surface)
                openedLink = observation;
            return false;
        };
        await SignalPagePointAsync(window, "#paint", "private-paint");
        await SignalPagePointAsync(window, "#related", "private-link");
        var child = await LoadedAsync(window, "related");
        window.HoldObservation = null;
        Require(child.PrivateSessionID == root.PrivateSessionID && child.Surface != root.Surface,
            "A link from a private tab needs a new page in the source session.");
        await CheckStorageAsync(window, child, Private);

        await window.RunFixtureCommand(command => command.CloseTab(root.Surface.TabID));
        Require(window.PageFor(root.Surface) is null, "Closing the root must release its page.");
        Require(openedLink is not null && !window.DeliverDelayed(openedLink).Accepted,
            "A link observation from the closed source must be rejected.");
        await CheckStorageAsync(window, child, Private);

        var previousChild = child.Surface;
        var replacement = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.HoldObservation = observation =>
        {
            if (observation.Surface.TabID == previousChild.TabID && observation.Surface != previousChild &&
                observation.Kind == "completed" && observation.Url == child.Url)
                replacement.TrySetResult();
            return false;
        };
        await window.ReplaceSurfaceAsync();
        await replacement.Task.WaitAsync(TimeSpan.FromSeconds(15));
        window.HoldObservation = null;
        child = window.Selection;
        Require(child.PrivateSessionID == root.PrivateSessionID && window.PageFor(previousChild) is null,
            "Replacing the only live member must keep its session and release the old page.");
        await CheckStorageAsync(window, child, Private);

        await window.RunFixtureCommand(command => command.NewPrivateTab(Url("independent")));
        var independent = await LoadedAsync(window, "independent");
        Require(independent.PrivateSessionID.HasValue && independent.PrivateSessionID != child.PrivateSessionID,
            "An independent private tab needs a fresh session.");
        await CheckStorageAsync(window, independent, Empty);
        Require(window.Snapshot.Rows.Single().Tabs.Length == 3, "Regular and private pages must share the row.");

        await window.RunFixtureCommand(command => command.SelectTab(child.Surface.TabID));
        Signal("private-close-last");
        await WaitForAsync(() => window.AddressReady && window.PageFor(child.Surface) is null,
            "Ctrl+W closed the last related tab");
        Require(window.PageFor(child.Surface) is null, "Closing the last related tab must release its page.");
        var retired = await window.ProbeRetiredPrivateContextAsync(child, Url("probe"), Storage);
        Require(JsonSerializer.Deserialize<string[]>(retired)?.SequenceEqual(Empty) == true,
            "Recreating the retired native context must start with empty cookies and local storage.");

        await window.RunFixtureCommand(command => command.SelectTab(regular.Surface.TabID));
        await window.RunFixtureCommand(command => command.Submit(Url("regular-read")));
        await CheckStorageAsync(window, await LoadedAsync(window, "regular-read"), Regular);
        var offers = browser.Offers("private marker", regular.Surface, new());
        Require(offers.Field?.Offers.All(offer => offer.Kind != "history") == true,
            "Private navigation must stay out of ordinary history.");

        if (engine == PageEngine.WebView2)
            await CheckPrivateWindowAsync();

        await window.RunFixtureCommand(command => command.SelectTab(independent.Surface.TabID));
        await window.RunFixtureCommand(command => command.SplitTabs(regular.Surface.TabID, independent.Surface.TabID));
        Require(window.Snapshot.VisibleSurfaces.Length == 2 && window.Selection.Surface == independent.Surface,
            "Leave a mixed split with the private tab selected for the restore test.");
        File.WriteAllText(Expected, regular.Surface.TabID.ToString());
    }

    private async Task CheckPrivateWindowAsync()
    {
        Signal("private-window-open");
        await WaitForAsync(() => privateWindow?.AddressReady == true, "the private window created with Ctrl+Shift+N");
        var window = privateWindow!;
        Require(window.IsPrivateOnly && window.Title == "Yab Dev (Private)" && window.Selection.PrivateSessionID.HasValue,
            "The new private window must start on its own private tab.");
        await window.RunFixtureCommand(command => command.Submit(Url("window")));
        var selected = await LoadedAsync(window, "window");
        await CheckStorageAsync(window, selected, Empty);
        var (x, y) = await BrowserFixture.PagePointAsync(window.Page!, "#paint");
        Signal("private-window-close", $"{WindowNative.GetWindowHandle(window)}\n{x}\n{y}");
        await WaitForAsync(() => privateWindowClosed, "closing the private window's last tab through Ctrl+W");
    }

    private async Task CheckRestoreAsync(MainWindow window)
    {
        var row = window.Snapshot.Rows.Single();
        var tab = row.Tabs.Single();
        Require(tab.Surface.TabID == Guid.Parse(File.ReadAllText(Expected)) && tab.Url == Url("regular-read") &&
            tab.PrivateSessionID is null && row.Splits.Length == 0 && row.SelectedTabID is null &&
            window.Snapshot.VisibleSurfaces.Length == 0, "The restored row must contain only the regular tab and no selection.");
        await window.RunFixtureCommand(command => command.SelectTab(tab.Surface.TabID));
        var page = await LoadedAsync(window, "regular-read");
        // A restore already knows the URL and title from disk. Wait for the live document as well.
        await WaitForAsync(async () => (await window.Page!.ReadFixtureAsync("location.href")) ==
            JsonSerializer.Serialize(Url("regular-read")), "the restored live document");
        await CheckStorageAsync(window, page, Regular);
    }

    private async Task<BrowserSelection> LoadedAsync(MainWindow window, string mode)
    {
        await WaitForAsync(() => window.Selection.Url == Url(mode) && window.Page is not null &&
            window.Selection.Title == (mode == "private-marker" ? "Private marker" : "Private session " + mode), mode);
        return window.Selection;
    }

    private static async Task CheckStorageAsync(MainWindow window, BrowserSelection selection, string[] expected)
    {
        var page = window.PageFor(selection.Surface) ?? throw new InvalidOperationException("Expected a live page.");
        var result = await page.ReadFixtureAsync(Storage);
        Require(JsonSerializer.Deserialize<string[]>(result)?.SequenceEqual(expected) == true,
            $"Unexpected cookie or local storage on {selection.Url}: {result}");
    }

    private void Signal(string stage, string value = "ready") =>
        File.WriteAllText(Path.Combine(evidence, stage + ".ready"), value);

    private async Task SignalPagePointAsync(MainWindow window, string selector, string stage)
    {
        var (x, y) = await BrowserFixture.PagePointAsync(window.Page!, selector);
        Signal(stage, $"{x}\n{y}");
    }

    private static Task WaitForAsync(Func<bool> check, string description) =>
        WaitForAsync(() => Task.FromResult(check()), description);

    private static async Task WaitForAsync(Func<Task<bool>> check, string description)
    {
        var deadline = Environment.TickCount64 + 15000;
        while (Environment.TickCount64 < deadline)
        {
            if (await check())
                return;
            await Task.Delay(50);
        }
        throw new TimeoutException($"Timed out waiting for {description}.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}

public sealed partial class MainWindow
{
    internal async Task<string> ProbeRetiredPrivateContextAsync(BrowserSelection retired, string address, string script)
    {
        var id = retired.PrivateSessionID ?? throw new InvalidOperationException("The probe requires a private session.");
        var key = retired.Surface with { Generation = retired.Surface.Generation + 1 };
        if (privateSessions.Contains(id))
            throw new InvalidOperationException("The private session still has a logical member.");
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var previous = HoldObservation;
        HoldObservation = observation =>
        {
            if (observation.Surface == key && observation.Kind == "completed" && observation.Url == address)
                completed.TrySetResult();
            return previous?.Invoke(observation) == true;
        };
        try
        {
            var probe = await OpenPageAsync(retired with { Surface = key }, 0, 1);
            probe.Navigate(address);
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(15));
            return await probe.ReadFixtureAsync(script);
        }
        finally
        {
            HoldObservation = previous;
            RetirePage(key);
            engine.RetirePrivateSession(id);
        }
    }

    internal async Task CloseFixtureAsync()
    {
        AppWindow.Closing -= OnCefWindowClosing;
        closed = true;
        DisposePages();
        await engine.ShutdownAsync();
        Close();
    }
}
