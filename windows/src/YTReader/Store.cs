using System.ComponentModel;
using System.IO;
using System.Windows.Threading;
using Microsoft.VisualBasic.FileIO;

namespace YTReader;

/// Choices that stay between starts. Saved in settings.json.
sealed class AppSettings
{
    public Lang Lang { get; set; } = Lang.En;
    public Detail Detail { get; set; } = Detail.Medium;
    public bool ShowAsk { get; set; }
    public string FontFamily { get; set; } = ReadingFont.DefaultFamily;
    public double FontSize { get; set; } = ReadingFont.DefaultSize;

    static string FilePath => Path.Combine(Storage.Root, "settings.json");

    public static AppSettings Load()
    {
        var s = Storage.Read<AppSettings>(FilePath) ?? new AppSettings();
        s.FontSize = Math.Clamp(s.FontSize, ReadingFont.MinSize, ReadingFont.MaxSize);
        return s;
    }

    public void Save()
    {
        try { Storage.WriteAtomic(FilePath, System.Text.Json.JsonSerializer.Serialize(this, Storage.Json)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Only a preference. */ }
    }
}

/// One run of the pipeline: a new link, or another version of a saved video.
sealed class Job(string? url, string? videoId, Lang lang, Detail detail)
{
    public string? Url { get; } = url;
    public string? VideoId { get; } = videoId;
    public Lang Lang { get; } = lang;
    public Detail Detail { get; } = detail;
    public Dictionary<Step, StepState> States { get; } = StepText.All.ToDictionary(s => s, _ => StepState.Pending);
    public string? Error { get; set; }
    public DateTime Started { get; } = DateTime.UtcNow;
    /// True for a video file on this PC.
    public bool IsLocal { get; init; } = url != null && LocalVideo.PathFrom(url) != null;
    public string Label => (IsLocal && Url != null ? Path.GetFileName(LocalVideo.PathFrom(Url)) : Url) ?? $"{VideoId} → {Lang.Name()}, {Detail.Name()}";
}

/// All state of the window. Use it on the UI thread only.
sealed class Store
{
    /// Selection of the "New Video" row in the sidebar.
    public const string NewVideo = "__new_video__";

    public sealed record FailedQuestion(string Question, string Message);

    readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    public AppSettings Settings { get; } = AppSettings.Load();

    /// All versions: one item per video and language.
    public List<VideoReport> Reports { get; private set; } = Storage.LoadAll();
    /// Selected video id, or NewVideo, or null (the running job).
    public string? Selection { get; private set; } = NewVideo;
    public Job? Job { get; set; }
    /// Questions and answers per video id, oldest first.
    public Dictionary<string, List<QA>> Questions { get; } = [];
    /// The question Claude works on now, per video id.
    public Dictionary<string, string> Asking { get; } = [];
    public Dictionary<string, FailedQuestion> AskErrors { get; } = [];

    public event Action? Changed;
    public void Notify() => Changed?.Invoke();

    public Store()
    {
        foreach (var id in Reports.Select(r => r.VideoId).Distinct()) Questions[id] = Storage.LoadQuestions(id);
    }

    public bool IsBusy => Job is { Error: null };
    public Lang Lang => Settings.Lang;
    public Detail Detail => Settings.Detail;

    /// One item per video, newest first.
    public IEnumerable<VideoReport> Videos => Reports.DistinctBy(r => r.VideoId);

    public IEnumerable<Lang> Languages(string videoId) =>
        LangText.All.Where(l => Reports.Exists(r => r.VideoId == videoId && r.Lang == l));

    /// The version in the chosen language, else any version.
    public VideoReport? Report(string videoId) =>
        Reports.Find(r => r.VideoId == videoId && r.Lang == Lang) ?? Reports.Find(r => r.VideoId == videoId);

    /// The report shown in the main area, if any.
    public VideoReport? ShownReport =>
        Selection is null or NewVideo || Selection == Job?.VideoId ? null : Report(Selection);

    public void Select(string? id)
    {
        if (Selection == id) return;
        Selection = id;
        Notify();
    }

    public void Change(Action<AppSettings> change)
    {
        change(Settings);
        Settings.Save();
        Notify();
    }

    public void Start(string url)
    {
        if (url.Trim() is { Length: > 0 } u) Run(new Job(u, null, Lang, Detail));
    }

    /// Makes the video again in the chosen language and chapter detail.
    public void Remake(string videoId) => Run(new Job(null, videoId, Lang, Detail) { IsLocal = Report(videoId)?.LocalFile != null });

    public void Retry(Job job) => Run(new Job(job.Url, job.VideoId, job.Lang, job.Detail) { IsLocal = job.IsLocal });

    async void Run(Job job)
    {
        if (IsBusy) return;
        Job = job;
        if (job.Url != null) Selection = null;
        Notify();
        var pipeline = new Pipeline(job.Lang, job.Detail, (step, state) => dispatcher.BeginInvoke(() =>
        {
            job.States[step] = state;
            Notify();
        }));
        try
        {
            var report = await Task.Run(() => job.Url != null ? pipeline.Run(job.Url) : pipeline.Remake(job.VideoId!));
            Reports = Storage.LoadAll();
            Questions.TryAdd(report.VideoId, Storage.LoadQuestions(report.VideoId));
            Job = null;
            Selection = report.VideoId;
        }
        catch (Exception e) { job.Error = e.Message; }
        Notify();
    }

    /// Asks Claude about a video. One question at a time per video.
    public async void Ask(string raw, string videoId)
    {
        var question = raw.Trim();
        if (question.Length == 0 || Asking.ContainsKey(videoId)) return;
        AskErrors.Remove(videoId);
        Asking[videoId] = question;
        Notify();
        var versions = Reports.Where(r => r.VideoId == videoId).ToList();
        var history = Questions.GetValueOrDefault(videoId) ?? [];
        try
        {
            var answer = await Task.Run(() => Asker.Ask(question, videoId, versions, history));
            // The video can be deleted while Claude works.
            if (Report(videoId) != null)
            {
                List<QA> items = [.. Questions.GetValueOrDefault(videoId) ?? [], new QA { Question = question, Answer = answer }];
                Storage.SaveQuestions(items, videoId);
                Questions[videoId] = items;
            }
        }
        catch (Exception e)
        {
            if (Report(videoId) != null) AskErrors[videoId] = new FailedQuestion(question, e.Message);
        }
        Asking.Remove(videoId);
        Notify();
    }

    public void DeleteQuestion(Guid id, string videoId)
    {
        var items = (Questions.GetValueOrDefault(videoId) ?? []).Where(q => q.Id != id).ToList();
        try { Storage.SaveQuestions(items, videoId); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }   // keep it on screen
        Questions[videoId] = items;
        Notify();
    }

    /// Moves the video's folder to the Recycle Bin. Returns an error message, or null.
    public string? Delete(string videoId)
    {
        if (IsBusy && Job!.VideoId == videoId) return "This video is in progress. Delete it when it is done.";
        try { FileSystem.DeleteDirectory(Storage.Folder(videoId), UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException or Win32Exception)
        {
            return $"Could not delete the video: {e.Message}";
        }
        Questions.Remove(videoId);
        AskErrors.Remove(videoId);
        if (Selection == videoId) Selection = NewVideo;
        Reports = Storage.LoadAll();
        Notify();
        return null;
    }
}
