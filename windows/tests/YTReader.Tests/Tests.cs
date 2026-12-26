using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using YTReader;

// Copies of this program play yt-dlp, ffmpeg and claude (see Fakes), so the full run works offline.
var self = Path.GetFileNameWithoutExtension(Environment.ProcessPath)!;
if (self != "YTReader.Tests" || args is ["--echo", ..]) return Fakes.Run(self, args);

var data = Directory.CreateTempSubdirectory("ytreader-tests-").FullName;
Environment.SetEnvironmentVariable("YTREADER_DATA", data);
// German number format: "3,5" must never reach ffmpeg.
CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = new CultureInfo("de-DE");
foreach (var tool in new[] { "yt-dlp", "ffmpeg", "claude", "whisper-cli", "ffprobe" })
    File.Copy(Environment.ProcessPath!, Path.Combine(AppContext.BaseDirectory, tool + ".exe"), true);

int failed = 0;
void Equal<T>(string name, T actual, T expected)
{
    bool ok = EqualityComparer<T>.Default.Equals(actual, expected);
    if (!ok) failed++;
    Console.WriteLine(ok ? $"ok    {name}" : $"FAIL  {name}\n      expected: {expected}\n      actual:   {actual}");
}
async Task<string> Error(Func<Task> work)
{
    try { await work(); return "no error"; } catch (ToolError e) { return e.Message; }
}
static JsonElement J(string s) => JsonDocument.Parse(s).RootElement;

// Text
Equal("time", $"{Time.Format(5)} {Time.Format(754)} {Time.Format(3723)}", "0:05 12:34 1:02:03");
var vtt = "WEBVTT\r\nKind: captions\r\n\r\n00:00:01.500 --> 00:00:03.000 align:start\r\nhello<00:00:02.000><c> world</c>\r\n\r\n"
    + "00:00:03.000 --> 00:00:05.000\r\nhello world\r\nTom &amp; Jerry\r\n\r\n01:00:30.000 --> 01:00:31.000\r\nlate\r\n";
Equal("captions: repeats and tags go away", Transcript.Compact(Transcript.ParseVtt(vtt)), "[0:01] hello world Tom & Jerry\n[1:00:30] late");
Equal("chapter count", Detail.Medium.Range(45) + ", " + Detail.Fine.Range(5), "7 to 12, 5 to 8");

static string FileName(string title) => new VideoReport { VideoId = "id1", Title = title }.MarkdownFileName;
Equal("file name: forbidden characters", FileName("Was ist KI? Teil 1/2: \"Über\" uns..."), "Was ist KI Teil 1 2 Über uns.md");
Equal("file name: nothing left", FileName("???"), "id1.md");
Equal("file name: long title", FileName(new string('a', 119) + "😀 end"), new string('a', 119) + ".md");

// Subtitle choice
Equal("subs: both kinds", Pipeline.PickSubtitles(J("""{"language":"de","subtitles":{"en":[],"de":[],"live_chat":[]},"automatic_captions":{"en":[],"de":[],"de-orig":[]}}""")), ("de", "de-orig"));
Equal("subs: language with region", Pipeline.PickSubtitles(J("""{"language":"de-DE","subtitles":{},"automatic_captions":{"en":[],"de":[]}}""")), (null, "de"));
Equal("subs: nulls", Pipeline.PickSubtitles(J("""{"language":null,"subtitles":null,"automatic_captions":{"en":[]}}""")), (null, "en"));
Equal("subs: none", Pipeline.PickSubtitles(J("""{"subtitles":{"live_chat":[]}}""")), (null, null));
Equal("spoken words", Transcript.SpokenWords("[0:01] [Door opens] Hello there (laughs) - 12 you"), 3);

// Programs: arguments and UTF-8 must arrive unchanged
var tricky = new[] { "--echo", "", "{\"a\":\"b c\"}", "C:\\dir with space\\", "ünï → 日本" };
var echo = await Shell.Exec("YTReader.Tests", tricky, null, "Grüße 日本", default);
Equal("arguments and stdin", echo.Out, string.Join("\n", tricky.Skip(1)) + "\nGrüße 日本");

