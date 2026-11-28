import Foundation

package struct WebsiteProfileMembership: Codable {
    package static let defaultID = UUID(uuidString: "00000000-0000-0000-0000-000000000001")!

    package let id: UUID
    let ownSignIns: Bool
    let signInWith: UUID?

    package init(id: UUID, ownSignIns: Bool, signInWith: UUID? = nil) {
        self.id = id
        self.ownSignIns = ownSignIns
        self.signInWith = signInWith
    }

    /// The logical profile outlives the Space that originally owned it.
    package var profileID: UUID { ownSignIns ? signInWith ?? id : Self.defaultID }
}
