using System.Diagnostics;
using System.Text.Json;

namespace YabWindows;

internal sealed partial class BrowserFixture
{
    private async Task CheckSpaceMovesAsync(MainWindow window, PageSurface separateSelection)
    {
        var source = await ReadWorkTabAsync(window);
        var firstPage = window.Page!;
        Signal("new-split-tab.ready");
        await WaitForAsync(() => window.Selection.Surface != source && window.AddressReady, "new native tab ready");
        Signal("partner-address.ready");
        await WaitForAsync(() => window.Selection.Url == Url("partner"), "partner navigated from the new native tab");
        var partner = window.Selection.Surface;
        var secondPage = window.Page!;
        await firstPage.ReadFixtureAsync("window.moveMarker = 'first document'");
        await secondPage.ReadFixtureAsync("window.moveMarker = 'second document'");

        Signal("split-tabs.ready");
        await WaitForAsync(() => window.Snapshot.VisibleSurfaces.Length == 2, "both split panes in the active Space");
        var livePair = window.Snapshot.VisibleSurfaces;
        Require(livePair.ToHashSet().SetEquals([source, partner]), "The split should contain the two existing tabs.");
        await PauseForScreenshotAsync("before-space-move");

        Signal("move-to-shared.ready");
        await WaitForAsync(() => Space(window, sharedID).Tabs.Any(tab => tab.Surface == source),
                           "same-profile move from the native field");
        Require(window.Selection.SpaceID == workID && window.Snapshot.VisibleSurfaces.Length == 0,
                "The move must leave Work selected with an empty tab row.");
        Require(window.PageFor(source) == firstPage && window.PageFor(partner) == secondPage,
                "The move must park both live native pages.");
        var sharedRow = Space(window, sharedID);
        Require(!livePair.Any(item => item.TabID == sharedRow.SelectedTabID),
                "The destination's existing selection must remain selected.");
        Require(sharedRow.Splits.Any(pair => pair.FirstTabID == livePair[0].TabID && pair.SecondTabID == livePair[1].TabID),
                "The split must retain its order in the shared Space.");
        Signal("shared-tab.ready", $"{livePair[0].TabID:D}");
        await WaitForAsync(() => window.Selection.SpaceID == sharedID &&
                                 window.Snapshot.VisibleSurfaces.SequenceEqual(livePair),
                           "the split reattached in Shared");
        await CheckMovedPageAsync(window, source, "Shared website profile", "first document", signedIn: true);
        await CheckMovedPageAsync(window, partner, "Split partner", "second document", signedIn: true);
        Log("Same-profile move kept both page objects, their in-memory markers, pane order, cookie, and local storage.");
        await PauseForScreenshotAsync("shared-split");

        Signal("move-to-separate.ready");
        await WaitForAsync(() => Space(window, separateID).Splits.Length == 1, "cross-profile split move");
        var separate = Space(window, separateID);
        Require(separate.SelectedTabID == separateSelection.TabID && separate.ProfileID != sharedRow.ProfileID,
                "The independent Space must retain its existing selection and profile.");
        Require(window.PageFor(source) is null && window.PageFor(partner) is null,
                "The old split surfaces must retire when crossing profiles.");
        var late = window.DeliverDelayed(new("completed", partner, 1, Url("retired"), "Late page"));
        Require(!late.Accepted, "The retired surface must not update the moved tab.");
        var mapped = separate.Splits.Single();
        var fresh = SplitSurfaces(separate, mapped);
        Require(fresh.All(surface => livePair.All(old => old.TabID != surface.TabID)),
                "Both cross-profile panes need new tab IDs.");
        Signal("separate-tab.ready", $"{fresh[0].TabID:D}");
        await WaitForAsync(() => window.Selection.SpaceID == separateID &&
                                 window.Snapshot.VisibleSurfaces.SequenceEqual(fresh), "independent split visible");
        await CheckMovedPageAsync(window, fresh[0], TitleFor(livePair[0], source), null, signedIn: false);
        await CheckMovedPageAsync(window, fresh[1], TitleFor(livePair[1], source), null, signedIn: false);
        Log("Cross-profile move remapped both tabs, rejected a retired callback, and opened without the source cookie or storage.");
        await PauseForScreenshotAsync("separate-split");

        Signal("undo-space-move.ready");
        await WaitForAsync(() => window.Selection.SpaceID == sharedID &&
                                 window.Snapshot.VisibleSurfaces.Length == 2, "undo returns to Shared");
        var restoredRow = Space(window, sharedID);
        var restored = SplitSurfaces(restoredRow, restoredRow.Splits.Single());
        Require(restored.All(surface => fresh.Concat(livePair).All(old => old.TabID != surface.TabID)),
                "Undo across profiles must remap the split again.");
        Require(restoredRow.SelectedTabID == restored[0].TabID &&
                Space(window, separateID).SelectedTabID == separateSelection.TabID,
                "Undo must restore the source selection and preserve the destination selection.");
        await CheckMovedPageAsync(window, restored[0], TitleFor(livePair[0], source), null, signedIn: true);
        await CheckMovedPageAsync(window, restored[1], TitleFor(livePair[1], source), null, signedIn: true);
        Log("Undo moved the split back in order, restored the source selection, and reopened both pages with Shared sign-ins.");

        Signal("delete-origin.ready");
        await WaitForAsync(() => window.Snapshot.Rows.All(row => row.ID != workID), "originating Space deleted");
        Require(Space(window, sharedID).ProfileID == workID, "Shared must keep the original website profile ID.");
        Signal("reopen-shared.ready");
        await WaitForAsync(() => window.Snapshot.VisibleSurfaces.Length == 1 &&
                                 window.Selection.Url is null && window.AddressReady, "new empty Shared tab");
        Signal("shared-address.ready");
        await WaitForAsync(() => window.Selection.SpaceID == sharedID && window.Selection.Url == Url("partner") &&
                                 window.Snapshot.VisibleSurfaces.Length == 1, "new live page in Shared after deletion");
        await CheckMovedPageAsync(window, window.Selection.Surface, "Split partner", null, signedIn: true);
        Log("After deleting Work, a new live tab in Shared still read the original profile cookie and local storage.");
        await PauseForScreenshotAsync("shared-after-delete");

        Signal("new-space-after-delete.ready");
        await WaitForAsync(() => window.Snapshot.Rows.Any(row => row.Name == "Still shared" &&
                                 row.ID == window.Selection.SpaceID && window.AddressReady), "new shared Space through the native dialog");
        Require(window.Selection.ProfileID == workID, "A Space created from Shared should inherit the surviving profile.");
        Signal("new-space-address.ready");
        await WaitForAsync(() => window.Selection.Url == Url("read"), "first page in the new Space");
        await CheckMovedPageAsync(window, window.Selection.Surface, "Shared website profile", null, signedIn: true);
        Log("A new Space created from Shared inherited the surviving website profile.");
    }