// Full run
var steps = new List<string>();
Pipeline Make(Lang l = Lang.En) => new(l, Detail.Medium, (s, st) => { lock (steps) steps.Add($"{s} {st}"); });
var r = await Make().Run("https://www.youtube.com/watch?v=abc_DEF-123");
var dir = Storage.Folder(r.VideoId);
Equal("run: title", r.Title, "Grüße & \"quotes\" 日本");
Equal("run: chapters sorted, no doubles, inside the video", string.Join(",", r.Chapters.Select(c => c.Start)), "0,60,100");
Equal("run: pictures", string.Join(",", r.Chapters.Select(c => c.Image)), "chapter-00000.jpg,chapter-00060.jpg,chapter-00100.jpg");
Equal("run: picture time uses a dot", File.ReadAllText(Path.Combine(dir, "chapter-00100.jpg")), "99.5");
Equal("run: video is deleted", Directory.GetFiles(dir, "video.*").Length, 0);
Equal("run: every step done", steps.Count(s => s.EndsWith("Done")), 5);
var json = File.ReadAllText(Path.Combine(dir, "report.en.json"));
Equal("report file: same form as the macOS app", json.Contains("\"language\": \"en\"") && json.Contains("\"shortSummary\"")
    && System.Text.RegularExpressions.Regex.IsMatch(json, "\"createdAt\": \"\\d{4}-\\d\\d-\\d\\dT\\d\\d:\\d\\d:\\d\\dZ\""), true);

await Make(Lang.De).Remake(r.VideoId);
Equal("remake adds a language", string.Join(",", Storage.LoadAll().Select(x => x.Lang).Order()), "En,De");
File.WriteAllText(Path.Combine(dir, "report.de.json"), "{ broken");
Equal("a broken file does not stop the app", Storage.LoadAll().Count, 1);

Storage.SaveQuestions([new QA { Question = "Q?", Answer = "A" }], r.VideoId);
Equal("questions saved", Storage.LoadQuestions(r.VideoId).Single().Answer, "A");
Equal("ask", await Asker.Ask("Why?", r.VideoId, [r], Storage.LoadQuestions(r.VideoId)), "answer to Why?");

Equal("run: normal subtitles are kept", File.ReadAllText(Path.Combine(dir, "transcript.txt")).Contains("by hand"), true);
var sounds = await Make().Run("https://youtu.be/sounds");
Equal("sound effects only: automatic captions win", File.ReadAllText(Path.Combine(Storage.Folder("sounds"), "transcript.txt")).StartsWith("[0:01] automatic hello"), true);
await Make().Run("https://youtu.be/soundsfail");
Equal("automatic captions fail: subtitles by hand stay", File.ReadAllText(Path.Combine(Storage.Folder("soundsfail"), "transcript.txt")), "[0:01] [Door] hello");

// When things go wrong
Equal("yt-dlp error is shown", await Error(() => Make().Run("https://youtu.be/unavailable")), "yt-dlp failed (exit 1):\nERROR: Video unavailable");
Equal("playlist", await Error(() => Make().Run("https://youtube.com/playlist")), "This link is a playlist or channel. Paste the link of one video.");
Equal("bad id cannot leave the folder", await Error(() => Make().Run("https://youtu.be/evil")), "yt-dlp gave no video info for this link.");
steps.Clear();
Equal("claude error is shown", await Error(() => Make().Run("https://youtu.be/nologin")), "Claude error: Please run /login");
Equal("claude error: video is deleted", Directory.GetFiles(Storage.Folder("nologin"), "video.*").Length, 0);
var noVideo = await Make().Run("https://youtu.be/novideo");
Equal("no video: report without pictures", $"{noVideo.Chapters.Count} {noVideo.Chapters.Count(c => c.Image != null)}", "3 0");
var watch = System.Diagnostics.Stopwatch.StartNew();
if (Directory.Exists(Speech.Folder)) Directory.Delete(Speech.Folder, true);
Equal("no captions, speech-to-text not set up", (await Error(() => Make().Run("https://youtu.be/nosubs"))).StartsWith("This video has no captions."), true);
Equal("a failed run stops the slow download", watch.Elapsed < TimeSpan.FromSeconds(10), true);

