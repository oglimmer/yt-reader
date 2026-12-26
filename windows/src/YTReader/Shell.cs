using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace YTReader;

/// An error with a message that is ready to show to the user.
sealed class ToolError(string message) : Exception(message);

/// Runs command-line tools.
static class Shell
{
    public sealed record Result(int ExitCode, string Out, string Err);

    static readonly ConcurrentDictionary<Process, byte> Running = new();

    /// Read again on every call, so a tool installed while the app is open is found without a restart.
    static List<string> SearchPath()
    {
        static string Dir(Environment.SpecialFolder f, string sub) => Path.Combine(Environment.GetFolderPath(f), sub);
        var dirs = new List<string>
        {
            AppContext.BaseDirectory,
            Speech.Folder,
            Dir(Environment.SpecialFolder.LocalApplicationData, @"Microsoft\WinGet\Links"),
            Dir(Environment.SpecialFolder.UserProfile, @".local\bin"),
            Dir(Environment.SpecialFolder.UserProfile, @"scoop\shims"),
            Dir(Environment.SpecialFolder.CommonApplicationData, @"chocolatey\bin"),
            Dir(Environment.SpecialFolder.ApplicationData, "npm"),
        };
        string?[] paths =
        [
            Environment.GetEnvironmentVariable("PATH"),
            Registry.GetValue(@"HKEY_CURRENT_USER\Environment", "Path", null) as string,
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Environment", "Path", null) as string,
        ];
        foreach (var p in paths)
            dirs.AddRange((p ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(d => d.Trim('"')).Where(Path.IsPathFullyQualified));
        return dirs.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// The program and the arguments that must come first, or null.
    static (string Exe, string[] Prefix)? Locate(string tool, List<string> path)
    {
        foreach (var dir in path)
        {
            var exe = Path.Combine(dir, tool + ".exe");
            if (File.Exists(exe)) return (exe, []);
        }
        if (tool != "claude") return null;
        // npm installs a claude.cmd. cmd.exe would break the quotes in our arguments, so start what is behind it.
        foreach (var dir in path)
        {
            var package = Path.Combine(dir, @"node_modules\@anthropic-ai\claude-code");
            var exe = Path.Combine(package, @"bin\claude.exe");
            if (File.Exists(exe)) return (exe, []);
            var script = Path.Combine(package, "cli.js");
            if (File.Exists(script) && Locate("node", path) is { } node) return (node.Exe, [script]);
        }
        return null;
    }

    public static bool Has(string tool) => Locate(tool, SearchPath()) != null;

    static string Hint(string tool) => tool switch
    {
        "yt-dlp" => "Run in PowerShell: winget install yt-dlp.yt-dlp",
        "ffmpeg" or "ffprobe" => "Run in PowerShell: winget install yt-dlp.FFmpeg",
        "claude" => "Install Claude Code: https://claude.com/claude-code",
        _ => "",
    };

    /// Runs a tool and returns its stdout. Throws with the stderr tail on failure.
    public static async Task<string> Run(string tool, IEnumerable<string> args, string? cwd = null, CancellationToken ct = default)
    {
        var r = await Exec(tool, args, cwd, null, ct);
        return r.ExitCode == 0 ? r.Out : throw Failure(tool, r);
    }

    public static ToolError Failure(string tool, Result r)
    {
        var text = string.IsNullOrWhiteSpace(r.Err) ? r.Out : r.Err;
        var tail = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(6);
        return new ToolError($"{tool} failed (exit {r.ExitCode}):\n{string.Join("\n", tail)}");
    }

    public static async Task<Result> Exec(string tool, IEnumerable<string> args, string? cwd, string? stdin, CancellationToken ct)
    {
        var path = SearchPath();
        var found = Locate(tool, path) ?? throw new ToolError($"Cannot find `{tool}`. {Hint(tool)}");
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var psi = new ProcessStartInfo(found.Exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8,
            WorkingDirectory = cwd ?? Storage.Root,
        };
        foreach (var a in found.Prefix.Concat(args)) psi.ArgumentList.Add(a);
        psi.Environment["PATH"] = string.Join(';', path);
        // Do not let the child `claude` think it runs nested inside Claude Code.
        psi.Environment.Remove("CLAUDECODE");

        using var p = new Process { StartInfo = psi };
        try { p.Start(); }
        catch (Win32Exception e) { throw new ToolError($"Cannot start {tool}: {e.Message}"); }
        Running[p] = 0;
        try
        {
            var output = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var errors = p.StandardError.ReadToEndAsync(CancellationToken.None);
            using (ct.Register(() => Kill(p)))
            {
                try
                {
                    if (stdin != null) await p.StandardInput.WriteAsync(stdin);
                    p.StandardInput.Close();
                }
                catch (IOException) { /* The tool stopped early. Its exit code tells why. */ }
                await p.WaitForExitAsync(CancellationToken.None);
                var result = new Result(p.ExitCode, await output, await errors);
                ct.ThrowIfCancellationRequested();
                return result;
            }
        }
        finally { Running.TryRemove(p, out _); }
    }

    static void Kill(Process p)
    {
        try { p.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException) { /* already gone */ }
    }

    /// Windows does not stop child processes with their parent. Call this when the app closes.
    public static void KillAll()
    {
        foreach (var p in Running.Keys) Kill(p);
    }
}
