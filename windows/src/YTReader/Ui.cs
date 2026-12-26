using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace YTReader;

/// Reading font for reports.
static class ReadingFont
{
    public const string DefaultFamily = "System";
    public const double DefaultSize = 14, MinSize = 10, MaxSize = 28;

    /// Built-in choices first, then every installed font family.
    public static readonly string[] BuiltIn = ["System", "Serif", "Monospaced"];
    public static readonly string[] Installed = Fonts.SystemFontFamilies.Select(f => f.Source).Order().ToArray();

    public static FontFamily Family(string name) => new(name switch
    {
        "System" => "Segoe UI",
        "Serif" => "Georgia",
        "Monospaced" => "Consolas",
        _ => name + ", Segoe UI",
    });
}

/// Names of the theme brushes we use (from the built-in Fluent theme; they follow light and dark mode).
/// Link is our own (set in MainWindow): the theme uses the Windows accent color, which can be grey like normal text.
static class Theme
{
    public const string Text = "TextFillColorPrimaryBrush", Secondary = "TextFillColorSecondaryBrush",
        Link = "LinkBrush", Subtle = "SubtleFillColorSecondaryBrush",
        Divider = "DividerStrokeColorDefaultBrush", Red = "SystemFillColorCriticalBrush", Green = "SystemFillColorSuccessBrush";
}

static partial class Ui
{
    public const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";

    public static T Brush<T>(this T e, DependencyProperty p, string key) where T : FrameworkElement
    {
        e.SetResourceReference(p, key);
        return e;
    }
    public static T Ink<T>(this T e, string key) where T : FrameworkContentElement
    {
        e.SetResourceReference(TextElement.ForegroundProperty, key);
        return e;
    }

    /// Puts the cursor in a field, but never takes the keyboard away from another program:
    /// in a window that is not active, the field gets the focus when the user comes back.
    public static void FocusField(this UIElement field)
    {
        if (Window.GetWindow(field) is not { } window) return;
        if (window.IsActive) field.Focus(); else FocusManager.SetFocusedElement(window, field);
    }

    public static TextBlock Text(string text, double size = 14, string brush = Theme.Text, FontWeight? weight = null) =>
        new TextBlock { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap }
            .Brush(TextBlock.ForegroundProperty, brush);

    public static TextBlock Icon(string glyph, double size = 16, string brush = Theme.Text) =>
        new TextBlock { Text = glyph, FontFamily = new FontFamily(IconFont), FontSize = size,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }
            .Brush(TextBlock.ForegroundProperty, brush);

    public static Button IconButton(string glyph, string help, Action click, double size = 14)
    {
        var b = new Button { Content = Icon(glyph, size), ToolTip = help, Style = (Style)Application.Current.FindResource("ToolButton") };
        System.Windows.Automation.AutomationProperties.SetName(b, help);
        b.Click += (_, _) => click();
        return b;
    }

