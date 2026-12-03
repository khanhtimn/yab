import Foundation
import YabBrowser

private struct Configuration: Decodable {
    let windowID: UUID
    let spaces: [WebsiteProfileMembership]?
    let searchTemplate: String?
    let session: SavedBrowserSession?
    let privateOnly: Bool?
}

private struct Command: Decodable {
    enum Operation: String, Decodable {
        case submit, selectSpace, replaceSurface, observe, offers, activateOffer, recoverRenderer, inspectDocument
        case newTab, openFrom, selectTab, focusSurface, splitTabs, unsplitTab, createSpace, removeSpace, moveTab, undoMove
        case current, openWindow, closeWindow, createFolder, updateFolder, removeFolder, setFolderOpen
        case setTabPlacement, pinTab, reorderTab, closeTab, setAgentAttention
    }

    let operation: Operation
    let text: String?
    let spaceID: UUID?
    let observation: PageObservation?
    let surface: PageSurface?
    let document: PageDocument?
    let capabilities: BrowserCapabilities?
    let offerContext: BrowserOfferContext?
    let offer: BrowserOffer?
    let tabID: UUID?
    let firstTabID: UUID?
    let secondTabID: UUID?
    let name: String?
    let ownSignIns: Bool?
    let folder: BrowserFolder?
    let folderID: UUID?
    let parentID: UUID?
    let open: Bool?
    let placement: BrowserTabPlacement?
    let privacy: BrowserTabPrivacy?
    let pin: String?
    let customMark: String?
    let share: Double?
    let nextTabID: UUID?
    let needed: Bool?
    let sourceWindowID: UUID?

    func apply(to model: inout BrowserModel) -> BrowserUpdate? {
        switch operation {
        case .submit:
            guard let text else { return nil }
            return model.submit(text)
        case .selectSpace:
            guard let spaceID else { return nil }
            return model.selectSpace(spaceID)
        case .replaceSurface:
            return model.replaceSurface()
        case .recoverRenderer:
            guard let surface else { return nil }
            return model.recoverRenderer(surface)
        case .observe:
            guard let observation else { return nil }
            return model.observe(observation)
        case .activateOffer:
            guard let text, let surface, let offerContext, let offer else { return nil }
            return model.activateOffer(offer, from: offerContext, text: text, on: surface, capabilities: capabilities ?? .init())
        case .newTab:
            return model.newTab(text: text, privacy: privacy)
        case .openFrom:
            guard let surface else { return nil }
            return model.openFrom(surface, url: text)
        case .selectTab:
            guard let tabID else { return nil }
            return model.selectTab(tabID)
        case .focusSurface:
            guard let surface else { return nil }
            return model.focusSurface(surface)
        case .splitTabs:
            guard let firstTabID, let secondTabID else { return nil }
            return model.splitTabs(firstTabID, secondTabID, share: share ?? 0.5)
        case .unsplitTab:
            guard let tabID else { return nil }
            return model.unsplitTab(tabID)
        case .createSpace:
            guard let name, let ownSignIns else { return nil }
            return model.createSpace(name: name, ownSignIns: ownSignIns)
        case .removeSpace:
            guard let spaceID else { return nil }
            return model.removeSpace(spaceID)
        case .moveTab:
            guard let tabID, let spaceID else { return nil }
            return model.moveTab(tabID, to: spaceID)
        case .undoMove:
            return model.undoMove()
        case .createFolder:
            guard let name else { return nil }
            return model.createFolder(name: name, parentID: parentID, tabID: tabID)
        case .updateFolder:
            guard let folder else { return nil }
            return model.updateFolder(folder)
        case .removeFolder:
            guard let folderID else { return nil }
            return model.removeFolder(folderID)
        case .setFolderOpen:
            guard let folderID, let open else { return nil }
            return model.setFolderOpen(folderID, open: open)
        case .setTabPlacement:
            guard let tabID, let placement else { return nil }
            return model.setTabPlacement(tabID, placement: placement, folderID: folderID, pin: pin, name: name, customMark: customMark)
        case .pinTab:
            guard let tabID else { return nil }
            return model.pinTab(tabID)
        case .reorderTab:
            guard let tabID, let nextTabID else { return nil }
            return model.reorderTab(tabID, before: nextTabID)
        case .closeTab:
            guard let tabID else { return nil }
            return model.closeTab(tabID)
        case .setAgentAttention:
            guard let tabID, let needed else { return nil }
            return model.setAgentAttention(tabID, needed: needed)
        case .current, .openWindow, .closeWindow, .offers, .inspectDocument:
            return nil
        }
    }
}

private struct WindowCommand: Decodable {
    let windowID: UUID
    let command: Command
}

// The caller serializes all access, including the two reads needed to copy a reply.
private final class BrowserHandle {
    private let defaultWindowID: UUID
    private var session: BrowserSession
    private var encodedSession: (revision: UInt64, data: Data)?
    var reply: Data

