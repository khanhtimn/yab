import Foundation
import Testing
@testable import Fast

struct LinkStatusIDNTests {
    @Test func linkStatusReadsDecoded() {
        let url = URL(string: "https://xn--caf-dma.fr/menu")!
        #expect(LinkStatus.place(url) == "café.fr/menu")
        #expect(LinkStatus.place(URL(string: "https://xn--80ak6aa92e.com/")!) == "xn--80ak6aa92e.com/")
    }
}
