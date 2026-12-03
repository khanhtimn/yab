import Foundation

package struct BrowserCapabilities: Codable {
    package let canReload: Bool
    package let canFullScreen: Bool
    package let isFullScreen: Bool
    package let canOpenWindow: Bool?
    package let canOpenPrivateWindow: Bool?
    package let canOpenDevTools: Bool?

    package init(canReload: Bool = false, canFullScreen: Bool = false, isFullScreen: Bool = false,
                 canOpenWindow: Bool = false, canOpenPrivateWindow: Bool = false, canOpenDevTools: Bool = false) {
        self.canReload = canReload
        self.canFullScreen = canFullScreen
        self.isFullScreen = isFullScreen
        self.canOpenWindow = canOpenWindow
        self.canOpenPrivateWindow = canOpenPrivateWindow
        self.canOpenDevTools = canOpenDevTools
    }
}

package struct BrowserOfferContext: Codable, Equatable {
    package let text: String
    package let surface: PageSurface
    package let navigationID: UInt64?
    package let isNavigating: Bool
}

package struct BrowserFieldOffers: Codable {
    package let context: BrowserOfferContext
    package let offers: [BrowserOffer]
}

package struct BrowserOffer: Codable, Equatable {
    package enum Kind: String, Codable { case address, file, history, search, command }

    package let kind: Kind
    package let label: String
    package let url: String?
    package let command: BrowserCommandOffer?

    init(kind: Kind, label: String, url: String? = nil, command: BrowserCommandOffer? = nil) {
        self.kind = kind
        self.label = label
        self.url = url
        self.command = command
    }
}

package enum BrowserCommandID: String, Codable, CaseIterable {
    case reload, fullScreen, developerTools
    case newTab, newSpace, deleteSpace, moveToSpace, splitWith, closeSplit, undoMove
    case newWindow, pinTab, unpinTab, keepTab, unkeepTab
    case newPrivateWindow, newPrivateTab, newRelatedPrivateTab, closeTab
    case newFolder, newFolderWithTab, moveToFolder, removeFromFolder, newFolderInside, renameFolder, removeFolder
}

package struct BrowserCommandOffer: Codable, Equatable {
    package let id: BrowserCommandID
    package let aliases: [String]
    package let shortcut: String
    package let exactMatch: Bool
    package let isOn: Bool?
}

package struct BrowserCommandEffect: Codable {
    package let id: BrowserCommandID
    package let surface: PageSurface
    package let isFullScreen: Bool?
    package let document: PageDocument?
}

extension BrowserCommandID {
    func offer(matching text: String, capabilities: BrowserCapabilities, tabCommands: Set<BrowserCommandID>) -> BrowserOffer? {
        switch self {
        case .reload:
            guard capabilities.canReload else { return nil }
            return offer(matching: text, label: "Reload Page", aliases: ["refresh"], shortcut: "Ctrl+R")
        case .fullScreen:
            guard capabilities.canFullScreen else { return nil }
            return offer(matching: text, label: capabilities.isFullScreen ? "Exit Full Screen" : "Enter Full Screen",
                         aliases: ["full screen"], shortcut: "F11", isOn: capabilities.isFullScreen)
        case .newWindow:
            guard capabilities.canOpenWindow == true else { return nil }
            return offer(matching: text, label: "New Window", aliases: ["open window"], shortcut: "Ctrl+N")
        case .newPrivateWindow:
            guard capabilities.canOpenPrivateWindow == true else { return nil }
            return offer(matching: text, label: "New Private Window", aliases: ["open private window"], shortcut: "Ctrl+Shift+N")
        case .developerTools:
            guard capabilities.canOpenDevTools == true, tabCommands.contains(self) else { return nil }
            return offer(matching: text, label: "Developer Tools", aliases: ["devtools", "inspect page"], shortcut: "Ctrl+Shift+I")
        default:
            guard tabCommands.contains(self) else { return nil }
            let (label, aliases, shortcut) = tabCommand
            let isOn: Bool? = switch self {
            case .pinTab, .keepTab: false
            case .unpinTab, .unkeepTab: true
            default: nil
            }
            return offer(matching: text, label: label, aliases: aliases, shortcut: shortcut, isOn: isOn)
        }
    }

    private var tabCommand: (String, [String], String) {
        switch self {
        case .newTab: ("New Tab", ["add tab"], "Ctrl+T")
        case .newSpace: ("New Space", ["add space"], "")
        case .deleteSpace: ("Delete Space", ["remove space"], "")
        case .moveToSpace: ("Move to Space", ["move tab to space", "move split to space"], "")
        case .splitWith: ("Split with", ["split tab"], "")
        case .closeSplit: ("Close Split", ["unsplit"], "")
        case .undoMove: ("Undo Move", ["undo tab move"], "")
        case .newPrivateTab: ("New Private Tab", ["open private tab"], "")
        case .newRelatedPrivateTab: ("New Related Private Tab", ["open related private tab"], "")
        case .closeTab: ("Close Tab", ["close current tab"], "Ctrl+W")
        case .pinTab: ("Pin Tab", ["pin page"], "")
        case .unpinTab: ("Unpin Tab", ["unpin page"], "")
        case .keepTab: ("Keep Tab", ["keep page"], "")
        case .unkeepTab: ("Don’t Keep Tab", ["don't keep tab", "unkeep tab"], "")
        case .newFolder: ("New Folder", ["create folder"], "")
        case .newFolderWithTab: ("New Folder with Tab", ["group tab"], "")
        case .moveToFolder: ("Move to Folder", ["move tab to folder"], "")
        case .removeFromFolder: ("Remove from Folder", ["take tab out of folder"], "")
        case .newFolderInside: ("New Folder Inside", ["nested folder"], "")
        case .renameFolder: ("Rename Folder", ["change folder name"], "")
        case .removeFolder: ("Remove Folder, Keep Tabs", ["ungroup folder", "remove folder"], "")
        case .reload, .fullScreen, .newWindow, .newPrivateWindow, .developerTools:
            preconditionFailure("Native commands have their own presentation.")
        }
    }

    private func offer(matching text: String, label: String, aliases: [String], shortcut: String,
                       isOn: Bool? = nil) -> BrowserOffer? {
        let names = ([label] + aliases).map(Self.normalized)
        let exact = names.contains(text)
        guard exact || (text.count >= 3 && names.contains { $0.hasPrefix(text) }) else { return nil }
        let command = BrowserCommandOffer(id: self, aliases: aliases, shortcut: shortcut, exactMatch: exact, isOn: isOn)
        return BrowserOffer(kind: .command, label: label, command: command)
    }

    static func normalized(_ text: String) -> String {
        text.split(whereSeparator: \.isWhitespace).joined(separator: " ").lowercased()
    }
}

struct BrowserSearchRoute {
    let template: String
    let host: String

    init?(_ template: String) {
        let trimmed = template.trimmingCharacters(in: .whitespacesAndNewlines)
        // A literal search marker would also be replaced when rendering the URL.
        guard !trimmed.contains(Address.searchMark), let host = Address.searchTemplateHost(trimmed) else { return nil }
        self.host = host
        self.template = trimmed
    }

    func url(for text: String) -> URL? {
        Address.searchURL(for: text, template: template)
    }
}