    init?(configuration: Configuration) {
        let spaces = configuration.spaces ?? [.init(id: WebsiteProfileMembership.defaultID, ownSignIns: false)]
        let model: BrowserSession?
        if let saved = configuration.session {
            guard configuration.privateOnly != true else { return nil }
            model = BrowserSession.restore(saved, searchTemplate: configuration.searchTemplate)
        } else {
            model = BrowserSession(windowID: configuration.windowID, spaces: spaces, searchTemplate: configuration.searchTemplate,
                                   privateOnly: configuration.privateOnly ?? false)
        }
        guard let model, var update = model.update(for: configuration.windowID) else { return nil }
        update.sessionRevision = model.saved.revision
        guard let reply = try? JSONEncoder().encode(update) else { return nil }
        defaultWindowID = configuration.windowID
        session = model
        self.reply = reply
    }

    func apply(_ command: Command, to windowID: UUID? = nil) -> Bool {
        let id = windowID ?? defaultWindowID
        let update: BrowserUpdate?
        switch command.operation {
        case .openWindow:
            guard session.openWindow(id, from: command.sourceWindowID) else { return false }
            update = session.update(for: id)
        case .closeWindow:
            update = session.closeWindow(id)
        case .current:
            update = session.update(for: id)
        case .offers:
            guard let text = command.text, let surface = command.surface else { return false }
            update = session.offers(for: text, on: surface, capabilities: command.capabilities ?? .init(), in: id)
        case .inspectDocument:
            guard let document = command.document else { return false }
            update = session.inspectDocument(document, in: id)
        default:
            update = session.perform(in: id, command.apply(to:))
        }
        guard var update else { return false }
        update.sessionRevision = session.saved.revision
        guard let encoded = try? JSONEncoder().encode(update) else { return false }
        reply = encoded
        return true
    }

    func sessionData() -> Data? {
        guard !session.privateOnly else { return nil }
        if let cached = encodedSession, cached.revision == session.saved.revision { return cached.data }
        guard let data = try? JSONEncoder().encode(session.saved) else { return nil }
        encodedSession = (session.saved.revision, data)
        return data
    }
}

private func decode<T: Decodable>(_ type: T.Type, _ input: UnsafePointer<UInt8>?, _ length: Int32) -> T? {
    guard let input, length > 0 else { return nil }
    return try? JSONDecoder().decode(type, from: Data(bytes: input, count: Int(length)))
}

@c(yab_browser_abi_version)
public func abiVersion() -> UInt32 { 1 }

@c(yab_browser_create_v1)
public func create(_ input: UnsafePointer<UInt8>?, _ length: Int32) -> UnsafeMutableRawPointer? {
    guard let configuration = decode(Configuration.self, input, length),
          let handle = BrowserHandle(configuration: configuration) else { return nil }
    return Unmanaged.passRetained(handle).toOpaque()
}

@c(yab_browser_destroy_v1)
public func destroy(_ handle: UnsafeMutableRawPointer?) {
    guard let handle else { return }
    Unmanaged<BrowserHandle>.fromOpaque(handle).release()
}

@c(yab_browser_apply_v1)
public func apply(_ handle: UnsafeMutableRawPointer?, _ input: UnsafePointer<UInt8>?, _ length: Int32) -> Int32 {
    guard let handle else { return -1 }
    let browser = Unmanaged<BrowserHandle>.fromOpaque(handle).takeUnretainedValue()
    if let command = decode(Command.self, input, length) {
        return browser.apply(command) ? 0 : -1
    }
    guard let request = decode(WindowCommand.self, input, length) else { return -1 }
    return browser.apply(request.command, to: request.windowID) ? 0 : -1
}

@c(yab_browser_read_v1)
public func read(_ handle: UnsafeMutableRawPointer?, _ output: UnsafeMutablePointer<UInt8>?, _ capacity: Int32) -> Int32 {
    guard let handle, capacity >= 0 else { return -1 }
    let reply = Unmanaged<BrowserHandle>.fromOpaque(handle).takeUnretainedValue().reply
    return copy(reply, to: output, capacity: capacity)
}

@c(yab_browser_session_read_v1)
public func readSession(_ handle: UnsafeMutableRawPointer?, _ output: UnsafeMutablePointer<UInt8>?, _ capacity: Int32) -> Int32 {
    guard let handle, capacity >= 0,
          let session = Unmanaged<BrowserHandle>.fromOpaque(handle).takeUnretainedValue().sessionData() else { return -1 }
    return copy(session, to: output, capacity: capacity)
}

private func copy(_ reply: Data, to output: UnsafeMutablePointer<UInt8>?, capacity: Int32) -> Int32 {
    guard let length = Int32(exactly: reply.count) else { return -1 }
    if let output, capacity >= length {
        reply.copyBytes(to: output, count: Int(length))
    }
    return length
}