// Speech to text
Directory.CreateDirectory(Speech.Folder);
foreach (var f in new[] { "model.bin", "vad.bin" }) File.WriteAllText(Path.Combine(Speech.Folder, f), "");
await Make().Run("https://youtu.be/speech_nosubs");
Equal("no captions: speech to text", File.ReadAllText(Path.Combine(Storage.Folder("speech_nosubs"), "transcript.txt")), "[0:02] hello from the audio");
Equal("the audio is deleted", Directory.GetFiles(Storage.Folder("speech_nosubs"), "audio.*").Length, 0);
Equal("music only", await Error(() => Make().Run("https://youtu.be/music_nosubs")), "No speech found in the audio.");

// Video files from this PC
var mine = Path.Combine(data, "Mein Vidéo 100%.MP4");
File.WriteAllText(mine, "my video");
Equal("path: quotes, link, plain text", $"{LocalVideo.PathFrom($"\"{mine}\"") == mine} {LocalVideo.PathFrom("https://youtu.be/x")} {LocalVideo.PathFrom("youtu.be/x")}", "True  ");
steps.Clear();
var local = await Make().Run($"\"{mine}\"");
Equal("file: report", $"{local.Title}|{local.LocalFile == mine}|{local.Source}|{local.Duration}", "Mein Vidéo 100%|True|Video file|100,5");
Equal("file: speech to text and pictures", $"{File.ReadAllText(Path.Combine(Storage.Folder(local.VideoId), "transcript.txt"))}|{local.Chapters.Count(c => c.Image != null)}|{steps.Count(s => s.EndsWith("Done"))}", "[0:02] hello from the audio|3|5");
Equal("file: the user's video is untouched", File.ReadAllText(mine), "my video");
Equal("file: no path in what Claude gets", local.Markdown.Contains(data) || local.Markdown.Contains("youtube"), false);
Equal("file: saved and loaded", Storage.LoadAll().Single(x => x.VideoId == local.VideoId).LocalFile, mine);
var moved = Path.Combine(data, "moved.mp4");
File.Move(mine, moved);
var again = await Make(Lang.De).Remake(local.VideoId);
Equal("file is gone: another language still works", $"{again.Lang} {again.Chapters.Count(c => c.Image != null)}", "De 3");
again = await Make().Run(moved);
Equal("file: same video after a rename", $"{again.VideoId == local.VideoId} {again.LocalFile == moved}", "True True");
File.WriteAllText(Path.Combine(data, "silent.mp4"), "silent");
Equal("file: no sound", await Error(() => Make().Run(Path.Combine(data, "silent.mp4"))), "This video has no sound, so there is no speech to read.");
File.WriteAllText(Path.Combine(data, "nolength.webm"), "nolength");
Equal("file: length is missing", (await Make().Run(Path.Combine(data, "nolength.webm"))).Duration, 77.25);
File.WriteAllText(Path.Combine(data, "phone.mp4"), "phone");
Equal("file: upright phone video", $"{await LocalVideo.Rotation(Path.Combine(data, "phone.mp4"))} {await LocalVideo.Rotation(moved)}", "90 0");
File.WriteAllText(Path.Combine(data, "notes.txt"), "x");
Equal("file: wrong type", await Error(() => Make().Run(Path.Combine(data, "notes.txt"))), "notes.txt is not a video file that the app knows.");
Equal("file: not there", (await Error(() => Make().Run(@"C:\nope\x.mp4"))).StartsWith("Cannot find the file"), true);

Directory.Delete(data, true);
Console.WriteLine(failed == 0 ? "All tests passed." : $"{failed} FAILED");
return failed;

