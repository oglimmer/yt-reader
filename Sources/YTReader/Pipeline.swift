import Foundation

enum Step: Int, CaseIterable, Identifiable {
    case info, transcript, video, claude, frames
    var id: Int { rawValue }
    var label: String {
        switch self {
        case .info: return "Get video info"
        case .transcript: return "Get transcript"
        case .video: return "Download video"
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

        init(info: [String: Any]) throws {
            guard let id = info["id"] as? String else { throw ToolError("yt-dlp gave no video info for this link.") }
            videoId = id
            title = info["title"] as? String ?? id
            channel = (info["channel"] ?? info["uploader"]) as? String ?? ""
            duration = (info["duration"] as? Double) ?? Double(info["duration"] as? Int ?? 0)
            ytChapters = (info["chapters"] as? [[String: Any]] ?? []).compactMap { c -> String? in
                guard let t = c["title"] as? String, let s = c["start_time"] as? Double else { return nil }
                return "[\(Time.format(Int(s)))] \(t)"
            }
        }
    }

    /// Full run for a new link.
    func run(url: String) async throws -> VideoReport {
        // 1. Video info
        await update(.info, .running)
        let infoText = try await Shell.run("yt-dlp", ["-J", "--no-playlist", "--no-warnings", url])
        guard let info = try JSONSerialization.jsonObject(with: Data(infoText.utf8)) as? [String: Any] else {
            throw ToolError("yt-dlp gave no video info for this link.")
        }
        let meta = try Meta(info: info)

        let dir = Storage.folder(for: meta.videoId)
        // Keep other language versions; clear only when there is no report yet.
        if !FileManager.default.fileExists(atPath: dir.path) {
            try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        }
        let infoFile = dir.appendingPathComponent("info.json")
        try Data(infoText.utf8).write(to: infoFile)
        await update(.info, .done)

        // 2. Transcript, and the video download in parallel.
        await update(.transcript, .running)
        await update(.video, .running)
        let existing = existingVideo(in: dir)
        let videoTask = Task { () async throws -> String? in
            if let existing { return existing }
            return try await downloadVideo(infoFile: infoFile, dir: dir)
        }

        let transcript: String
        do {
            transcript = try await fetchTranscript(info: info, infoFile: infoFile, dir: dir)
            await update(.transcript, .done)
        } catch {
            await update(.transcript, .failed)
            _ = try? await videoTask.value
            throw error
        }

        return try await finish(meta: meta, transcript: transcript, dir: dir) {
            try await videoTask.value
        }
    }

    /// Makes another language version of a video we already have.
    /// Reuses info and transcript. The video was deleted after the first run, so it downloads again for the pictures.
    func remake(videoId: String) async throws -> VideoReport {
        let dir = Storage.folder(for: videoId)
        await update(.info, .running)
        guard let data = try? Data(contentsOf: dir.appendingPathComponent("info.json")),
              let info = try JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            await update(.info, .failed)
            throw ToolError("The saved video info is missing. Delete the video and paste the link again.")
        }
        let meta = try Meta(info: info)
        await update(.info, .done)

        await update(.transcript, .running)
        guard let transcript = try? String(contentsOf: dir.appendingPathComponent("transcript.txt"), encoding: .utf8) else {
            await update(.transcript, .failed)
            throw ToolError("The saved transcript is missing. Delete the video and paste the link again.")
        }
        await update(.transcript, .done)
        await update(.video, .running)
        let infoFile = dir.appendingPathComponent("info.json")
        let videoTask = Task { () async throws -> String? in
            if let existing = existingVideo(in: dir) { return existing }
            return try await downloadVideo(infoFile: infoFile, dir: dir)
        }
        return try await finish(meta: meta, transcript: transcript, dir: dir) {
            try await videoTask.value
        }
    }

