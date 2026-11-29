import Foundation
import YabBrowser

private struct Configuration: Decodable {
    let windowID: UUID
    let spaces: [WebsiteProfileMembership]?
    let searchTemplate: String?
}

private struct Command: Decodable {
    enum Operation: String, Decodable {
        case submit, selectSpace, replaceSurface, observe, offers, activateOffer
        case newTab, selectTab, focusSurface, splitTabs, unsplitTab, createSpace, removeSpace, moveTab, undoMove
    }

    let operation: Operation
    let text: String?
    let spaceID: UUID?
    let observation: PageObservation?
    let surface: PageSurface?
    let capabilities: BrowserCapabilities?
    let offerContext: BrowserOfferContext?
    let offer: BrowserOffer?
    let tabID: UUID?
    let firstTabID: UUID?
    let secondTabID: UUID?
    let name: String?
    let ownSignIns: Bool?
}

// The caller serializes all access, including the two reads needed to copy a reply.
private final class BrowserHandle {
    var model: BrowserModel
    var reply: Data

    init?(configuration: Configuration) {
        let spaces = configuration.spaces ?? [.init(id: WebsiteProfileMembership.defaultID, ownSignIns: false)]
        guard let model = BrowserModel(windowID: configuration.windowID, spaces: spaces, searchTemplate: configuration.searchTemplate),
              let reply = try? JSONEncoder().encode(model.currentUpdate) else { return nil }
        self.model = model
        self.reply = reply
    }

    func apply(_ command: Command) -> Bool {
        let update: BrowserUpdate
        switch command.operation {
        case .submit:
            guard let text = command.text else { return false }
            update = model.submit(text)
        case .selectSpace:
            guard let id = command.spaceID, let selection = model.selectSpace(id) else { return false }
            update = selection
        case .replaceSurface:
            update = model.replaceSurface()
        case .observe:
            guard let event = command.observation else { return false }
            update = model.observe(event)
        case .offers:
            guard let text = command.text, let surface = command.surface else { return false }
            update = model.offers(for: text, on: surface, capabilities: command.capabilities ?? .init())
        case .activateOffer:
            guard let text = command.text, let surface = command.surface,
                  let context = command.offerContext, let offer = command.offer else { return false }
            update = model.activateOffer(offer, from: context, text: text, on: surface, capabilities: command.capabilities ?? .init())
        case .newTab:
            update = model.newTab(text: command.text)
        case .selectTab:
            guard let id = command.tabID else { return false }
            update = model.selectTab(id)
        case .focusSurface:
            guard let surface = command.surface else { return false }
            update = model.focusSurface(surface)
        case .splitTabs:
            guard let first = command.firstTabID, let second = command.secondTabID else { return false }
            update = model.splitTabs(first, second)
        case .unsplitTab:
            guard let id = command.tabID else { return false }
            update = model.unsplitTab(id)
        case .createSpace:
            guard let name = command.name, let own = command.ownSignIns else { return false }
            update = model.createSpace(name: name, ownSignIns: own)
        case .removeSpace:
            guard let id = command.spaceID else { return false }
            update = model.removeSpace(id)
        case .moveTab:
            guard let tab = command.tabID, let to = command.spaceID else { return false }
            update = model.moveTab(tab, to: to)
        case .undoMove:
            update = model.undoMove()
        }
        guard let encoded = try? JSONEncoder().encode(update) else { return false }
        reply = encoded
        return true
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
    guard let handle, let command = decode(Command.self, input, length) else { return -1 }
    return Unmanaged<BrowserHandle>.fromOpaque(handle).takeUnretainedValue().apply(command) ? 0 : -1
}

@c(yab_browser_read_v1)
public func read(_ handle: UnsafeMutableRawPointer?, _ output: UnsafeMutablePointer<UInt8>?, _ capacity: Int32) -> Int32 {
    guard let handle, capacity >= 0 else { return -1 }
    let reply = Unmanaged<BrowserHandle>.fromOpaque(handle).takeUnretainedValue().reply
    guard let length = Int32(exactly: reply.count) else { return -1 }
    if let output, capacity >= length {
        reply.copyBytes(to: output, count: Int(length))
    }
    return length
}