    /// A turning arc: "working on it".
    public static FrameworkElement Spinner(double size = 16)
    {
        double r = size / 2 - 1;
        var arc = new Path
        {
            Width = size, Height = size, StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Data = new PathGeometry([new PathFigure(new Point(size / 2, 1),
                [new ArcSegment(new Point(1, size / 2), new Size(r, r), 0, true, SweepDirection.Clockwise, true)], false)]),
            RenderTransform = new RotateTransform(0, size / 2, size / 2),
        }.Brush(Shape.StrokeProperty, Theme.Link);
        arc.Loaded += (_, _) => arc.RenderTransform.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever });
        return arc;
    }

    /// Opens a web link in the browser. Links can come from Claude's answer, so only http(s) is allowed.
    public static void Open(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http")) return;
        try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { MessageBox.Show($"Could not open {url}", "YT Reader"); }
    }

    /// The main window's player for video files.
    public static Action<VideoReport, int>? Player { get; set; }

    /// Goes to this moment: on YouTube, or in our player for a video file.
    public static void OpenVideo(VideoReport report, int seconds)
    {
        if (report.LocalFile is not { } file) Open(report.Link(seconds));
        else if (!LocalVideo.IsSupported(file)) MessageBox.Show($"The video file is not there any more:\n{file}", "YT Reader");
        else Player?.Invoke(report, seconds);
    }

    /// Opens a video file in the default player.
    public static void OpenFile(string file)
    {
        // Only known video types: a copied report must not be able to start a program.
        if (!LocalVideo.IsSupported(file)) return;
        try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { MessageBox.Show($"No program can open {file}", "YT Reader"); }
    }

    /// Tooltip for a link to a moment in the video.
    public static string TimeHelp(VideoReport report, int seconds) =>
        report.LocalFile != null ? $"Play from {Time.Format(seconds)}" : $"Open on YouTube at {Time.Format(seconds)}";

    public static void ShowInExplorer(string folder)
    {
        if (Directory.Exists(folder)) Process.Start("explorer.exe", $"\"{folder}\"")?.Dispose();
    }

    public static void Copy(string text)
    {
        // Another program can hold the clipboard for a moment.
        try { Clipboard.SetDataObject(text, true); }
        catch (ExternalException) { MessageBox.Show("Another program is using the clipboard. Try again.", "YT Reader"); }
    }

    public static Hyperlink Link(string label, string url) => Link(label, url, () => Open(url));
    public static Hyperlink TimeLink(string label, VideoReport report, int seconds) =>
        Link(label, TimeHelp(report, seconds), () => OpenVideo(report, seconds));
    public static Hyperlink Link(string label, string help, Action click)
    {
        var h = new Hyperlink(new Run(label)) { ToolTip = help, TextDecorations = null }.Ink(Theme.Link);
        h.Click += (_, _) => click();
        return h;
    }

    // Text documents (the user can select and copy across all of it)

    public static FlowDocumentScrollViewer Viewer() => new()
    {
        IsToolBarVisible = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = true, FocusVisualStyle = null,
        IsSelectionEnabled = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
    };

    public static FlowDocument Document(AppSettings s) => new FlowDocument
    {
        FontFamily = ReadingFont.Family(s.FontFamily), FontSize = s.FontSize,
        TextAlignment = TextAlignment.Left, Background = Brushes.Transparent, IsOptimalParagraphEnabled = false,
    }.Ink(Theme.Text);

    public static Paragraph Paragraph(double size, double bottom, params Inline[] inlines)
    {
        var p = new Paragraph { FontSize = size, LineHeight = size * 1.5, Margin = new Thickness(0, 0, 0, bottom) };
        p.Inlines.AddRange(inlines);
        return p;
    }

    [GeneratedRegex(@"\*\*(?<b>.+?)\*\*|`(?<c>[^`]+)`|\[(?<l>[^\]]+)\]\((?<u>https?://[^)\s]+)\)|(?<!\w)\*(?<i>[^\s*](?:[^*]*[^\s*])?)\*(?!\w)|\[(?<t>(?:(?<h>\d{1,2}):)?(?<m>\d{1,3}):(?<s>\d{2}))\](?!\()")]
    private static partial Regex Markup();

    /// Inline Markdown. With `video`, each [m:ss] becomes a link to that moment.
    public static IEnumerable<Inline> Markdown(string s, VideoReport? video = null)
    {
        int at = 0;
        foreach (Match m in Markup().Matches(s))
        {
            Inline? made = null;
            if (m.Groups["b"].Success) made = new Bold();
            else if (m.Groups["i"].Success) made = new Italic();
            else if (m.Groups["c"].Success) made = new Run(m.Groups["c"].Value) { FontFamily = new FontFamily("Consolas") };
            else if (m.Groups["u"].Success) made = Link(m.Groups["l"].Value, m.Groups["u"].Value);
            else if (video != null) made = TimeLink(m.Groups["t"].Value, video, Seconds(m));
            if (made == null) continue;
            if (made is Span span and not Hyperlink)
                span.Inlines.AddRange(Markdown(m.Groups["b"].Success ? m.Groups["b"].Value : m.Groups["i"].Value, video));
            if (m.Index > at) yield return new Run(s[at..m.Index]);
            yield return made;
            at = m.Index + m.Length;
        }
        if (at < s.Length) yield return new Run(s[at..]);
    }

    static int Seconds(Match m)
    {
        int N(string g) => m.Groups[g].Success ? int.Parse(m.Groups[g].Value) : 0;
        return N("h") * 3600 + N("m") * 60 + N("s");
    }
}
