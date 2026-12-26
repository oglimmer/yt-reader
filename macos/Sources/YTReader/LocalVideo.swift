import CryptoKit
import Foundation

/// A video (or sound) file on this Mac, as an alternative to a YouTube link.
enum LocalVideo {
    private static let sound: Set<String> = ["mp3", "m4a", "wav", "flac", "ogg", "opus", "aac", "wma"]
    static let extensions: Set<String> = sound.union([
        "mp4", "mkv", "mov", "webm", "avi", "m4v", "wmv", "mpg", "mpeg", "ts", "m2ts", "mts", "flv", "3gp", "ogv",
    ])

    private static func ext(_ path: String) -> String { (path as NSString).pathExtension.lowercased() }
    private static func name(_ path: String) -> String { (path as NSString).lastPathComponent }

    static func isSound(_ path: String) -> Bool { sound.contains(ext(path)) }

    static func isSupported(_ path: String) -> Bool { extensions.contains(ext(path)) && isFile(path) }

    static func isFile(_ path: String) -> Bool {
        var folder: ObjCBool = false
        return FileManager.default.fileExists(atPath: path, isDirectory: &folder) && !folder.boolValue
    }

    /// The path, when the text is a file path and not a link. The path can have quotes around it.
    static func path(from text: String) -> String? {
        let t = text.trimmingCharacters(in: .whitespacesAndNewlines).trimmingCharacters(in: CharacterSet(charactersIn: "\"'"))
        if t.lowercased().hasPrefix("file://") { return URL(string: t)?.path }
        if t.hasPrefix("~/") { return (t as NSString).expandingTildeInPath }
        return t.hasPrefix("/") ? t : nil
    }

    /// Makes the same kind of info that yt-dlp gives for a YouTube video.
    static func readInfo(_ path: String) async throws -> String {
        guard isFile(path) else { throw ToolError("Cannot find the file \(path)") }
        guard isSupported(path) else { throw ToolError("\(name(path)) is not a video file that the app knows.") }
        _ = try Shell.find("ffprobe")
        let probe: String
        do {
            probe = try await Shell.run("ffprobe", ["-v", "error", "-show_entries", "format=duration:stream=codec_type", "-of", "json", path])
        } catch let e as ToolError {
            throw ToolError("Cannot read \(name(path)). The file may be damaged.\n\(e.message)")
        }
        let obj = (try? JSONSerialization.jsonObject(with: Data(probe.utf8))) as? [String: Any] ?? [:]
        let streams = obj["streams"] as? [[String: Any]] ?? []
        guard streams.contains(where: { $0["codec_type"] as? String == "audio" }) else {
            throw ToolError("This video has no sound, so there is no speech to read.")
        }
        var duration = number((obj["format"] as? [String: Any])?["duration"] as? String)
        if duration == nil { duration = try await measureDuration(path) }

        let info: [String: Any] = [
            "id": try id(path), "title": (name(path) as NSString).deletingPathExtension, "duration": duration ?? 0,
            "duration_string": Time.format(Int(duration ?? 0)), "local_file": path,
        ]
        let data = try JSONSerialization.data(withJSONObject: info, options: [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes])
        return String(decoding: data, as: UTF8.self)
    }

    /// Recordings made in a browser do not say how long they are. The last piece of sound tells it.
    private static func measureDuration(_ path: String) async throws -> Double {
        let times = try await Shell.run("ffprobe", [
            "-v", "error", "-select_streams", "a:0", "-show_entries", "packet=pts_time", "-of", "csv=p=0", path,
        ])
        let found = times.split(separator: "\n").reversed().lazy
            .compactMap { number($0.trimmingCharacters(in: CharacterSet(charactersIn: ", \r"))) }.first
        guard let found else { throw ToolError("Cannot find out how long this video is. The file may be damaged.") }
        return found
    }

    private static func number(_ s: String?) -> Double? {
        guard let s, let v = Double(s), v.isFinite, v > 0 else { return nil }
        return v
    }

    /// The same video gets the same id, also after it was moved or renamed: made from its size, start and end.
    /// The Windows app makes the same id for the same file.
    private static func id(_ path: String) throws -> String {
        let part: UInt64 = 1 << 20
        let file = try FileHandle(forReadingFrom: URL(fileURLWithPath: path))
        defer { try? file.close() }
        let size = try file.seekToEnd()
        var hash = SHA256()
        withUnsafeBytes(of: Int64(size).littleEndian) { hash.update(bufferPointer: $0) }
        try file.seek(toOffset: 0)
        hash.update(data: try file.read(upToCount: Int(part)) ?? Data())
        try file.seek(toOffset: size - min(part, size))
        hash.update(data: try file.read(upToCount: Int(part)) ?? Data())
        return "file-" + hash.finalize().prefix(8).map { String(format: "%02x", $0) }.joined()
    }
}
