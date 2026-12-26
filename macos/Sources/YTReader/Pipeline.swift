import Foundation

enum Step: Int, CaseIterable, Identifiable {
    case info, transcript, video, claude, frames
    var id: Int { rawValue }
    func label(local: Bool = false) -> String {
        switch self {
        case .info: return "Get video info"
        case .transcript: return local ? "Turn the speech into text" : "Get transcript"
        case .video: return local ? "Open video file" : "Download video"
        case .claude: return "Make chapters and summaries (Claude)"
        case .frames: return "Take a picture for each chapter"
        }
    }
}

enum StepState: Equatable { case pending, running, done, failed }

/// Does the real work: yt-dlp -> transcript -> claude -> ffmpeg.
struct Pipeline {
    let lang: Lang
    var detail: Detail = .medium
    let update: @Sendable (Step, StepState) async -> Void

    struct Meta {
        let videoId: String, title: String, channel: String, duration: Double, ytChapters: [String]
        let localFile: String?

        init(info: [String: Any]) throws {
            if ["playlist", "multi_video"].contains(info["_type"] as? String) {
                throw ToolError("This link is a playlist or channel. Paste the link of one video.")
            }
            // The id becomes a folder name.
            guard let id = info["id"] as? String, id.wholeMatch(of: #/[A-Za-z0-9_-]+/#) != nil else {
                throw ToolError("yt-dlp gave no video info for this link.")
            }
            videoId = id
            title = info["title"] as? String ?? id
            channel = info["channel"] as? String ?? info["uploader"] as? String ?? ""
            duration = info["duration"] as? Double ?? 0
            ytChapters = (info["chapters"] as? [[String: Any]] ?? []).compactMap { c -> String? in
                guard let t = c["title"] as? String, let s = c["start_time"] as? Double else { return nil }
                return "[\(Time.format(Int(s)))] \(t)"
            }
            localFile = info["local_file"] as? String
        }
    }

    private static func parseInfo(_ text: String) throws -> [String: Any] {
        guard let info = (try? JSONSerialization.jsonObject(with: Data(text.utf8))) as? [String: Any] else {
            throw ToolError("yt-dlp gave no video info for this link.")
        }
        return info
    }

    /// Runs one step and reports how it ended.
    private func step<T>(_ step: Step, _ work: () async throws -> T) async throws -> T {
        await update(step, .running)
        do {
            let result = try await work()
            await update(step, .done)
            return result
        } catch {
            await update(step, .failed)
            throw error
        }
    }

    /// Full run for a new link, or for a video file on this Mac.
    func run(source: String) async throws -> VideoReport {
        let (info, meta, dir) = try await step(.info) {
            let text: String
            if let path = LocalVideo.path(from: source) {
                text = try await LocalVideo.readInfo(path)
            } else {
                // "--": the pasted text is always a link, never an option.
                text = try await Shell.run("yt-dlp", ["-J", "--no-playlist", "--flat-playlist", "--no-warnings", "--", source])
            }
            let info = try Self.parseInfo(text)
            let meta = try Meta(info: info)
            let dir = Storage.folder(for: meta.videoId)
            try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
            try Data(text.utf8).write(to: dir.appendingPathComponent("info.json"), options: .atomic)
            return (info, meta, dir)
        }
        return try await finish(meta: meta, dir: dir) {
            guard let file = meta.localFile else { return try await fetchTranscript(info: info, dir: dir) }
            // The same file again, for example in another language.
            if let saved = try? readSaved(dir, "transcript.txt", "transcript") { return saved }
            return try await transcribeAudio(dir: dir, localFile: file)
        }
    }

    /// Makes another version of a video we already have. Reuses info and transcript.
    /// A YouTube video was deleted after the first run, so it downloads again for the pictures.
    func remake(videoId: String) async throws -> VideoReport {
        let dir = Storage.folder(for: videoId)
        let meta = try await step(.info) {
            try Meta(info: try Self.parseInfo(try readSaved(dir, "info.json", "video info")))
        }
        return try await finish(meta: meta, dir: dir) { try readSaved(dir, "transcript.txt", "transcript") }
    }