    private async Task<PageSurface> ReadWorkTabAsync(MainWindow window)
    {
        await window.SelectSpaceAsync(workID);
        window.SubmitAddress(Url("read"));
        return (await WaitForPageAsync(window, "read", "Shared website profile")).Surface;
    }

    private static BrowserRow Space(MainWindow window, Guid id) => window.Snapshot.Rows.Single(row => row.ID == id);

    private static PageSurface[] SplitSurfaces(BrowserRow row, BrowserSplit split) =>
        [row.Tabs.Single(tab => tab.Surface.TabID == split.FirstTabID).Surface,
         row.Tabs.Single(tab => tab.Surface.TabID == split.SecondTabID).Surface];

    private static string TitleFor(PageSurface key, PageSurface first) =>
        key == first ? "Shared website profile" : "Split partner";

    private static async Task CheckMovedPageAsync(MainWindow window, PageSurface key, string title, string? marker,
                                                  bool signedIn)
    {
        var script = $$"""
            document.title === {{JsonSerializer.Serialize(title)}}
                ? [document.cookie, localStorage.getItem('identity'), window.moveMarker ?? null]
                : null
            """;
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (window.PageFor(key) is { } page && window.AddressReady)
            {
                var state = JsonSerializer.Deserialize<string?[]>(await page.ReadFixtureAsync(script));
                if (state is not null)
                {
                    var expected = new[] { signedIn ? "fixture=fixture-user" : "", signedIn ? "fixture-user" : null, marker };
                    Require(state.SequenceEqual(expected), $"Unexpected page and website profile state for {title}: {string.Join(", ", state)}.");
                    return;
                }
            }
            await Task.Delay(50);
        }
        throw new TimeoutException($"Timed out waiting for the live {title} pane.");
    }
}
