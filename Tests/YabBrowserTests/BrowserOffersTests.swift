import Foundation
import Testing
import YabBrowser

struct BrowserOffersTests {
    @Test func developerToolsRanksFirstAndCapturesTheCommittedDocument() throws {
        var browser = try #require(BrowserModel(spaces: [.init(id: WebsiteProfileMembership.defaultID, ownSignIns: false)]))
        let surface = browser.selection.surface
        let capabilities = BrowserCapabilities(canOpenDevTools: true)
        let words = "developer tools"
        let address = "https://example.net/inspect"
        let blank = browser.offers(for: words, on: surface, capabilities: capabilities)
        #expect(blank.field?.offers.map(\.kind) == [.search])

        let started = browser.observe(.init(kind: .started, surface: surface, navigationID: 1))
        #expect(started.accepted)
        let committed = browser.observe(.init(kind: .completed, surface: surface, navigationID: 1,
                                              url: address, title: "Developer Tools Guide"))
        let document = try #require(committed.selection.document)
        let field = try #require(browser.offers(for: words, on: surface, capabilities: capabilities).field)
        #expect(field.offers.map(\.kind) == [.command, .history, .search])
        let offer = try #require(field.offers.first)
        #expect(offer.command?.id == .developerTools && offer.command?.shortcut == "Ctrl+Shift+I")
        let accepted = browser.activateOffer(offer, from: field.context, text: words, on: surface, capabilities: capabilities)
        #expect(accepted.commandEffect?.document == document)
        #expect(!browser.activateOffer(offer, from: field.context, text: words, on: surface, capabilities: .init()).accepted)

        _ = browser.observe(.init(kind: .started, surface: surface, navigationID: 2))
        _ = browser.observe(.init(kind: .completed, surface: surface, navigationID: 2, url: address))
        #expect(browser.selection.document != document)
        #expect(!browser.activateOffer(offer, from: field.context, text: words, on: surface, capabilities: capabilities).accepted)
    }

