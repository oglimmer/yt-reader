using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace YTReader;

enum Lang { En, De }

/// How many chapters to make.
enum Detail { Coarse, Medium, Fine }

static class LangText
{
    public static readonly Lang[] All = [Lang.En, Lang.De];

    static string Pick(Lang l, string en, string de) => l == Lang.En ? en : de;

    /// "en" / "de": used in file names, JSON and on the command line.
    public static string Id(this Lang l) => Pick(l, "en", "de");
    public static string Code(this Lang l) => Pick(l, "EN", "DE");
    public static string Name(this Lang l) => Pick(l, "English", "Deutsch");
    public static string PromptName(this Lang l) => Pick(l, "English", "German");

    // Labels shown inside a report, in the report's own language.
    public static string ShortSummary(this Lang l) => Pick(l, "Short summary", "Kurze Zusammenfassung");
    public static string LongSummary(this Lang l) => Pick(l, "Long summary", "Ausführliche Zusammenfassung");
    public static string Chapters(this Lang l) => Pick(l, "Chapters", "Kapitel");
    public static string OpenOnYouTube(this Lang l) => Pick(l, "Open on YouTube", "Auf YouTube öffnen");
    public static string PlayVideo(this Lang l) => Pick(l, "Play video", "Video abspielen");
    public static string Missing(this Lang l) => Pick(l, "There is no English version of this video yet.", "Dieses Video gibt es noch nicht auf Deutsch.");
    public static string MakeVersion(this Lang l) => Pick(l, "Make English version", "Deutsche Version erstellen");

    // Labels of the question panel.
    public static string Ask(this Lang l) => Pick(l, "Ask", "Fragen");
    public static string AskTitle(this Lang l) => Pick(l, "Ask about this video", "Frag etwas zu diesem Video");
    public static string AskHint(this Lang l) => Pick(l, "Claude answers from the transcript, the summary and the video info.", "Claude antwortet mit Transkript, Zusammenfassung und Videoinfos.");
    public static string AskPlaceholder(this Lang l) => Pick(l, "Your question", "Deine Frage");
    public static string Thinking(this Lang l) => Pick(l, "Claude is thinking…", "Claude denkt nach…");
    public static string TryAgain(this Lang l) => Pick(l, "Try again", "Nochmal versuchen");
    public static string CopyAnswer(this Lang l) => Pick(l, "Copy answer", "Antwort kopieren");
    public static string DeleteQuestion(this Lang l) => Pick(l, "Delete question", "Frage löschen");

    public static string DetailName(this Lang l, Detail d) => l == Lang.En
        ? d.Name().ToLowerInvariant()
        : d switch { Detail.Coarse => "grob", Detail.Medium => "mittel", _ => "fein" };
    public static string DetailNote(this Lang l, Detail made) =>
        Pick(l, $"These chapters are {l.DetailName(made)}.", $"Diese Kapitel sind {l.DetailName(made)}.");
    public static string RemakeAs(this Lang l, Detail d) =>
        Pick(l, $"Remake as {l.DetailName(d)}", $"Neu erstellen: {l.DetailName(d)}");
}

static class DetailText
{
    public static readonly Detail[] All = [Detail.Coarse, Detail.Medium, Detail.Fine];

    public static string Name(this Detail d) => d.ToString();

    /// Chapter count range for a video of this many minutes.
    public static string Range(this Detail d, int minutes)
    {
        int band = minutes < 10 ? 0 : minutes < 30 ? 1 : minutes < 90 ? 2 : 3;
        string[] r = d switch
        {
            Detail.Coarse => ["2 to 3", "3 to 5", "4 to 7", "6 to 10"],
            Detail.Medium => ["3 to 5", "5 to 8", "7 to 12", "10 to 18"],
            _ => ["5 to 8", "8 to 14", "12 to 20", "18 to 30"],
        };
        return r[band];
    }

    public static string PromptHint(this Detail d) => d switch
    {
        Detail.Coarse => "Make only big chapters. Merge related topics into one chapter.",
        Detail.Medium => "Split at real topic changes.",
        _ => "Make small, detailed chapters. Split at every new subtopic, example or step.",
    };
}

sealed class Chapter
{
    public int Start { get; set; }
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    /// File name inside the report folder.
    public string? Image { get; set; }
}

