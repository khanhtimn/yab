import Foundation

package struct PageSurface: Codable, Equatable {
    package let tabID: UUID
    package let generation: UInt64
}

package struct PageDocument: Codable, Equatable {
    package let surface: PageSurface
    package let navigationID: UInt64
}

package struct BrowserSelection: Codable, Equatable {
    package let windowID: UUID
    package let spaceID: UUID
    package let profileID: UUID
    package let privateSessionID: UUID?
    package let surface: PageSurface
    package let url: String?
    package let title: String?
    package let rendererFailed: Bool
    package let document: PageDocument?
}

package struct BrowserUpdate: Encodable {
    package let selection: BrowserSelection
    package let snapshot: BrowserSnapshot
    package let navigations: [BrowserNavigation]
    package let navigateTo: String?
    package let accepted: Bool
    package let field: BrowserFieldOffers?
    package let commandEffect: BrowserCommandEffect?
    package var sessionRevision: UInt64? = nil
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
    package let folders: [BrowserFolder]
    package let selectedTabID: UUID?
    package let splits: [BrowserSplit]
}

package struct BrowserTab: Encodable {
    package let surface: PageSurface
    package let url: String?
    package let title: String?
    package let placement: BrowserTabPlacement
    package let privacy: BrowserTabPrivacy
    package let privateSessionID: UUID?
    package let canPlace: Bool
    package let mirrorID: UUID?
    package let folderID: UUID?
    package let pin: String?
    package let name: String?
    package let customMark: String?
    package let home: String?
    package let homeTitle: String?
    package let rendererFailed: Bool
}

package struct BrowserSplit: Codable, Equatable {
    package let id: UUID
    package let firstTabID: UUID
    package let secondTabID: UUID
    package let share: Double

    var tabIDs: [UUID] { [firstTabID, secondTabID] }

    func remapped(_ tabIDs: [UUID: UUID]) -> BrowserSplit? {
        guard let first = tabIDs[firstTabID], let second = tabIDs[secondTabID] else { return nil }
        return BrowserSplit(id: id, firstTabID: first, secondTabID: second, share: share)
    }
}

package struct BrowserNavigation: Encodable {
    package let surface: PageSurface
    package let url: String
}

