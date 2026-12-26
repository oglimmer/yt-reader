using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace YTReader;

/// A video (or sound) file on this PC, as an alternative to a YouTube link.
static class LocalVideo
{
    static readonly string[] Sound = [".mp3", ".m4a", ".wav", ".flac", ".ogg", ".opus", ".aac", ".wma"];
    public static readonly string[] Extensions =
    [
        ".mp4", ".mkv", ".mov", ".webm", ".avi", ".m4v", ".wmv", ".mpg", ".mpeg", ".ts", ".m2ts", ".mts", ".flv", ".3gp", ".ogv",
        .. Sound,
    ];

    public static bool IsSound(string path) => Sound.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static bool IsSupported(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) && File.Exists(path);

    /// The path, when the text is a file path and not a link. Explorer's "Copy as path" puts quotes around it.
    public static string? PathFrom(string text)
    {
        text = text.Trim().Trim('"');
        if (Uri.TryCreate(text, UriKind.Absolute, out var u) && u.IsFile) return u.LocalPath;
        return Path.IsPathFullyQualified(text) ? text : null;
    }

    /// Makes the same kind of info that yt-dlp gives for a YouTube video.
    public static async Task<string> ReadInfo(string path)
    {
        if (!File.Exists(path)) throw new ToolError($"Cannot find the file {path}");
        if (!IsSupported(path)) throw new ToolError($"{Path.GetFileName(path)} is not a video file that the app knows.");
        string probe;
        try { probe = await Shell.Run("ffprobe", ["-v", "error", "-show_entries", "format=duration:stream=codec_type", "-of", "json", path]); }
        catch (ToolError e) when (Shell.Has("ffprobe")) { throw new ToolError($"Cannot read {Path.GetFileName(path)}. The file may be damaged.\n{e.Message}"); }

        using var doc = JsonDocument.Parse(probe);
        bool sound = doc.RootElement.Get("streams") is { ValueKind: JsonValueKind.Array } streams
            && streams.EnumerateArray().Any(s => s.Str("codec_type") == "audio");
        if (!sound) throw new ToolError("This video has no sound, so there is no speech to read.");
        double duration = Number(doc.RootElement.Get("format")?.Str("duration")) ?? await MeasureDuration(path);

        return new JsonObject
        {
            ["id"] = Id(path), ["title"] = Path.GetFileNameWithoutExtension(path), ["duration"] = duration,
            ["duration_string"] = Time.Format((int)duration), ["local_file"] = path,
        }.ToJsonString(Storage.Json);
    }

    /// Recordings made in a browser do not say how long they are. The last piece of sound tells it.
    static async Task<double> MeasureDuration(string path)
    {
        var times = await Shell.Run("ffprobe", ["-v", "error", "-select_streams", "a:0", "-show_entries", "packet=pts_time", "-of", "csv=p=0", path]);
        return times.Split('\n').Select(t => Number(t.Trim().TrimEnd(','))).LastOrDefault(t => t != null)
            ?? throw new ToolError("Cannot find out how long this video is. The file may be damaged.");
    }

    /// Phones save upright videos sideways, with a note how to turn them. Returns degrees clockwise.
    public static async Task<double> Rotation(string path)
    {
        try
        {
            var text = await Shell.Run("ffprobe", ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream_side_data=rotation", "-of", "csv=p=0", path]);
            return 0 - text.Split([',', '\n']).Select(t => double.TryParse(t.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0)
                .FirstOrDefault(v => v != 0);
        }
        catch (ToolError) { return 0; }
    }

    static double? Number(string? s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;

    /// The same video gets the same id, also after it was moved or renamed: made from its size, start and end.
    static string Id(string path)
    {
        const int part = 1 << 20;
        using var file = File.OpenRead(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[part];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, file.Length);
        hash.AppendData(buffer, 0, 8);
        hash.AppendData(buffer, 0, file.ReadAtLeast(buffer, part, throwOnEndOfStream: false));
        file.Seek(-Math.Min(part, file.Length), SeekOrigin.End);
        hash.AppendData(buffer, 0, file.ReadAtLeast(buffer, part, throwOnEndOfStream: false));
        return "file-" + Convert.ToHexStringLower(hash.GetHashAndReset())[..16];
    }
}