    private func finish(meta: Meta, transcript: String, dir: URL,
                        video: () async throws -> String?) async throws -> VideoReport {
        // 3. Claude
        await update(.claude, .running)
        let result: ClaudeResult
        do {
            result = try await askClaude(meta: meta, transcript: transcript, dir: dir)
            await update(.claude, .done)
        } catch {
            await update(.claude, .failed)
            _ = try? await video()
            deleteVideo(in: dir)
            throw error
        }

        var chapters = result.chapters
            .map { Chapter(start: max(0, min($0.start_seconds, Int(meta.duration))), title: $0.title, summary: $0.summary) }
            .sorted { $0.start < $1.start }
        chapters = chapters.reduce(into: [Chapter]()) { acc, c in
            if acc.last?.start != c.start { acc.append(c) }
        }

        // 4. Wait for the video, then take pictures.
        let videoFile: String?
        do {
            videoFile = try await video()
            await update(.video, videoFile == nil ? .failed : .done)
        } catch {
            videoFile = nil
            await update(.video, .failed)
        }

        if let videoFile {
            await update(.frames, .running)
            let videoPath = dir.appendingPathComponent(videoFile).path
            for i in chapters.indices {
                let start = chapters[i].start
                let name = String(format: "chapter-%05d.jpg", start)
                let out = dir.appendingPathComponent(name)
                if FileManager.default.fileExists(atPath: out.path) {
                    chapters[i].image = name   // made earlier for another language
                    continue
                }
                // A few seconds in, so we skip fades and title cards a bit.
                let t = max(0, min(Double(start) + 3, meta.duration - 1))
                do {
                    _ = try await Shell.run("ffmpeg", [
                        "-y", "-loglevel", "error", "-ss", String(t), "-i", videoPath,
                        "-frames:v", "1", "-vf", "scale=640:-2", "-q:v", "3", out.path,
                    ])
                    chapters[i].image = name
                } catch {
                    // One missing picture is fine.
                }
            }
            await update(.frames, .done)
        } else {
            await update(.frames, .failed)
        }
        // Keep only the pictures, not a copy of the video.
        deleteVideo(in: dir)

        let report = VideoReport(
            videoId: meta.videoId, url: "https://www.youtube.com/watch?v=\(meta.videoId)", title: meta.title,
            channel: meta.channel, duration: meta.duration, shortSummary: result.short_summary,
            longSummary: result.long_summary, chapters: chapters, videoFile: nil, createdAt: Date(),
            language: lang, detail: detail)
        try Storage.save(report)
        return report
    }

    private func existingVideo(in dir: URL) -> String? {
        let files = (try? FileManager.default.contentsOfDirectory(atPath: dir.path)) ?? []
        return files.first { $0.hasPrefix("video.") && !$0.hasSuffix(".part") }
    }

    // MARK: - Video

    /// Removes the video and any partial download (yt-dlp names them video.*).
    private func deleteVideo(in dir: URL) {
        let files = (try? FileManager.default.contentsOfDirectory(atPath: dir.path)) ?? []
        for f in files where f.hasPrefix("video.") {
            try? FileManager.default.removeItem(at: dir.appendingPathComponent(f))
        }
    }

    private func downloadVideo(infoFile: URL, dir: URL) async throws -> String? {
        // Video only, max 720p. We only need it for pictures.
        _ = try await Shell.run("yt-dlp", [
            "--load-info-json", infoFile.path, "--no-warnings", "--no-progress",
            "-f", "bv*[height<=720][ext=mp4]/bv*[height<=720]/b[height<=720]/b",
            "-o", dir.appendingPathComponent("video.%(ext)s").path,
        ])
        let files = try FileManager.default.contentsOfDirectory(atPath: dir.path)
        return files.first { $0.hasPrefix("video.") && !$0.hasSuffix(".part") }
    }

    // MARK: - Transcript

    private func fetchTranscript(info: [String: Any], infoFile: URL, dir: URL) async throws -> String {
        let lang = (info["language"] as? String) ?? "en"
        let manual = Array((info["subtitles"] as? [String: Any] ?? [:]).keys).filter { $0 != "live_chat" }
        let auto = Array((info["automatic_captions"] as? [String: Any] ?? [:]).keys)

        var flag = "--write-subs"
        var key: String?
        if !manual.isEmpty {
            key = [lang, "en", "en-US", "en-GB"].first(where: { manual.contains($0) })
                ?? manual.first { $0.hasPrefix(lang) } ?? manual.first { $0.hasPrefix("en") } ?? manual.sorted().first
        } else if !auto.isEmpty {
            flag = "--write-auto-subs"
            key = ["\(lang)-orig", lang, "en-orig", "en"].first(where: { auto.contains($0) })
        }
        guard let key else {
            // No subtitles: make our own transcript from the audio.
            return try await transcribeAudio(infoFile: infoFile, dir: dir)
        }

        _ = try await Shell.run("yt-dlp", [
            "--load-info-json", infoFile.path, "--no-warnings", "--skip-download",
            flag, "--sub-langs", key, "--sub-format", "vtt/best", "--convert-subs", "vtt",
            "-o", dir.appendingPathComponent("subs.%(ext)s").path,
        ])
        let files = try FileManager.default.contentsOfDirectory(atPath: dir.path)
        guard let vtt = files.first(where: { $0.hasPrefix("subs.") && $0.hasSuffix(".vtt") }) else {
            throw ToolError("yt-dlp did not save the subtitles.")
        }
        let raw = try String(contentsOf: dir.appendingPathComponent(vtt), encoding: .utf8)
        let text = Transcript.compact(Transcript.parseVTT(raw))
        guard !text.isEmpty else { throw ToolError("The subtitles are empty.") }
        try text.write(to: dir.appendingPathComponent("transcript.txt"), atomically: true, encoding: .utf8)
        return text
    }