static class Fakes
{
    public static int Run(string tool, string[] args)
    {
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        string Stdin() => new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)).ReadToEnd();
        int Fail(string message) { Console.Error.WriteLine(message); return 1; }
        string After(string option) => args[Array.IndexOf(args, option) + 1];

        if (args[0] == "--echo") { stdout.Write(string.Join("\n", args.Skip(1)) + "\n" + Stdin()); return 0; }
        if (tool == "whisper-cli")
        {
            if (After("-m") != "model.bin" || !File.Exists("model.bin") || !File.Exists(After("-vm"))) return Fail("model not found");
            var said = args.Contains("--vad") && After("-f").Contains("music") ? "[Music]" : "hello from the audio";
            File.WriteAllText(After("-of") + ".vtt", $"WEBVTT\n\n00:00:02.000 --> 00:00:04.000\n {said}\n\n");
            return 0;
        }
        if (tool == "ffprobe")
        {
            var file = File.ReadAllText(args[^1]);
            if (args.Contains("stream_side_data=rotation")) { stdout.Write(file == "phone" ? "-90\n" : "\n"); return 0; }
            if (args.Contains("a:0")) { stdout.Write("0.0\n33.5\n77.25\nN/A\n"); return 0; }
            var kinds = file == "silent" ? """{"codec_type":"video"}""" : """{"codec_type":"video"},{"codec_type":"audio"}""";
            stdout.Write("{\"streams\":[" + kinds + "],\"format\":{" + (file == "nolength" ? "" : "\"duration\":\"100.500000\"") + "}}");
            return 0;
        }
        if (tool == "ffmpeg" && args.Contains("-ar")) { File.Copy(After("-i"), args[^1]); return 0; }
        if (tool == "ffmpeg") { File.WriteAllText(args[^1], After("-ss")); return 0; }
        if (tool == "yt-dlp")
        {
            if (args[0] == "-J")
            {
                var id = args[^1].Split('/', '=')[^1];
                if (args[^2] != "--") return Fail("the link must come after --");
                if (id == "unavailable") return Fail("ERROR: Video unavailable");
                if (id == "playlist") { stdout.Write("""{"_type":"playlist","id":"PL1"}"""); return 0; }
                if (id == "evil") id = "..";
                var subs = id.EndsWith("nosubs") ? "{}" : """{"en":[]}""";
                stdout.Write($$"""{"id":"{{id}}","title":"Grüße & \"quotes\" 日本","channel":null,"uploader":"Someone","duration":100.5,"language":"en","subtitles":{{subs}},"automatic_captions":{{subs}},"chapters":[{"title":"Intro","start_time":0}]}""");
                return 0;
            }
            var id2 = Path.GetFileName(Path.GetDirectoryName(After("--load-info-json")))!;
            var output = After("-o");
            if (args.Contains("--skip-download"))
            {
                bool auto = args.Contains("--write-auto-subs");
                if (auto && id2 == "soundsfail") return Fail("HTTP Error 429");
                var words = auto ? "automatic hello " + string.Join(' ', Enumerable.Repeat("word", 200))
                    : id2.StartsWith("sounds") ? "[Door] hello" : "hello by hand " + string.Join(' ', Enumerable.Repeat("word", 200));
                File.WriteAllText(output.Replace("%(ext)s", "en.vtt"), $"WEBVTT\n\n00:00:01.000 --> 00:00:02.000\n{words}\n");
                return 0;
            }
            if (id2 == "novideo") return Fail("ERROR: no video");
            File.WriteAllText(output.Replace("%(ext)s", "mp4.part"), "half");
            if (After("-f") == "ba/b") { File.WriteAllText(output.Replace("%(ext)s", "webm"), "sound"); return 0; }
            if (id2 == "nosubs") Thread.Sleep(60000);
            File.Move(output.Replace("%(ext)s", "mp4.part"), output.Replace("%(ext)s", "mp4"));
            return 0;
        }
        // claude
        var prompt = Stdin();
        if (After("--tools") != "" || !prompt.Contains("hello")) return Fail("bad call");
        if (Environment.CurrentDirectory.EndsWith("nologin")) { stdout.Write("""{"type":"result","is_error":true,"result":"Please run /login"}"""); return 1; }
        if (!args.Contains("--json-schema"))
        {
            stdout.Write(JsonSerializer.Serialize(new { type = "result", is_error = false, result = "answer to " + prompt.Trim().Split('\n')[^1] }));
            return 0;
        }
        JsonDocument.Parse(After("--json-schema"));
        stdout.Write("""{"type":"result","is_error":false,"structured_output":{"short_summary":"s","long_summary":"l","chapters":[{"start_seconds":60,"title":"b","summary":"b"},{"start_seconds":0,"title":"a","summary":"a"},{"start_seconds":60,"title":"x","summary":"x"},{"start_seconds":999,"title":"c","summary":"c"}]}}""");
        return 0;
    }
}
