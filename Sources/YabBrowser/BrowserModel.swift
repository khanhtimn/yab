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

    package init(selection: BrowserSelection, navigateTo: String? = nil, accepted: Bool = true) {
        self.selection = selection
        self.navigateTo = navigateTo
        self.accepted = accepted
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
    }

    private let windowID: UUID
    private var rows: [UUID: Row]
    private var selected: UUID
    private var generation: UInt64 = 1
    private var lastNavigation: UInt64?
    private var navigating = false

    package init?(windowID: UUID = UUID(), spaces: [WebsiteProfileMembership]) {
        guard let first = spaces.first, Set(spaces.map(\.id)).count == spaces.count else { return nil }
        self.windowID = windowID
        rows = Dictionary(uniqueKeysWithValues: spaces.map { ($0.id, Row(membership: $0)) })
        selected = first.id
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
        let url = Address.destination(for: typed, searchTemplate: Address.defaultSearchTemplate)
        return BrowserUpdate(selection: selection, navigateTo: url?.absoluteString)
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
            }
        }
        return BrowserUpdate(selection: selection)
    }
}
