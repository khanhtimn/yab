import Foundation

package struct PageSurface: Codable, Equatable {
    package let tabID: UUID
    package let generation: UInt64
}

package struct BrowserSelection: Codable, Equatable {
    package let windowID: UUID
    package let spaceID: UUID
    package let profileID: UUID
    package let surface: PageSurface
    package let url: String?
    package let title: String?
}

package struct BrowserUpdate: Encodable {
    package let selection: BrowserSelection
    package let navigateTo: String?
    package let accepted: Bool
    package let field: BrowserFieldOffers?
    package let commandEffect: BrowserCommandEffect?

    package init(selection: BrowserSelection, navigateTo: String? = nil, accepted: Bool = true,
                 field: BrowserFieldOffers? = nil, commandEffect: BrowserCommandEffect? = nil) {
        self.selection = selection
        self.navigateTo = navigateTo
        self.accepted = accepted
        self.field = field
        self.commandEffect = commandEffect
    }
}

package struct PageObservation: Codable {
    package enum Kind: String, Codable { case started, completed }

    let kind: Kind
    let surface: PageSurface
    let navigationID: UInt64
    let url: String?
    let title: String?

    package init(kind: Kind, surface: PageSurface, navigationID: UInt64, url: String? = nil, title: String? = nil) {
        self.kind = kind
        self.surface = surface
        self.navigationID = navigationID
        self.url = url
        self.title = title
    }
}

package struct BrowserModel {
    private struct Row {
        let membership: WebsiteProfileMembership
        let tabID = UUID()
        var url: String?
        var title: String?
        var history: [BrowserOffer] = []

        mutating func recordVisit(_ address: String, title: String?) {
            guard let url = URL(string: address), ["http", "https"].contains(url.scheme?.lowercased()),
                  url.host()?.isEmpty == false, url.user() == nil, url.password() == nil else { return }
            let address = url.absoluteString
            history.removeAll { $0.url == address }
            let label = title.flatMap { $0.isEmpty ? nil : $0 } ?? Address.shown(url)
            history.insert(BrowserOffer(kind: .history, label: label, url: address), at: 0)
            if history.count > 100 { history.removeLast() }
        }
    }

    private let windowID: UUID
    private var rows: [UUID: Row]
    private var selected: UUID
    private var generation: UInt64 = 1
    private var lastNavigation: UInt64?
    private var navigating = false
    private let searchRoute: BrowserSearchRoute?

    package init?(windowID: UUID = UUID(), spaces: [WebsiteProfileMembership], searchTemplate: String? = nil) {
        guard let first = spaces.first, Set(spaces.map(\.id)).count == spaces.count else { return nil }
        self.windowID = windowID
        rows = Dictionary(uniqueKeysWithValues: spaces.map { ($0.id, Row(membership: $0)) })
        selected = first.id
        searchRoute = BrowserSearchRoute(searchTemplate ?? Address.defaultSearchTemplate)
    }

    package var selection: BrowserSelection {
        let row = rows[selected]!
        return BrowserSelection(windowID: windowID, spaceID: selected, profileID: row.membership.profileID,
                                surface: PageSurface(tabID: row.tabID, generation: generation),
                                url: row.url, title: row.title)
    }

    package mutating func selectSpace(_ id: UUID) -> BrowserUpdate? {
        guard rows[id] != nil else { return nil }
        guard id != selected else { return BrowserUpdate(selection: selection) }
        selected = id
        return replaceSurface()
    }

    package mutating func replaceSurface() -> BrowserUpdate {
        generation += 1
        lastNavigation = nil
        navigating = false
        return BrowserUpdate(selection: selection, navigateTo: selection.url)
    }

    package func submit(_ typed: String) -> BrowserUpdate {
        let url: URL?
        switch Address.windowsFieldIntent(for: typed) {
        case .address(let address), .file(let address): url = address
        case .query(let text): url = searchRoute?.url(for: text)
        case .none: url = nil
        }
        return BrowserUpdate(selection: selection, navigateTo: url?.absoluteString)
    }

    package func offers(for text: String, on surface: PageSurface, capabilities: BrowserCapabilities) -> BrowserUpdate {
        guard surface == selection.surface else { return BrowserUpdate(selection: selection, accepted: false) }
        let context = offerContext(for: text, on: surface)
        return BrowserUpdate(selection: selection, field: BrowserFieldOffers(context: context, offers: fieldOffers(text, capabilities)))
    }

    package func activateOffer(_ offer: BrowserOffer, from context: BrowserOfferContext, text: String, on surface: PageSurface,
                               capabilities: BrowserCapabilities) -> BrowserUpdate {
        guard surface == selection.surface, context == offerContext(for: text, on: surface),
              let current = fieldOffers(text, capabilities).first(where: { $0 == offer }) else {
            return BrowserUpdate(selection: selection, accepted: false)
        }
        if let command = current.command {
            let effect = BrowserCommandEffect(id: command.id, surface: surface, isFullScreen: command.isOn.map { !$0 })
            return BrowserUpdate(selection: selection, commandEffect: effect)
        }
        return BrowserUpdate(selection: selection, navigateTo: current.url)
    }

    private func offerContext(for text: String, on surface: PageSurface) -> BrowserOfferContext {
        BrowserOfferContext(text: text, surface: surface, navigationID: lastNavigation, isNavigating: navigating)
    }

    private func fieldOffers(_ text: String, _ capabilities: BrowserCapabilities) -> [BrowserOffer] {
        switch Address.windowsFieldIntent(for: text) {
        case .address(let url):
            return [BrowserOffer(kind: .address, label: Address.shown(url), url: url.absoluteString)]
        case .file(let url):
            return [BrowserOffer(kind: .file, label: url.absoluteString, url: url.absoluteString)]
        case .query(let query):
            return queryOffers(query, capabilities)
        case .none:
            return []
        }
    }

    private func queryOffers(_ text: String, _ capabilities: BrowserCapabilities) -> [BrowserOffer] {
        let query = BrowserCommandID.normalized(text)
        let commands = BrowserCommandID.allCases.compactMap { $0.offer(matching: query, capabilities: capabilities) }
        let history = rows[selected]!.history.lazy.filter {
            $0.label.localizedCaseInsensitiveContains(query) || $0.url?.localizedCaseInsensitiveContains(query) == true
        }.prefix(5)
        let search = searchRoute.flatMap { route in
            route.url(for: text).map { BrowserOffer(kind: .search, label: route.host, url: $0.absoluteString) }
        }
        return commands.filter { $0.command?.exactMatch == true } + history + [search].compactMap { $0 }
            + commands.filter { $0.command?.exactMatch == false }
    }

    package mutating func observe(_ event: PageObservation) -> BrowserUpdate {
        let rejected = BrowserUpdate(selection: selection, accepted: false)
        guard event.surface == selection.surface else { return rejected }
        switch event.kind {
        case .started:
            if let lastNavigation, event.navigationID <= lastNavigation {
                // A redirect repeats the ID of the navigation in progress.
                guard navigating, event.navigationID == lastNavigation else { return rejected }
            }
            lastNavigation = event.navigationID
            navigating = true
        case .completed:
            guard navigating, event.navigationID == lastNavigation else { return rejected }
            navigating = false
            if let url = event.url {
                rows[selected]?.url = url
                rows[selected]?.title = event.title
                rows[selected]?.recordVisit(url, title: event.title)
            }
        }
        return BrowserUpdate(selection: selection)
    }
}
