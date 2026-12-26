using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace YTReader;

/// Plays a video file of the user above the report. Uses the video types that Windows itself can play.
partial class PlayerView : UserControl
{
    static double volume = 0.8;   // stays while the app is open

    public string VideoId { get; }
    readonly string file;
    readonly Action close;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    double? startAt;      // wanted position while the file still opens
    bool opened, playing, showing;

    /// True after a file without a picture was opened (sound files).
    public bool SoundOnly { get; private set; }
    public event Action? LayoutKnown;

    public PlayerView(string videoId, string file, Action close)
    {
        (VideoId, this.file, this.close) = (videoId, file, close);
        InitializeComponent();
        VolumeSlider.Value = Media.Volume = volume;
        timer.Tick += (_, _) => ShowPosition();
        PreviewKeyDown += OnKey;
        ShowState();
        Media.Source = new Uri(file);
        if (!LocalVideo.IsSound(file)) Turn();
    }

    /// Windows does not turn upright phone videos by itself.
    async void Turn()
    {
        var angle = await LocalVideo.Rotation(file);
        if (angle != 0) Media.LayoutTransform = new RotateTransform(angle);
    }

    public void PlayFrom(int seconds)
    {
        if (opened) Media.Position = TimeSpan.FromSeconds(seconds); else startAt = seconds;
        Play();
        PlayButton.FocusField();
    }

    /// Lets go of the file, so the user can move or delete it.
    public void Stop()
    {
        timer.Stop();
        Media.Stop();
        Media.Close();
        Media.Source = null;
    }

    void Play()
    {
        if (opened && Media.NaturalDuration.HasTimeSpan && Media.Position >= Media.NaturalDuration.TimeSpan) Media.Position = TimeSpan.Zero;
        Media.Play();
        playing = true;
        timer.Start();
        ShowState();
    }

    void Pause()
    {
        Media.Pause();
        playing = false;
        timer.Stop();
        ShowState();
        ShowPosition();
    }

    void ShowState()
    {
        PlayIcon.Text = playing ? "\uE769" : "\uE768";
        PlayButton.ToolTip = playing ? "Pause (Space)" : "Play (Space)";
        AutomationProperties.SetName(PlayButton, playing ? "Pause" : "Play");
    }

    void ShowPosition()
    {
        if (!opened) return;
        double now = Media.Position.TotalSeconds;
        showing = true;   // this change is not the user's
        if (now > Position.Maximum) Position.Maximum = now;   // the file did not say how long it is
        Position.Value = now;
        showing = false;
        ShowTime();
    }

    void ShowTime() => TimeText.Text = $"{Time.Format((int)Position.Value)} / {Time.Format((int)Position.Maximum)}";

    void OnOpened(object sender, RoutedEventArgs e)
    {
        opened = true;
        if (Media.NaturalDuration.HasTimeSpan) Position.Maximum = Media.NaturalDuration.TimeSpan.TotalSeconds;
        if (startAt is { } s) Media.Position = TimeSpan.FromSeconds(s);
        startAt = null;
        SoundOnly = !Media.HasVideo;
        if (SoundOnly)
        {
            Screen.Visibility = Visibility.Collapsed;
            if (!LocalVideo.IsSound(file)) ShowNotice("Windows can only play the sound of this video here. The square button with the arrow opens it in your default player.");
        }
        ShowPosition();
        LayoutKnown?.Invoke();
    }

    void OnFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        Pause();
        SoundOnly = true;
        Screen.Visibility = Visibility.Collapsed;
        ShowNotice("Windows cannot play this type of video here. The square button with the arrow opens it in your default player.");
        LayoutKnown?.Invoke();
    }

    void ShowNotice(string text)
    {
        NoticeText.Text = text;
        Notice.Visibility = Visibility.Visible;
    }

    void OnSeek(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (showing || !opened) return;
        Media.Position = TimeSpan.FromSeconds(e.NewValue);
        ShowTime();
    }

    void OnVolume(object sender, RoutedPropertyChangedEventArgs<double> e) => Media.Volume = volume = e.NewValue;
    void OnEnded(object sender, RoutedEventArgs e) => Pause();
    void OnPlayPause(object sender, RoutedEventArgs e) { if (playing) Pause(); else Play(); }
    void OnScreenClick(object sender, MouseButtonEventArgs e) => OnPlayPause(sender, e);
    void OnClose(object sender, RoutedEventArgs e) => close();
    void OnOpenOutside(object sender, RoutedEventArgs e) { Pause(); Ui.OpenFile(file); }

    void OnKey(object sender, KeyEventArgs e)
    {
        // The volume slider needs the arrow keys itself.
        int step = VolumeSlider.IsKeyboardFocusWithin ? 0 : e.Key switch { Key.Left => -5, Key.Right => 5, _ => 0 };
        if (Keyboard.Modifiers != ModifierKeys.None || step == 0 && e.Key != Key.Space) return;
        e.Handled = true;
        if (step == 0) OnPlayPause(sender, e);
        else Position.Value = Math.Clamp(Media.Position.TotalSeconds + step, 0, Position.Maximum);
    }
}
