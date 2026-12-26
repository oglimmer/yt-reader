using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;

namespace YTReader;

/// Side panel: ask about the open video and read the answers.
sealed class AskPanel : UserControl
{
    public string VideoId { get; }
    readonly Store store;
    readonly FlowDocumentScrollViewer viewer = Ui.Viewer();
    readonly StackPanel empty = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24) };
    readonly TextBox draft;
    readonly TextBlock placeholder = Ui.Text("", 14, "TextFillColorTertiaryBrush");
    readonly Button send;
    VideoReport report;
    (Lang, List<QA>, string?, Store.FailedQuestion?, string, double)? shown;

    public AskPanel(Store store, VideoReport report)
    {
        (this.store, this.report, VideoId) = (store, report, report.VideoId);
        draft = new TextBox { TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MaxLines = 6, FontSize = 14, Style = (Style)FindResource("PlainTextBox") };
        draft.TextChanged += (_, _) => UpdateInput();
        draft.PreviewKeyDown += (_, e) =>
        {
            // Enter sends, Shift+Enter makes a new line.
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            Send();
        };
        placeholder.IsHitTestVisible = false;
        placeholder.Margin = new Thickness(2, 0, 0, 0);
        send = Ui.IconButton("\uE724", "Ask", Send, 16);
        send.VerticalAlignment = VerticalAlignment.Bottom;
        DockPanel.SetDock(send, Dock.Right);

        var field = new Border
        {
            CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(12), Padding = new Thickness(10, 4, 4, 4),
            Child = new DockPanel { Children = { send, new Grid { VerticalAlignment = VerticalAlignment.Center, Children = { placeholder, draft } } } },
        }.Brush(Border.BackgroundProperty, "ControlFillColorDefaultBrush").Brush(Border.BorderBrushProperty, "ControlStrongStrokeColorDefaultBrush");
        draft.GotKeyboardFocus += (_, _) => field.SetResourceReference(Border.BorderBrushProperty, "IconOrange");
        draft.LostKeyboardFocus += (_, _) => field.SetResourceReference(Border.BorderBrushProperty, "ControlStrongStrokeColorDefaultBrush");
        var line = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = field }.Brush(Border.BorderBrushProperty, Theme.Divider);
        DockPanel.SetDock(line, Dock.Bottom);
        Content = new DockPanel { Children = { line, new Grid { Children = { viewer, empty } } } };
        Loaded += (_, _) => draft.FocusField();
    }

    bool CanSend => !store.Asking.ContainsKey(VideoId) && draft.Text.Trim().Length > 0;

    void UpdateInput()
    {
        placeholder.Visibility = draft.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        send.IsEnabled = CanSend;
    }

    void Send()
    {
        if (!CanSend) return;
        var text = draft.Text;
        draft.Clear();
        store.Ask(text, VideoId);
        draft.Focus();
    }

    public void Update(VideoReport current)
    {
        report = current;
        var lang = report.Lang;
        placeholder.Text = lang.AskPlaceholder();
        send.ToolTip = lang.Ask();
        AutomationProperties.SetName(draft, lang.AskPlaceholder());
        UpdateInput();

        var s = store.Settings;
        var history = store.Questions.GetValueOrDefault(VideoId) ?? (store.Questions[VideoId] = []);
        var pending = store.Asking.GetValueOrDefault(VideoId);
        var failed = store.AskErrors.GetValueOrDefault(VideoId);
        var now = (lang, history, pending, failed, s.FontFamily, s.FontSize);
        if (shown == now) return;   // keep the scroll position and the selected text
        var before = shown;
        shown = now;

        bool nothing = history.Count == 0 && pending == null && failed == null;
        viewer.Visibility = nothing ? Visibility.Collapsed : Visibility.Visible;
        empty.Visibility = nothing ? Visibility.Visible : Visibility.Collapsed;
        if (nothing)
        {
            empty.Children.Clear();
            empty.Children.Add(Ui.Icon("\uE8BD", 32, Theme.Secondary));
            foreach (var t in new[] { Ui.Text(lang.AskTitle(), 17, weight: FontWeights.SemiBold), Ui.Text(lang.AskHint(), 13, Theme.Secondary) })
            {
                t.TextAlignment = TextAlignment.Center;
                t.Margin = new Thickness(0, 8, 0, 0);
                empty.Children.Add(t);
            }
            return;
        }

        var (doc, lastQuestion) = Build(s, lang, history, pending, failed);
        viewer.Document = doc;
        // Show the new question or the start of the new answer. After a delete, stay near the end.
        bool deleted = before is { } b && b.Item1 == lang && history.Count < b.Item2.Count;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => (deleted ? doc.Blocks.LastBlock : lastQuestion)?.BringIntoView());
    }

    (FlowDocument, Block?) Build(AppSettings s, Lang lang, List<QA> history, string? pending, Store.FailedQuestion? failed)
    {
        double size = s.FontSize;
        var doc = Ui.Document(s);
        doc.PagePadding = new Thickness(16);
        Block? last = null;

        void Question(string text)
        {
            var p = Ui.Paragraph(size, 10, new Run(text) { FontWeight = FontWeights.SemiBold });
            p.Padding = new Thickness(10, 7, 10, 7);
            p.SetResourceReference(TextElement.BackgroundProperty, Theme.Subtle);
            doc.Blocks.Add(last = p);
        }

        foreach (var qa in history)
        {
            Question(qa.Question);
            foreach (var line in qa.Answer.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                bool bullet = line.StartsWith("- ") || line.StartsWith("* ");
                var p = Ui.Paragraph(size, bullet ? 4 : 8, [.. Ui.Markdown(bullet ? "•  " + line[2..] : line, report)]);
                if (bullet) (p.Margin, p.TextIndent) = (new Thickness(16, 0, 0, 4), -14);
                doc.Blocks.Add(p);
            }
            var tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 0, 0, 0) };
            tools.Children.Add(Ui.IconButton("\uE8C8", lang.CopyAnswer(), () => Ui.Copy(qa.Answer)));
            tools.Children.Add(Ui.IconButton("\uE74D", lang.DeleteQuestion(), () => store.DeleteQuestion(qa.Id, VideoId)));
            doc.Blocks.Add(new BlockUIContainer(tools) { Margin = new Thickness(0, 0, 0, 14) });
        }
        if (pending != null)
        {
            Question(pending);
            var text = Ui.Text(lang.Thinking(), size, Theme.Secondary);
            text.Margin = new Thickness(8, 0, 0, 0);
            doc.Blocks.Add(new BlockUIContainer(new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Spinner(), text } }));
        }
        if (failed != null)
        {
            Question(failed.Question);
            doc.Blocks.Add(Ui.Paragraph(size, 8, new Run(failed.Message).Ink(Theme.Red)));
            var again = new Button { Content = lang.TryAgain(), HorizontalAlignment = HorizontalAlignment.Left };
            again.Click += (_, _) => store.Ask(failed.Question, VideoId);
            doc.Blocks.Add(new BlockUIContainer(again));
        }
        return (doc, last);
    }
}
