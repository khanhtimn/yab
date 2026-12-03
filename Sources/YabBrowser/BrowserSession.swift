import Foundation

package enum BrowserTabPlacement: String, Codable, CaseIterable {
    case sharedPin, pin, kept, today

    var isPinned: Bool { self == .pin || self == .sharedPin }
}

package enum BrowserTabPrivacy: String, Codable {
    case regular, `private`, agent
}

package struct BrowserFolder: Codable, Equatable {
    package let id: UUID
    package let name: String
    package let parentID: UUID?
    package let open: Bool
    package let customMark: String?
    package let color: String?

    package init(id: UUID = UUID(), name: String, parentID: UUID? = nil, open: Bool = true,
                 customMark: String? = nil, color: String? = nil) {
        self.id = id
        self.name = name
        self.parentID = parentID
        self.open = open
        self.customMark = customMark
        self.color = color
    }
}

struct BrowserTabPlacementDetails: Codable, Equatable {
    var placement: BrowserTabPlacement = .today
    var mirrorID: UUID?
    var folderID: UUID?
    var pin: String?
    var name: String?
    var customMark: String?
    var home: String?
    var homeTitle: String?
}

struct SavedBrowserTab: Codable, Equatable {
    let id: UUID
    let address: String
    let title: String?
    let details: BrowserTabPlacementDetails

    static func writes(_ address: String) -> Bool {
        guard let url = URL(string: address) else { return false }
        return url.isFileURL || (["http", "https"].contains(url.scheme?.lowercased()) && url.host()?.isEmpty == false)
    }
}

struct SavedBrowserRow: Codable, Equatable {
    let id: UUID
    let name: String
    let profileID: UUID
    let tabs: [SavedBrowserTab]
    let folders: [BrowserFolder]
    let selectedTabID: UUID?
    let splits: [BrowserSplit]
}

package struct SavedBrowserWindow: Codable, Equatable {
    package let id: UUID
    let activeSpaceID: UUID
    let rows: [SavedBrowserRow]
    let sharedPins: [SavedBrowserTab]
    let sharedSplits: [BrowserSplit]
}

package struct SavedBrowserSession: Codable, Equatable {
    package static let currentVersion = 1
    package let version: Int
    package let revision: UInt64
    package let windows: [SavedBrowserWindow]

    init(revision: UInt64, windows: [SavedBrowserWindow]) {
        version = Self.currentVersion
        self.revision = revision
        self.windows = windows
    }
}

// The native host serializes commands for all of its windows through this
// model. Mirroring changes placement, while each window owns its own pages.
package struct BrowserSession {
    private var windows: [BrowserModel]
    private let searchTemplate: String?
    package let privateOnly: Bool
    package private(set) var saved: SavedBrowserSession

    package init?(windowID: UUID, spaces: [WebsiteProfileMembership], searchTemplate: String? = nil,
                  privateOnly: Bool = false) {
        guard let first = BrowserModel(windowID: windowID, spaces: spaces, searchTemplate: searchTemplate,
                                       privateOnly: privateOnly) else { return nil }
        self.init(windows: [first], revision: 0, searchTemplate: searchTemplate, privateOnly: privateOnly)
    }

    private init(windows: [BrowserModel], revision: UInt64, searchTemplate: String?, privateOnly: Bool = false) {
        self.windows = windows
        self.searchTemplate = searchTemplate
        self.privateOnly = privateOnly
        saved = SavedBrowserSession(revision: revision, windows: privateOnly ? [] : windows.map(\.savedWindow))
    }

    package static func restore(_ saved: SavedBrowserSession, searchTemplate: String? = nil) -> BrowserSession? {
        guard saved.version == SavedBrowserSession.currentVersion, let first = saved.windows.first,
              Set(saved.windows.map(\.id)).count == saved.windows.count,
              saved.windows.allSatisfy({ window in
                  window.rows.elementsEqual(first.rows) { $0.id == $1.id && $0.name == $1.name && $0.profileID == $1.profileID }
              }) else { return nil }
        let tabs = saved.windows.flatMap { $0.sharedPins + $0.rows.flatMap(\.tabs) }
        guard Set(tabs.map(\.id)).count == tabs.count else { return nil }
        let windows = saved.windows.compactMap { BrowserModel.restore($0, searchTemplate: searchTemplate) }
        guard windows.count == saved.windows.count else { return nil }
        return BrowserSession(windows: windows, revision: saved.revision, searchTemplate: searchTemplate)
    }

    package func update(for id: UUID) -> BrowserUpdate? {
        windows.first { $0.id == id }?.currentUpdate
    }

    package func offers(for text: String, on surface: PageSurface, capabilities: BrowserCapabilities, in id: UUID) -> BrowserUpdate? {
        windows.first { $0.id == id }?.offers(for: text, on: surface, capabilities: capabilities)
    }

    package func inspectDocument(_ document: PageDocument, in id: UUID) -> BrowserUpdate? {
        windows.first { $0.id == id }?.inspectDocument(document)
    }

    package mutating func openWindow(_ id: UUID, from sourceID: UUID? = nil) -> Bool {
        guard !privateOnly, !windows.contains(where: { $0.id == id }),
              let source = sourceID.map({ source in windows.first { $0.id == source } }) ?? windows.first else { return false }
        windows.append(source.newWindow(id, searchTemplate: searchTemplate))
        save()
        return true
    }

    package mutating func closeWindow(_ id: UUID) -> BrowserUpdate? {
        guard windows.count > 1, let index = windows.firstIndex(where: { $0.id == id }) else { return nil }
        windows.remove(at: index)
        save()
        return windows[0].currentUpdate
    }

    package mutating func perform(in id: UUID, _ command: (inout BrowserModel) -> BrowserUpdate?) -> BrowserUpdate? {
        guard let index = windows.firstIndex(where: { $0.id == id }) else { return nil }
        let before = windows[index]
        guard let update = command(&windows[index]) else { return nil }
        guard update.accepted else { return update }
        let source = windows[index]
        for other in windows.indices where other != index {
            windows[other].follow(source, previous: before)
        }
        save()
        return update
    }

    private mutating func save() {
        guard !privateOnly else { return }
        let next = windows.map(\.savedWindow)
        if next != saved.windows {
            saved = SavedBrowserSession(revision: saved.revision &+ 1, windows: next)
        }
    }
}
