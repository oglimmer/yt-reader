import Foundation

enum Lang: String, Codable, CaseIterable, Identifiable {
    case en, de
    var id: String { rawValue }
    var code: String { rawValue.uppercased() }
    var name: String { self == .en ? "English" : "Deutsch" }
    var promptName: String { self == .en ? "English" : "German" }

    // Labels shown inside a report, in the report's own language.
    var shortSummary: String { self == .en ? "Short summary" : "Kurze Zusammenfassung" }
    var longSummary: String { self == .en ? "Long summary" : "Ausführliche Zusammenfassung" }
    var chapters: String { self == .en ? "Chapters" : "Kapitel" }
    var openOnYouTube: String { self == .en ? "Open on YouTube" : "Auf YouTube öffnen" }
    var playVideo: String { self == .en ? "Play video" : "Video abspielen" }
    var missing: String { self == .en ? "There is no English version of this video yet." : "Dieses Video gibt es noch nicht auf Deutsch." }
    var makeVersion: String { self == .en ? "Make English version" : "Deutsche Version erstellen" }

    // Labels of the question panel.
    var ask: String { self == .en ? "Ask" : "Fragen" }
    var askTitle: String { self == .en ? "Ask about this video" : "Frag etwas zu diesem Video" }
    var askHint: String {
        self == .en ? "Claude answers from the transcript, the summary and the video info."
            : "Claude antwortet mit Transkript, Zusammenfassung und Videoinfos."
    }
    var askPlaceholder: String { self == .en ? "Your question" : "Deine Frage" }
    var thinking: String { self == .en ? "Claude is thinking…" : "Claude denkt nach…" }
    var tryAgain: String { self == .en ? "Try again" : "Nochmal versuchen" }
    var copyAnswer: String { self == .en ? "Copy answer" : "Antwort kopieren" }
    var deleteQuestion: String { self == .en ? "Delete question" : "Frage löschen" }

    func detailName(_ d: Detail) -> String {
        switch (self, d) {
        case (.en, _): return d.name.lowercased()
        case (.de, .coarse): return "grob"
        case (.de, .medium): return "mittel"
        case (.de, .fine): return "fein"
        }
    }
    func detailNote(made: Detail) -> String {
        self == .en ? "These chapters are \(detailName(made))." : "Diese Kapitel sind \(detailName(made))."
    }
    func remakeAs(_ d: Detail) -> String {
        self == .en ? "Remake as \(detailName(d))" : "Neu erstellen: \(detailName(d))"
    }
}

/// How many chapters to make.
enum Detail: String, Codable, CaseIterable, Identifiable {
    case coarse, medium, fine
    var id: String { rawValue }
    var name: String { rawValue.capitalized }

    /// Chapter count range for a video of this many minutes.
    func range(minutes: Int) -> String {
        let band = minutes < 10 ? 0 : minutes < 30 ? 1 : minutes < 90 ? 2 : 3
        switch self {
        case .coarse: return ["2 to 3", "3 to 5", "4 to 7", "6 to 10"][band]
        case .medium: return ["3 to 5", "5 to 8", "7 to 12", "10 to 18"][band]
        case .fine: return ["5 to 8", "8 to 14", "12 to 20", "18 to 30"][band]
        }
    }

    var promptHint: String {
        switch self {
        case .coarse: return "Make only big chapters. Merge related topics into one chapter."
        case .medium: return "Split at real topic changes."
        case .fine: return "Make small, detailed chapters. Split at every new subtopic, example or step."
        }
    }
}

struct Chapter: Codable, Identifiable, Hashable {
    var start: Int
    var title: String
    var summary: String
    var image: String?   // file name inside the report folder

    var id: Int { start }
}

struct VideoReport: Codable, Identifiable, Hashable {
    var videoId: String
    var url: String
    var title: String
    var channel: String
    var duration: Double
    var shortSummary: String
    var longSummary: String
    var chapters: [Chapter]
    var videoFile: String?
    var createdAt: Date
    var language: Lang?   // nil = old report from before the switch = English
    var detail: Detail?   // nil = old report = medium

    var lang: Lang { language ?? .en }
    var chapterDetail: Detail { detail ?? .medium }
    var id: String { "\(videoId)-\(lang.rawValue)" }

    func link(at seconds: Int) -> URL {
        URL(string: "https://www.youtube.com/watch?v=\(videoId)&t=\(seconds)s")!
    }

    /// The path, when this is a video file from this Mac and not from YouTube.
    var localFile: String? {
        guard let u = URL(string: url), u.isFileURL else { return nil }
        return u.path
    }
    /// Shown under the title.
    var source: String { localFile == nil ? channel : "Video file" }

