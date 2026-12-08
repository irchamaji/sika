using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Sika.App.Panel;
using Sika.Core.Store;
using Sika.Core.Support;
using Sika.Windows;

namespace Sika.App.Windows;

/// <summary>The Settings window (the Mac's SettingsView): General, Lyrics Panel with a live preview, Lyrics Window, About.
/// Every control writes straight into <see cref="AppSettings"/>, which saves and applies live.</summary>
public partial class SettingsWindow : Window
{
    public enum Tab { General, Panel, Stage, About }

    private readonly AppSettings _settings;
    private readonly AppPaths _paths;
    private readonly Func<string> _diagnostics;
    private readonly Func<Task<string>> _checkForUpdates;
    private readonly Func<WasapiCaptureSource.OutputInfo?> _output;
    private readonly LyricsPanelView _preview;

    public SettingsWindow(AppSettings settings, AppPaths paths, Func<string> diagnostics, Func<WasapiCaptureSource.OutputInfo?> output, Action replayStageIntro, Func<Task<string>> checkForUpdates)
    {
        InitializeComponent();
        _settings = settings;
        _paths = paths;
        _diagnostics = diagnostics;
        _checkForUpdates = checkForUpdates;
        _output = output;
        DataContext = settings;
        IntervalBox.ItemsSource = new[] { (5.0, "5 seconds"), (10.0, "10 seconds"), (20.0, "20 seconds"), (30.0, "30 seconds") }
            .Select(x => new { Seconds = x.Item1, Label = x.Item2 }).ToList();
        ListenBox.ItemsSource = new[]
            {
                (ListenMode.SystemAudio, "What the PC plays"), (ListenMode.Microphone, "The microphone"),
                (ListenMode.Both, "The PC, else the microphone"),
                (ListenMode.PearDesktop, "YouTube Music app (Pear Desktop), else the PC"),
            }
            .Select(x => new { Mode = x.Item1, Label = x.Item2 }).ToList();
        LoginBox.IsChecked = LoginItem.IsEnabled;
        VersionText.Text = AppController.Version;

        // The real panel view with sample lyrics, over a colourful backdrop so transparency is visible.
        _preview = new LyricsPanelView(settings, new PanelActions()) { Margin = new Thickness(14) };
        PreviewHost.Background = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromRgb(0xFF, 0x95, 0x00), 0), new(Color.FromRgb(0xFF, 0x2D, 0x55), 0.35),
            new(Color.FromRgb(0xAF, 0x52, 0xDE), 0.7), new(Color.FromRgb(0x30, 0xB0, 0xC7), 1),
        }, new Point(0, 0), new Point(1, 1));
        PreviewHost.Child = _preview;
        _preview.SetContent(Sika.Core.Playback.PanelContent.Make(PanelPreview.SampleState()), animate: false);
        // Replay shows only while the lyrics window is open.
        StageScroll.Content = new StageAppearanceForm(settings, replayStageIntro, () => settings.StageVisible);
        settings.PropertyChanged += OnSettingsChanged;
        Closed += (_, _) => settings.PropertyChanged -= OnSettingsChanged;
        UpdateEnabledRows();
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        PreviewHost.Height = Math.Max(150, _settings.PanelFontSize * 5.2);
        _preview.ApplySettings();
        UpdateEnabledRows();
    }

    private void UpdateEnabledRows()
    {
        var mode = _settings.ListenMode;
        MicrophoneCaption.Text = mode switch
        {
            ListenMode.Microphone => "Sika recognises music playing around you through the microphone. It doesn’t hear what the PC plays through headphones.",
            ListenMode.Both => "While the PC plays something, Sika listens to that. When the PC has been quiet for 3 seconds, it listens to the microphone instead. The microphone stays on the whole time.",
            ListenMode.PearDesktop => "While the YouTube Music app Pear Desktop plays, Sika takes the song and its exact position from it: no Shazam, and the lyrics stay in time through seeks and pauses. In Pear Desktop turn on Plugins → API Server, then quit and reopen it once. The first time, it asks you to allow “sika”. When it isn’t playing, Sika listens to what the PC plays.",
            _ => "Sika recognises what your PC plays. Choose the microphone to recognise music playing around you: in a café, the office, on TV.",
        };
        MediaControlsBox.IsEnabled = mode != ListenMode.Microphone;   // the PC's media controls say nothing about music in the room
        RecognitionText.Text = mode switch
        {
            ListenMode.Microphone => "Shazam (microphone)",
            ListenMode.Both => "Shazam (what the PC plays, else the microphone)",
            ListenMode.PearDesktop => "Pear Desktop, else Shazam (what the PC plays)",
            _ => "Shazam (what the PC plays)",
        };
        var hasBackground = _settings.PanelBackground != PanelBackground.None;
        BackgroundColorRow.IsEnabled = hasBackground;
        OpacityRow.IsEnabled = hasBackground;
    }

    /// <summary>The window is reused: closing hides it.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = true;
        Hide();
    }

    public void ShowTab(Tab? tab)
    {
        if (tab is { } t) Tabs.SelectedItem = t switch { Tab.Panel => PanelTab, Tab.Stage => StageTab, Tab.About => AboutTab, _ => GeneralTab };
        var o = _output();
        OutputText.Text = o is null ? "No audio device is being captured." : $"Listening to: {o.Device} ({o.Format}){(o.Muted ? " — muted" : "")}";
        LoginBox.IsChecked = LoginItem.IsEnabled;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void LoginBox_Click(object sender, RoutedEventArgs e)
    {
        try { LoginItem.Set(LoginBox.IsChecked == true); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            MessageBox.Show(this, ex.Message, "Sika", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        LoginBox.IsChecked = LoginItem.IsEnabled;
    }

    private void ResetAppearance_Click(object sender, RoutedEventArgs e) => _settings.ResetPanelAppearance();
    private void OpenLyricsFolder_Click(object sender, RoutedEventArgs e) => AppController.OpenFolder(_paths.LocalLyrics);
    private void OpenDataFolder_Click(object sender, RoutedEventArgs e) => AppController.OpenFolder(_paths.Root);
    private void OpenLog_Click(object sender, RoutedEventArgs e) => AppController.OpenPath(Log.FilePath);
    private void OpenSound_Click(object sender, RoutedEventArgs e) => AppController.OpenSoundSettings();
    private void OpenMicrophone_Click(object sender, RoutedEventArgs e) => AppController.OpenMicrophoneSettings();

    private void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(_diagnostics()); CopyButton.Content = "Copied ✓"; }
        catch (System.Runtime.InteropServices.COMException) { CopyButton.Content = "Clipboard busy, try again"; }
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        UpdateText.Text = "Checking…";
        UpdateText.Text = await _checkForUpdates();
    }
}

/// <summary>RadioButton ↔ enum value.</summary>
public sealed class EnumToBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Equals(value, parameter);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? parameter : Binding.DoNothing;
}

/// <summary>0.55 → "55%".</summary>
public sealed class PercentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double d ? $"{Math.Round(d * 100):0}%" : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
