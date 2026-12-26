using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace YTReader;

enum Step { Info, Transcript, Video, Claude, Frames }
enum StepState { Pending, Running, Done, Failed }

static class StepText
{
    public static readonly Step[] All = Enum.GetValues<Step>();
    public static string Label(this Step s, bool local = false) => s switch
    {
        Step.Info => "Get video info",
        Step.Transcript => local ? "Turn the speech into text" : "Get transcript",
        Step.Video => local ? "Open video file" : "Download video",
        Step.Claude => "Make chapters and summaries (Claude)",
        _ => "Take a picture for each chapter",
    };
}

/// Does the real work: yt-dlp -> transcript -> claude -> ffmpeg.
sealed partial class Pipeline(Lang lang, Detail detail, Action<Step, StepState> update)
{
    sealed record Meta(string VideoId, string Title, string Channel, double Duration, List<string> YtChapters, string? LocalFile);

    [GeneratedRegex("^[A-Za-z0-9_-]+$")] private static partial Regex SafeId();

    static Meta ReadMeta(JsonElement info)
    {
        if (info.Str("_type") is "playlist" or "multi_video")
            throw new ToolError("This link is a playlist or channel. Paste the link of one video.");
        // The id becomes a folder name.
        if (info.Str("id") is not { } id || !SafeId().IsMatch(id))
            throw new ToolError("yt-dlp gave no video info for this link.");
        var chapters = new List<string>();
        if (info.Get("chapters") is { ValueKind: JsonValueKind.Array } list)
            foreach (var c in list.EnumerateArray())
                if (c.Str("title") is { } t && c.Num("start_time") is { } s)
                    chapters.Add($"[{Time.Format((int)s)}] {t}");
        return new Meta(id, info.Str("title") ?? id, info.Str("channel") ?? info.Str("uploader") ?? "",
                        info.Num("duration") ?? 0, chapters, info.Str("local_file"));
    }

