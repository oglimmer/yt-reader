using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace YTReader;

partial class MainWindow : Window
{
    readonly Store store;
    readonly NewVideoView newVideo;
    readonly ToggleButton askToggle;
    readonly StackPanel reportTools = new() { Orientation = Orientation.Horizontal };
    readonly Dictionary<Detail, RadioButton> details = [];
    readonly Dictionary<Lang, RadioButton> langs = [];
    AskPanel? askPanel;
    PlayerView? player;
    bool rendering;
    string sidebarKey = "";
    double askWidth = 360;

    /// Follows the text color of the theme, to notice a change between light and dark.
    static readonly DependencyProperty InkProperty = DependencyProperty.Register("Ink", typeof(Brush), typeof(MainWindow),
        new PropertyMetadata(null, (_, e) =>
        {
            if (e.NewValue is not SolidColorBrush ink) return;
            bool dark = ink.Color.R > 128;
            Application.Current.Resources[Theme.Link] = new SolidColorBrush(dark ? Color.FromRgb(0x7D, 0xB8, 0xFF) : Color.FromRgb(0x0B, 0x5C, 0xAD));
        }));

    public MainWindow(Store store)
    {
        this.store = store;
        SetResourceReference(InkProperty, Theme.Text);   // before anything uses the link color
        InitializeComponent();
        newVideo = new NewVideoView(store);

        askToggle = new ToggleButton
        {
            Style = (Style)FindResource("ToolButton"), Content = Ui.Icon("\uE8BD"), ToolTip = "Ask a question about this video (Ctrl+K)",
        };
        AutomationProperties.SetName(askToggle, "Ask");
        askToggle.Click += (_, _) => ToggleAsk();
        reportTools.Children.Add(askToggle);
        reportTools.Children.Add(Ui.IconButton("\uE8C8", "Copy as Markdown", () => { if (store.ShownReport is { } r) Ui.Copy(r.Markdown); }, 16));
        reportTools.Children.Add(Ui.IconButton("\uE896", "Download as Markdown file (Ctrl+S)", SaveMarkdown, 16));
        reportTools.Children.Add(Ui.IconButton("\uED25", "Show in Explorer", () => { if (store.ShownReport is { } r) Ui.ShowInExplorer(Storage.Folder(r.VideoId)); }, 16));
        Toolbar.Children.Add(reportTools);
        Toolbar.Children.Add(Segments(DetailText.All, d => d.Name(), "How many chapters (Ctrl+7 Coarse, Ctrl+8 Medium, Ctrl+9 Fine)", details, SetDetail));
        Toolbar.Children.Add(Segments(LangText.All, l => l.Code(), "Summary language (Ctrl+1 English, Ctrl+2 Deutsch)", langs, SetLang));
        Toolbar.Children.Add(Ui.IconButton("\uE713", "Reading font (Ctrl+,)", OpenSettings, 16));

        Sidebar.SelectionChanged += (_, _) =>
        {
            if (!rendering && Sidebar.SelectedItem is ListBoxItem { Tag: SidebarTag t }) store.Select(t.Id);
        };
        PreviewKeyDown += OnKey;
        PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            ChangeSize(Math.Sign(e.Delta));
        };
        Activated += (_, _) => newVideo.ReadClipboard();
        // Preview events: the text fields inside must not refuse the file first.
        PreviewDragEnter += OnDrag;
        PreviewDragOver += OnDrag;
        PreviewDrop += OnDrop;
        dropTimer.Tick += (_, _) => HideDropHint();
        store.Changed += Render;
        Ui.Player = Play;
        Closed += (_, _) =>
        {
            store.Changed -= Render;
            ClosePlayer();
        };
        Render();
    }

    /// While a file is over the window, Windows reports it all the time. Without news for a moment, it is gone.
    readonly DispatcherTimer dropTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };

    void HideDropHint()
    {
        dropTimer.Stop();
        DropHint.Visibility = Visibility.Collapsed;
    }

    static string? DroppedVideo(DragEventArgs e) =>
        (e.Data.GetData(DataFormats.FileDrop) as string[])?.FirstOrDefault(LocalVideo.IsSupported);

    void OnDrag(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;   // dragged text goes to the text fields as usual
        e.Handled = true;
        bool ok = DroppedVideo(e) != null;
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        ShowDropHint(ok);
        dropTimer.Stop();
        dropTimer.Start();
    }

    internal void ShowDropHint(bool ok)
    {
        DropText.Text = ok ? "Drop the video file here" : "This is not a video file";
        DropHint.Visibility = Visibility.Visible;
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Handled = true;
        HideDropHint();
        if (DroppedVideo(e) is not { } file) return;
        Activate();
        store.Select(Store.NewVideo);
        newVideo.UseFile(file);
    }

    /// Id null = the running job.
    sealed record SidebarTag(string? Id);

    static Border Segments<T>(T[] values, Func<T, string> label, string help, Dictionary<T, RadioButton> into, Action<T> choose) where T : notnull
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var v in values)
        {
            var b = new RadioButton { Content = label(v), ToolTip = help, GroupName = typeof(T).Name, Style = (Style)Application.Current.FindResource("Segment") };
            b.Click += (_, _) => choose(v);
            into[v] = b;
            row.Children.Add(b);
        }
        return new Border { Child = row, CornerRadius = new CornerRadius(6), Margin = new Thickness(10, 0, 0, 0) }
            .Brush(Border.BackgroundProperty, Theme.Subtle);
    }

    void SetLang(Lang l) => store.Change(s => s.Lang = l);
    void SetDetail(Detail d) => store.Change(s => s.Detail = d);
    void ToggleAsk() => store.Change(s => s.ShowAsk = !s.ShowAsk);
    void ChangeSize(int step) => store.Change(s =>
        s.FontSize = step == 0 ? ReadingFont.DefaultSize : Math.Clamp(s.FontSize + step, ReadingFont.MinSize, ReadingFont.MaxSize));
    void OpenSettings() => new SettingsWindow(store) { Owner = this }.ShowDialog();

    void SaveMarkdown()
    {
        if (store.ShownReport is not { } report) return;
        var dialog = new SaveFileDialog
        {
            Title = "Download as Markdown file", FileName = report.MarkdownFileName, DefaultExt = ".md",
            Filter = "Markdown file|*.md|Text file|*.txt",
            // Windows remembers the last folder. This one is for the first time.
            DefaultDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
        };
        if (dialog.ShowDialog(this) != true) return;
        try { File.WriteAllText(dialog.FileName, report.Markdown); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not save the file: {e.Message}", "YT Reader", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        // Not Ctrl+Alt: that is AltGr, which types characters like { [ ] } on German keyboards.
        if ((Keyboard.Modifiers & ~ModifierKeys.Shift) != ModifierKeys.Control) return;
        Action? action = e.Key switch
        {
            Key.N => () => store.Select(Store.NewVideo),
            Key.S when store.ShownReport != null => SaveMarkdown,
            Key.K when store.ShownReport != null => ToggleAsk,
            Key.OemPlus or Key.Add => () => ChangeSize(1),
            Key.OemMinus or Key.Subtract => () => ChangeSize(-1),
            Key.D0 or Key.NumPad0 => () => ChangeSize(0),
            Key.D1 or Key.NumPad1 => () => SetLang(Lang.En),
            Key.D2 or Key.NumPad2 => () => SetLang(Lang.De),
            Key.D7 or Key.NumPad7 => () => SetDetail(Detail.Coarse),
            Key.D8 or Key.NumPad8 => () => SetDetail(Detail.Medium),
            Key.D9 or Key.NumPad9 => () => SetDetail(Detail.Fine),
            Key.OemComma => OpenSettings,
            _ => null,
        };
        if (action == null) return;
        e.Handled = true;
        action();
    }

    /// Brings the window in line with the store. Views that did not change stay, with their scroll position.
    void Render()
    {
        rendering = true;
        try
        {
            RenderSidebar();
            var report = store.ShownReport;
            reportTools.Visibility = report != null ? Visibility.Visible : Visibility.Collapsed;
            askToggle.IsChecked = store.Settings.ShowAsk;
            details[store.Detail].IsChecked = true;
            langs[store.Lang].IsChecked = true;

            if (report != null)
            {
                if (Main.Content is not ReportView v || v.Report != report) Main.Content = v = new ReportView(store, report);
                v.Update();
            }
            else if (store.Job is { } job && store.Selection != Store.NewVideo && (store.Selection == null || store.Selection == job.VideoId))
            {
                if (Main.Content is not JobView v || v.Job != job) Main.Content = v = new JobView(store, job);
                v.Update();
            }
            else
            {
                if (Main.Content != newVideo) Main.Content = newVideo;
                newVideo.Update();
            }
            RenderAsk(report);
            // The player stays while the user changes the language, and closes with its video.
            if (player != null && player.VideoId != report?.VideoId) ClosePlayer();
        }
        finally { rendering = false; }
    }

    void Play(VideoReport report, int seconds)
    {
        if (player?.VideoId != report.VideoId)
        {
            ClosePlayer();
            PlayerHost.Child = player = new PlayerView(report.VideoId, report.LocalFile!, ClosePlayer);
            player.LayoutKnown += SizePlayer;
            PlayerHost.Visibility = Visibility.Visible;
            PlayerRow.Height = new GridLength(Math.Max(220, Center.ActualHeight * 0.45));
            PlayerRow.MinHeight = 160;
            PlayerSplitter.Visibility = Visibility.Visible;
        }
        player.PlayFrom(seconds);
    }

    /// Without a picture, only the buttons need room.
    void SizePlayer()
    {
        if (player is not { SoundOnly: true }) return;
        PlayerRow.MinHeight = 0;
        PlayerRow.Height = GridLength.Auto;
        PlayerSplitter.Visibility = Visibility.Collapsed;
    }

    void ClosePlayer()
    {
        player?.Stop();
        PlayerHost.Child = player = null;
        PlayerRow.MinHeight = 0;
        PlayerRow.Height = GridLength.Auto;
        PlayerHost.Visibility = PlayerSplitter.Visibility = Visibility.Collapsed;
    }

    void RenderAsk(VideoReport? report)
    {
        bool show = report != null && store.Settings.ShowAsk;
        if (AskColumn.ActualWidth > 0 && AskHost.Visibility == Visibility.Visible) askWidth = AskColumn.ActualWidth;
        AskSplitter.Visibility = AskHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        AskColumn.MinWidth = show ? 280 : 0;
        AskColumn.MaxWidth = show ? 600 : 0;
        AskColumn.Width = new GridLength(show ? askWidth : 0);
        if (!show)
        {
            AskHost.Child = askPanel = null;
            return;
        }
        // A new video starts with an empty text field.
        if (askPanel?.VideoId != report!.VideoId) AskHost.Child = askPanel = new AskPanel(store, report);
        askPanel.Update(report);
    }

    void RenderSidebar()
    {
        var videos = store.Videos.ToList();
        var key = string.Join("|", videos.Select(v => $"{v.VideoId},{string.Join(',', store.Languages(v.VideoId))}"))
            + $"|{store.Job?.GetHashCode()}|{store.Job?.Error != null}";
        if (key != sidebarKey)
        {
            sidebarKey = key;
            Sidebar.Items.Clear();
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Ui.Icon("\uE710", 14));
            row.Children.Add(new TextBlock { Text = "New Video", FontSize = 14, Margin = new Thickness(10, 0, 0, 0) });
            Add(Store.NewVideo, "New Video (Ctrl+N)", row);
            if (store.Job is { } job)
            {
                Header("Working");
                var line = new DockPanel();
                var icon = job.Error == null ? Ui.Spinner(14) : Ui.Icon("\uE7BA", 14, Theme.Red);
                icon.Margin = new Thickness(0, 0, 8, 0);
                line.Children.Add(icon);
                line.Children.Add(new TextBlock { Text = job.Label, TextTrimming = TextTrimming.CharacterEllipsis });
                Add(null, job.Label, line);
            }
            Header("Videos");
            foreach (var v in videos) Add(v.VideoId, v.Title, VideoRow(v)).ContextMenu = VideoMenu(v.VideoId);
        }
        // A job for a saved video shows under that video; a job for a new link has its own row.
        var selected = store.Selection == null && store.Job == null ? Store.NewVideo : store.Selection;
        Sidebar.SelectedItem = Sidebar.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is SidebarTag t && t.Id == selected);
    }

    ListBoxItem Add(string? id, string name, UIElement content)
    {
        var item = new ListBoxItem { Content = content, Tag = new SidebarTag(id) };
        AutomationProperties.SetName(item, name);
        // The "Working" row of a remake is not a selection of its own: it opens the video it works on.
        if (id == null) item.PreviewMouseLeftButtonUp += (_, _) => store.Select(store.Job?.VideoId);
        Sidebar.Items.Add(item);
        return item;
    }

    void Header(string text) => Sidebar.Items.Add(new ListBoxItem
    {
        IsEnabled = false, Focusable = false, Content = Ui.Text(text, 12, Theme.Secondary, FontWeights.SemiBold),
    });

    StackPanel VideoRow(VideoReport v)
    {
        var line = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
        foreach (var l in store.Languages(v.VideoId).Reverse())
        {
            var badge = new Border { Child = Ui.Text(l.Code(), 10, Theme.Secondary, FontWeights.Bold), CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 1, 4, 1), Margin = new Thickness(4, 0, 0, 0) }
                .Brush(Border.BackgroundProperty, Theme.Subtle);
            DockPanel.SetDock(badge, Dock.Right);
            line.Children.Add(badge);
        }
        var info = Ui.Text($"{v.Source} · {Time.Format((int)v.Duration)}", 12, Theme.Secondary);
        info.TextWrapping = TextWrapping.NoWrap;
        info.TextTrimming = TextTrimming.CharacterEllipsis;
        line.Children.Add(info);
        var title = new TextBlock { Text = v.Title, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, LineHeight = 19, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, MaxHeight = 38 };
        return new StackPanel { Children = { title, line } };
    }

    ContextMenu VideoMenu(string videoId)
    {
        var show = new MenuItem { Header = "Show in Explorer" };
        show.Click += (_, _) => Ui.ShowInExplorer(Storage.Folder(videoId));
        var delete = new MenuItem { Header = "Delete (move to Recycle Bin)" };
        delete.Click += (_, _) =>
        {
            if (store.Delete(videoId) is { } error) MessageBox.Show(this, error, "YT Reader", MessageBoxButton.OK, MessageBoxImage.Warning);
        };
        return new ContextMenu { Items = { show, delete } };
    }
}