    private func readSaved(_ dir: URL, _ file: String, _ what: String) throws -> String {
        guard let text = try? String(contentsOf: dir.appendingPathComponent(file), encoding: .utf8) else {
            throw ToolError("The saved \(what) is missing. Delete the video and paste the link again.")
        }
        return text
    }

    private func finish(meta: Meta, dir: URL, transcript getTranscript: () async throws -> String) async throws -> VideoReport {
        // The video downloads while we get the transcript and Claude works.
        let videoTask = Task {
            try await step(.video) {
                if let file = meta.localFile { return try findLocal(file) }
                return try await downloadVideo(dir: dir)
            }
        }
        // Keep only the pictures, not a copy of the video. (A video file of the user is somewhere else and stays.)
        defer { deleteFiles(in: dir, prefix: "video.") }

        let result: ClaudeResult
        do {
            let transcript = try await step(.transcript, getTranscript)
            result = try await step(.claude) { try await askClaude(meta: meta, transcript: transcript, dir: dir) }
        } catch {
            videoTask.cancel()
            _ = try? await videoTask.value
            throw error
        }

        var chapters = result.chapters
            .map { Chapter(start: max(0, min($0.start_seconds, Int(meta.duration))), title: $0.title, summary: $0.summary) }
            .sorted { $0.start < $1.start }
        chapters = chapters.reduce(into: [Chapter]()) { acc, c in
            if acc.last?.start != c.start { acc.append(c) }
        }

        let video = try? await videoTask.value   // a report without pictures is fine
        await takePictures(&chapters, video: video, meta: meta, dir: dir)

        let report = VideoReport(
            videoId: meta.videoId,
            url: meta.localFile.map { URL(fileURLWithPath: $0).absoluteString } ?? "https://www.youtube.com/watch?v=\(meta.videoId)",
            title: meta.title, channel: meta.channel, duration: meta.duration, shortSummary: result.short_summary,
            longSummary: result.long_summary, chapters: chapters, videoFile: nil, createdAt: Date(),
            language: lang, detail: detail)
        try Storage.save(report)
        return report
    }

    private func takePictures(_ chapters: inout [Chapter], video: String?, meta: Meta, dir: URL) async {
        await update(.frames, .running)
        for i in chapters.indices {
            let start = chapters[i].start
            let name = String(format: "chapter-%05d.jpg", start)
            let out = dir.appendingPathComponent(name).path
            if let video, !FileManager.default.fileExists(atPath: out) {   // may be there from another language
                // A few seconds in, so we skip fades and title cards a bit.
                let t = max(0, min(Double(start) + 3, meta.duration - 1))
                // One missing picture is fine.
                _ = try? await Shell.run("ffmpeg", [
                    "-y", "-loglevel", "error", "-ss", String(t), "-i", video,
                    "-frames:v", "1", "-vf", "scale=640:-2", "-q:v", "3", out,
                ])
            }
            if FileManager.default.fileExists(atPath: out) { chapters[i].image = name }
        }
        await update(.frames, chapters.allSatisfy { $0.image == nil } ? .failed : .done)
    }

    // MARK: - Files

    private func files(in dir: URL, prefix: String) -> [String] {
        ((try? FileManager.default.contentsOfDirectory(atPath: dir.path)) ?? []).filter { $0.hasPrefix(prefix) }.sorted()
    }

    private func deleteFiles(in dir: URL, prefix: String) {
        for f in files(in: dir, prefix: prefix) {
            try? FileManager.default.removeItem(at: dir.appendingPathComponent(f))
        }
    }

    /// The finished file that starts with this prefix; not a partial download.
    private func findFile(in dir: URL, prefix: String) -> String? {
        files(in: dir, prefix: prefix)
            .first { !$0.hasSuffix(".part") && !$0.hasSuffix(".ytdl") && !$0.contains(".part-") }
            .map { dir.appendingPathComponent($0).path }
    }

    /// yt-dlp reads % in an output path as a placeholder.
    private func outputPath(_ dir: URL, _ name: String) -> String {
        dir.path.replacingOccurrences(of: "%", with: "%%") + "/" + name
    }

