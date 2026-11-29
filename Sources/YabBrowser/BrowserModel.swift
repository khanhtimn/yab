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
    package let snapshot: BrowserSnapshot
    package let navigations: [BrowserNavigation]
    package let navigateTo: String?
    package let accepted: Bool
    package let field: BrowserFieldOffers?
    package let commandEffect: BrowserCommandEffect?
}

package struct BrowserSnapshot: Encodable {
    package let activeSpaceID: UUID
    package let rows: [BrowserRow]
    package let visibleSurfaces: [PageSurface]
    package let canUndoMove: Bool
}

package struct BrowserRow: Encodable {
    package let id: UUID
    package let name: String
    package let profileID: UUID
    package let tabs: [BrowserTab]
    package let selectedTabID: UUID?
    package let splits: [BrowserSplit]
}

package struct BrowserTab: Encodable {
    package let surface: PageSurface
    package let url: String?
    package let title: String?
}

package struct BrowserSplit: Encodable, Equatable {
    package let id: UUID
    package let firstTabID: UUID
    package let secondTabID: UUID

    var tabIDs: [UUID] { [firstTabID, secondTabID] }

    func remapped(_ tabIDs: [UUID: UUID]) -> BrowserSplit? {
        guard let first = tabIDs[firstTabID], let second = tabIDs[secondTabID] else { return nil }
        return BrowserSplit(id: id, firstTabID: first, secondTabID: second)
    }
}

