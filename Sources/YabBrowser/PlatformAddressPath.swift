import Foundation

enum PlatformAddressPath {
    /// Missing files still resolve to file URLs so the engine can report the error.
    static func resolve(_ text: String) -> URL? {
        #if os(Windows)
        let path = text.replacingOccurrences(of: "\\", with: "/")
        var parts = URLComponents()
        parts.scheme = "file"
        let prefix = Array(path.prefix(3))
        if prefix.count == 3, prefix[0].isASCII, prefix[0].isLetter, prefix[1] == ":", prefix[2] == "/" {
            parts.host = ""
            parts.path = "/" + path
        } else if path.hasPrefix("//"), let share = path.dropFirst(2).firstIndex(of: "/") {
            let server = path[path.index(path.startIndex, offsetBy: 2)..<share]
            guard !server.isEmpty, server.allSatisfy({ $0.isLetter || $0.isNumber || $0 == "-" || $0 == "." }),
                  path.index(after: share) < path.endIndex, path[path.index(after: share)] != "/" else { return nil }
            parts.host = String(server)
            parts.path = String(path[share...])
        } else {
            return nil
        }
        return parts.url
        #else
        var path = text
        if path == "~" || path.hasPrefix("~/") {
            path = FileManager.default.homeDirectoryForCurrentUser.path + path.dropFirst()
        }
        guard path.hasPrefix("/"), !path.hasPrefix("//") else { return nil }
        return URL(fileURLWithPath: path).standardizedFileURL
        #endif
    }
}
