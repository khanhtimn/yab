import Foundation
import Testing
import YabBrowser

struct BrowserTabRowsTests {
    @Test func aPrivatePaneKeepsItsSessionWhenAMixedSplitCrossesProfiles() throws {
        let source = UUID(), destination = UUID()
        var browser = try #require(BrowserModel(spaces: [
            .init(id: source, ownSignIns: false), .init(id: destination, ownSignIns: true),
        ]))
        let regular = browser.submit("http://127.0.0.1/regular").selection.surface
        let privateTab = browser.newTab(text: "http://127.0.0.1/private", privacy: .private).selection
        #expect(browser.splitTabs(regular.tabID, privateTab.surface.tabID).accepted)

        let moved = browser.moveTab(privateTab.surface.tabID, to: destination)
        let row = try #require(moved.snapshot.rows.first { $0.id == destination })
        #expect(row.tabs.count == 2 && row.splits.count == 1)
        #expect(row.tabs.contains { $0.surface == privateTab.surface && $0.privateSessionID == privateTab.privateSessionID })
        #expect(moved.navigations.map(\.url) == ["http://127.0.0.1/regular"])
        #expect(moved.navigations.first?.surface != regular)

        let undone = browser.undoMove()
        #expect(undone.selection.surface == privateTab.surface)
        #expect(undone.selection.privateSessionID == privateTab.privateSessionID)
        #expect(undone.navigations.map(\.url) == ["http://127.0.0.1/regular"])
    }

    @Test func tabMenuCommandsReflectTheActiveRow() throws {
        var browser = try #require(BrowserModel(spaces: [.init(id: UUID(), ownSignIns: true, name: "Work")]))
        let first = browser.selection.surface
        #expect(browser.offers(for: "Move to Space", on: first, capabilities: .init()).field?.offers.first?.kind == .search)
        let other = browser.createSpace(name: "Shared", ownSignIns: false).selection.spaceID
        let work = try #require(browser.currentUpdate.snapshot.rows.first).id
        _ = browser.selectSpace(work)
        let move = try #require(browser.offers(for: "move tab to space", on: first, capabilities: .init()).field)
        #expect(move.offers.first?.command?.id == .moveToSpace)
        #expect(move.offers.first?.command?.exactMatch == true)
        let second = browser.newTab().selection.surface
        #expect(browser.offers(for: "split with", on: second, capabilities: .init()).field?.offers.first?.command?.id == .splitWith)
        _ = browser.splitTabs(second.tabID, first.tabID)
        #expect(browser.offers(for: "unsplit", on: second, capabilities: .init()).field?.offers.first?.command?.id == .closeSplit)
        _ = browser.moveTab(second.tabID, to: other)
        let empty = browser.selection.surface
        #expect(browser.offers(for: "undo move", on: empty, capabilities: .init()).field?.offers.first?.command?.id == .undoMove)
    }

    @Test func sharedProfileSurvivesDeletingItsOriginAndEmptyRowsCanNavigate() throws {
        let origin = UUID()
        var browser = try #require(BrowserModel(spaces: [.init(id: origin, ownSignIns: true, name: "Work")]))
        let before = browser.selection.surface
        let shared = browser.createSpace(name: "Shared", ownSignIns: false)
        let spaceID = shared.selection.spaceID
        #expect(shared.selection.profileID == origin)
        #expect(shared.snapshot.visibleSurfaces.isEmpty)
        let address = "https://example.net/shared"
        let loaded = browser.submit(address)
        let survivor = loaded.selection.surface
        #expect(loaded.navigations.first?.url == address)
        #expect(loaded.navigations.first?.surface == survivor)

        let removed = browser.removeSpace(origin)
        #expect(removed.accepted)
        #expect(removed.snapshot.rows.map(\.id) == [spaceID])
        #expect(removed.selection.profileID == origin)
        #expect(removed.snapshot.visibleSurfaces == [survivor])
        #expect(!browser.observe(.init(kind: .started, surface: before, navigationID: 1)).accepted)
        #expect(!browser.removeSpace(spaceID).accepted)
        let independent = browser.createSpace(name: "Separate", ownSignIns: true)
        #expect(independent.selection.profileID == independent.selection.spaceID)
        #expect(independent.selection.profileID != origin)
    }

    @Test func movingEitherSplitMemberKeepsBothLiveAndSelectsTheSourceNeighbor() throws {
        let source = UUID()
        let destination = UUID()
        var browser = try #require(BrowserModel(spaces: [
            .init(id: source, ownSignIns: true),
            .init(id: destination, ownSignIns: true, signInWith: source),
        ]))
        let first = browser.selection.surface
        let second = browser.newTab().selection.surface
        let neighbor = browser.newTab().selection.surface
        let split = browser.splitTabs(first.tabID, second.tabID)
        #expect(split.snapshot.visibleSurfaces == [first, second])
        #expect(browser.focusSurface(second).accepted)
        #expect(browser.observe(.init(kind: .started, surface: second, navigationID: 7)).accepted)

        let moved = browser.moveTab(second.tabID, to: destination)
        #expect(moved.selection.spaceID == source)
        #expect(moved.selection.surface == neighbor)
        #expect(moved.snapshot.visibleSurfaces == [neighbor])
        #expect(moved.navigations.isEmpty)
        let row = try #require(moved.snapshot.rows.first { $0.id == destination })
        #expect(row.tabs.map(\.surface) == [first, second])
        #expect(row.selectedTabID == first.tabID)
        #expect(row.splits == split.snapshot.rows.first?.splits)
        #expect(!browser.focusSurface(second).accepted)

        let address = "https://example.net/in-flight"
        #expect(browser.observe(.init(kind: .completed, surface: second, navigationID: 7, url: address)).accepted)
        let selected = browser.selectSpace(destination)
        let shown = try #require(selected)
        #expect(shown.snapshot.visibleSurfaces == [first, second])
        #expect(shown.navigations.isEmpty)
        let focused = browser.focusSurface(second)
        #expect(focused.selection.surface == second)
        #expect(focused.selection.url == address)
    }

    @Test func crossProfileMoveAndUndoReopenTheSplitWithoutOverwritingOtherTabs() throws {
        let source = UUID()
        let destination = UUID()
        var browser = try #require(BrowserModel(spaces: [
            .init(id: source, ownSignIns: true),
            .init(id: destination, ownSignIns: true),
        ]))
        let existing = browser.selectSpace(destination)!.selection.surface
        let existingURL = "https://example.net/existing"
        #expect(browser.observe(.init(kind: .started, surface: existing, navigationID: 1)).accepted)
        #expect(browser.observe(.init(kind: .completed, surface: existing, navigationID: 1, url: existingURL)).accepted)
        _ = browser.selectSpace(source)

        let first = browser.selection.surface
        let firstURL = "https://example.net/first"
        #expect(browser.observe(.init(kind: .started, surface: first, navigationID: 1)).accepted)
        #expect(browser.observe(.init(kind: .completed, surface: first, navigationID: 1, url: firstURL)).accepted)
        let secondURL = "https://example.net/pending"
        let second = browser.newTab(text: secondURL).selection.surface
        #expect(browser.observe(.init(kind: .started, surface: second, navigationID: 1)).accepted)
        let neighbor = browser.newTab().selection.surface
        let split = browser.splitTabs(first.tabID, second.tabID)
        _ = browser.focusSurface(second)

        let moved = browser.moveTab(second.tabID, to: destination)
        #expect(moved.accepted)
        #expect(moved.snapshot.canUndoMove)
        #expect(moved.selection.surface == neighbor)
        let target = try #require(moved.snapshot.rows.last)
        #expect(target.selectedTabID == existing.tabID)
        let movedTabs = Array(target.tabs.dropFirst())
        #expect(movedTabs.count == 2)
        let freshFirst = try #require(movedTabs.first).surface
        let freshSecond = try #require(movedTabs.last).surface
        #expect(freshFirst.tabID != first.tabID)
        #expect(freshSecond.tabID != second.tabID)
        #expect(target.splits.first?.id == split.snapshot.rows.first?.splits.first?.id)
        #expect(target.splits.first?.firstTabID == freshFirst.tabID)
        #expect(target.splits.first?.secondTabID == freshSecond.tabID)
        #expect(moved.navigations.map(\.surface) == [freshFirst, freshSecond])
        #expect(moved.navigations.map(\.url) == [firstURL, secondURL])
        #expect(!browser.observe(.init(kind: .completed, surface: second, navigationID: 1,
                                       url: "https://example.net/stale", title: "Stale")).accepted)

        let extra = browser.newTab().selection.surface
        let changed = "https://example.net/changed"
        #expect(browser.observe(.init(kind: .started, surface: existing, navigationID: 2)).accepted)
        #expect(browser.observe(.init(kind: .completed, surface: existing, navigationID: 2, url: changed)).accepted)
        #expect(browser.observe(.init(kind: .started, surface: freshSecond, navigationID: 1)).accepted)
        let updatedPage = "https://example.net/updated"
        #expect(browser.observe(.init(kind: .completed, surface: freshSecond, navigationID: 1, url: updatedPage)).accepted)

        _ = browser.selectSpace(destination)
        let undone = browser.undoMove()
        #expect(undone.selection.spaceID == source)
        #expect(!undone.snapshot.canUndoMove)
        let restored = try #require(undone.snapshot.rows.first)
        let restoredFirst = try #require(restored.tabs.first).surface
        let restoredSecond = try #require(restored.tabs.dropFirst().first).surface
        #expect(![first.tabID, freshFirst.tabID].contains(restoredFirst.tabID))
        #expect(![second.tabID, freshSecond.tabID].contains(restoredSecond.tabID))
        #expect(restored.tabs.map(\.surface) == [restoredFirst, restoredSecond, neighbor, extra])
        #expect(undone.selection.surface == restoredSecond)
        #expect(undone.snapshot.visibleSurfaces == [restoredFirst, restoredSecond])
        #expect(undone.navigations.map(\.url) == [firstURL, updatedPage])
        let remaining = try #require(undone.snapshot.rows.last)
        #expect(remaining.tabs.map(\.surface) == [existing])
        #expect(remaining.tabs.first?.url == changed)
        #expect(remaining.selectedTabID == existing.tabID)
    }
}
