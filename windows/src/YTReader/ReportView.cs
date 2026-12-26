using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace YTReader;

/// The finished summary: short, long, and the chapters with pictures.
sealed class ReportView : UserControl
{
    const double PictureWidth = 260, PictureHeight = 146, Gap = 16;

    public VideoReport Report { get; }
    readonly Store store;
    readonly FlowDocumentScrollViewer viewer = Ui.Viewer();
    readonly Border banner = new() { CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(24, 12, 24, 0) };
    readonly List<TableColumn> textColumns = [];
    (string Family, double Size, bool Wide) built;

    public ReportView(Store store, VideoReport report)
    {
        (this.store, Report) = (store, report);
        DockPanel.SetDock(banner, Dock.Top);
        Content = new DockPanel { Children = { banner, viewer } };
        SizeChanged += (_, _) => Update();
    }

    public void Update()
    {
        UpdateBanner();
        if (ActualWidth == 0) return;
        var s = store.Settings;
        // About 70 characters per line, so the text is easy to read.
        double side = Math.Max(ActualWidth < 460 ? 18 : 40, (ActualWidth - Math.Max(600, s.FontSize * 46)) / 2);
        // Picture beside the text, or above it when the question panel makes the page narrow.
        double textWidth = ActualWidth - 2 * side - 20 - PictureWidth - Gap;
        bool wide = textWidth >= 240;
        if (built != (s.FontFamily, s.FontSize, wide))
        {
            built = (s.FontFamily, s.FontSize, wide);
            viewer.Document = Build(s, wide);
        }
        viewer.Document.PagePadding = new Thickness(side, 32, side, 32);
        // Star columns do not work beside a cell with a picture (the text gets no room), so set the width.
        foreach (var c in textColumns) c.Width = new GridLength(Math.Max(1, textWidth));
    }

    void UpdateBanner()
    {
        var lang = store.Lang;
        (string Icon, string Text, string Button)? b =
            Report.Lang != lang ? ("\uE774", lang.Missing(), lang.MakeVersion())
            : Report.ChapterDetail != store.Detail ? ("\uEA37", lang.DetailNote(Report.ChapterDetail), lang.RemakeAs(store.Detail))
            : null;
        banner.Visibility = b == null ? Visibility.Collapsed : Visibility.Visible;
        if (b == null) return;
        banner.SetResourceReference(Border.BackgroundProperty,
            Report.Lang != lang ? "SystemFillColorCautionBackgroundBrush" : "SystemFillColorAttentionBackgroundBrush");
        var button = new Button { Content = b.Value.Button, IsEnabled = !store.IsBusy };
        button.Click += (_, _) => store.Remake(Report.VideoId);
        DockPanel.SetDock(button, Dock.Right);
        var text = Ui.Text(b.Value.Text);
        text.VerticalAlignment = VerticalAlignment.Center;
        text.Margin = new Thickness(10, 0, 10, 0);
        banner.Child = new DockPanel { Children = { button, Ui.Icon(b.Value.Icon), text } };
    }

    FlowDocument Build(AppSettings s, bool wide)
    {
        double size = s.FontSize;
        var lang = Report.Lang;
        var doc = Ui.Document(s);
        textColumns.Clear();

        var title = Ui.Paragraph(size * 2, 4, new Bold(new Run(Report.Title)));
        title.LineHeight = size * 2.5;
        doc.Blocks.Add(title);
        doc.Blocks.Add(Ui.Paragraph(size, 26,
            new Run($"{Report.Source} · {Time.Format((int)Report.Duration)}   ").Ink(Theme.Secondary),
            Report.LocalFile is { } file ? Ui.Link(lang.PlayVideo(), file, () => Ui.OpenVideo(Report, 0)) : Ui.Link(lang.OpenOnYouTube(), Report.Url)));

        Paragraph Heading(string text) => Ui.Paragraph(size * 1.45, 8, new Bold(new Run(text)));
        doc.Blocks.Add(Heading(lang.ShortSummary()));
        doc.Blocks.Add(Ui.Paragraph(size * 1.15, 24, new Run(Report.ShortSummary)));
        doc.Blocks.Add(Heading(lang.LongSummary()));
        foreach (var p in Report.LongSummary.Replace("\r", "").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            doc.Blocks.Add(Ui.Paragraph(size, 12, [.. Ui.Markdown(p)]));

        var chapters = Heading(lang.Chapters());
        chapters.Margin = new Thickness(0, 14, 0, 16);
        doc.Blocks.Add(chapters);
        for (int i = 0; i < Report.Chapters.Count; i++)
            AddChapter(doc, Report.Chapters[i], size, wide, last: i == Report.Chapters.Count - 1);
        return doc;
    }

    void AddChapter(FlowDocument doc, Chapter c, double size, bool wide, bool last)
    {
        var picture = new BlockUIContainer(Picture(c));
        var text = new Section();
        text.Blocks.Add(Ui.Paragraph(size * 0.9, 2, new Bold(Ui.TimeLink(Time.Format(c.Start), Report, c.Start))));
        text.Blocks.Add(Ui.Paragraph(size * 1.15, 4, new Bold(new Run(c.Title))));
        text.Blocks.Add(Ui.Paragraph(size, 0, new Run(c.Summary)));

        Block row;
        if (wide)
        {
            var cells = new TableRow { Cells = { new TableCell(picture) { Padding = new Thickness(0) }, new TableCell(text) { Padding = new Thickness(0) } } };
            var textColumn = new TableColumn();
            textColumns.Add(textColumn);
            row = new Table
            {
                CellSpacing = 0,
                Columns = { new TableColumn { Width = new GridLength(PictureWidth + Gap) }, textColumn },
                RowGroups = { new TableRowGroup { Rows = { cells } } },
            };
        }
        else
        {
            picture.Margin = new Thickness(0, 0, 0, 12);
            row = new Section { Blocks = { picture, text } };
        }
        row.Margin = new Thickness(0, 0, 0, last ? 0 : 20);
        if (!last)
        {
            row.Padding = new Thickness(0, 0, 0, 20);
            row.BorderThickness = new Thickness(0, 0, 0, 1);
            row.SetResourceReference(Block.BorderBrushProperty, Theme.Divider);
        }
        doc.Blocks.Add(row);
    }

    FrameworkElement Picture(Chapter c)
    {
        var frame = new Border { Width = PictureWidth, Height = PictureHeight, CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Left,
            Cursor = Cursors.Hand, ToolTip = Ui.TimeHelp(Report, c.Start) };
        AutomationProperties.SetName(frame, $"Picture of the chapter {c.Title}");
        if (Load(c.Image) is { } image) frame.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        else
        {
            frame.SetResourceReference(Border.BackgroundProperty, Theme.Subtle);
            frame.Child = Ui.Icon("\uE8B9", 22, Theme.Secondary);
        }
        frame.MouseLeftButtonUp += (_, _) => Ui.OpenVideo(Report, c.Start);
        return frame;
    }

    BitmapImage? Load(string? name)
    {
        if (name == null) return null;
        try
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;   // do not keep the file open, so it can be deleted
            b.UriSource = new Uri(Path.Combine(Storage.Folder(Report.VideoId), Path.GetFileName(name)));
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException or FileFormatException) { return null; }
    }
}
