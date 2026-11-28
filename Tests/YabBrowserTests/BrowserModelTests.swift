import Foundation
import Testing
import YabBrowser

struct BrowserModelTests {
    @Test func spacesWithSeparateTabsCanUseAnExistingWebsiteProfile() throws {
        let work = UUID()
        let shared = UUID()
        let separate = UUID()
        var browser = try #require(BrowserModel(spaces: [
            WebsiteProfileMembership(id: work, ownSignIns: true),
            WebsiteProfileMembership(id: shared, ownSignIns: true, signInWith: work),
            WebsiteProfileMembership(id: separate, ownSignIns: false, signInWith: work),
        ]))
        let first = browser.selection
        #expect(first.profileID == work)
        let sharedUpdate = browser.selectSpace(shared)
        let second = try #require(sharedUpdate).selection
        #expect(second.profileID == first.profileID)
        #expect(second.surface.tabID != first.surface.tabID)
        let separateUpdate = browser.selectSpace(separate)
        let third = try #require(separateUpdate).selection
        #expect(third.profileID == WebsiteProfileMembership.defaultID)
        let restored = browser.selectSpace(work)
        #expect(restored?.selection.surface.tabID == first.surface.tabID)
    }

    @Test func completionFromRetiredSurfaceCannotChangeTheCurrentPage() throws {
        var browser = try #require(BrowserModel(spaces: [
            WebsiteProfileMembership(id: WebsiteProfileMembership.defaultID, ownSignIns: false),
        ]))
        let origin = "http://127.0.0.1:8765"
        let retired = browser.selection.surface
        #expect(browser.submit("127.0.0.1:8765/old").navigateTo == origin + "/old")
        let oldStart = browser.observe(.init(kind: .started, surface: retired, navigationID: 1))
        #expect(oldStart.accepted)

        let replacement = browser.replaceSurface().selection.surface
        #expect(replacement.tabID == retired.tabID)
        #expect(replacement.generation != retired.generation)
        let newStart = browser.observe(.init(kind: .started, surface: replacement, navigationID: 1))
        #expect(newStart.accepted)
        let late = browser.observe(.init(kind: .completed, surface: retired, navigationID: 1,
                                         url: origin + "/old", title: "Retired page"))
        #expect(!late.accepted)
        let current = browser.observe(.init(kind: .completed, surface: replacement, navigationID: 1,
                                            url: origin + "/current", title: "Current page"))
        #expect(current.accepted)
        #expect(current.selection.url == origin + "/current")
        #expect(current.selection.title == "Current page")
    }
}
