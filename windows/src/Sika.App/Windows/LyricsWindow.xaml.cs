using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Sika.Core.Lyrics;
using Sika.Core.Playback;

namespace Sika.App.Windows;

/// <summary>What the lyrics window can ask the engine to do (wired by AppController).</summary>
public sealed class LyricsWindowActions
{
    public Action<int> SyncToLine { get; init; } = _ => { };
    public Action<double> SetOffset { get; init; } = _ => { };
    public Action<Sika.Core.Lyrics.Lyrics> UseLyrics { get; init; } = _ => { };
    public Action Reload { get; init; } = () => { };
    public Action<bool> SetInstrumental { get; init; } = _ => { };
    public Action Reidentify { get; init; } = () => { };
}

/// <summary>One row in the lyrics list.</summary>
public sealed class LineRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public int Index { get; init; }
    public string Time { get; init; } = "";
    public string Text { get; init; } = "";
    public string? Pronunciation { get; init; }
    public bool HasPronunciation { get; init; }

    private bool _isCurrent;
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }
    private bool _flash;
    public bool Flash { get => _flash; set => Set(ref _flash, value); }

    private void Set<T>(ref T f, T v, [CallerMemberName] string? n = null)
    {
        if (EqualityComparer<T>.Default.Equals(f, v)) return;
        f = v;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}

