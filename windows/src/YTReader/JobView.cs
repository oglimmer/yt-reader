using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace YTReader;

/// Progress of the running job, or its error.
sealed class JobView : UserControl
{
    public Job Job { get; }
    readonly Store store;
    readonly StackPanel page = new() { MaxWidth = 720, Margin = new Thickness(40, 32, 40, 32), HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock clock = Ui.Text("", brush: Theme.Secondary);

    public JobView(Store store, Job job)
    {
        (this.store, Job) = (store, job);
        Content = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Tick();
        Loaded += (_, _) => timer.Start();
        Unloaded += (_, _) => timer.Stop();
        Tick();
    }

    void Tick() => clock.Text = $"Running for {(int)(DateTime.UtcNow - Job.Started).TotalSeconds} s";

    public void Update()
    {
        page.Children.Clear();
        void Add(FrameworkElement e, double top) { e.Margin = new Thickness(0, top, 0, 0); page.Children.Add(e); }

        Add(Ui.Text(Job.Error == null ? "Making the summary" : "Could not make the summary", 22, weight: FontWeights.Bold), 0);
        Add(Ui.Text(Job.Label, brush: Theme.Secondary), 4);
        Add(Ui.Text($"{Job.Lang.Name()}, {Job.Detail.Name().ToLowerInvariant()} chapters", brush: Theme.Secondary), 2);

        foreach (var step in StepText.All)
        {
            var state = Job.States[step];
            var icon = state switch
            {
                StepState.Running when Job.Error == null => Ui.Spinner(16),
                StepState.Done => Ui.Icon("\uE73E", 16, Theme.Green),
                StepState.Failed => Ui.Icon("\uE711", 16, Theme.Red),
                _ => Ui.Icon("\uEA3A", 16, Theme.Secondary),
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Grid { Width = 20, Height = 20, Margin = new Thickness(0, 0, 10, 0), Children = { icon } });
            row.Children.Add(Ui.Text(step.Label(Job.IsLocal), brush: state == StepState.Pending ? Theme.Secondary : Theme.Text));
            Add(row, step == Step.Info ? 24 : 12);
        }

        if (Job.Error == null)
        {
            Add(clock, 24);
            return;
        }
        var error = new TextBox
        {
            Text = Job.Error, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas"), FontSize = 13,
            Style = (Style)FindResource("PlainTextBox"),
        };
        Add(new Border { Child = error, Padding = new Thickness(12), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) }
            .Brush(Border.BackgroundProperty, "SystemFillColorCriticalBackgroundBrush").Brush(Border.BorderBrushProperty, Theme.Red), 24);

        var again = new Button { Content = "Try again", Style = (Style)FindResource("PrimaryButton"), IsDefault = true, Padding = new Thickness(18, 7, 18, 7) };
        again.Click += (_, _) => store.Retry(Job);
        var close = new Button { Content = "Close", Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(18, 7, 18, 7) };
        close.Click += (_, _) => { store.Job = null; store.Notify(); };
        Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { again, close } }, 16);
    }
}
