using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace YTReader;

static partial class Program
{
    [LibraryImport("kernel32.dll")] private static partial nint GetStdHandle(int id);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AttachConsole(int processId);

    /// Without arguments: the app. For testing, without a window:
    ///   YTReader --cli <url, video file or video id> [en|de] [coarse|medium|fine]
    ///   YTReader --ask <video id> <question>     (prints the answer, saves nothing)
    ///   YTReader --snapshot <folder>             (draws the main screens to PNG files)
    [STAThread]
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Shell.KillAll();
        switch (args)
        {
            case ["--cli", var what, .. var rest]:
                var lang = rest.ElementAtOrDefault(0) == "de" ? Lang.De : Lang.En;
                var detail = Enum.TryParse<Detail>(rest.ElementAtOrDefault(1), true, out var d) ? d : Detail.Medium;
                return Print(async () =>
                {
                    var p = new Pipeline(lang, detail, (step, state) => Console.WriteLine($"{step.Label(LocalVideo.PathFrom(what) != null)}: {state}"));
                    // A link runs everything; a saved video id only adds another version.
                    var r = what.Contains('/') || LocalVideo.PathFrom(what) != null ? await p.Run(what) : await p.Remake(what);
                    return $"{r.Markdown}\nSaved in {Storage.Folder(r.VideoId)}";
                });
            case ["--ask", var id, var question]:
                return Print(() => Asker.Ask(question, id, Storage.LoadAll().Where(r => r.VideoId == id), Storage.LoadQuestions(id)));
        }

        var app = new Application { ThemeMode = ThemeMode.System };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/YTReader;component/Styles.xaml", UriKind.Relative) });
        if (args is ["--snapshot", var folder])
        {
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            return Print(async () => { await Snapshot.Run(app, folder); return "done"; }, app);
        }
        app.DispatcherUnhandledException += (_, e) =>
        {
            e.Handled = true;
            MessageBox.Show(e.Exception.Message, "YT Reader", MessageBoxButton.OK, MessageBoxImage.Error);
        };
        return app.Run(new MainWindow(new Store()));
    }

    static int Print(Func<Task<string>> work, Application? app = null)
    {
        // A window program has no console of its own: use the one it was started from.
        if (GetStdHandle(-11) == 0) AttachConsole(-1);
        try { Console.OutputEncoding = Encoding.UTF8; } catch (IOException) { }
        int code = 0;
        async Task Go()
        {
            try { Console.WriteLine(await work()); }
            catch (Exception e) { Console.WriteLine($"ERROR: {(app == null ? e.Message : e)}"); code = 1; }
        }
        if (app == null) Go().GetAwaiter().GetResult();
        else
        {
            app.Startup += async (_, _) => { await Go(); app.Shutdown(); };
            app.Run();
        }
        return code;
    }
}