/// <summary>The full-lyrics window (the Mac's LyricsWindowView): every line with timestamps and pronunciation,
/// the current line highlighted with auto-scroll (Follow), click a line to sync, a timing editor, and
/// Choose Other Lyrics.</summary>
public partial class LyricsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly LyricsWindowActions _actions;
    private readonly Func<double> _position;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly ObservableCollection<LineRow> _rows = [];
    private NowPlaying _np = new();
    private Sika.Core.Lyrics.Lyrics? _shownLyrics;
    private bool _shownPronunciation;
    private int? _shownIndex;
    private bool _updatingSlider;

    public LyricsWindow(AppSettings settings, LyricsWindowActions actions, Func<double> position)
    {
        InitializeComponent();
        _settings = settings;
        _actions = actions;
        _position = position;
        LinesList.ItemsSource = _rows;
        RestoreBounds_();
        _clock.Tick += (_, _) => ClockText.Text = _np.Track is null ? "" : LyricsTiming.Clock(_position());
        _clock.Start();
        Closed += (_, _) => _clock.Stop();
        // Save the window's place once it stops moving (not on every pixel of a drag).
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveBounds(); };
        LocationChanged += (_, _) => { _saveTimer.Stop(); _saveTimer.Start(); };
        SizeChanged += (_, _) => { _saveTimer.Stop(); _saveTimer.Start(); };
        FollowButton.Checked += (_, _) => ScrollToCurrent(animated: true);
    }

    public void Update(NowPlaying np)
    {
        _np = np;
        if (np.Track is { } t)
        {
            TitleText.Text = t.Title;
            var roman = Romanizer.Romanize(t.Title, np.Lyrics?.RomanizationHint() ?? Romanizer.Hint.None);
            RomanTitleText.Text = roman ?? "";
            RomanTitleText.Visibility = roman is null ? Visibility.Collapsed : Visibility.Visible;
            ArtistText.Text = t.Artist + (t.Album is { } a ? $" · {a}" : "");
            Title = $"Lyrics — {t.Title}";
        }
        else
        {
            TitleText.Text = "Sika";
            RomanTitleText.Visibility = Visibility.Collapsed;
            ArtistText.Text = "";
            Title = "Lyrics";
        }

        var hasTrack = np.Track is not null;
        TimingPanel.Visibility = TimingSeparator.Visibility = hasTrack ? Visibility.Visible : Visibility.Collapsed;
        _updatingSlider = true;
        OffsetSlider.Value = Math.Clamp(np.LyricsOffset, -10, 10);
        _updatingSlider = false;
        OffsetText.Text = $"{np.LyricsOffset:+0.00;-0.00;+0.00} s";
        ResetButton.IsEnabled = np.LyricsOffset != 0;
        SourceText.Text = np.Lyrics?.Source ?? "No lyrics";
        SourceText.ToolTip = np.Lyrics?.Source;
        InstrumentalBox.IsChecked = np.IsInstrumental;

        // Body
        LinesScroll.Visibility = PlainScroll.Visibility = Placeholder.Visibility = Visibility.Collapsed;
        if (!hasTrack)
        {
            ShowPlaceholder(np.IsIdentifying ? "Identifying song…" : "Nothing playing", "Play music on your PC. Sika recognises it with Shazam.");
        }
        else if (np.IsInstrumental)
        {
            ShowPlaceholder("♪ Instrumental", "Marked as having no lyrics. Untick “Instrumental” to show lyrics again.");
        }
        else if (np.Lyrics is { IsSynced: true } lyrics)
        {
            LinesScroll.Visibility = Visibility.Visible;
            if (!ReferenceEquals(lyrics, _shownLyrics) || _shownPronunciation != _settings.PanelShowPronunciation) Rebuild(lyrics);
            if (np.LineIndex != _shownIndex)
            {
                if (_shownIndex is { } old && old < _rows.Count) _rows[old].IsCurrent = false;
                if (np.LineIndex is { } i && i < _rows.Count) _rows[i].IsCurrent = true;
                _shownIndex = np.LineIndex;
                if (FollowButton.IsChecked == true) ScrollToCurrent(animated: true);
            }
        }
        else if (np.Lyrics?.Plain is { Length: > 0 } plain)
        {
            PlainScroll.Visibility = Visibility.Visible;
            PlainText.Text = plain;
        }
        else
        {
            ShowPlaceholder("No lyrics found", "Try “Choose Other Lyrics…” to search LRCLIB, or add your own .lrc file.");
        }
    }

    private void ShowPlaceholder(string title, string detail)
    {
        Placeholder.Visibility = Visibility.Visible;
        PlaceholderTitle.Text = title;
        PlaceholderDetail.Text = detail;
        _shownLyrics = null;
    }

    private void Rebuild(Sika.Core.Lyrics.Lyrics lyrics)
    {
        _shownLyrics = lyrics;
        _shownPronunciation = _settings.PanelShowPronunciation;
        _shownIndex = null;
        _rows.Clear();
        for (var i = 0; i < lyrics.Lines.Count; i++)
        {
            var l = lyrics.Lines[i];
            var showPron = _settings.PanelShowPronunciation && l.Pronunciation is not null;
            _rows.Add(new LineRow
            {
                Index = i, Time = LyricsTiming.Clock(l.Time), Text = l.Text.Length == 0 ? "♪" : l.Text,
                Pronunciation = showPron ? l.Pronunciation : null, HasPronunciation = showPron,
            });
        }
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => ScrollToCurrent(animated: false));
    }

    /// <summary>Centres the current line (the Mac's scrollTo(anchor: .center)).</summary>
    private void ScrollToCurrent(bool animated)
    {
        if (_np.LineIndex is not { } i || i >= _rows.Count) return;
        if (LinesList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement row || !row.IsLoaded) return;
        var y = row.TransformToAncestor(LinesScroll).Transform(new Point(0, 0)).Y + LinesScroll.VerticalOffset;
        var target = Math.Max(0, y + row.ActualHeight / 2 - LinesScroll.ViewportHeight / 2);
        if (!animated) { LinesScroll.ScrollToVerticalOffset(target); return; }
        var from = LinesScroll.VerticalOffset;
        var start = DateTime.UtcNow;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) =>
        {
            var t = Math.Min(1, (DateTime.UtcNow - start).TotalMilliseconds / 350);
            var eased = t < 0.5 ? 2 * t * t : 1 - Math.Pow(-2 * t + 2, 2) / 2;
            LinesScroll.ScrollToVerticalOffset(from + (target - from) * eased);
            if (t >= 1) timer.Stop();
        };
        timer.Start();
    }

    private void Row_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not LineRow row) return;
        _actions.SyncToLine(row.Index);
        row.Flash = true;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        t.Tick += (_, _) => { row.Flash = false; t.Stop(); };
        t.Start();
    }

    private void OffsetSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updatingSlider) _actions.SetOffset(e.NewValue);
    }

    private void Later_Click(object sender, RoutedEventArgs e) => _actions.SetOffset(_np.LyricsOffset - 0.25);
    private void Earlier_Click(object sender, RoutedEventArgs e) => _actions.SetOffset(_np.LyricsOffset + 0.25);
    private void Reset_Click(object sender, RoutedEventArgs e) => _actions.SetOffset(0);
    private void Reload_Click(object sender, RoutedEventArgs e) => _actions.Reload();
    private void Reidentify_Click(object sender, RoutedEventArgs e) => _actions.Reidentify();
    private void Instrumental_Click(object sender, RoutedEventArgs e) => _actions.SetInstrumental(InstrumentalBox.IsChecked == true);

    private void Choose_Click(object sender, RoutedEventArgs e)
    {
        if (_np.Track is not { } track) return;
        var dialog = new ChooseLyricsWindow(track, _np.Lyrics?.Source) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Chosen is { } lyrics) _actions.UseLyrics(lyrics);
    }

    // MARK: Position

    private void RestoreBounds_()
    {
        if (_settings.LyricsWindowBounds is { Length: 4 } b
            && new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight)
                .IntersectsWith(new Rect(b[0], b[1], b[2], b[3])))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = b[0]; Top = b[1]; Width = b[2]; Height = b[3];
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    private void SaveBounds()
    {
        if (!IsLoaded || WindowState != WindowState.Normal) return;
        _settings.LyricsWindowBounds = [Math.Round(Left), Math.Round(Top), Math.Round(Width), Math.Round(Height)];
        _settings.SaveBounds();
    }
}