    // MARK: - Video

    private func findLocal(_ file: String) throws -> String {
        guard LocalVideo.isFile(file) else { throw ToolError("Cannot find the file \(file)") }
        return file
    }

    private func downloadVideo(dir: URL) async throws -> String {
        deleteFiles(in: dir, prefix: "video.")
        // Video only, max 720p. We only need it for pictures.
        _ = try await Shell.run("yt-dlp", [
            "--load-info-json", dir.appendingPathComponent("info.json").path, "--no-warnings", "--no-progress",
            "-f", "bv*[height<=720][ext=mp4]/bv*[height<=720]/b[height<=720]/b",
            "-o", outputPath(dir, "video.%(ext)s"),
        ])
        guard let file = findFile(in: dir, prefix: "video.") else { throw ToolError("yt-dlp did not save the video.") }
        return file
    }

    // MARK: - Transcript

    /// The subtitle tracks to try: made by hand and automatic (language keys, nil when there is none).
    static func pickSubtitles(_ info: [String: Any]) -> (manual: String?, auto: String?) {
        let lang = info["language"] as? String ?? "en"
        let basic = String(lang.prefix { $0 != "-" })   // "de-DE" -> "de": automatic captions have no region
        let manual = (info["subtitles"] as? [String: Any] ?? [:]).keys.filter { $0 != "live_chat" }.sorted()
        let auto = Set((info["automatic_captions"] as? [String: Any] ?? [:]).keys)
        return ([lang, basic, "en", "en-US", "en-GB"].first { manual.contains($0) }
                    ?? manual.first { $0.hasPrefix(basic) } ?? manual.first { $0.hasPrefix("en") } ?? manual.first,
                ["\(lang)-orig", "\(basic)-orig", lang, basic, "en-orig", "en"].first { auto.contains($0) })
    }

    private func fetchTranscript(info: [String: Any], dir: URL) async throws -> String {
        let (manual, auto) = Self.pickSubtitles(info)
        // No subtitles: make our own transcript from the audio.
        if manual == nil && auto == nil { return try await transcribeAudio(dir: dir) }

        deleteFiles(in: dir, prefix: "subs.")
        var text = ""
        if let manual { text = try await downloadSubtitles(dir: dir, flag: "--write-subs", key: manual) }
        // Some creators only upload sound effects ("[Door opens]"). Then the automatic captions have the real text.
        // Normal speech has more than 100 words per minute.
        let spoken = Transcript.spokenWords(text)
        let minutes = (info["duration"] as? Double ?? 0) / 60
        if let auto, manual == nil || Double(spoken) < 30 * minutes {
            do {
                let other = try await downloadSubtitles(dir: dir, flag: "--write-auto-subs", key: auto)
                if manual == nil || Transcript.spokenWords(other) > 2 * spoken { text = other }
            } catch where !text.isEmpty && !(error is CancellationError) {
                // Keep the subtitles made by hand.
            }
        }
        guard !text.isEmpty else { throw ToolError("The subtitles are empty.") }
        try text.write(to: dir.appendingPathComponent("transcript.txt"), atomically: true, encoding: .utf8)
        return text
    }

    private func downloadSubtitles(dir: URL, flag: String, key: String) async throws -> String {
        let name = flag == "--write-subs" ? "subs.manual" : "subs.auto"
        _ = try await Shell.run("yt-dlp", [
            "--load-info-json", dir.appendingPathComponent("info.json").path, "--no-warnings", "--skip-download",
            flag, "--sub-langs", key, "--sub-format", "vtt/best", "--convert-subs", "vtt",
            "-o", outputPath(dir, name + ".%(ext)s"),
        ])
        guard let vtt = files(in: dir, prefix: name + ".").first(where: { $0.hasSuffix(".vtt") }) else {
            throw ToolError("yt-dlp did not save the subtitles.")
        }
        let raw = try String(contentsOf: dir.appendingPathComponent(vtt), encoding: .utf8)
        return Transcript.compact(Transcript.parseVTT(raw))
    }

