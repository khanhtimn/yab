import Foundation

enum PlatformAddressPath {
    /// Missing files still resolve to file URLs so the engine can report the error.
    static func resolve(_ text: String) -> URL? {
        #if os(Windows)
        resolveWindows(text)
        #else
        var path = text
        if path == "~" || path.hasPrefix("~/") {
            path = FileManager.default.homeDirectoryForCurrentUser.path + path.dropFirst()
        }
        guard path.hasPrefix("/"), !path.hasPrefix("//") else { return nil }
        return URL(fileURLWithPath: path).standardizedFileURL
        #endif
    }

    /// Recognize path intent even when the text cannot name an absolute file.
    static func resemblesWindowsPath(_ text: String) -> Bool {
        hasDrive(text) || text.hasPrefix("/") || text.contains("\\")
    }

    static func resolveWindows(_ text: String) -> URL? {
        let path = text.replacingOccurrences(of: "\\", with: "/")
        let file: Substring
        var parts = URLComponents()
        parts.scheme = "file"
        if hasDrive(path), path.dropFirst(2).hasPrefix("/") {
            parts.host = ""
            parts.path = "/" + path
            file = path.dropFirst(2)
        } else if path.hasPrefix("//"), let share = path.dropFirst(2).firstIndex(of: "/") {
            let server = path.dropFirst(2).prefix(upTo: share)
            guard !server.isEmpty, server != ".", server != "..",
                  server.allSatisfy({ $0.isLetter || $0.isNumber || $0 == "-" || $0 == "." }),
                  path.index(after: share) < path.endIndex, path[path.index(after: share)] != "/" else { return nil }
            parts.host = String(server)
            file = path[share...]
            guard let shareName = file.dropFirst().split(separator: "/").first, shareName != ".", shareName != ".." else { return nil }
            parts.path = String(file)
        } else {
            return nil
        }
        let illegal = CharacterSet(charactersIn: #"<>:"|?*"#).union(.controlCharacters)
        guard file.unicodeScalars.allSatisfy({ !illegal.contains($0) }) else { return nil }
        return parts.url
    }

    static func isWindowsFileURL(_ parts: URLComponents) -> Bool {
        guard parts.user == nil, parts.password == nil, parts.port == nil, parts.path.hasPrefix("/"),
              !parts.path.contains("\\") else { return false }
        let host = parts.host ?? ""
        let local = parts.path.dropFirst()
        if host.isEmpty || (host.lowercased() == "localhost" && hasDrive(local)) {
            return hasDrive(local) && resolveWindows(String(local)) != nil
        }
        return resolveWindows("//" + host + parts.path) != nil
    }

    private static func hasDrive<T: StringProtocol>(_ text: T) -> Bool {
        guard let drive = text.first, drive.isASCII, drive.isLetter else { return false }
        return text.dropFirst().first == ":"
    }
}