package struct BrowserNavigation: Encodable {
    package let surface: PageSurface
    package let url: String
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
    private struct Tab {
        var surface = PageSurface(tabID: UUID(), generation: 1)
        var isInitialBlank = false
        var url: String?
        var title: String?
        var lastNavigation: UInt64?
        var navigating = false
        var requestedURL: String?
        var loadingURL: String?

        var id: UUID { surface.tabID }
        var addressToCarry: String? { requestedURL ?? loadingURL ?? url }
        var snapshot: BrowserTab { BrowserTab(surface: surface, url: url, title: title) }
        var navigation: BrowserNavigation? { addressToCarry.map { BrowserNavigation(surface: surface, url: $0) } }
    }

    private struct Move {
        struct Placement {
            let originalID: UUID
            let arrivedID: UUID
            let index: Int
        }

        let sourceID: UUID
        let targetID: UUID
        let selectedTabID: UUID?
        let placements: [Placement]
    }

    private struct Row {
        let id: UUID
        let name: String
        let profileID: UUID
        var tabs: [Tab] = []
        var selectedTabID: UUID?
        var splits: [BrowserSplit] = []
        var history: [BrowserOffer] = []

        var selectedIndex: Int? { tabs.firstIndex { $0.id == selectedTabID } }
        var selectedTab: Tab? { selectedIndex.map { tabs[$0] } }
        var snapshot: BrowserRow {
            BrowserRow(id: id, name: name, profileID: profileID, tabs: tabs.map(\.snapshot),
                       selectedTabID: selectedTabID, splits: splits)
        }

        func split(containing id: UUID) -> BrowserSplit? {
            splits.first { $0.firstTabID == id || $0.secondTabID == id }
        }

        mutating func append(_ tab: Tab) {
            tabs.append(tab)
            selectedTabID = tab.id
        }

        mutating func removeTabs(_ ids: Set<UUID>) {
            let first = tabs.firstIndex { ids.contains($0.id) }
            tabs.removeAll { ids.contains($0.id) }
            splits.removeAll { $0.tabIDs.contains(where: ids.contains) }
            if let selectedTabID, ids.contains(selectedTabID), let first {
                self.selectedTabID = tabs.isEmpty ? nil : tabs[min(first, tabs.count - 1)].id
            }
        }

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
    private var rows: [Row]
    private var active = 0
    private var lastMove: Move?
    private let searchRoute: BrowserSearchRoute?

    package init?(windowID: UUID = UUID(), spaces: [WebsiteProfileMembership], searchTemplate: String? = nil) {
        guard !spaces.isEmpty, Set(spaces.map(\.id)).count == spaces.count else { return nil }
        self.windowID = windowID
        rows = spaces.enumerated().map { index, space in
            let name = space.name ?? (spaces.count == 1 ? "Default" : "Space \(index + 1)")
            var row = Row(id: space.id, name: name, profileID: space.profileID)
            row.append(Tab(isInitialBlank: true))
            return row
        }
        searchRoute = BrowserSearchRoute(searchTemplate ?? Address.defaultSearchTemplate)
    }

    package var selection: BrowserSelection {
        let row = rows[active]
        let tab = row.selectedTab
        return BrowserSelection(windowID: windowID, spaceID: row.id, profileID: row.profileID,
                                surface: tab?.surface ?? PageSurface(tabID: row.id, generation: 0),
                                url: tab?.url, title: tab?.title)
    }

    private var visibleSurfaces: [PageSurface] {
        let row = rows[active]
        guard let tab = row.selectedTab else { return [] }
        guard let split = row.split(containing: tab.id) else { return [tab.surface] }
        return split.tabIDs.compactMap { id in row.tabs.first { $0.id == id }?.surface }
    }

    package var currentUpdate: BrowserUpdate { update() }

    private func update(navigations: [BrowserNavigation] = [], legacyNavigation: String? = nil,
                        accepted: Bool = true, field: BrowserFieldOffers? = nil,
                        commandEffect: BrowserCommandEffect? = nil) -> BrowserUpdate {
        let snapshot = BrowserSnapshot(activeSpaceID: rows[active].id, rows: rows.map(\.snapshot),
                                       visibleSurfaces: visibleSurfaces, canUndoMove: lastMove != nil)
        return BrowserUpdate(selection: selection, snapshot: snapshot, navigations: navigations,
                             navigateTo: legacyNavigation ?? navigations.first { $0.surface == selection.surface }?.url,
                             accepted: accepted, field: field, commandEffect: commandEffect)
    }

    package mutating func selectSpace(_ id: UUID) -> BrowserUpdate? {
        guard let index = rows.firstIndex(where: { $0.id == id }) else { return nil }
        guard active != index else { return update() }
        active = index
        return update(legacyNavigation: selection.url)
    }

    package mutating func newTab(text: String? = nil) -> BrowserUpdate {
        rows[active].append(Tab())
        return text.map { submit($0) } ?? update()
    }

    package mutating func selectTab(_ id: UUID) -> BrowserUpdate {
        guard rows[active].tabs.contains(where: { $0.id == id }) else { return update(accepted: false) }
        rows[active].selectedTabID = id
        return update()
    }

    package mutating func focusSurface(_ surface: PageSurface) -> BrowserUpdate {
        guard visibleSurfaces.contains(surface) else { return update(accepted: false) }
        return selectTab(surface.tabID)
    }

    package mutating func splitTabs(_ first: UUID, _ second: UUID) -> BrowserUpdate {
        let row = rows[active]
        guard first != second, row.split(containing: first) == nil, row.split(containing: second) == nil,
              let firstIndex = row.tabs.firstIndex(where: { $0.id == first }),
              let secondIndex = row.tabs.firstIndex(where: { $0.id == second }) else {
            return update(accepted: false)
        }
        let keepSecond = row.selectedTabID == second
        let anchor = keepSecond ? secondIndex : firstIndex
        let other = keepSecond ? firstIndex : secondIndex
        let tab = rows[active].tabs.remove(at: other)
        let adjustedAnchor = other < anchor ? anchor - 1 : anchor
        rows[active].tabs.insert(tab, at: keepSecond ? adjustedAnchor : adjustedAnchor + 1)
        rows[active].splits.append(BrowserSplit(id: UUID(), firstTabID: first, secondTabID: second))
        rows[active].selectedTabID = keepSecond ? second : first
        return update()
    }

    package mutating func unsplitTab(_ id: UUID) -> BrowserUpdate {
        guard let split = rows[active].split(containing: id) else { return update(accepted: false) }
        rows[active].splits.removeAll { $0.id == split.id }
        return update()
    }

    package mutating func createSpace(name: String, ownSignIns: Bool) -> BrowserUpdate {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty, !rows.contains(where: { $0.name.localizedCaseInsensitiveCompare(name) == .orderedSame })
        else { return update(accepted: false) }
        let id = UUID()
        rows.append(Row(id: id, name: name, profileID: ownSignIns ? id : rows[active].profileID))
        active = rows.count - 1
        return update()
    }

    package mutating func removeSpace(_ id: UUID) -> BrowserUpdate {
        guard rows.count > 1, let index = rows.firstIndex(where: { $0.id == id }) else { return update(accepted: false) }
        rows.remove(at: index)
        if active == index {
            active = min(index, rows.count - 1)
        } else if active > index {
            active -= 1
        }
        if lastMove?.sourceID == id || lastMove?.targetID == id { lastMove = nil }
        return update()
    }

    package mutating func moveTab(_ id: UUID, to spaceID: UUID) -> BrowserUpdate {
        guard let target = rows.firstIndex(where: { $0.id == spaceID }), target != active,
              rows[active].tabs.contains(where: { $0.id == id }) else { return update(accepted: false) }
        let source = rows[active]
        let split = source.split(containing: id)
        let ids = split?.tabIDs ?? [id]
        let positions = ids.compactMap { id in source.tabs.firstIndex { $0.id == id } }
        let moving = positions.map { source.tabs[$0] }
        let crossesProfiles = source.profileID != rows[target].profileID
        let arrived = crossesProfiles ? moving.map(reopen) : moving
        let mapped = Dictionary(uniqueKeysWithValues: zip(ids, arrived.map(\.id)))
        lastMove = Move(sourceID: source.id, targetID: spaceID, selectedTabID: source.selectedTabID,
                        placements: zip(positions, arrived).map { index, tab in
                            Move.Placement(originalID: source.tabs[index].id, arrivedID: tab.id, index: index)
                        })
        rows[active].removeTabs(Set(ids))
        if rows[target].tabs.count == 1, rows[target].tabs[0].isInitialBlank {
            rows[target].tabs.removeAll()
            rows[target].selectedTabID = nil
        }
        rows[target].tabs += arrived
        if let split = split?.remapped(mapped) { rows[target].splits.append(split) }
        if rows[target].selectedTabID == nil { rows[target].selectedTabID = arrived.first?.id }
        return update(navigations: crossesProfiles ? arrived.compactMap(\.navigation) : [])
    }

    package mutating func undoMove() -> BrowserUpdate {
        guard let move = lastMove,
              let source = rows.firstIndex(where: { $0.id == move.sourceID }),
              let target = rows.firstIndex(where: { $0.id == move.targetID }) else { return update(accepted: false) }
        let placements = move.placements.sorted { $0.index < $1.index }
        let returning = placements.compactMap { placement in rows[target].tabs.first { $0.id == placement.arrivedID } }
        guard returning.count == placements.count else { return update(accepted: false) }
        let ids = Set(returning.map(\.id))
        let splits = rows[target].splits.filter { $0.tabIDs.allSatisfy(ids.contains) }
        let crossesProfiles = rows[source].profileID != rows[target].profileID
        let restored = crossesProfiles ? returning.map(reopen) : returning
        let mapped = Dictionary(uniqueKeysWithValues: zip(returning.map(\.id), restored.map(\.id)))

        rows[target].removeTabs(ids)
        for (placement, tab) in zip(placements, restored) {
            rows[source].tabs.insert(tab, at: min(placement.index, rows[source].tabs.count))
            if placement.originalID == move.selectedTabID { rows[source].selectedTabID = tab.id }
        }
        rows[source].splits += splits.compactMap { $0.remapped(mapped) }
        if rows[source].selectedTabID == nil { rows[source].selectedTabID = rows[source].tabs.first?.id }
        active = source
        lastMove = nil
        return update(navigations: crossesProfiles ? restored.compactMap(\.navigation) : [])
    }

    private func reopen(_ tab: Tab) -> Tab {
        Tab(url: tab.addressToCarry, title: tab.title)
    }

    package mutating func replaceSurface() -> BrowserUpdate {
        guard let index = rows[active].selectedIndex else { return update(accepted: false) }
        var tab = rows[active].tabs[index]
        tab.surface = PageSurface(tabID: tab.id, generation: tab.surface.generation + 1)
        tab.requestedURL = tab.addressToCarry
        tab.loadingURL = nil
        tab.lastNavigation = nil
        tab.navigating = false
        rows[active].tabs[index] = tab
        return update(navigations: [tab.navigation].compactMap { $0 })
    }

    package mutating func submit(_ typed: String) -> BrowserUpdate {
        let url: URL?
        switch Address.windowsFieldIntent(for: typed) {
        case .address(let address), .file(let address): url = address
        case .query(let text): url = searchRoute?.url(for: text)
        case .none: url = nil
        }
        return navigate(to: url?.absoluteString)
    }

    private mutating func navigate(to url: String?) -> BrowserUpdate {
        guard let url else { return update() }
        if rows[active].selectedTabID == nil { rows[active].append(Tab()) }
        guard let index = rows[active].selectedIndex else { return update(accepted: false) }
        rows[active].tabs[index].isInitialBlank = false
        rows[active].tabs[index].requestedURL = url
        return update(navigations: [BrowserNavigation(surface: rows[active].tabs[index].surface, url: url)])
    }

    package func offers(for text: String, on surface: PageSurface, capabilities: BrowserCapabilities) -> BrowserUpdate {
        guard surface == selection.surface else { return update(accepted: false) }
        let context = offerContext(for: text, on: surface)
        return update(field: BrowserFieldOffers(context: context, offers: fieldOffers(text, capabilities)))
    }

    package mutating func activateOffer(_ offer: BrowserOffer, from context: BrowserOfferContext, text: String,
                                        on surface: PageSurface, capabilities: BrowserCapabilities) -> BrowserUpdate {
        guard surface == selection.surface, context == offerContext(for: text, on: surface),
              let current = fieldOffers(text, capabilities).first(where: { $0 == offer }) else {
            return update(accepted: false)
        }
        if let command = current.command {
            let effect = BrowserCommandEffect(id: command.id, surface: surface, isFullScreen: command.isOn.map { !$0 })
            return update(commandEffect: effect)
        }
        return navigate(to: current.url)
    }

    private func offerContext(for text: String, on surface: PageSurface) -> BrowserOfferContext {
        let tab = rows[active].selectedTab
        return BrowserOfferContext(text: text, surface: surface, navigationID: tab?.lastNavigation,
                                   isNavigating: tab?.navigating ?? false)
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
        let available = availableTabCommands
        let commands = BrowserCommandID.allCases.compactMap {
            $0.offer(matching: query, capabilities: capabilities, tabCommands: available)
        }
        let history = rows[active].history.lazy.filter {
            $0.label.localizedCaseInsensitiveContains(query) || $0.url?.localizedCaseInsensitiveContains(query) == true
        }.prefix(5)
        let search = searchRoute.flatMap { route in
            route.url(for: text).map { BrowserOffer(kind: .search, label: route.host, url: $0.absoluteString) }
        }
        return commands.filter { $0.command?.exactMatch == true } + history + [search].compactMap { $0 }
            + commands.filter { $0.command?.exactMatch == false }
    }

    private var availableTabCommands: Set<BrowserCommandID> {
        let row = rows[active]
        var commands: Set<BrowserCommandID> = [.newTab, .newSpace]
        if rows.count > 1 { commands.insert(.deleteSpace) }
        if lastMove != nil { commands.insert(.undoMove) }
        if let selected = row.selectedTabID {
            if rows.count > 1 { commands.insert(.moveToSpace) }
            if row.split(containing: selected) != nil {
                commands.insert(.closeSplit)
            } else if row.tabs.contains(where: { $0.id != selected && row.split(containing: $0.id) == nil }) {
                commands.insert(.splitWith)
            }
        }
        return commands
    }

    package mutating func observe(_ event: PageObservation) -> BrowserUpdate {
        guard let row = rows.firstIndex(where: { $0.tabs.contains { $0.surface == event.surface } }),
              let index = rows[row].tabs.firstIndex(where: { $0.surface == event.surface }) else {
            return update(accepted: false)
        }
        var tab = rows[row].tabs[index]
        switch event.kind {
        case .started:
            if let lastNavigation = tab.lastNavigation, event.navigationID <= lastNavigation {
                // A redirect repeats the ID of the navigation in progress.
                guard tab.navigating, event.navigationID == lastNavigation else { return update(accepted: false) }
                tab.loadingURL = event.url ?? tab.loadingURL
            } else {
                tab.loadingURL = event.url ?? tab.requestedURL
                tab.requestedURL = nil
            }
            tab.lastNavigation = event.navigationID
            tab.navigating = true
            tab.isInitialBlank = false
        case .completed:
            guard tab.navigating, event.navigationID == tab.lastNavigation else { return update(accepted: false) }
            tab.navigating = false
            tab.loadingURL = nil
            if let url = event.url {
                tab.url = url
                tab.title = event.title
                rows[row].recordVisit(url, title: event.title)
            }
        }
        rows[row].tabs[index] = tab
        return update()
    }
}