    /// Speech to text on this Mac with `sr-transcribe` (from the sound-recorder repo, Qwen3-ASR).
    /// Used for video files, and when a YouTube video has no subtitles.
    private func transcribeAudio(dir: URL, localFile: String? = nil) async throws -> String {
        _ = try Shell.find("sr-transcribe")   // fail fast with the install hint
        deleteFiles(in: dir, prefix: "audio.")
        defer { deleteFiles(in: dir, prefix: "audio.") }
        if localFile == nil {
            _ = try await Shell.run("yt-dlp", [
                "--load-info-json", dir.appendingPathComponent("info.json").path, "--no-warnings", "--no-progress",
                "-f", "ba/b", "-o", outputPath(dir, "audio.src.%(ext)s"),
            ])
        }
        guard let src = localFile ?? findFile(in: dir, prefix: "audio.src.") else {
            throw ToolError("yt-dlp did not save the audio.")
        }
        // 16 kHz mono WAV: what the speech model wants.
        let wav = dir.appendingPathComponent("audio.wav").path
        _ = try await Shell.run("ffmpeg", ["-y", "-loglevel", "error", "-i", src, "-vn", "-ac", "1", "-ar", "16000", wav])
        // Writes audio.txt: "[mm:ss] Speaker 1: text" blocks, split by blank lines.
        _ = try await Shell.run("sr-transcribe", [wav])
        let raw = (try? String(contentsOf: dir.appendingPathComponent("audio.txt"), encoding: .utf8)) ?? ""
        let text = raw.split(separator: "\n").map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }.joined(separator: "\n")
        guard !text.isEmpty else { throw ToolError("No speech found in the audio.") }
        try text.write(to: dir.appendingPathComponent("transcript.txt"), atomically: true, encoding: .utf8)
        return text
    }

    // MARK: - Claude

    struct ClaudeChapter: Decodable { let start_seconds: Int; let title: String; let summary: String }
    struct ClaudeResult: Decodable { let short_summary: String; let long_summary: String; let chapters: [ClaudeChapter] }

    static let schema = """
    {"type":"object","additionalProperties":false,
     "properties":{
      "short_summary":{"type":"string"},
      "long_summary":{"type":"string"},
      "chapters":{"type":"array","minItems":1,"items":{"type":"object","additionalProperties":false,
        "properties":{"start_seconds":{"type":"integer"},"title":{"type":"string"},"summary":{"type":"string"}},
        "required":["start_seconds","title","summary"]}}},
     "required":["short_summary","long_summary","chapters"]}
    """

    private func askClaude(meta: Meta, transcript: String, dir: URL) async throws -> ClaudeResult {
        let (title, duration, ytChapters) = (meta.title, meta.duration, meta.ytChapters)
        let origin = meta.localFile == nil ? "Channel: \(meta.channel)" : "File on the user's Mac; the title is the file name."
        let minutes = max(1, Int(duration / 60))
        let suggested = detail.range(minutes: minutes)
        var prompt = """
        You get the transcript of a video. Each line starts with a [m:ss] or [h:mm:ss] timestamp.
        Some transcripts come from speech recognition: they can have misheard words and labels like "Speaker 1:".

        Title: \(title)
        \(origin)
        Length: \(Time.format(Int(duration)))

        Do this:
        1. Split the video into \(suggested) chapters. \(detail.promptHint)
           The number of chapters is important: stay inside \(suggested).
           - start_seconds is the chapter start in seconds. Take it from a transcript timestamp.
           - The first chapter starts at 0. Chapters are in time order.
           - title: short and specific (max 8 words).
           - summary: 2 to 4 sentences. Say what is said, with concrete facts, names and numbers.
        2. short_summary: 2 or 3 sentences. The main point of the whole video.
        3. long_summary: 4 to 8 paragraphs, split by a blank line. Cover the full argument,
           key facts and conclusions. You may use **bold** for key terms. No headings.

        Write all titles and summaries in \(lang.promptName), even if the video uses another language.
        Use only facts from the transcript.

        """
        if !ytChapters.isEmpty {
            prompt += "\nThe creator made these chapters. Use them as hints for where topics change, but follow the chapter count above (merge or split them as needed):\n" + ytChapters.joined(separator: "\n") + "\n"
        }
        prompt += "\nTRANSCRIPT:\n" + transcript

        let obj = try await Claude.run(prompt, dir: dir, schema: Self.schema)
        try JSONSerialization.data(withJSONObject: obj)
            .write(to: dir.appendingPathComponent("claude.\(lang.rawValue).json"), options: .atomic)
        let payload: Data
        if let structured = obj["structured_output"], JSONSerialization.isValidJSONObject(structured) {
            payload = try JSONSerialization.data(withJSONObject: structured)
        } else if let text = obj["result"] as? String,
                  let a = text.firstIndex(of: "{"), let b = text.lastIndex(of: "}") {
            payload = Data(text[a...b].utf8)
        } else {
            throw ToolError("Claude answer had no result.")
        }
        do { return try JSONDecoder().decode(ClaudeResult.self, from: payload) } catch {
            throw ToolError("Claude answer did not have the expected form. Try again.")
        }
    }
}