sealed class VideoReport
{
    public required string VideoId { get; set; }
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string Channel { get; set; } = "";
    public double Duration { get; set; }
    public string ShortSummary { get; set; } = "";
    public string LongSummary { get; set; } = "";
    public List<Chapter> Chapters { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    /// Missing in old macOS reports = English.
    public Lang? Language { get; set; }
    /// Missing in old macOS reports = medium.
    public Detail? Detail { get; set; }

    [JsonIgnore] public Lang Lang => Language ?? Lang.En;
    [JsonIgnore] public Detail ChapterDetail => Detail ?? YTReader.Detail.Medium;

    /// The path, when this is a video file from this PC and not from YouTube.
    [JsonIgnore] public string? LocalFile => Uri.TryCreate(Url, UriKind.Absolute, out var u) && u.IsFile ? u.LocalPath : null;
    /// Shown under the title.
    [JsonIgnore] public string Source => LocalFile != null ? "Video file" : Channel;

    /// The title as a file name that Windows accepts.
    [JsonIgnore]
    public string MarkdownFileName
    {
        get
        {
            var name = string.Concat(Title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? ' ' : c));
            name = string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (name.Length > 120) name = name[..(char.IsHighSurrogate(name[119]) ? 119 : 120)];   // do not cut an emoji in half
            name = name.Trim(' ', '.');
            return (name.Length > 0 ? name : VideoId) + ".md";
        }
    }

    public string Link(int seconds) => $"https://www.youtube.com/watch?v={VideoId}&t={seconds}s";

    [JsonIgnore]
    public string Markdown
    {
        get
        {
            var s = new StringBuilder();
            s.Append($"# {Title}\n\n{Source} · {Time.Format((int)Duration)} · {(LocalFile is { } f ? Path.GetFileName(f) : Url)}\n\n");
            s.Append($"## {Lang.ShortSummary()}\n\n{ShortSummary}\n\n## {Lang.LongSummary()}\n\n{LongSummary}\n\n## {Lang.Chapters()}\n\n");
            foreach (var c in Chapters)
                s.Append($"### {(LocalFile != null ? Time.Format(c.Start) : $"[{Time.Format(c.Start)}]({Link(c.Start)})")} {c.Title}\n\n{c.Summary}\n\n");
            return s.ToString();
        }
    }
}

/// One question about a video, with its answer.
sealed class QA
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Question { get; set; } = "";
    public string Answer { get; set; } = "";
    public DateTimeOffset AskedAt { get; set; } = DateTimeOffset.UtcNow;
}

static class Time
{
    public static string Format(int total)
    {
        int h = total / 3600, m = total % 3600 / 60, s = total % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m}:{s:00}";
    }
}

/// Reads and writes the same files as the macOS app, so a video folder can be copied between the two.
static class Storage
{
    /// %LOCALAPPDATA%\YTReader, or the folder in YTREADER_DATA (for testing).
    public static readonly string Root = Directory.CreateDirectory(
        Environment.GetEnvironmentVariable("YTREADER_DATA") is { Length: > 0 } custom
            ? Path.GetFullPath(custom)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YTReader")).FullName;

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase), new SwiftDateConverter() },
    };

    public static string Folder(string videoId) => Path.Combine(Root, videoId);
    static string QuestionsFile(string videoId) => Path.Combine(Folder(videoId), "questions.json");

    public static void Save(VideoReport report)
    {
        var dir = Folder(report.VideoId);
        WriteAtomic(Path.Combine(dir, $"report.{report.Lang.Id()}.json"), JsonSerializer.Serialize(report, Json));
        // Old single-language file is English; the new file replaces it.
        if (report.Lang == Lang.En) File.Delete(Path.Combine(dir, "report.json"));
    }

    public static void SaveQuestions(List<QA> items, string videoId) =>
        WriteAtomic(QuestionsFile(videoId), JsonSerializer.Serialize(items, Json));

    public static List<QA> LoadQuestions(string videoId) => Read<List<QA>>(QuestionsFile(videoId)) ?? [];

    /// All versions of all videos (one item per video and language), newest first.
    public static List<VideoReport> LoadAll() =>
        Directory.EnumerateDirectories(Root)
            .SelectMany(dir => Directory.EnumerateFiles(dir, "report*.json"))
            .Select(Read<VideoReport>).OfType<VideoReport>()
            .OrderByDescending(r => r.CreatedAt).ToList();

    public static T? Read<T>(string path) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// A crash while writing must not leave half a file.
    public static void WriteAtomic(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }

    /// Swift's ISO 8601 decoder does not accept fractions of a second.
    sealed class SwiftDateConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) =>
            DateTimeOffset.Parse(r.GetString() ?? "", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        public override void Write(Utf8JsonWriter w, DateTimeOffset v, JsonSerializerOptions o) =>
            w.WriteStringValue(v.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
    }
}
