using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace YTReader;

/// The start page: paste a link, check the settings, make the summary.
partial class NewVideoView : UserControl
{
    readonly Store store;
    string? clipboardLink;
    string? command;
    bool updating;

    [GeneratedRegex(@"^https?://(www\.|m\.)?(youtube\.com/(watch|shorts/|live/)|youtu\.be/)\S+$")] private static partial Regex YouTubeLink();
    [GeneratedRegex(@"^https?://(www\.)?")] private static partial Regex LinkStart();

    public NewVideoView(Store store)
    {
        this.store = store;
        InitializeComponent();
        LangBox.ItemsSource = LangText.All.Select(l => l.Name()).ToList();
        DetailBox.ItemsSource = DetailText.All.Select(d => d.Name().ToLowerInvariant()).ToList();
        Link.GotKeyboardFocus += (_, _) => ShowFocus(true);
        Link.LostKeyboardFocus += (_, _) => ShowFocus(false);
        Loaded += (_, _) => { ReadClipboard(); Link.FocusField(); };
    }

    void ShowFocus(bool on)
    {
        // The padding gives back the extra pixel, so the text does not move.
        Field.BorderThickness = new Thickness(on ? 2 : 1);
        Field.Padding = on ? new Thickness(13, 0, 5, 0) : new Thickness(14, 0, 6, 0);
        Field.SetResourceReference(Border.BorderBrushProperty, on ? "IconOrange" : "ControlStrongStrokeColorDefaultBrush");
    }

    public void Update()
    {
        updating = true;
        LangBox.SelectedIndex = (int)store.Lang;
        DetailBox.SelectedIndex = (int)store.Detail;
        updating = false;

        var link = Link.Text.Trim();
        Placeholder.Visibility = Show(Link.Text.Length == 0);
        ClearButton.Visibility = Show(Link.Text.Length > 0);
        ClipButton.Visibility = Show(clipboardLink != null && clipboardLink != link);
        ClipText.Text = $"Use the copied link: {LinkStart().Replace(clipboardLink ?? "", "")}";
        MakeButton.IsEnabled = link.Length > 0 && !store.IsBusy;
        BusyText.Visibility = Show(store.IsBusy);
        UpdateTools();
    }

    static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    /// Tells the user what to install before the first try fails.
    void UpdateTools()
    {
        bool video = Shell.Has("yt-dlp"), ffmpeg = Shell.Has("ffmpeg"), claude = Shell.Has("claude");
        List<string> missing = [.. video ? Array.Empty<string>() : ["yt-dlp"], .. ffmpeg ? Array.Empty<string>() : ["ffmpeg"], .. claude ? Array.Empty<string>() : ["Claude Code"]];
        ToolsBox.Visibility = Show(missing.Count > 0);
        // The yt-dlp package brings ffmpeg along.
        command = !video ? "winget install yt-dlp.yt-dlp" : !ffmpeg ? "winget install yt-dlp.FFmpeg" : null;
        ToolsCopy.Visibility = Show(command != null);
        ToolsText.Text = $"Still missing on this PC: {string.Join(", ", missing)}."
            + (command != null ? $"\nRun in PowerShell: {command}" : "")
            + (claude ? "" : "\nGet Claude Code from https://claude.com/claude-code and log in.");
    }

    public void ReadClipboard()
    {
        string text = "";
        try { if (Clipboard.ContainsText()) text = Clipboard.GetText().Trim(); }
        catch (ExternalException) { /* Another program holds the clipboard. */ }
        clipboardLink = text.Length < 300 && YouTubeLink().IsMatch(text) ? text : null;
        Update();
    }

    void OnText(object sender, TextChangedEventArgs e) => Update();
    void OnClear(object sender, RoutedEventArgs e) { Link.Clear(); Link.Focus(); }
    void OnChoose(object sender, RoutedEventArgs e)
    {
        var types = string.Join(';', LocalVideo.Extensions.Select(x => "*" + x));
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose a video file", Filter = $"Video and sound files|{types}" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) UseFile(dialog.FileName);
    }
    void OnUseClipboard(object sender, RoutedEventArgs e) => Fill(clipboardLink ?? "");
    /// Only fills the field, so the user can still choose the language and the chapters.
    public void UseFile(string path) => Fill(path);
    void Fill(string text)
    {
        Link.Text = text;
        Link.CaretIndex = Link.Text.Length;
        Link.FocusField();
    }
    void OnLang(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && LangBox.SelectedIndex >= 0) store.Change(s => s.Lang = (Lang)LangBox.SelectedIndex);
    }
    void OnDetail(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && DetailBox.SelectedIndex >= 0) store.Change(s => s.Detail = (Detail)DetailBox.SelectedIndex);
    }
    void OnCopyCommand(object sender, RoutedEventArgs e) => Ui.Copy(command ?? "");
    void OnMake(object sender, RoutedEventArgs e)
    {
        var url = Link.Text;
        Link.Clear();
        store.Start(url);
    }
}
