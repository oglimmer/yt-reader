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
        case "ffmpeg", "ffprobe": hint = "Run: brew install ffmpeg"
        case "claude": hint = "Install Claude Code: https://claude.com/claude-code"
        case "sr-transcribe": hint = "The app needs it to turn speech into text, because there are no subtitles. Install it from the sound-recorder repo: uv tool install ./transcribe"
        default: hint = ""
        }
        throw ToolError("Cannot find `\(name)`. \(hint)")
    }

    static func has(_ name: String) -> Bool { (try? find(name)) != nil }

    struct Result { let exitCode: Int32, out: String, err: String }

    /// Runs a tool and returns its stdout. Throws with the stderr tail on failure.
    static func run(_ tool: String, _ args: [String], cwd: URL? = nil) async throws -> String {
        let r = try await exec(tool, args, cwd: cwd)
        guard r.exitCode == 0 else { throw failure(tool, r) }
        return r.out
    }

    static func failure(_ tool: String, _ r: Result) -> ToolError {
        let text = r.err.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? r.out : r.err
        return ToolError("\(tool) failed (exit \(r.exitCode)):\n\(text.split(separator: "\n").suffix(6).joined(separator: "\n"))")
    }

    /// Runs a tool. When the Swift task is cancelled, the tool stops too.
    static func exec(_ tool: String, _ args: [String], cwd: URL? = nil, stdin: String? = nil) async throws -> Result {
        let exe = try find(tool)
        let child = Child()
        return try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { cont in
                DispatchQueue.global(qos: .userInitiated).async {
                    let p = child.process
                    p.executableURL = exe
                    p.arguments = args
                    p.environment = environment
                    if let cwd { p.currentDirectoryURL = cwd }
                    let out = Pipe(), err = Pipe(), inPipe = Pipe()
                    p.standardOutput = out
                    p.standardError = err
                    p.standardInput = stdin == nil ? FileHandle.nullDevice : inPipe
                    do { try child.start() } catch {
                        cont.resume(throwing: error is CancellationError ? error
                            : ToolError("Cannot start \(tool): \(error.localizedDescription)"))
                        return
                    }
                    if let stdin {
                        DispatchQueue.global().async {
                            let handle = inPipe.fileHandleForWriting
                            // A tool that stops early must not stop the app. Its exit code tells why.
                            _ = fcntl(handle.fileDescriptor, F_SETNOSIGPIPE, 1)
                            try? handle.write(contentsOf: Data(stdin.utf8))
                            try? handle.close()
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
                    child.ended()
                    if child.isCancelled { cont.resume(throwing: CancellationError()); return }
                    cont.resume(returning: Result(exitCode: p.terminationStatus,
                                                  out: String(decoding: outData, as: UTF8.self),
                                                  err: String(decoding: errData, as: UTF8.self)))
                }
            }
        } onCancel: { child.cancel() }
    }

    /// macOS does not stop child processes with their parent. Call this when the app closes.
    static func killAll() { Child.cancelAll() }

    /// One running tool that can be stopped from another thread.
    private final class Child: @unchecked Sendable {
        private static let lock = NSLock()
        private static var running: [ObjectIdentifier: Child] = [:]
        private static var closing = false

        let process = Process()
        private var cancelled = false

        var isCancelled: Bool { Self.lock.withLock { cancelled } }

        func start() throws {
            try Self.lock.withLock {
                if cancelled || Self.closing { throw CancellationError() }
                try process.run()
                Self.running[ObjectIdentifier(self)] = self
            }
        }

        func ended() { Self.lock.withLock { Self.running[ObjectIdentifier(self)] = nil } }

        func cancel() {
            Self.lock.withLock {
                cancelled = true
                if Self.running[ObjectIdentifier(self)] != nil { stop() }
            }
        }

        static func cancelAll() {
            lock.withLock {
                closing = true
                for c in running.values {
                    c.cancelled = true
                    c.stop()
                }
            }
        }

        private func stop() {
            guard process.isRunning else { return }
            Self.killTree(process.processIdentifier)
        }

        /// The tools start tools of their own (yt-dlp starts ffmpeg).
        private static func killTree(_ pid: pid_t) {
            var pids = [pid_t](repeating: 0, count: 256)
            _ = proc_listchildpids(pid, &pids, Int32(pids.count * MemoryLayout<pid_t>.size))
            for child in pids where child > 0 { killTree(child) }
            kill(pid, SIGTERM)
        }
    }
}
