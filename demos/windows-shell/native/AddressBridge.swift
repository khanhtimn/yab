import Foundation

enum DiaryPage { static let scheme = "yab" }
enum ArtifactPages { static let scheme = "yab-artifact" }

@c(yab_address_v1)
public func yabAddress(
    _ input: UnsafePointer<UInt8>?, _ inputLength: Int32,
    _ output: UnsafeMutablePointer<UInt8>?, _ capacity: Int32
) -> Int32 {
    guard let input, inputLength >= 0, capacity >= 0,
          let typed = String(bytes: UnsafeBufferPointer(start: input, count: Int(inputLength)), encoding: .utf8)
    else { return -1 }
    guard let url = Address.url(from: typed) else { return 0 }
    let bytes = Array(url.absoluteString.utf8)
    guard let length = Int32(exactly: bytes.count) else { return -1 }
    if let output, capacity >= length {
        output.update(from: bytes, count: bytes.count)
    }
    return length
}
