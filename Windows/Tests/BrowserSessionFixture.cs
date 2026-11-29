using System.Diagnostics;
using System.Text.Json;
using WinRT.Interop;

namespace YabWindows;

internal sealed class BrowserSessionFixture(string evidence, string origin)
{
    private sealed record Expected(Guid First, Guid Second, Guid Space, Guid SharedSpace, Guid SeparateSpace,
                                   Guid Pin, Guid Kept, Guid OtherPin, Guid OtherKept, Guid Folder, Guid Inner,
                                   Guid FirstPane, Guid SecondPane, Guid Split);

    private string Url(string mode) => $"{origin}/profile.html?mode={mode}";
    private string Expectations => Path.Combine(evidence, "expected-session.json");

    internal static MainWindow[]? Launch()
    {
        if (Environment.GetEnvironmentVariable("YAB_WINDOWS_VERIFY_SESSION") != "1")
            return null;
        var evidence = Environment.GetEnvironmentVariable("YAB_WINDOWS_FIXTURE")
            ?? throw new InvalidOperationException("The session fixture needs a fresh evidence directory.");
        var origin = Environment.GetEnvironmentVariable("YAB_WINDOWS_FIXTURE_ORIGIN");
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var address) || address.Scheme != "http" || !address.IsLoopback)
            throw new InvalidOperationException("The session fixture needs a loopback HTTP server.");
        return new BrowserSessionFixture(evidence, address.GetLeftPart(UriPartial.Authority)).Start();
    }

    private MainWindow[] Start()
    {
        var restore = File.Exists(Expectations);
        var session = BrowserBridge.Session.Open(Path.Combine(evidence, "windows-session.json"),
            [new(Guid.NewGuid(), false, Name: "Work"), new(Guid.NewGuid(), false, Name: "Shared"),
             new(Guid.NewGuid(), true, Name: "Separate")]);
        if (restore)
            Require(session.WindowIDs.Count == 2, "Both saved windows must reopen from disk.");
        else
            Require(session.WindowIDs.Count == 1, "The fixture requires a fresh session.");

        var windows = new List<MainWindow>();
        void OpenWindow(Guid id, Guid? source = null)
        {
            var window = new MainWindow(PageEngine.WebView2, Path.Combine(evidence, "profile"), session.ForWindow(id, source),
                openWindow: () => OpenWindow(Guid.NewGuid(), id));
            windows.Add(window);
            window.Activate();
        }
        foreach (var id in session.WindowIDs)
            OpenWindow(id);
        _ = RunAsync(session, windows, restore);
        return windows.ToArray();
    }

    private async Task RunAsync(BrowserBridge.Session session, List<MainWindow> windows, bool restore)
    {
        try
        {
            if (restore)
                await CheckRestoredAsync(windows[0], windows[1]);
            else
                await WriteAsync(windows[0], windows);
            await CaptureAsync(windows[0], restore ? "session-restored" : "session-saved");
            File.WriteAllText(Path.Combine(evidence, restore ? "session-pass.txt" : "session-seeded.txt"),
                restore ? "Restored two live windows, Space rows, folders, mirrors, split order, and empty selection."
                        : "Saved two windows and closed cleanly.");
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(evidence, "failure.txt"), error.ToString());
        }
        finally
        {
            session.Dispose();
            foreach (var window in windows.AsEnumerable().Reverse())
                window.Close();
        }
    }

    private async Task WriteAsync(MainWindow first, List<MainWindow> windows)
    {
        await WaitForAsync(() => first.AddressReady, "the first native window");
        var spaces = first.Snapshot.Rows;
        var pin = await OpenAsync(first, "read");
        Signal("session-pin", pin.ToString());
        await WaitForAsync(() => first.Snapshot.Rows[0].Tabs[0].Placement == BrowserTabPlacement.SharedPin,
            "shared pin through the native tab menu");
        var kept = await OpenAsync(first, "partner", newTab: true);
        Signal("session-keep");
        await WaitForAsync(() => first.Snapshot.Rows[0].Tabs.Any(tab =>
            tab.Surface.TabID == kept && tab.Placement == BrowserTabPlacement.Kept), "Keep Tab through Address");
        Signal("session-folder");
        await WaitForAsync(() => first.Snapshot.Rows[0].Folders.Any(folder => folder.Name == "Reading"),
            "new folder through Address");
        var folder = first.Snapshot.Rows[0].Folders.Single().ID;
        Signal("session-nested", folder.ToString());
        await WaitForAsync(() => first.Snapshot.Rows[0].Folders.Any(item => item.ParentID == folder),
            "nested folder through its context menu");
        var inner = first.Snapshot.Rows[0].Folders.Single(item => item.ParentID == folder).ID;
        Signal("session-move-folder");
        await WaitForAsync(() => first.Snapshot.Rows[0].Tabs.Any(tab => tab.Surface.TabID == kept && tab.FolderID == inner),
            "move to a nested folder through Address");
        Signal("session-collapse", inner.ToString());
        await WaitForAsync(() => first.Snapshot.Rows[0].Folders.Any(item => item.ID == inner && !item.Open),
            "collapse the native folder button");

        Signal("session-new-window");
        await WaitForAsync(() => windows.Count == 2 && windows[1].AddressReady, "the window created with Ctrl+N");
        var second = windows[1];
        var otherPin = second.Snapshot.Rows[0].Tabs.Single(tab => tab.MirrorID == pin);
        var otherKept = second.Snapshot.Rows[0].Tabs.Single(tab => tab.MirrorID == kept);
        Require(otherPin.Surface.TabID != pin && otherKept.Surface.TabID != kept, "Each window needs its own pages.");
        await second.RunFixtureCommand(browser => browser.SelectTab(otherKept.Surface.TabID));
        await OpenAsync(second, "linked");
        await second.RunFixtureCommand(browser => browser.NewTab());

        var left = await OpenAsync(first, "current", newTab: true);
        var right = await OpenAsync(first, "separate", newTab: true);
        await first.RunFixtureCommand(browser => browser.SplitTabs(left, right, 0.4));
        var split = first.Snapshot.Rows[0].Splits.Single().ID;
        var expected = new Expected(first.Selection.WindowID, second.Selection.WindowID, spaces[0].ID,
            spaces[1].ID, spaces[2].ID, pin, kept, otherPin.Surface.TabID, otherKept.Surface.TabID,
            folder, inner, left, right, split);
        File.WriteAllText(Expectations, JsonSerializer.Serialize(expected));
    }

    private async Task CheckRestoredAsync(MainWindow first, MainWindow second)
    {
        var expected = JsonSerializer.Deserialize<Expected>(File.ReadAllText(Expectations))!;
        await WaitForAsync(() => first.AddressReady && second.AddressReady, "restored native windows");
        Require(first.Selection.WindowID == expected.First && second.Selection.WindowID == expected.Second,
            "Window identities must survive relaunch.");
        var rows = first.Snapshot.Rows;
        var work = rows.Single(row => row.ID == expected.Space);
        Require(work.Tabs.Select(tab => tab.Surface.TabID).SequenceEqual(
            [expected.Pin, expected.Kept, expected.FirstPane, expected.SecondPane]), "Tab order or identity changed.");
        var inner = work.Folders.Single(folder => folder.ID == expected.Inner);
        Require(inner.ParentID == expected.Folder && !inner.Open && work.Tabs[1].FolderID == inner.ID,
            "Nested folder state or tab membership changed.");
        var split = work.Splits.Single();
        Require(split == new BrowserSplit(expected.Split, expected.FirstPane, expected.SecondPane, 0.4)
            && first.Snapshot.VisibleSurfaces.Select(surface => surface.TabID).SequenceEqual([expected.FirstPane, expected.SecondPane])
            && work.SelectedTabID == expected.SecondPane, "Split or selected pane changed.");
        await CheckPageAsync(first, work.Tabs[2].Surface, "Replacement page");
        await CheckPageAsync(first, work.Tabs[3].Surface, "Separate website profile");
        var leftWidth = JsonSerializer.Deserialize<int>(await first.PageFor(work.Tabs[2].Surface)!.ReadFixtureAsync("innerWidth"));
        var rightWidth = JsonSerializer.Deserialize<int>(await first.PageFor(work.Tabs[3].Surface)!.ReadFixtureAsync("innerWidth"));
        Require(leftWidth > 0 && rightWidth > 0 && Math.Abs((double)leftWidth / (leftWidth + rightWidth) - 0.4) < 0.03,
            "The restored engine panes must use the saved width ratio.");
        Require(rows.Single(row => row.ID == expected.SharedSpace).Tabs.Single().Surface == work.Tabs[0].Surface
            && rows.Single(row => row.ID == expected.SeparateSpace).Tabs.Length == 0, "Shared pin crossed its website profile.");

        var other = second.Snapshot.Rows.Single(row => row.ID == expected.Space);
        Require(other.Tabs.Select(tab => tab.Surface.TabID).SequenceEqual([expected.OtherPin, expected.OtherKept])
            && other.Tabs[0].MirrorID == expected.Pin && other.Tabs[1].MirrorID == expected.Kept,
            "The second window must keep its mirrored tabs and their own IDs.");
        Require(other.SelectedTabID is null && second.Snapshot.VisibleSurfaces.Length == 0 && second.AddressText == "",
            "A row left on an excluded tab must restore without a selection.");
        await second.RunFixtureCommand(browser => browser.SelectTab(expected.OtherKept));
        await CheckPageAsync(second, other.Tabs[1].Surface, "Linked page");
        Require(first.Snapshot.Rows[0].Tabs[1].Url == Url("partner"), "A mirror must retain its window's own page.");
    }

    private async Task<Guid> OpenAsync(MainWindow window, string mode, bool newTab = false)
    {
        if (newTab)
            await window.RunFixtureCommand(browser => browser.NewTab());
        var address = Url(mode);
        window.SubmitAddress(address);
        await WaitForAsync(() => window.Selection.Url == address && window.Selection.Title is not null, "fixture page " + mode);
        return window.Selection.Surface.TabID;
    }

    private static async Task CheckPageAsync(MainWindow window, PageSurface surface, string title)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(15))
        {
            if (window.PageFor(surface) is { } page &&
                (await page.ReadFixtureAsync("document.querySelector('h1')?.textContent")) == JsonSerializer.Serialize(title))
                return;
            await Task.Delay(50);
        }
        throw new TimeoutException($"Timed out waiting for restored page {title}.");
    }

    private async Task CaptureAsync(MainWindow window, string stage)
    {
        window.Activate();
        var points = new List<string> { WindowNative.GetWindowHandle(window).ToString() };
        foreach (var surface in window.Snapshot.VisibleSurfaces)
        {
            var (x, y) = await BrowserFixture.PagePointAsync(window.PageFor(surface)!, "#paint");
            points.Add($"{x},{y}");
        }
        Signal(stage, string.Join(Environment.NewLine, points));
        await WaitForAsync(() => File.Exists(Path.Combine(evidence, stage + ".continue")), stage + " screenshot");
    }

    private void Signal(string stage, string value = "ready") =>
        File.WriteAllText(Path.Combine(evidence, stage + ".ready"), value);

    private static async Task WaitForAsync(Func<bool> condition, string description)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            if (timer.Elapsed >= TimeSpan.FromSeconds(15))
                throw new TimeoutException($"Timed out waiting for {description}.");
            await Task.Delay(50);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