// MARK: - VTT parsing

enum Transcript {
    /// Counts the words of a transcript, without timestamps and sound descriptions like "[Door opens]".
    /// Languages without spaces have few "words", so there every 3 letters count as one.
    static func spokenWords(_ transcript: String) -> Int {
        let text = transcript.replacingOccurrences(of: #"\[[^\]]*\]|\([^)]*\)"#, with: " ", options: .regularExpression)
        let words = text.split(whereSeparator: \.isWhitespace).filter { $0.contains(where: \.isLetter) }.count
        let letters = text.unicodeScalars.filter { $0.value >= 0x0E00 && $0.properties.isAlphabetic }.count
        return max(words, letters / 3)
    }

    /// Returns (start seconds, line). Removes the repeated lines of YouTube auto-captions.
    static func parseVTT(_ raw: String) -> [(Double, String)] {
        let text = raw.replacingOccurrences(of: "\r\n", with: "\n")
        var result: [(Double, String)] = []
        var recent: [String] = []
        for block in text.components(separatedBy: "\n\n") {
            let lines = block.split(separator: "\n").map(String.init)
            guard let ti = lines.firstIndex(where: { $0.contains("-->") }) else { continue }
            let start = seconds(lines[ti].components(separatedBy: "-->")[0])
            for line in lines[(ti + 1)...] {
                let clean = cleanup(line)
                if clean.isEmpty || recent.contains(clean) { continue }
                result.append((start, clean))
                recent.append(clean)
                if recent.count > 3 { recent.removeFirst() }
            }
        }
        return result
    }

    /// Joins lines into about 20-second paragraphs: "[m:ss] text ...".
    static func compact(_ lines: [(Double, String)]) -> String {
        var out: [String] = []
        var bucketStart: Double = -1000
        var current: [String] = []
        for (t, line) in lines {
            if t - bucketStart >= 20 {
                if !current.isEmpty { out.append("[\(Time.format(Int(bucketStart)))] " + current.joined(separator: " ")) }
                bucketStart = t
                current = []
            }
            current.append(line)
        }
        if !current.isEmpty { out.append("[\(Time.format(Int(bucketStart)))] " + current.joined(separator: " ")) }
        return out.joined(separator: "\n")
    }

    private static func seconds(_ s: String) -> Double {
        let parts = s.trimmingCharacters(in: .whitespaces).split(separator: ":").map { Double($0) ?? 0 }
        return parts.reduce(0) { $0 * 60 + $1 }
    }

    private static func cleanup(_ line: String) -> String {
        var s = line.replacingOccurrences(of: "<[^>]*>", with: "", options: .regularExpression)
        for (a, b) in [("&amp;", "&"), ("&lt;", "<"), ("&gt;", ">"), ("&quot;", "\""), ("&#39;", "'"), ("&nbsp;", " ")] {
            s = s.replacingOccurrences(of: a, with: b)
        }
        return s.trimmingCharacters(in: .whitespaces)
    }
}
