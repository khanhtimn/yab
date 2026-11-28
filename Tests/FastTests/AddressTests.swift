import Foundation
import Testing
@testable import Fast

struct TabAddressTests {
    /// A tab's row says a site's address beside its name; Yab's own pages
    /// have none (yab://mail read "mail mail"), mail says its account.
    @MainActor @Test func yabsOwnPagesSayNoAddress() {
        #expect(Tab.place(URL(string: "https://www.example.com/docs")!) == "example.com/docs")
        #expect(Tab.place(URL(string: "yab://task/1F2E")!) == "")
        #expect(Tab.place(URL(string: "yab://you")!) == "")
        #expect(Tab.ownIcon(URL(string: "https://example.com")!) == nil)
    }
}
