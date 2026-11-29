import Foundation
import Testing
import YabBrowser

struct BrowserSessionTests {
    @Test func aNewWindowUsesItsSourceSpaceAndAClosedWindowIsRemoved() throws {
        let first = UUID(), second = UUID(), home = UUID(), separate = UUID()
        var session = try #require(BrowserSession(windowID: first, spaces: [
            .init(id: home, ownSignIns: false), .init(id: separate, ownSignIns: true)
        ]))
        _ = session.perform(in: first) { $0.selectSpace(separate) }
        let opened = session.openWindow(second, from: first)
        #expect(opened)
        #expect(session.update(for: second)?.selection.spaceID == separate)
        #expect(session.update(for: second)?.snapshot.visibleSurfaces.isEmpty == true)
        let remaining = session.closeWindow(first)
        #expect(remaining?.selection.windowID == second)
        #expect(session.saved.windows.map(\.id) == [second])
    }

    @Test func keptTabsAndSharedPinsMirrorPlacementWithIndependentPagesAndSelections() throws {
        let firstWindow = UUID(), secondWindow = UUID()
        let work = UUID(), reading = UUID(), separate = UUID()
        var session = try #require(BrowserSession(windowID: firstWindow, spaces: [
            .init(id: work, ownSignIns: false), .init(id: reading, ownSignIns: false), .init(id: separate, ownSignIns: true),
        ]))
        let pinned = try #require(session.perform(in: firstWindow) { browser in
            let tab = open("https://example.net/pin", in: &browser)
            return browser.setTabPlacement(tab.tabID, placement: .sharedPin, pin: "P")
        }).selection.surface
        let kept = try #require(session.perform(in: firstWindow) { browser in
            let tab = open("https://example.net/kept", in: &browser, new: true)
            let folder = browser.createFolder(name: "Reading").snapshot.rows[0].folders[0]
            return browser.setTabPlacement(tab.tabID, placement: .kept, folderID: folder.id)
        }).selection.surface
        let opened = session.openWindow(secondWindow)
        #expect(opened)
        let second = try #require(session.update(for: secondWindow))
        let secondPin = second.snapshot.rows[0].tabs[0]
        let secondKept = second.snapshot.rows[0].tabs[1]
        #expect(secondPin.mirrorID == pinned.tabID && secondPin.surface.tabID != pinned.tabID)
        #expect(secondKept.mirrorID == kept.tabID && secondKept.surface.tabID != kept.tabID)
        #expect(second.snapshot.rows[1].tabs.map(\.surface) == [secondPin.surface])
        #expect(second.snapshot.rows[2].tabs.isEmpty)
        #expect(second.snapshot.visibleSurfaces.isEmpty)
        #expect(second.snapshot.rows[0].folders.map(\.name) == ["Reading"])

        _ = session.perform(in: secondWindow) { browser in
            commit("https://example.net/own-page", on: secondKept.surface, in: &browser)
            return browser.selectTab(secondKept.surface.tabID)
        }
        let sessionData = try JSONEncoder().encode(session.saved)
        let saved = try JSONDecoder().decode(SavedBrowserSession.self, from: sessionData)
        var restored = try #require(BrowserSession.restore(saved))
        #expect(restored.update(for: firstWindow)?.selection.url == "https://example.net/kept")
        #expect(restored.update(for: secondWindow)?.selection.url == "https://example.net/own-page")
        #expect(restored.update(for: secondWindow)?.selection.surface.tabID == secondKept.surface.tabID)

        _ = restored.perform(in: secondWindow) { $0.setTabPlacement(secondKept.surface.tabID, placement: .today) }
        let firstAfter = try #require(restored.update(for: firstWindow))
        #expect(firstAfter.selection.surface.tabID == kept.tabID)
        #expect(firstAfter.snapshot.rows[0].tabs.map(\.placement) == [.sharedPin, .today])
        _ = restored.perform(in: secondWindow) { $0.closeTab(secondPin.surface.tabID) }
        #expect(restored.update(for: firstWindow)?.snapshot.rows[1].tabs.isEmpty == true)
    }

    @Test func relaunchPreservesEligibleOrderFoldersAndSplitsWithNothingSelected() throws {
        let firstSpace = UUID(), secondSpace = UUID(), window = UUID()
        var browser = try #require(BrowserModel(windowID: window, spaces: [
            .init(id: firstSpace, ownSignIns: false), .init(id: secondSpace, ownSignIns: true),
        ]))
        let first = open("https://example.net/first", in: &browser)
        let second = open("https://example.net/second", in: &browser, new: true)
        let split = try #require(browser.splitTabs(first.tabID, second.tabID, share: 0.4).snapshot.rows.first?.splits.first)
        let kept = open("file:///C:/fixture/kept.html", in: &browser, new: true)
        let parent = try #require(browser.createFolder(name: "Reading").snapshot.rows.first?.folders.first)
        let child = try #require(browser.createFolder(name: "Later", parentID: parent.id).snapshot.rows.first?.folders.last)
        _ = browser.setFolderOpen(child.id, open: false)
        #expect(browser.setTabPlacement(kept.tabID, placement: .kept, folderID: child.id, name: "Reference").accepted)
        let third = open("https://example.net/third", in: &browser, new: true)
        let privateTab = browser.newTab(privacy: .private).selection.surface
        commit("https://example.net/private", on: privateTab, in: &browser)
        #expect(browser.splitTabs(third.tabID, privateTab.tabID).accepted)
        #expect(browser.selectTab(privateTab.tabID).accepted)
        _ = browser.selectSpace(secondSpace)
        let other = open("https://example.net/other", in: &browser)
        _ = browser.selectSpace(firstSpace)

        var restored = try #require(BrowserModel.restore(browser.savedWindow))
        let row = try #require(restored.currentUpdate.snapshot.rows.first)
        #expect(row.tabs.map(\.surface.tabID) == [kept.tabID, first.tabID, second.tabID, third.tabID])
        #expect(row.tabs.first?.name == "Reference")
        #expect(row.tabs.first?.folderID == child.id)
        #expect(row.folders.map(\.name) == ["Reading", "Later"])
        #expect(row.folders.last?.parentID == parent.id)
        #expect(row.folders.last?.open == false)
        #expect(row.splits == [split])
        #expect(row.selectedTabID == nil)
        #expect(restored.currentUpdate.snapshot.visibleSurfaces.isEmpty)
        #expect(restored.selectSpace(secondSpace)?.selection.surface.tabID == other.tabID)
        #expect(restored.selection.surface != other)
    }

    @Test func removingAFolderKeepsItsTabsAndNestedFoldersInBothWindows() throws {
        let first = UUID(), second = UUID(), space = UUID()
        var session = try #require(BrowserSession(windowID: first, spaces: [.init(id: space, ownSignIns: false)]))
        let row = try #require(session.perform(in: first) { browser in
            let root = browser.createFolder(name: "Reading").snapshot.rows[0].folders[0].id
            let nested = browser.createFolder(name: "Later", parentID: root).snapshot.rows[0].folders[1].id
            let a = open("https://example.net/first", in: &browser)
            let b = open("https://example.net/second", in: &browser, new: true)
            _ = browser.setTabPlacement(a.tabID, placement: .kept, folderID: root)
            return browser.setTabPlacement(b.tabID, placement: .kept, folderID: nested)
        }).snapshot.rows[0]
        let root = row.folders[0].id, nested = row.folders[1].id
        let opened = session.openWindow(second)
        #expect(opened)
        let secondTabs = try #require(session.update(for: second)).snapshot.rows[0].tabs.map(\.surface)
        _ = session.perform(in: second) { $0.removeFolder(root) }
        for (id, surfaces) in [(first, row.tabs.map(\.surface)), (second, secondTabs)] {
            let restored = try #require(session.update(for: id)).snapshot.rows[0]
            #expect(restored.tabs.map(\.surface) == surfaces)
            #expect(restored.tabs.map(\.folderID) == [nil, nested])
            #expect(restored.folders.map(\.id) == [nested])
            #expect(restored.folders.first?.parentID == nil)
        }
    }

    @Test func undoingASpaceMoveReturnsAKeptTabToItsFolder() throws {
        let first = UUID(), second = UUID()
        var browser = try #require(BrowserModel(spaces: [
            .init(id: first, ownSignIns: false), .init(id: second, ownSignIns: true)
        ]))
        let tab = open("https://example.net/reading", in: &browser)
        let folder = try #require(browser.createFolder(name: "Reading").snapshot.rows[0].folders.first)
        _ = browser.setTabPlacement(tab.tabID, placement: .kept, folderID: folder.id)
        let moved = browser.moveTab(tab.tabID, to: second)
        #expect(moved.snapshot.rows[1].tabs.first?.folderID == nil)
        let undone = browser.undoMove()
        #expect(undone.snapshot.rows[0].tabs.first?.folderID == folder.id)
        #expect(undone.snapshot.rows[0].tabs.first?.placement == .kept)
    }

    private func open(_ url: String, in browser: inout BrowserModel, new: Bool = false) -> PageSurface {
        let surface = (new ? browser.newTab(text: url) : browser.submit(url)).selection.surface
        commit(url, on: surface, in: &browser)
        return surface
    }

    private func commit(_ url: String, on surface: PageSurface, in browser: inout BrowserModel) {
        #expect(browser.observe(.init(kind: .started, surface: surface, navigationID: 1, url: url)).accepted)
        #expect(browser.observe(.init(kind: .completed, surface: surface, navigationID: 1, url: url)).accepted)
    }
}
