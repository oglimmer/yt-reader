using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace YTReader;

/// Draws the main screens off-screen to PNG files, for visual review. Uses the newest saved video.
static class Snapshot
{
    public static async Task Run(Application app, string folder)
    {
        Directory.CreateDirectory(folder);
        var store = new Store();
        // Set directly, not with Change(): the user's settings.json must stay as it is.
        var s = store.Settings;
        (s.ShowAsk, s.FontFamily, s.FontSize) = (false, ReadingFont.DefaultFamily, ReadingFont.DefaultSize);
        var video = store.Videos.FirstOrDefault();
        if (video != null) (s.Lang, s.Detail) = (video.Lang, video.ChapterDetail);

        async Task Shot(string name, double width = 1200, double height = 800, bool drop = false)
        {
            var window = new MainWindow(store) { Width = width, Height = height, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
            if (drop) window.ShowDropHint(true);
            await Save(window, Path.Combine(folder, name + ".png"));
        }

        foreach (var (mode, suffix) in new[] { (ThemeMode.Light, "light"), (ThemeMode.Dark, "dark") })
        {
            app.ThemeMode = mode;
            store.Job = null;
            store.Select(Store.NewVideo);
            await Shot($"1-new-{suffix}");
            await Shot($"1-drop-{suffix}", drop: true);
            if (video != null)
            {
                store.Select(video.VideoId);
                await Shot($"2-report-{suffix}");
            }
            store.Job = new Job("https://www.youtube.com/watch?v=aircAruvnKk", null, Lang.En, Detail.Medium);
            store.Job.States[Step.Info] = store.Job.States[Step.Transcript] = StepState.Done;
            store.Job.States[Step.Video] = store.Job.States[Step.Claude] = StepState.Running;
            store.Select(null);
            await Shot($"3-job-{suffix}");
            store.Job.Error = "yt-dlp failed (exit 1):\nERROR: [youtube] aircAruvnKk: Video unavailable";
            await Shot($"4-error-{suffix}");
        }

        app.ThemeMode = ThemeMode.Light;
        store.Job = null;
        store.Select(Store.NewVideo);
        await Shot("5-new-min", 900, 600);
        await Save(new SettingsWindow(store) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false }, Path.Combine(folder, "7-settings.png"));
        if (video == null) return;

        store.Select(video.VideoId);
        await Shot("5-report-min", 900, 600);
        await Shot("6-report-tall", 1200, 2400);
        s.Lang = video.Lang == Lang.En ? Lang.De : Lang.En;
        if (store.Report(video.VideoId)!.Lang != s.Lang) await Shot("6-report-other-language");
        s.Lang = video.Lang;

        // Question panel: empty, an answer with a running question, and an error.
        s.ShowAsk = true;
        store.Questions[video.VideoId] = [];
        await Shot("8-ask-empty");
        store.Questions[video.VideoId] = [new QA { Question = "What is the main point?",
            Answer = "The video compares **three things** [1:03]:\n\n- Quality [1:10]\n- Control and price [1:02:06], with a longer line that has to wrap in the panel" }];
        store.Asking[video.VideoId] = "And who is the winner?";
        app.ThemeMode = ThemeMode.Dark;
        await Shot("8-ask-dark");
        app.ThemeMode = ThemeMode.Light;
        store.Asking.Clear();
        store.AskErrors[video.VideoId] = new Store.FailedQuestion("And who is the winner?", "claude failed (exit 1)");
        await Shot("8-ask-min", 900, 600);
    }

    static async Task Save(Window window, string file)
    {
        window.Show();
        await Task.Delay(500);
        var root = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        using (var f = File.Create(file)) png.Save(f);
        window.Close();
        Console.WriteLine($"wrote {file}");
    }
}
