import Foundation

package struct BrowserCapabilities: Codable {
    package let canReload: Bool
    package let canFullScreen: Bool
    package let isFullScreen: Bool

    package init(canReload: Bool = false, canFullScreen: Bool = false, isFullScreen: Bool = false) {
        self.canReload = canReload
        self.canFullScreen = canFullScreen
        self.isFullScreen = isFullScreen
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
    case reload, fullScreen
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
}

extension BrowserCommandID {
    func offer(matching text: String, capabilities: BrowserCapabilities) -> BrowserOffer? {
        switch self {
        case .reload:
            guard capabilities.canReload else { return nil }
            return offer(matching: text, label: "Reload Page", aliases: ["refresh"], shortcut: "Ctrl+R")
        case .fullScreen:
            guard capabilities.canFullScreen else { return nil }
            return offer(matching: text, label: capabilities.isFullScreen ? "Exit Full Screen" : "Enter Full Screen",
                         aliases: ["full screen"], shortcut: "F11", isOn: capabilities.isFullScreen)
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