package struct PageObservation: Codable {
    package enum Kind: String, Codable { case started, completed, openLink, rendererFailed }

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
        var documentNavigation: UInt64?
        var navigating = false
        var rendererFailed = false
        var requestedURL: String?
        var loadingURL: String?
        var privacy: BrowserTabPrivacy = .regular
        var privateSessionID: UUID?
        var needsUserAttention = false
        var details = BrowserTabPlacementDetails()

        var id: UUID { surface.tabID }
        var document: PageDocument? {
            guard !rendererFailed, requestedURL == nil, let documentNavigation else { return nil }
            return PageDocument(surface: surface, navigationID: documentNavigation)
        }
        var addressToCarry: String? { requestedURL ?? loadingURL ?? url }
        var canPlace: Bool { privacy == .regular && url.map(SavedBrowserTab.writes) == true }
        var snapshot: BrowserTab {
            BrowserTab(surface: surface, url: url, title: title, placement: details.placement, privacy: privacy,
                       privateSessionID: privateSessionID,
                       canPlace: canPlace, mirrorID: details.mirrorID, folderID: details.folderID, pin: details.pin, name: details.name,
                       customMark: details.customMark, home: details.home, homeTitle: details.homeTitle,
                       rendererFailed: rendererFailed)
        }
        var navigation: BrowserNavigation? { addressToCarry.map { BrowserNavigation(surface: surface, url: $0) } }

        func saved(visible: Bool) -> SavedBrowserTab? {
            guard privacy != .private, privacy != .agent || needsUserAttention || visible,
                  let address = requestedURL ?? url ?? loadingURL, SavedBrowserTab.writes(address) else { return nil }
            return SavedBrowserTab(id: id, address: address, title: address == url ? title : nil, details: details)
        }

        static func restored(_ entry: SavedBrowserTab, id: UUID? = nil) -> Tab {
            Tab(surface: PageSurface(tabID: id ?? entry.id, generation: UInt64.random(in: 2...UInt64.max / 2)),
                url: entry.address, title: entry.title, details: entry.details)
        }
    }

    private struct Move {
        struct Placement {
            let originalID: UUID
            let arrivedID: UUID
            let index: Int
            let folderID: UUID?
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
        var folders: [BrowserFolder] = []
        var selectedTabID: UUID?
        var splits: [BrowserSplit] = []
        var history: [BrowserOffer] = []

        var selectedIndex: Int? { tabs.firstIndex { $0.id == selectedTabID } }
        var selectedTab: Tab? { selectedIndex.map { tabs[$0] } }
        var snapshot: BrowserRow {
            BrowserRow(id: id, name: name, profileID: profileID, tabs: tabs.map(\.snapshot), folders: folders,
                       selectedTabID: selectedTabID, splits: splits)
        }

        func split(containing id: UUID) -> BrowserSplit? {
            splits.first { $0.firstTabID == id || $0.secondTabID == id }
        }

        mutating func append(_ tab: Tab) {
            tabs.append(tab)
            selectedTabID = tab.id
        }

        mutating func orderPlacements() {
            let inOrder = tabs
            tabs = BrowserTabPlacement.allCases.flatMap { placement in inOrder.filter { $0.details.placement == placement } }
        }

        func includesFolder(_ id: UUID?) -> Bool { id.map { id in folders.contains { $0.id == id } } ?? true }

        mutating func removeFolder(_ id: UUID) {
            guard let index = folders.firstIndex(where: { $0.id == id }) else { return }
            let parent = folders.remove(at: index).parentID
            for index in folders.indices where folders[index].parentID == id {
                let folder = folders[index]
                folders[index] = BrowserFolder(id: folder.id, name: folder.name, parentID: parent, open: folder.open,
                                               customMark: folder.customMark, color: folder.color)
            }
            for index in tabs.indices where tabs[index].details.folderID == id {
                tabs[index].details.folderID = parent
            }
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
    package var id: UUID { windowID }
    private var rows: [Row]
    private var active = 0
    private var lastMove: Move?
    private let searchRoute: BrowserSearchRoute?
    private let privateOnly: Bool
    // Shared pins are mounted in the active row or parked here. Parked Space
    // rows refer to them by ID so one window has one live page for each pin.
    private var parkedPins: [Tab] = []
    private var sharedSplits: [BrowserSplit] = []

    private var sharedPins: [Tab] {
        showsPins(in: active) ? rows[active].tabs.filter { $0.details.placement == .sharedPin } : parkedPins
    }

    private func showsPins(in index: Int) -> Bool {
        rows[index].profileID == WebsiteProfileMembership.defaultID
    }

    private func projectedRow(at index: Int) -> Row {
        var row = rows[index]
        if showsPins(in: index) {
            if index != active { row.tabs = sharedPins + row.tabs }
            row.splits = sharedSplits + row.splits
        }
        return row
    }

    private mutating func parkPins() {
        guard showsPins(in: active) else { return }
        parkedPins = sharedPins
        rows[active].tabs.removeAll { $0.details.placement == .sharedPin }
    }

    private mutating func mountPins() {
        guard showsPins(in: active) else { return }
        rows[active].tabs = parkedPins + rows[active].tabs
        parkedPins = []
    }

    package init?(windowID: UUID = UUID(), spaces: [WebsiteProfileMembership], searchTemplate: String? = nil,
                  privateOnly: Bool = false) {
        guard !spaces.isEmpty, Set(spaces.map(\.id)).count == spaces.count, !privateOnly || spaces.count == 1 else { return nil }
        self.windowID = windowID
        self.privateOnly = privateOnly
        rows = spaces.enumerated().map { index, space in
            let name = space.name ?? (spaces.count == 1 ? "Default" : "Space \(index + 1)")
            var row = Row(id: space.id, name: name, profileID: space.profileID)
            if !privateOnly { row.append(Tab(isInitialBlank: true)) }
            return row
        }
        searchRoute = BrowserSearchRoute(searchTemplate ?? Address.defaultSearchTemplate)
        if privateOnly { _ = newTab(privacy: .private) }
    }

    package var selection: BrowserSelection {
        let row = projectedRow(at: active)
        let tab = row.selectedTab
        return BrowserSelection(windowID: windowID, spaceID: row.id, profileID: row.profileID,
                                privateSessionID: tab?.privateSessionID,
                                surface: tab?.surface ?? PageSurface(tabID: row.id, generation: 0),
                                url: tab?.url, title: tab?.title, rendererFailed: tab?.rendererFailed ?? false,
                                document: tab?.document)
    }

    private var visibleSurfaces: [PageSurface] {
        let row = projectedRow(at: active)
        guard let tab = row.selectedTab else { return [] }
        guard let split = row.split(containing: tab.id) else { return [tab.surface] }
        return split.tabIDs.compactMap { id in row.tabs.first { $0.id == id }?.surface }
    }

    package var currentUpdate: BrowserUpdate { update() }

    private func update(navigations: [BrowserNavigation] = [], legacyNavigation: String? = nil,
                        accepted: Bool = true, field: BrowserFieldOffers? = nil,
                        commandEffect: BrowserCommandEffect? = nil) -> BrowserUpdate {
        let snapshot = BrowserSnapshot(activeSpaceID: rows[active].id, rows: rows.indices.map { projectedRow(at: $0).snapshot },
                                       visibleSurfaces: visibleSurfaces, canUndoMove: lastMove != nil)
        return BrowserUpdate(selection: selection, snapshot: snapshot, navigations: navigations,
                             navigateTo: legacyNavigation ?? navigations.first { $0.surface == selection.surface }?.url,
                             accepted: accepted, field: field, commandEffect: commandEffect)
    }

    package mutating func selectSpace(_ id: UUID) -> BrowserUpdate? {
        guard let index = rows.firstIndex(where: { $0.id == id }) else { return nil }
        guard active != index else { return update() }
        parkPins()
        active = index
        mountPins()
        return update(legacyNavigation: selection.url)
    }

    package mutating func newTab(text: String? = nil, privacy: BrowserTabPrivacy? = nil) -> BrowserUpdate {
        let kind = privateOnly ? .private : privacy ?? (rows[active].selectedTab?.privacy == .private ? .private : .regular)
        rows[active].append(Tab(privacy: kind, privateSessionID: kind == .private ? UUID() : nil))
        return text.map { submit($0) } ?? update()
    }

    package mutating func openFrom(_ source: PageSurface, url: String? = nil, navigationID: UInt64? = nil) -> BrowserUpdate {
        guard let tab = rows[active].tabs.first(where: { $0.surface == source }),
              let session = tab.privateSessionID,
              navigationID.map({ $0 == tab.document?.navigationID }) ?? true else { return update(accepted: false) }
        var address: URL?
        if let url {
            guard let target = URL(string: url), ["http", "https"].contains(target.scheme?.lowercased()),
                  target.host()?.isEmpty == false else { return update(accepted: false) }
            address = target
        }
        rows[active].append(Tab(privacy: .private, privateSessionID: session))
        return navigate(to: address?.absoluteString)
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

    package mutating func splitTabs(_ first: UUID, _ second: UUID, share: Double = 0.5) -> BrowserUpdate {
        let row = projectedRow(at: active)
        guard share > 0, share < 1, first != second, row.split(containing: first) == nil, row.split(containing: second) == nil,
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
        rows[active].orderPlacements()
        let split = BrowserSplit(id: UUID(), firstTabID: first, secondTabID: second, share: share)
        if [firstIndex, secondIndex].allSatisfy({ row.tabs[$0].details.placement == .sharedPin }) {
            sharedSplits.append(split)
            for index in rows.indices { rows[index].splits.removeAll { $0.tabIDs.contains(where: split.tabIDs.contains) } }
        } else {
            rows[active].splits.append(split)
        }
        rows[active].selectedTabID = keepSecond ? second : first
        return update()
    }

    package mutating func unsplitTab(_ id: UUID) -> BrowserUpdate {
        guard let split = projectedRow(at: active).split(containing: id) else { return update(accepted: false) }
        rows[active].splits.removeAll { $0.id == split.id }
        sharedSplits.removeAll { $0.id == split.id }
        return update()
    }

    package mutating func createSpace(name: String, ownSignIns: Bool) -> BrowserUpdate {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !privateOnly, !name.isEmpty, !rows.contains(where: { $0.name.localizedCaseInsensitiveCompare(name) == .orderedSame })
        else { return update(accepted: false) }
        let id = UUID()
        parkPins()
        rows.append(Row(id: id, name: name, profileID: ownSignIns ? id : rows[active].profileID))
        active = rows.count - 1
        mountPins()
        return update()
    }

    package mutating func removeSpace(_ id: UUID) -> BrowserUpdate {
        guard rows.count > 1, let index = rows.firstIndex(where: { $0.id == id }) else { return update(accepted: false) }
        parkPins()
        rows.remove(at: index)
        if active == index {
            active = min(index, rows.count - 1)
        } else if active > index {
            active -= 1
        }
        mountPins()
        if lastMove?.sourceID == id || lastMove?.targetID == id { lastMove = nil }
        return update()
    }

    package mutating func moveTab(_ id: UUID, to spaceID: UUID) -> BrowserUpdate {
        guard let target = rows.firstIndex(where: { $0.id == spaceID }), target != active,
              rows[active].tabs.contains(where: { $0.id == id }) else { return update(accepted: false) }
        let source = projectedRow(at: active)
        let split = source.split(containing: id)
        let ids = split?.tabIDs ?? [id]
        let positions = ids.compactMap { id in source.tabs.firstIndex { $0.id == id } }
        let moving = positions.map { source.tabs[$0] }
        guard moving.allSatisfy({ $0.details.placement != .sharedPin }) else { return update(accepted: false) }
        let crossesProfiles = source.profileID != rows[target].profileID
        let arrived = moving.map { tab in
            var next = crossesProfiles && tab.privateSessionID == nil ? reopen(tab) : tab
            next.details.folderID = nil
            return next
        }
        let mapped = Dictionary(uniqueKeysWithValues: zip(ids, arrived.map(\.id)))
        lastMove = Move(sourceID: source.id, targetID: spaceID, selectedTabID: source.selectedTabID,
                        placements: zip(positions, arrived).map { index, tab in
                            Move.Placement(originalID: source.tabs[index].id, arrivedID: tab.id,
                                           index: index, folderID: source.tabs[index].details.folderID)
                        })
        rows[active].removeTabs(Set(ids))
        if rows[target].tabs.count == 1, rows[target].tabs[0].isInitialBlank {
            rows[target].tabs.removeAll()
            rows[target].selectedTabID = nil
        }
        rows[target].tabs += arrived
        rows[target].orderPlacements()
        if let split = split?.remapped(mapped) { rows[target].splits.append(split) }
        if rows[target].selectedTabID == nil { rows[target].selectedTabID = arrived.first?.id }
        return update(navigations: arrived.filter { !ids.contains($0.id) }.compactMap(\.navigation))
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
        let restored = returning.map { crossesProfiles && $0.privateSessionID == nil ? reopen($0) : $0 }
        let mapped = Dictionary(uniqueKeysWithValues: zip(returning.map(\.id), restored.map(\.id)))

        rows[target].removeTabs(ids)
        parkPins()
        for (placement, var tab) in zip(placements, restored) {
            tab.details.folderID = rows[source].includesFolder(placement.folderID) ? placement.folderID : nil
            let pinCount = showsPins(in: source) ? parkedPins.count : 0
            rows[source].tabs.insert(tab, at: min(max(placement.index - pinCount, 0), rows[source].tabs.count))
            if placement.originalID == move.selectedTabID { rows[source].selectedTabID = tab.id }
        }
        rows[source].splits += splits.compactMap { $0.remapped(mapped) }
        if rows[source].selectedTabID == nil { rows[source].selectedTabID = rows[source].tabs.first?.id }
        active = source
        mountPins()
        lastMove = nil
        return update(navigations: restored.filter { !ids.contains($0.id) }.compactMap(\.navigation))
    }

    private func reopen(_ tab: Tab) -> Tab {
        Tab(url: tab.addressToCarry, title: tab.title, privacy: tab.privacy,
            needsUserAttention: tab.needsUserAttention, details: tab.details)
    }

    package mutating func replaceSurface() -> BrowserUpdate {
        guard let index = rows[active].selectedIndex else { return update(accepted: false) }
        var tab = rows[active].tabs[index]
        tab.surface = PageSurface(tabID: tab.id, generation: tab.surface.generation + 1)
        tab.requestedURL = tab.addressToCarry
        tab.loadingURL = nil
        tab.lastNavigation = nil
        tab.documentNavigation = nil
        tab.navigating = false
        tab.rendererFailed = false
        rows[active].tabs[index] = tab
        return update(navigations: [tab.navigation].compactMap { $0 })
    }

    package mutating func recoverRenderer(_ surface: PageSurface) -> BrowserUpdate {
        let current = selection
        guard current.surface == surface, current.rendererFailed else { return update(accepted: false) }
        return replaceSurface()
    }

    package func inspectDocument(_ document: PageDocument) -> BrowserUpdate {
        update(accepted: selection.document == document)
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
        if rows[active].selectedTabID == nil { _ = newTab() }
        guard let index = rows[active].selectedIndex, !rows[active].tabs[index].rendererFailed else {
            return update(accepted: false)
        }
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
            let effect = BrowserCommandEffect(id: command.id, surface: surface,
                                              isFullScreen: command.id == .fullScreen ? command.isOn.map { !$0 } : nil,
                                              document: command.id == .developerTools ? selection.document : nil)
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
        let row = projectedRow(at: active)
        var commands: Set<BrowserCommandID> = [.newTab, .newPrivateTab]
        if !privateOnly { commands.formUnion([.newSpace, .newFolder]) }
        if !row.folders.isEmpty { commands.formUnion([.newFolderInside, .renameFolder, .removeFolder]) }
        if rows.count > 1 { commands.insert(.deleteSpace) }
        if lastMove != nil { commands.insert(.undoMove) }
        if let tab = row.selectedTab {
            if selection.document != nil { commands.insert(.developerTools) }
            commands.insert(.closeTab)
            if tab.privacy == .private { commands.insert(.newRelatedPrivateTab) }
            let selected = tab.id
            let split = row.split(containing: selected)
            let moving = Set(split?.tabIDs ?? [selected])
            if rows.count > 1, !row.tabs.contains(where: { moving.contains($0.id) && $0.details.placement == .sharedPin }) {
                commands.insert(.moveToSpace)
            }
            if tab.details.placement.isPinned {
                commands.insert(.unpinTab)
            } else {
                if tab.details.placement == .kept { commands.insert(.unkeepTab) }
                if tab.details.folderID != nil { commands.insert(.removeFromFolder) }
                if tab.canPlace {
                    commands.formUnion([.pinTab, .newFolderWithTab])
                    if tab.details.placement != .kept { commands.insert(.keepTab) }
                    if !row.folders.isEmpty { commands.insert(.moveToFolder) }
                }
            }
            if split != nil {
                commands.insert(.closeSplit)
            } else if row.tabs.contains(where: { $0.id != selected && row.split(containing: $0.id) == nil }) {
                commands.insert(.splitWith)
            }
        }
        return commands
    }

    package mutating func observe(_ event: PageObservation) -> BrowserUpdate {
        if event.kind == .openLink {
            guard visibleSurfaces.contains(event.surface), let url = event.url else { return update(accepted: false) }
            return openFrom(event.surface, url: url, navigationID: event.navigationID)
        }
        if let row = rows.firstIndex(where: { $0.tabs.contains { $0.surface == event.surface } }),
           let index = rows[row].tabs.firstIndex(where: { $0.surface == event.surface }) {
            guard Self.apply(event, to: &rows[row].tabs[index]) else { return update(accepted: false) }
            if event.kind == .completed, let url = event.url, rows[row].tabs[index].privacy == .regular {
                rows[row].recordVisit(url, title: event.title)
            }
            return update()
        }
        guard let index = parkedPins.firstIndex(where: { $0.surface == event.surface }) else { return update(accepted: false) }
        return update(accepted: Self.apply(event, to: &parkedPins[index]))
    }

    private static func apply(_ event: PageObservation, to tab: inout Tab) -> Bool {
        guard !tab.rendererFailed else { return false }
        switch event.kind {
        case .started:
            if let lastNavigation = tab.lastNavigation, event.navigationID <= lastNavigation {
                // A redirect repeats the ID of the navigation in progress.
                guard tab.navigating, event.navigationID == lastNavigation else { return false }
                tab.loadingURL = event.url ?? tab.loadingURL
            } else {
                tab.loadingURL = event.url ?? tab.requestedURL
                tab.requestedURL = nil
            }
            tab.lastNavigation = event.navigationID
            tab.documentNavigation = nil
            tab.navigating = true
            tab.isInitialBlank = false
        case .completed:
            guard tab.navigating, event.navigationID == tab.lastNavigation else { return false }
            tab.navigating = false
            tab.loadingURL = nil
            if let url = event.url {
                tab.documentNavigation = event.navigationID
                tab.url = url
                tab.title = event.title
            }
        case .rendererFailed:
            tab.rendererFailed = true
            tab.requestedURL = tab.url ?? tab.addressToCarry
            tab.loadingURL = nil
            tab.documentNavigation = nil
            tab.navigating = false
        case .openLink:
            return false
        }
        return true
    }
}

extension BrowserModel {
    package mutating func createFolder(name: String, parentID: UUID? = nil, tabID: UUID? = nil) -> BrowserUpdate {
        let folder = BrowserFolder(name: name.trimmingCharacters(in: .whitespacesAndNewlines), parentID: parentID)
        guard !privateOnly, !folder.name.isEmpty, rows[active].includesFolder(parentID) else { return update(accepted: false) }
        rows[active].folders.append(folder)
        if let tabID {
            let placed = setTabPlacement(tabID, placement: .kept, folderID: folder.id)
            if !placed.accepted { rows[active].folders.removeLast() }
            return placed.accepted ? placed : update(accepted: false)
        }
        return update()
    }

    package mutating func setFolderOpen(_ id: UUID, open: Bool) -> BrowserUpdate {
        guard let folder = rows[active].folders.first(where: { $0.id == id }) else { return update(accepted: false) }
        return updateFolder(BrowserFolder(id: id, name: folder.name, parentID: folder.parentID, open: open,
                                          customMark: folder.customMark, color: folder.color))
    }

    package mutating func updateFolder(_ folder: BrowserFolder) -> BrowserUpdate {
        guard !folder.name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
              let index = rows[active].folders.firstIndex(where: { $0.id == folder.id }) else { return update(accepted: false) }
        var folders = rows[active].folders
        folders[index] = folder
        guard Self.validFolders(folders) else { return update(accepted: false) }
        rows[active].folders = folders
        return update()
    }

    package mutating func removeFolder(_ id: UUID) -> BrowserUpdate {
        guard rows[active].includesFolder(id) else { return update(accepted: false) }
        rows[active].removeFolder(id)
        return update()
    }

    package mutating func setTabPlacement(_ id: UUID, placement: BrowserTabPlacement, folderID: UUID? = nil,
                                         pin: String? = nil, name: String? = nil, customMark: String? = nil) -> BrowserUpdate {
        let row = rows[active]
        guard let index = row.tabs.firstIndex(where: { $0.id == id }), row.includesFolder(folderID),
              !placement.isPinned || folderID == nil, placement != .sharedPin || showsPins(in: active) else {
            return update(accepted: false)
        }
        var tab = row.tabs[index]
        let previous = tab.details
        let durable = placement != .today
        guard !durable || tab.privacy == .regular && tab.saved(visible: false) != nil else { return update(accepted: false) }
        tab.details = BrowserTabPlacementDetails(
            placement: placement, mirrorID: durable ? previous.mirrorID ?? id : nil,
            folderID: folderID, pin: placement.isPinned ? pin ?? previous.pin : nil,
            name: name ?? previous.name, customMark: customMark ?? previous.customMark,
            home: durable ? previous.home ?? tab.saved(visible: false)?.address : nil,
            homeTitle: durable ? previous.homeTitle ?? tab.title : nil
        )
        rows[active].tabs[index] = tab
        rows[active].orderPlacements()
        if previous.placement == .sharedPin && placement != .sharedPin { forgetSharedPin(id, keepingActive: true) }
        return update()
    }

    package mutating func pinTab(_ id: UUID) -> BrowserUpdate {
        setTabPlacement(id, placement: showsPins(in: active) ? .sharedPin : .pin)
    }

    package mutating func reorderTab(_ id: UUID, before nextID: UUID) -> BrowserUpdate {
        let row = projectedRow(at: active)
        guard id != nextID, let from = row.tabs.firstIndex(where: { $0.id == id }),
              let to = row.tabs.firstIndex(where: { $0.id == nextID }),
              row.tabs[from].details.placement == row.tabs[to].details.placement,
              row.tabs[from].details.folderID == row.tabs[to].details.folderID,
              row.split(containing: id) == nil, row.split(containing: nextID) == nil else { return update(accepted: false) }
        let tab = rows[active].tabs.remove(at: from)
        rows[active].tabs.insert(tab, at: from < to ? to - 1 : to)
        return update()
    }

    package mutating func closeTab(_ id: UUID) -> BrowserUpdate {
        guard let tab = rows[active].tabs.first(where: { $0.id == id }) else { return update(accepted: false) }
        rows[active].removeTabs([id])
        if tab.details.placement == .sharedPin { forgetSharedPin(id, keepingActive: false) }
        return update()
    }

    package mutating func setAgentAttention(_ id: UUID, needed: Bool) -> BrowserUpdate {
        guard let index = rows[active].tabs.firstIndex(where: { $0.id == id && $0.privacy == .agent })
        else { return update(accepted: false) }
        rows[active].tabs[index].needsUserAttention = needed
        return update()
    }

    private mutating func forgetSharedPin(_ id: UUID, keepingActive: Bool) {
        sharedSplits.removeAll { $0.tabIDs.contains(id) }
        for index in rows.indices where !keepingActive || index != active {
            if rows[index].selectedTabID == id { rows[index].selectedTabID = nil }
            rows[index].splits.removeAll { $0.tabIDs.contains(id) }
        }
    }

    package var savedWindow: SavedBrowserWindow {
        let visible = Set(visibleSurfaces.map(\.tabID))
        let pins = sharedPins.compactMap { $0.saved(visible: visible.contains($0.id)) }
        let pinIDs = Set(pins.map(\.id))
        let savedRows = rows.indices.map { index in
            let row = rows[index]
            let tabs = row.tabs.filter { $0.details.placement != .sharedPin }
                .compactMap { $0.saved(visible: visible.contains($0.id)) }
            let eligible = Set(tabs.map(\.id)).union(showsPins(in: index) ? pinIDs : [])
            return SavedBrowserRow(id: row.id, name: row.name, profileID: row.profileID, tabs: tabs, folders: row.folders,
                                   selectedTabID: row.selectedTabID.flatMap { eligible.contains($0) ? $0 : nil },
                                   splits: row.splits.filter { $0.tabIDs.allSatisfy(eligible.contains) })
        }
        return SavedBrowserWindow(id: windowID, activeSpaceID: rows[active].id, rows: savedRows, sharedPins: pins,
                                  sharedSplits: sharedSplits.filter { $0.tabIDs.allSatisfy(pinIDs.contains) })
    }

    package static func restore(_ saved: SavedBrowserWindow, searchTemplate: String? = nil) -> BrowserModel? {
        guard let active = saved.rows.firstIndex(where: { $0.id == saved.activeSpaceID }),
              Set(saved.rows.map(\.id)).count == saved.rows.count else { return nil }
        let allTabs = saved.rows.flatMap(\.tabs) + saved.sharedPins
        guard Set(allTabs.map(\.id)).count == allTabs.count,
              allTabs.allSatisfy({ SavedBrowserTab.writes($0.address) }),
              saved.sharedPins.allSatisfy({ $0.details.placement == .sharedPin && $0.details.mirrorID != nil && $0.details.folderID == nil }),
              validSplits(saved.sharedSplits, ids: Set(saved.sharedPins.map(\.id))) else { return nil }
        var rows: [Row] = []
        let pinIDs = Set(saved.sharedPins.map(\.id))
        for entry in saved.rows {
            let eligible = Set(entry.tabs.map(\.id)).union(entry.profileID == WebsiteProfileMembership.defaultID ? pinIDs : [])
            guard validFolders(entry.folders),
                  validSplits(entry.splits, ids: eligible),
                  Set(entry.splits.flatMap(\.tabIDs)).isDisjoint(with: saved.sharedSplits.flatMap(\.tabIDs)),
                  entry.selectedTabID.map(eligible.contains) ?? true else { return nil }
            let folders = Set(entry.folders.map(\.id))
            guard entry.tabs.allSatisfy({
                $0.details.placement != .sharedPin && ($0.details.folderID.map(folders.contains) ?? true)
                    && ($0.details.placement == .today || $0.details.mirrorID != nil)
            }) else { return nil }
            rows.append(Row(id: entry.id, name: entry.name, profileID: entry.profileID, tabs: entry.tabs.map { Tab.restored($0) },
                            folders: entry.folders, selectedTabID: entry.selectedTabID, splits: entry.splits))
        }
        var browser = BrowserModel(windowID: saved.id, rows: rows, searchTemplate: searchTemplate)
        browser.active = active
        browser.parkedPins = saved.sharedPins.map { Tab.restored($0) }
        browser.sharedSplits = saved.sharedSplits
        browser.mountPins()
        return browser
    }

    private init(windowID: UUID, rows: [Row], searchTemplate: String?) {
        self.windowID = windowID
        self.privateOnly = false
        self.rows = rows
        self.searchRoute = BrowserSearchRoute(searchTemplate ?? Address.defaultSearchTemplate)
    }

    private static func validFolders(_ folders: [BrowserFolder]) -> Bool {
        let lookup = Dictionary(folders.map { ($0.id, $0) }, uniquingKeysWith: { first, _ in first })
        guard lookup.count == folders.count else { return false }
        return folders.allSatisfy { folder in
            var seen: Set<UUID> = [folder.id]
            var parent = folder.parentID
            while let id = parent {
                guard let ancestor = lookup[id], seen.insert(id).inserted else { return false }
                parent = ancestor.parentID
            }
            return true
        }
    }

    private static func validSplits(_ splits: [BrowserSplit], ids: Set<UUID>) -> Bool {
        let members = splits.flatMap(\.tabIDs)
        return Set(splits.map(\.id)).count == splits.count && Set(members).count == members.count
            && members.allSatisfy(ids.contains) && splits.allSatisfy { $0.share > 0 && $0.share < 1 }
    }
}

extension BrowserModel {
    private struct MirrorList: Equatable {
        let tabs: [SavedBrowserTab]
        let folders: [BrowserFolder]
        let splits: [BrowserSplit]

        init(tabs: [Tab] = [], folders: [BrowserFolder] = [], splits: [BrowserSplit] = []) {
            let entries = tabs.compactMap { $0.details.mirrorID == nil ? nil : $0.saved(visible: false) }
            let keys = Dictionary(entries.compactMap { entry in entry.details.mirrorID.map { (entry.id, $0) } },
                                  uniquingKeysWith: { first, _ in first })
            self.tabs = entries
            self.splits = splits.compactMap { $0.remapped(keys) }
            let byID = Dictionary(uniqueKeysWithValues: folders.map { ($0.id, $0) })
            var folderIDs: Set<UUID> = []
            for tab in entries {
                var id = tab.details.folderID
                while let found = id, folderIDs.insert(found).inserted { id = byID[found]?.parentID }
            }
            self.folders = folders.filter { folderIDs.contains($0.id) }
        }

        static func == (lhs: Self, rhs: Self) -> Bool {
            lhs.tabs.map(\.details) == rhs.tabs.map(\.details) && lhs.folders == rhs.folders && lhs.splits == rhs.splits
        }

        func copies(in existing: [Tab]) -> [Tab] {
            let byKey = Dictionary(existing.compactMap { tab in tab.details.mirrorID.map { ($0, tab) } },
                                   uniquingKeysWith: { first, _ in first })
            return tabs.map { entry in
                var copy = entry.details.mirrorID.flatMap { byKey[$0] } ?? Tab.restored(entry, id: UUID())
                copy.details = entry.details
                return copy
            }
        }
    }

    func newWindow(_ id: UUID, searchTemplate: String?) -> BrowserModel {
        var browser = BrowserModel(windowID: id, rows: rows.map { Row(id: $0.id, name: $0.name, profileID: $0.profileID) },
                                   searchTemplate: searchTemplate)
        browser.active = active
        browser.follow(self, previous: nil)
        return browser
    }

    mutating func follow(_ source: BrowserModel, previous: BrowserModel?) {
        if rows.map(\.id) != source.rows.map(\.id) {
            let current = rows[active].id
            parkPins()
            let existing = Dictionary(uniqueKeysWithValues: rows.map { ($0.id, $0) })
            rows = source.rows.map { existing[$0.id] ?? Row(id: $0.id, name: $0.name, profileID: $0.profileID) }
            active = rows.firstIndex { $0.id == current } ?? min(active, rows.count - 1)
            mountPins()
        }

        let newPins = MirrorList(tabs: source.sharedPins, splits: source.sharedSplits)
        let oldPins = previous.map { MirrorList(tabs: $0.sharedPins, splits: $0.sharedSplits) }
        if newPins != oldPins {
            let current = sharedPins
            let copies = newPins.copies(in: current)
            let keys = Dictionary(copies.compactMap { tab in tab.details.mirrorID.map { ($0, tab.id) } },
                                  uniquingKeysWith: { first, _ in first })
            let gone = Set(current.map(\.id)).subtracting(copies.map(\.id))
            if showsPins(in: active) { rows[active].removeTabs(gone) }
            for id in gone { forgetSharedPin(id, keepingActive: false) }
            parkPins()
            parkedPins = copies
            mountPins()
            sharedSplits = newPins.splits.compactMap { $0.remapped(keys) }
            let paired = Set(sharedSplits.flatMap(\.tabIDs))
            for index in rows.indices { rows[index].splits.removeAll { $0.tabIDs.contains(where: paired.contains) } }
        }

        for index in rows.indices {
            let row = source.rows[index]
            let old = previous?.rows.first { $0.id == row.id }
            let mirrors = MirrorList(tabs: row.tabs.filter { $0.details.placement != .sharedPin }, folders: row.folders)
            let before = old.map { MirrorList(tabs: $0.tabs.filter { $0.details.placement != .sharedPin }, folders: $0.folders) }
            for folder in before?.folders ?? [] where !row.includesFolder(folder.id) {
                rows[index].removeFolder(folder.id)
            }
            if mirrors != before { followKept(mirrors, at: index) }
        }
        if let move = lastMove, !rows.contains(where: { $0.id == move.sourceID }) || !rows.contains(where: { $0.id == move.targetID }) {
            lastMove = nil
        }
    }

    private mutating func followKept(_ list: MirrorList, at index: Int) {
        let row = rows[index]
        let current = row.tabs.filter { $0.details.placement != .sharedPin && $0.details.mirrorID != nil }
        let copies = list.copies(in: current)
        let copied = Set(copies.map(\.id))
        let paired = Set(row.splits.flatMap(\.tabIDs))
        var gone: Set<UUID> = []
        var demoted: [Tab] = []
        for var tab in current where !copied.contains(tab.id) {
            if tab.lastNavigation != nil || row.selectedTabID == tab.id || paired.contains(tab.id) {
                tab.details = BrowserTabPlacementDetails(name: tab.details.name, customMark: tab.details.customMark)
                demoted.append(tab)
            } else {
                gone.insert(tab.id)
            }
        }
        rows[index].removeTabs(gone)
        rows[index].tabs = copies + demoted + row.tabs.filter { $0.details.placement == .sharedPin || $0.details.mirrorID == nil }
        rows[index].orderPlacements()
        for folder in list.folders {
            if let found = rows[index].folders.firstIndex(where: { $0.id == folder.id }) {
                rows[index].folders[found] = folder
            } else {
                rows[index].folders.append(folder)
            }
        }
    }
}