    /// Speech to text on this Mac with `sr-transcribe` (from the sound-recorder repo, Qwen3-ASR).
    /// Used only when the video has no subtitles.
    private func transcribeAudio(infoFile: URL, dir: URL) async throws -> String {
        _ = try Shell.find("sr-transcribe")   // fail fast with the install hint
        let wav = dir.appendingPathComponent("audio.wav")
        defer { deleteAudio(in: dir) }
        _ = try await Shell.run("yt-dlp", [
            "--load-info-json", infoFile.path, "--no-warnings", "--no-progress",
            "-f", "ba/b", "-o", dir.appendingPathComponent("audio.src.%(ext)s").path,
        ])
        let files = try FileManager.default.contentsOfDirectory(atPath: dir.path)
        guard let src = files.first(where: { $0.hasPrefix("audio.src.") && !$0.hasSuffix(".part") }) else {
            throw ToolError("yt-dlp did not save the audio.")
        }
        // 16 kHz mono WAV: what the speech model wants.
        _ = try await Shell.run("ffmpeg", [
            "-y", "-loglevel", "error", "-i", dir.appendingPathComponent(src).path,
            "-vn", "-ac", "1", "-ar", "16000", wav.path,
        ])
        // Writes audio.txt: "[mm:ss] Speaker 1: text" blocks, split by blank lines.
        _ = try await Shell.run("sr-transcribe", [wav.path])
        let raw = (try? String(contentsOf: dir.appendingPathComponent("audio.txt"), encoding: .utf8)) ?? ""
        let text = raw.split(separator: "\n").map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }.joined(separator: "\n")
        guard !text.isEmpty else { throw ToolError("No speech found in the audio.") }
        try text.write(to: dir.appendingPathComponent("transcript.txt"), atomically: true, encoding: .utf8)
        return text
    }

    private func deleteAudio(in dir: URL) {
        let files = (try? FileManager.default.contentsOfDirectory(atPath: dir.path)) ?? []
        for f in files where f.hasPrefix("audio.") {
            try? FileManager.default.removeItem(at: dir.appendingPathComponent(f))
        }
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
        let (title, channel, duration, ytChapters) = (meta.title, meta.channel, meta.duration, meta.ytChapters)
        let minutes = max(1, Int(duration / 60))
        let suggested = detail.range(minutes: minutes)
        var prompt = """
        You get the transcript of a YouTube video. Each line starts with a [m:ss] or [h:mm:ss] timestamp.
        Some transcripts come from speech recognition: they can have misheard words and labels like "Speaker 1:".

        Title: \(title)
        Channel: \(channel)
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

        let out = try await Shell.run("claude", [
            "-p", "--output-format", "json", "--tools", "", "--no-session-persistence",
            "--json-schema", Self.schema,
        ], cwd: dir, stdin: prompt)
        try out.write(to: dir.appendingPathComponent("claude.\(lang.rawValue).json"), atomically: true, encoding: .utf8)

        guard let obj = try JSONSerialization.jsonObject(with: Data(out.utf8)) as? [String: Any] else {
            throw ToolError("Claude gave no JSON.")
        }
        if obj["is_error"] as? Bool == true {
            throw ToolError("Claude error: \(obj["result"] as? String ?? "unknown")")
        }
        let payload: Data
        if let structured = obj["structured_output"], JSONSerialization.isValidJSONObject(structured) {
            payload = try JSONSerialization.data(withJSONObject: structured)
        } else if let text = obj["result"] as? String,
                  let a = text.firstIndex(of: "{"), let b = text.lastIndex(of: "}") {
            payload = Data(text[a...b].utf8)
        } else {
            throw ToolError("Claude answer had no result.")
        }
        return try JSONDecoder().decode(ClaudeResult.self, from: payload)
    }
}

// MARK: - VTT parsing

enum Transcript {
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