    static let playScheme = "ytreader-play"
    /// Goes to this moment: on YouTube, or in our player for a video file (see `openLink` in ContentView).
    func timeLink(at seconds: Int) -> URL {
        localFile == nil ? link(at: seconds) : URL(string: "\(Self.playScheme):\(seconds)")!
    }
    /// Tooltip for a link to a moment in the video.
    func timeHelp(_ seconds: Int) -> String {
        localFile == nil ? "Open on YouTube at \(Time.format(seconds))" : "Play from \(Time.format(seconds))"
    }

    /// The title as a file name.
    var markdownFileName: String {
        let clean = title.components(separatedBy: CharacterSet(charactersIn: "/:\\").union(.controlCharacters).union(.newlines))
            .joined(separator: " ")
        var name = clean.split(separator: " ").joined(separator: " ")
        while name.utf8.count > 200 { name.removeLast() }   // macOS allows 255 bytes
        name = name.trimmingCharacters(in: CharacterSet(charactersIn: " ."))
        return (name.isEmpty ? videoId : name) + ".md"
    }

    var markdown: String {
        let from = localFile.map { ($0 as NSString).lastPathComponent } ?? url
        var s = "# \(title)\n\n\(source) · \(Time.format(Int(duration))) · \(from)\n\n"
        s += "## \(lang.shortSummary)\n\n\(shortSummary)\n\n## \(lang.longSummary)\n\n\(longSummary)\n\n## \(lang.chapters)\n\n"
        for c in chapters {
            let time = Time.format(c.start)
            s += "### \(localFile == nil ? "[\(time)](\(link(at: c.start)))" : time) \(c.title)\n\n\(c.summary)\n\n"
        }
        return s
    }
}

enum Time {
    static func format(_ total: Int) -> String {
        let h = total / 3600, m = (total % 3600) / 60, s = total % 60
        return h > 0 ? String(format: "%d:%02d:%02d", h, m, s) : String(format: "%d:%02d", m, s)
    }
}

enum Storage {
    /// ~/Library/Application Support/YTReader, or the folder in YTREADER_DATA (for testing).
    static let root: URL = {
        if let custom = ProcessInfo.processInfo.environment["YTREADER_DATA"], !custom.isEmpty {
            let dir = URL(fileURLWithPath: custom, isDirectory: true)
            try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
            return dir
        }
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        let dir = base.appendingPathComponent("YTReader", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }()

    static func folder(for videoId: String) -> URL {
        root.appendingPathComponent(videoId, isDirectory: true)
    }

    static func save(_ report: VideoReport) throws {
        let enc = JSONEncoder()
        enc.outputFormatting = [.prettyPrinted, .sortedKeys]
        enc.dateEncodingStrategy = .iso8601
        let dir = folder(for: report.videoId)
        try enc.encode(report).write(to: dir.appendingPathComponent("report.\(report.lang.rawValue).json"), options: .atomic)
        // Old single-language file is English; the new file replaces it.
        if report.lang == .en { try? FileManager.default.removeItem(at: dir.appendingPathComponent("report.json")) }
    }

    private static func questionsFile(_ videoId: String) -> URL {
        folder(for: videoId).appendingPathComponent("questions.json")
    }

    static func saveQuestions(_ items: [QA], videoId: String) throws {
        let enc = JSONEncoder()
        enc.outputFormatting = [.prettyPrinted, .sortedKeys]
        enc.dateEncodingStrategy = .iso8601
        try enc.encode(items).write(to: questionsFile(videoId), options: .atomic)
    }

    static func loadQuestions(videoId: String) -> [QA] {
        let dec = JSONDecoder()
        dec.dateDecodingStrategy = .iso8601
        guard let data = try? Data(contentsOf: questionsFile(videoId)) else { return [] }
        return (try? dec.decode([QA].self, from: data)) ?? []
    }

    /// All versions of all videos (one item per video and language).
    static func loadAll() -> [VideoReport] {
        let dec = JSONDecoder()
        dec.dateDecodingStrategy = .iso8601
        let fm = FileManager.default
        let dirs = (try? fm.contentsOfDirectory(at: root, includingPropertiesForKeys: nil)) ?? []
        return dirs.flatMap { dir -> [VideoReport] in
            let files = (try? fm.contentsOfDirectory(atPath: dir.path)) ?? []
            return files
                .filter { $0.hasPrefix("report") && $0.hasSuffix(".json") }
                .compactMap { name in
                    guard let data = try? Data(contentsOf: dir.appendingPathComponent(name)) else { return nil }
                    return try? dec.decode(VideoReport.self, from: data)
                }
        }
        .sorted { $0.createdAt > $1.createdAt }
    }
}
