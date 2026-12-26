using System.Windows;
using System.Windows.Controls;

namespace YTReader;

partial class SettingsWindow : Window
{
    readonly Store store;
    bool ready;

    public SettingsWindow(Store store)
    {
        this.store = store;
        InitializeComponent();
        FontBox.ItemsSource = ReadingFont.BuiltIn.Concat(ReadingFont.Installed).ToList();
        SizeSlider.Minimum = ReadingFont.MinSize;
        SizeSlider.Maximum = ReadingFont.MaxSize;
        Update();
    }

    void Update()
    {
        ready = false;
        var s = store.Settings;
        FontBox.SelectedItem = s.FontFamily;
        SizeSlider.Value = s.FontSize;
        SizeText.Text = $"{s.FontSize:0} pt";
        PreviewTitle.FontFamily = PreviewText.FontFamily = ReadingFont.Family(s.FontFamily);
        PreviewTitle.FontSize = s.FontSize * 1.45;
        PreviewText.FontSize = s.FontSize;
        PreviewText.LineHeight = s.FontSize * 1.5;
        ResetButton.IsEnabled = s.FontFamily != ReadingFont.DefaultFamily || s.FontSize != ReadingFont.DefaultSize;
        ready = true;
    }

    void Change(Action<AppSettings> change)
    {
        if (!ready) return;
        store.Change(change);
        Update();
    }

    void OnFont(object sender, SelectionChangedEventArgs e) => Change(s => s.FontFamily = FontBox.SelectedItem as string ?? ReadingFont.DefaultFamily);
    void OnSize(object sender, RoutedPropertyChangedEventArgs<double> e) => Change(s => s.FontSize = Math.Round(SizeSlider.Value));
    void OnReset(object sender, RoutedEventArgs e) => Change(s => (s.FontFamily, s.FontSize) = (ReadingFont.DefaultFamily, ReadingFont.DefaultSize));
}