    @Test func privateActionsRankFirstAndFollowTheActiveTab() throws {
        var browser = try #require(BrowserModel(spaces: [.init(id: WebsiteProfileMembership.defaultID, ownSignIns: false)]))
        let regular = browser.selection.surface
        let capabilities = BrowserCapabilities(canOpenPrivateWindow: true)
        let privateWindow = browser.offers(for: "open private window", on: regular, capabilities: capabilities)
        #expect(privateWindow.field?.offers.first?.command?.shortcut == "Ctrl+Shift+N")
        #expect(browser.offers(for: "new related private tab", on: regular, capabilities: capabilities)
            .field?.offers.first?.kind == .search)
        #expect(browser.observe(.init(kind: .started, surface: regular, navigationID: 1)).accepted)
        #expect(browser.observe(.init(kind: .completed, surface: regular, navigationID: 1,
                                     url: "https://example.net/private-tabs", title: "New Private Tab Guide")).accepted)
        let newTab = browser.offers(for: "new private tab", on: regular, capabilities: capabilities)
        #expect(newTab.field?.offers.map(\.kind) == [.command, .history, .search])
        #expect(newTab.field?.offers.first?.command?.id == .newPrivateTab)

        let privateTab = browser.newTab(privacy: .private).selection.surface
        let related = try #require(browser.offers(for: "new related private tab", on: privateTab,
                                                 capabilities: capabilities).field)
        #expect(related.offers.first?.command?.id == .newRelatedPrivateTab)
        let close = browser.offers(for: "close current tab", on: privateTab, capabilities: capabilities)
        #expect(close.field?.offers.first?.command?.shortcut == "Ctrl+W")
        let offer = try #require(related.offers.first)
        _ = browser.selectTab(regular.tabID)
        let stale = browser.activateOffer(offer, from: related.context, text: "new related private tab",
                                          on: privateTab, capabilities: capabilities)
        #expect(!stale.accepted)
    }

    @Test func sessionCommandsRespectPlacementAndRankAheadOfMatchingHistory() throws {
        var browser = try #require(BrowserModel(spaces: [.init(id: WebsiteProfileMembership.defaultID, ownSignIns: false)]))
        let surface = browser.selection.surface
        let url = "https://example.net/pin-help"
        #expect(browser.observe(.init(kind: .started, surface: surface, navigationID: 1)).accepted)
        #expect(browser.observe(.init(kind: .completed, surface: surface, navigationID: 1,
                                     url: url, title: "Pin Tab help")).accepted)
        let field = try #require(browser.offers(for: "pin tab", on: surface, capabilities: .init()).field)
        #expect(field.offers.map(\.kind) == [.command, .history, .search])
        let offer = try #require(field.offers.first)
        #expect(offer.command?.isOn == false)
        let activation = browser.activateOffer(offer, from: field.context, text: "pin tab", on: surface, capabilities: .init())
        #expect(activation.commandEffect?.id == .pinTab)
        #expect(activation.commandEffect?.isFullScreen == nil)

        _ = browser.pinTab(surface.tabID)
        #expect(!browser.activateOffer(offer, from: field.context, text: "pin tab", on: surface, capabilities: .init()).accepted)
        let unpin = browser.offers(for: "unpin page", on: surface, capabilities: .init()).field?.offers.first
        #expect(unpin?.command?.id == .unpinTab && unpin?.command?.isOn == true)
        let window = browser.offers(for: "open window", on: surface, capabilities: .init(canOpenWindow: true)).field?.offers.first
        #expect(window?.command?.id == .newWindow && window?.command?.shortcut == "Ctrl+N")
        #expect(browser.offers(for: "open window", on: surface, capabilities: .init()).field?.offers.first?.kind == .search)
    }

    @Test func exactAvailableAliasLeadsHistoryAndSelectedProviderSearch() throws {
        var browser = try #require(BrowserModel(spaces: [
            .init(id: WebsiteProfileMembership.defaultID, ownSignIns: false),
        ], searchTemplate: "https://search.example/find?q=%s"))
        let surface = browser.selection.surface
        let page = "https://example.net/refresh-guide"
        #expect(browser.observe(.init(kind: .started, surface: surface, navigationID: 1)).accepted)
        #expect(browser.observe(.init(kind: .completed, surface: surface, navigationID: 1,
                                      url: page, title: "Refresh Guide")).accepted)

        let reply = browser.offers(for: "  REFRESH  ", on: surface, capabilities: .init(canReload: true))
        let rows = try #require(reply.field).offers
        #expect(rows.map(\.kind) == [.command, .history, .search])
        #expect(rows.first?.command?.id == .reload)
        #expect(rows.first?.label == "Reload Page")
        #expect(rows.first?.command?.aliases == ["refresh"])
        #expect(rows.first?.command?.shortcut == "Ctrl+R")
        #expect(rows.first?.command?.exactMatch == true)
        #expect(rows.dropFirst().first?.url == page)
        #expect(rows.last?.url == "https://search.example/find?q=REFRESH")
    }

    @Test func literalDestinationsAndInvalidPathsNeverBecomeSearchOrCommandOffers() throws {
        var browser = try #require(BrowserModel(spaces: [
            .init(id: WebsiteProfileMembership.defaultID, ownSignIns: false),
        ], searchTemplate: "https://search.example/find?q=%s"))
        let surface = browser.selection.surface
        let capabilities = BrowserCapabilities(canReload: true)
        let destinations: [(String, String, BrowserOffer.Kind)] = [
            ("example.net/refresh", "https://example.net/refresh", .address),
            ("nas:5000/refresh", "http://nas:5000/refresh", .address),
            (#"C:\Fixture Folder\refresh #4.html"#, "file:///C:/Fixture%20Folder/refresh%20%234.html", .file),
            (#"\\fixture-host\share\refresh.html"#, "file://fixture-host/share/refresh.html", .file),
            ("file:///C:/refresh.html", "file:///C:/refresh.html", .file),
        ]
        for (input, destination, kind) in destinations {
            let offers = try #require(browser.offers(for: input, on: surface, capabilities: capabilities).field).offers
            #expect(offers.map(\.kind) == [kind], "\(input)")
            #expect(offers.first?.url == destination, "\(input)")
            #expect(browser.submit(input).navigateTo == destination, "\(input)")
        }

        for input in [#"D:refresh.html"#, #"\\fixture-host"#, #"\\.\PhysicalDrive0"#, #"C:\fixture|4.html"#,
                      "file://", "chrome://settings", "javascript:refresh()", "https://", "example.net:70000",
                      "https://example.net/refresh\npage", "mailto:person@example.net"] {
            let offers = try #require(browser.offers(for: input, on: surface, capabilities: capabilities).field).offers
            #expect(offers.isEmpty, "\(input)")
            #expect(browser.submit(input).navigateTo == nil, "\(input)")
        }
        #expect(browser.submit("note:3").navigateTo == "https://search.example/find?q=note%3A3")
        #expect(browser.submit("recipe: apple pie").navigateTo == "https://search.example/find?q=recipe%3A%20apple%20pie")
    }

    @Test func activationRechecksTheInputSurfaceAndCommandState() throws {
        var browser = try #require(BrowserModel(spaces: [
            .init(id: WebsiteProfileMembership.defaultID, ownSignIns: false),
        ]))
        let surface = browser.selection.surface
        let capabilities = BrowserCapabilities(canReload: true, canFullScreen: true)
        let fullScreen = BrowserCapabilities(canReload: true, canFullScreen: true, isFullScreen: true)
        let prefix = try #require(browser.offers(for: "ref", on: surface, capabilities: capabilities).field)
        #expect(prefix.offers.map(\.kind) == [.search, .command])
        #expect(prefix.offers.last?.command?.exactMatch == false)
        let reload = try #require(prefix.offers.last)
        #expect(!browser.activateOffer(reload, from: prefix.context, text: "refr", on: surface, capabilities: capabilities).accepted)
        #expect(!browser.activateOffer(reload, from: prefix.context, text: "ref", on: surface, capabilities: .init()).accepted)
        let reloaded = browser.activateOffer(reload, from: prefix.context, text: "ref", on: surface, capabilities: capabilities)
        #expect(reloaded.commandEffect?.id == .reload)
        #expect(reloaded.commandEffect?.surface == surface)
        #expect(reloaded.navigateTo == nil)

        let enter = try #require(browser.offers(for: "full screen", on: surface, capabilities: capabilities).field)
        let enterOffer = try #require(enter.offers.first)
        #expect(enterOffer.label == "Enter Full Screen")
        #expect(enterOffer.command?.shortcut == "F11")
        #expect(enterOffer.command?.isOn == false)
        #expect(!browser.activateOffer(enterOffer, from: enter.context, text: "full screen", on: surface,
                                       capabilities: fullScreen).accepted)
        let entered = browser.activateOffer(enterOffer, from: enter.context, text: "full screen", on: surface,
                                             capabilities: capabilities)
        #expect(entered.commandEffect?.id == .fullScreen)
        #expect(entered.commandEffect?.isFullScreen == true)

        let exit = try #require(browser.offers(for: "full screen", on: surface, capabilities: fullScreen).field)
        let exitOffer = try #require(exit.offers.first)
        #expect(exitOffer.label == "Exit Full Screen")
        #expect(exitOffer.command?.id == enterOffer.command?.id)
        #expect(exitOffer.command?.isOn == true)
        #expect(browser.activateOffer(exitOffer, from: exit.context, text: "full screen", on: surface,
                                      capabilities: fullScreen).commandEffect?.isFullScreen == false)

        #expect(browser.observe(.init(kind: .started, surface: surface, navigationID: 1)).accepted)
        #expect(!browser.activateOffer(reload, from: prefix.context, text: "ref", on: surface, capabilities: capabilities).accepted)
        let loading = try #require(browser.offers(for: "ref", on: surface, capabilities: capabilities).field)
        #expect(browser.observe(.init(kind: .completed, surface: surface, navigationID: 1, url: "https://example.net/")).accepted)
        #expect(!browser.activateOffer(reload, from: loading.context, text: "ref", on: surface, capabilities: capabilities).accepted)

        let replacement = browser.replaceSurface().selection.surface
        #expect(!browser.offers(for: "ref", on: surface, capabilities: capabilities).accepted)
        #expect(!browser.activateOffer(reload, from: prefix.context, text: "ref", on: replacement, capabilities: capabilities).accepted)
        #expect(browser.submit("refresh").navigateTo == "https://www.google.com/search?q=refresh")
    }
}
