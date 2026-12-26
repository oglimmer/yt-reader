import Foundation

struct ToolError: LocalizedError {
    let message: String
    init(_ message: String) { self.message = message }
    var errorDescription: String? { message }
}

/// Runs command-line tools. GUI apps get a tiny PATH, so we add the usual
/// Homebrew and user bin folders ourselves.
enum Shell {
    static let searchPath: [String] = {
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        let extra = [
            "/opt/homebrew/bin", "/usr/local/bin",
            "\(home)/.local/bin", "\(home)/.claude/local", "\(home)/.bun/bin",
            "/usr/bin", "/bin", "/usr/sbin", "/sbin",
        ]
        let current = (ProcessInfo.processInfo.environment["PATH"] ?? "")
            .split(separator: ":").map(String.init)
        var seen = Set<String>()
        return (extra + current).filter { seen.insert($0).inserted }
    }()

    static var environment: [String: String] {
        var env = ProcessInfo.processInfo.environment
        env["PATH"] = searchPath.joined(separator: ":")
        // Do not let the child `claude` think it runs nested inside Claude Code.
        env.removeValue(forKey: "CLAUDECODE")
        return env
    }

    static func find(_ name: String) throws -> URL {
        for dir in searchPath {
            let path = (dir as NSString).appendingPathComponent(name)
            if FileManager.default.isExecutableFile(atPath: path) {
                return URL(fileURLWithPath: path)
            }
        }
        let hint: String
        switch name {
        case "yt-dlp": hint = "Run: brew install yt-dlp"
        case "ffmpeg": hint = "Run: brew install ffmpeg"
        case "claude": hint = "Install Claude Code: https://claude.com/claude-code"
        case "sr-transcribe": hint = "This video has no subtitles. To transcribe the audio, install the helper from the sound-recorder repo: uv tool install ./transcribe"
        default: hint = ""
        }
        throw ToolError("Cannot find `\(name)`. \(hint)")
    }

    /// Runs a tool and returns its stdout. Throws with the stderr tail on failure.
    static func run(_ tool: String, _ args: [String], cwd: URL? = nil, stdin: String? = nil) async throws -> String {
        let exe = try find(tool)
        return try await withCheckedThrowingContinuation { cont in
            DispatchQueue.global(qos: .userInitiated).async {
                let p = Process()
                p.executableURL = exe
                p.arguments = args
                p.environment = environment
                if let cwd { p.currentDirectoryURL = cwd }
                let out = Pipe(), err = Pipe(), inPipe = Pipe()
                p.standardOutput = out
                p.standardError = err
                p.standardInput = stdin == nil ? FileHandle.nullDevice : inPipe
                do { try p.run() } catch {
                    cont.resume(throwing: ToolError("Cannot start \(tool): \(error.localizedDescription)"))
                    return
                }
                if let stdin {
                    DispatchQueue.global().async {
                        inPipe.fileHandleForWriting.write(Data(stdin.utf8))
                        try? inPipe.fileHandleForWriting.close()
                    }
                }
                let group = DispatchGroup()
                var errData = Data()
                group.enter()
                DispatchQueue.global().async {
                    errData = err.fileHandleForReading.readDataToEndOfFile()
                    group.leave()
                }
                let outData = out.fileHandleForReading.readDataToEndOfFile()
                group.wait()
                p.waitUntilExit()
                if p.terminationStatus != 0 {
                    let tail = String(decoding: errData, as: UTF8.self)
                        .split(separator: "\n").suffix(6).joined(separator: "\n")
                    cont.resume(throwing: ToolError("\(tool) failed (exit \(p.terminationStatus)):\n\(tail)"))
                } else {
                    cont.resume(returning: String(decoding: outData, as: UTF8.self))
                }
            }
        }
    }
}
