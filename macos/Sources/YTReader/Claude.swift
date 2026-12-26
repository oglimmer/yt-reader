import Foundation

enum Claude {
    /// Sends a prompt to `claude -p` and returns the result object.
    /// No tools and no user setup: the transcript and description are text from strangers.
    static func run(_ prompt: String, dir: URL, schema: String? = nil) async throws -> [String: Any] {
        var args = ["-p", "--output-format", "json", "--tools", "", "--no-session-persistence",
                    "--safe-mode", "--strict-mcp-config"]
        if let schema { args += ["--json-schema", schema] }
        let r = try await Shell.exec("claude", args, cwd: dir, stdin: prompt)

        // On an error (for example: not logged in), claude explains it in this JSON, not on stderr.
        let answer = parse(r.out)
        if let answer, answer["is_error"] as? Bool == true {
            let why = answer["result"] as? String ?? ""
            throw ToolError("Claude error: \(why.isEmpty ? "unknown" : why)")
        }
        guard r.exitCode == 0 else { throw Shell.failure("claude", r) }
        guard let answer else { throw ToolError("Claude gave no JSON.") }
        return answer
    }

    private static func parse(_ text: String) -> [String: Any]? {
        let json = try? JSONSerialization.jsonObject(with: Data(text.utf8))
        // With "verbose" on, claude prints all messages. The last one is the result.
        if let list = json as? [[String: Any]] { return list.last { $0["type"] as? String == "result" } }
        return json as? [String: Any]
    }
}