    static JsonElement ParseInfo(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException) { throw new ToolError("yt-dlp gave no video info for this link."); }
    }

    /// Runs one step and reports how it ended.
    async Task<T> Do<T>(Step step, Func<Task<T>> work)
    {
        update(step, StepState.Running);
        try
        {
            var result = await work();
            update(step, StepState.Done);
            return result;
        }
        catch
        {
            update(step, StepState.Failed);
            throw;
        }
    }

    /// Full run for a new link, or for a video file on this PC.
    public async Task<VideoReport> Run(string source)
    {
        var (info, meta, dir) = await Do(Step.Info, async () =>
        {
            // "--": the pasted text is always a link, never an option.
            var text = LocalVideo.PathFrom(source) is { } path ? await LocalVideo.ReadInfo(path)
                : await Shell.Run("yt-dlp", ["-J", "--no-playlist", "--flat-playlist", "--no-warnings", "--encoding", "utf-8", "--", source]);
            var info = ParseInfo(text);
            var meta = ReadMeta(info);
            var dir = Directory.CreateDirectory(Storage.Folder(meta.VideoId)).FullName;
            Storage.WriteAtomic(Path.Combine(dir, "info.json"), text);
            return (info, meta, dir);
        });
        return await Finish(meta, dir, () => meta.LocalFile switch
        {
            null => FetchTranscript(info, dir),
            // The same file again, for example in another language.
            _ when File.Exists(Path.Combine(dir, "transcript.txt")) => ReadSaved(dir, "transcript.txt", "transcript"),
            var file => TranscribeAudio(dir, file),
        });
    }

    /// Makes another version of a video we already have. Reuses info and transcript.
    /// A YouTube video was deleted after the first run, so it downloads again for the pictures.
    public async Task<VideoReport> Remake(string videoId)
    {
        var dir = Storage.Folder(videoId);
        var meta = await Do(Step.Info, async () => ReadMeta(ParseInfo(await ReadSaved(dir, "info.json", "video info"))));
        return await Finish(meta, dir, () => ReadSaved(dir, "transcript.txt", "transcript"));
    }

    static async Task<string> ReadSaved(string dir, string file, string what)
    {
        try { return await File.ReadAllTextAsync(Path.Combine(dir, file)); }
        catch (IOException) { throw new ToolError($"The saved {what} is missing. Delete the video and paste the link again."); }
    }

    async Task<VideoReport> Finish(Meta meta, string dir, Func<Task<string>> getTranscript)
    {
        // The video downloads while we get the transcript and Claude works.
        using var stop = new CancellationTokenSource();
        var videoTask = Do(Step.Video, () => meta.LocalFile != null ? FindLocal(meta.LocalFile) : DownloadVideo(dir, stop.Token));
        try
        {
            var transcript = await Do(Step.Transcript, getTranscript);
            var result = await Do(Step.Claude, () => AskClaude(meta, transcript, dir));

            var chapters = result.Chapters
                .Select(c => new Chapter
                {
                    Start = (int)Math.Max(0, Math.Min(c.StartSeconds, (int)meta.Duration)),
                    Title = c.Title, Summary = c.Summary,
                })
                .OrderBy(c => c.Start).DistinctBy(c => c.Start).ToList();

            string? video = null;
            try { video = await videoTask; }
            catch (Exception e) when (e is ToolError or IOException) { /* A report without pictures is fine. */ }

            await TakePictures(chapters, video, meta, dir);

            var report = new VideoReport
            {
                VideoId = meta.VideoId, Title = meta.Title,
                Url = meta.LocalFile != null ? new Uri(meta.LocalFile).AbsoluteUri : $"https://www.youtube.com/watch?v={meta.VideoId}",
                Channel = meta.Channel, Duration = meta.Duration, ShortSummary = result.ShortSummary,
                LongSummary = result.LongSummary, Chapters = chapters, CreatedAt = DateTimeOffset.UtcNow,
                Language = lang, Detail = detail,
            };
            Storage.Save(report);
            return report;
        }
        finally
        {
            stop.Cancel();
            try { await videoTask; } catch { /* handled above, or the run failed anyway */ }
            // Keep only the pictures, not a copy of the video. (A video file of the user is somewhere else and stays.)
            DeleteFiles(dir, "video.*");
        }
    }

    async Task TakePictures(List<Chapter> chapters, string? video, Meta meta, string dir)
    {
        update(Step.Frames, StepState.Running);
        int missing = 0;
        foreach (var c in chapters)
        {
            var name = $"chapter-{c.Start:00000}.jpg";
            var file = Path.Combine(dir, name);
            if (video != null && !File.Exists(file))   // may be there from another language
            {
                // A few seconds in, so we skip fades and title cards a bit.
                double t = Math.Max(0, Math.Min(c.Start + 3, meta.Duration - 1));
                try
                {
                    await Shell.Run("ffmpeg", ["-y", "-loglevel", "error", "-ss", t.ToString(CultureInfo.InvariantCulture),
                        "-i", video, "-frames:v", "1", "-vf", "scale=640:-2", "-q:v", "3", file]);
                }
                catch (ToolError) { /* One missing picture is fine. */ }
            }
            if (File.Exists(file)) c.Image = name; else missing++;
        }
        update(Step.Frames, missing == chapters.Count ? StepState.Failed : StepState.Done);
    }

    static void DeleteFiles(string dir, string pattern)
    {
        foreach (var f in Directory.GetFiles(dir, pattern))
            try { File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// The finished file that starts with this prefix; not a partial download.
    static string? FindFile(string dir, string prefix) => Directory.EnumerateFiles(dir, prefix + "*")
        .FirstOrDefault(f => !f.EndsWith(".part") && !f.EndsWith(".ytdl") && !f.Contains(".part-"));

    /// yt-dlp reads % in an output path as a placeholder.
    static string OutputPath(string dir, string name) => dir.Replace("%", "%%") + Path.DirectorySeparatorChar + name;

    // Video

    static Task<string> FindLocal(string file) => File.Exists(file) ? Task.FromResult(file)
        : throw new ToolError($"Cannot find the file {file}");

    static async Task<string> DownloadVideo(string dir, CancellationToken ct)
    {
        DeleteFiles(dir, "video.*");
        // Video only, max 720p. We only need it for pictures.
        await Shell.Run("yt-dlp", ["--load-info-json", Path.Combine(dir, "info.json"), "--no-warnings", "--no-progress",
            "-f", "bv*[height<=720][ext=mp4]/bv*[height<=720]/b[height<=720]/b",
            "-o", OutputPath(dir, "video.%(ext)s")], ct: ct);
        return FindFile(dir, "video.") ?? throw new ToolError("yt-dlp did not save the video.");
    }

    // Transcript

    /// The subtitle tracks to try: made by hand and automatic (language keys, null when there is none).
    internal static (string? Manual, string? Auto) PickSubtitles(JsonElement info)
    {
        static List<string> Keys(JsonElement? o) =>
            o is { ValueKind: JsonValueKind.Object } v ? v.EnumerateObject().Select(p => p.Name).ToList() : [];
        var language = info.Str("language") ?? "en";
        var basic = language.Split('-')[0];   // "de-DE" -> "de": automatic captions have no region
        var manual = Keys(info.Get("subtitles")).Where(k => k != "live_chat").Order(StringComparer.Ordinal).ToList();
        var auto = Keys(info.Get("automatic_captions"));
        return (new[] { language, basic, "en", "en-US", "en-GB" }.FirstOrDefault(manual.Contains)
                    ?? manual.Find(k => k.StartsWith(basic)) ?? manual.Find(k => k.StartsWith("en")) ?? manual.FirstOrDefault(),
                new[] { $"{language}-orig", $"{basic}-orig", language, basic, "en-orig", "en" }.FirstOrDefault(auto.Contains));
    }

    static async Task<string> FetchTranscript(JsonElement info, string dir)
    {
        var (manual, auto) = PickSubtitles(info);
        // No subtitles: make our own transcript from the audio.
        if (manual == null && auto == null) return await TranscribeAudio(dir);

        DeleteFiles(dir, "subs.*");
        var text = manual != null ? await DownloadSubtitles(dir, "--write-subs", manual) : "";
        // Some creators only upload sound effects ("[Door opens]"). Then the automatic captions have the real text.
        // Normal speech has more than 100 words per minute.
        int spoken = Transcript.SpokenWords(text);
        if (auto != null && spoken < 30 * (info.Num("duration") ?? 0) / 60 || manual == null)
        {
            try
            {
                var other = await DownloadSubtitles(dir, "--write-auto-subs", auto!);
                if (manual == null || Transcript.SpokenWords(other) > 2 * spoken) text = other;
            }
            catch (ToolError) when (text.Length > 0) { /* Keep the subtitles made by hand. */ }
        }
        if (text.Length == 0) throw new ToolError("The subtitles are empty.");
        Storage.WriteAtomic(Path.Combine(dir, "transcript.txt"), text);
        return text;
    }

    static async Task<string> DownloadSubtitles(string dir, string flag, string key)
    {
        var name = flag == "--write-subs" ? "subs.manual" : "subs.auto";
        await Shell.Run("yt-dlp", ["--load-info-json", Path.Combine(dir, "info.json"), "--no-warnings", "--skip-download",
            flag, "--sub-langs", key, "--sub-format", "vtt/best", "--convert-subs", "vtt",
            "-o", OutputPath(dir, name + ".%(ext)s")]);
        var vtt = Directory.EnumerateFiles(dir, name + ".*.vtt").FirstOrDefault()
            ?? throw new ToolError("yt-dlp did not save the subtitles.");
        return Transcript.Compact(Transcript.ParseVtt(await File.ReadAllTextAsync(vtt)));
    }

    /// Speech to text on this PC with whisper.cpp. Used for video files, and when a YouTube video has no captions at all.
    static async Task<string> TranscribeAudio(string dir, string? localFile = null)
    {
        Speech.Require();   // fail fast, before the download
        DeleteFiles(dir, "audio.*");
        try
        {
            if (localFile == null)
                await Shell.Run("yt-dlp", ["--load-info-json", Path.Combine(dir, "info.json"), "--no-warnings", "--no-progress",
                    "-f", "ba/b", "-o", OutputPath(dir, "audio.src.%(ext)s")]);
            var src = localFile ?? FindFile(dir, "audio.src.") ?? throw new ToolError("yt-dlp did not save the audio.");
            // 16 kHz mono WAV: what the speech model wants.
            var wav = Path.Combine(dir, "audio.wav");
            await Shell.Run("ffmpeg", ["-y", "-loglevel", "error", "-i", src, "-vn", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", wav]);
            var text = Transcript.Compact(Transcript.ParseVtt(await Speech.ToVtt(wav)));
            if (Transcript.SpokenWords(text) == 0) throw new ToolError("No speech found in the audio.");
            Storage.WriteAtomic(Path.Combine(dir, "transcript.txt"), text);
            return text;
        }
        finally { DeleteFiles(dir, "audio.*"); }
    }

    // Claude

    sealed record ClaudeChapter(double StartSeconds, string Title, string Summary);
    sealed record ClaudeResult(string ShortSummary, string LongSummary, List<ClaudeChapter> Chapters);

    static readonly JsonSerializerOptions SnakeCase = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, RespectRequiredConstructorParameters = true,
    };

    const string Schema = """
        {"type":"object","additionalProperties":false,
         "properties":{
          "short_summary":{"type":"string"},
          "long_summary":{"type":"string"},
          "chapters":{"type":"array","minItems":1,"items":{"type":"object","additionalProperties":false,
            "properties":{"start_seconds":{"type":"integer"},"title":{"type":"string"},"summary":{"type":"string"}},
            "required":["start_seconds","title","summary"]}}},
         "required":["short_summary","long_summary","chapters"]}
        """;

    async Task<ClaudeResult> AskClaude(Meta meta, string transcript, string dir)
    {
        var suggested = detail.Range(Math.Max(1, (int)(meta.Duration / 60)));
        var prompt = $"""
            You get the transcript of a video. Each line starts with a [m:ss] or [h:mm:ss] timestamp.
            Some transcripts come from speech recognition: they can have misheard words and labels like "Speaker 1:".

            Title: {meta.Title}
            {(meta.LocalFile != null ? "File on the user's PC; the title is the file name." : $"Channel: {meta.Channel}")}
            Length: {Time.Format((int)meta.Duration)}

            Do this:
            1. Split the video into {suggested} chapters. {detail.PromptHint()}
               The number of chapters is important: stay inside {suggested}.
               - start_seconds is the chapter start in seconds. Take it from a transcript timestamp.
               - The first chapter starts at 0. Chapters are in time order.
               - title: short and specific (max 8 words).
               - summary: 2 to 4 sentences. Say what is said, with concrete facts, names and numbers.
            2. short_summary: 2 or 3 sentences. The main point of the whole video.
            3. long_summary: 4 to 8 paragraphs, split by a blank line. Cover the full argument,
               key facts and conclusions. You may use **bold** for key terms. No headings.

            Write all titles and summaries in {lang.PromptName()}, even if the video uses another language.
            Use only facts from the transcript.

            """;
        if (meta.YtChapters.Count > 0)
            prompt += "\nThe creator made these chapters. Use them as hints for where topics change, but follow the chapter count above (merge or split them as needed):\n"
                + string.Join("\n", meta.YtChapters) + "\n";
        prompt += "\nTRANSCRIPT:\n" + transcript;

        var obj = await Claude.Run(prompt, dir, Schema);
        Storage.WriteAtomic(Path.Combine(dir, $"claude.{lang.Id()}.json"), obj.GetRawText());

        string json;
        if (obj.Get("structured_output") is { ValueKind: JsonValueKind.Object } structured) json = structured.GetRawText();
        else if (obj.Str("result") is { } text && text.IndexOf('{') is >= 0 and var a && text.LastIndexOf('}') is var b && b > a) json = text[a..(b + 1)];
        else throw new ToolError("Claude answer had no result.");
        try { return JsonSerializer.Deserialize<ClaudeResult>(json, SnakeCase)!; }
        catch (JsonException) { throw new ToolError("Claude answer did not have the expected form. Try again."); }
    }
}
