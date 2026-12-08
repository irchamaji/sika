using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Sika.Core.Lyrics;
using Sika.Core.Playback;
using Sika.Core.Recognition;

namespace Sika.App.Windows;

/// <summary>"Find Another Version" (the Mac's LyricsVersionsView): the LRCLIB lyrics that could belong to this song,
/// best match first. One click uses a version right away and the list stays open, so the next one is a click away.
/// The pick is remembered for the song (under any id) until Reload Lyrics.</summary>
public sealed class LyricsVersionsView : DockPanel
{
    private RecognizedTrack _track;
    /// <summary>Source of the lyrics in use now ("LRCLIB #123 …"), to mark the current version.</summary>
    private string? _current;
    private readonly Action<Sika.Core.Lyrics.Lyrics> _use;

    private readonly TextBlock _subtitle = new() { FontSize = 12, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBox _query = new() { VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Title and artist" };
    private readonly CheckBox _syncedOnly = new() { Content = "Synced only", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 2, 0, 2) };
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _message = new()
    {
        TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 380, Opacity = 0.65,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, Width = 160, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    private List<LrclibProvider.Entry> _results = [];
    private CancellationTokenSource? _search;

    public LyricsVersionsView(RecognizedTrack track, string? current, Action<Sika.Core.Lyrics.Lyrics> use, Action? done)
    {
        _track = track;
        _current = current;
        _use = use;
        Margin = new Thickness(16);
        LastChildFill = true;

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(new TextBlock { Text = "Lyrics versions", FontSize = 15, FontWeight = FontWeights.SemiBold });
        header.Children.Add(_subtitle);
        SetDock(header, Dock.Top);
        Children.Add(header);

        var search = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var button = new Button { Content = "Search", Margin = new Thickness(8, 0, 0, 0) };
        button.Click += (_, _) => _ = Search(useTrack: false);
        _query.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = Search(useTrack: false); } };
        _syncedOnly.Click += (_, _) => Show();
        SetDock(_syncedOnly, Dock.Right);
        SetDock(button, Dock.Right);
        search.Children.Add(_syncedOnly);
        search.Children.Add(button);
        search.Children.Add(_query);
        SetDock(search, Dock.Top);
        Children.Add(search);

        var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        if (done is not null)
        {
            var doneButton = new Button { Content = "Done", MinWidth = 80, IsCancel = true };
            doneButton.Click += (_, _) => done();
            SetDock(doneButton, Dock.Right);
            footer.Children.Add(doneButton);
        }
        footer.Children.Add(new TextBlock
        {
            Text = "Click a version to use it. Sika remembers it for this song.", FontSize = 12, Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        });
        SetDock(footer, Dock.Bottom);
        Children.Add(footer);

        _scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var body = new Grid();
        body.Children.Add(_scroll);
        body.Children.Add(_message);
        body.Children.Add(_progress);
        Children.Add(body);

        Reset();
    }

    /// <summary>The song or the lyrics in use changed: a new song searches again; a new pick only moves the mark.</summary>
    public void Update(RecognizedTrack track, string? current)
    {
        var newSong = track.Id != _track.Id;
        _track = track;
        _current = current;
        if (newSong) Reset(); else Show();
    }

    private void Reset()
    {
        _subtitle.Text = $"“{_track.Title}” · {_track.Artist}" + (_track.Duration is { } d ? $" · song {LyricsTiming.Clock(d)}" : "");
        _query.Text = $"{LrclibProvider.CleanTitle(_track.Title)} {LrclibProvider.PrimaryArtist(_track.Artist)}";
        _ = Search(useTrack: true);
    }

    private async Task Search(bool useTrack)
    {
        _search?.Cancel();
        var cts = _search = new CancellationTokenSource();
        var track = _track;
        _results = [];
        _list.Children.Clear();
        _message.Visibility = Visibility.Collapsed;
        _progress.Visibility = Visibility.Visible;
        try
        {
            var r = await new LrclibProvider().CandidatesAsync(track, useTrack ? null : _query.Text, cts.Token);
            if (cts.IsCancellationRequested || track.Id != _track.Id) return;
            _results = r;
            _progress.Visibility = Visibility.Collapsed;
            Show();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            _progress.Visibility = Visibility.Collapsed;
            _message.Text = ex.Message;
            _message.Foreground = Brushes.IndianRed;
            _message.Opacity = 1;
            _message.Visibility = Visibility.Visible;
        }
    }

    private void Show()
    {
        if (_progress.Visibility == Visibility.Visible) return;
        var shown = _syncedOnly.IsChecked == true
            ? _results.Where(e => !string.IsNullOrEmpty(e.SyncedLyrics) || e.Instrumental == true).ToList()
            : _results;
        var offset = _scroll.VerticalOffset;
        _list.Children.Clear();
        foreach (var e in shown) _list.Children.Add(Row(e));
        _scroll.ScrollToVerticalOffset(offset);
        _message.ClearValue(TextBlock.ForegroundProperty);
        _message.Opacity = 0.65;
        _message.Text = _results.Count == 0 ? "No results. Try a shorter title, or the title in its original language."
            : "Only versions without timing. Untick “Synced only” to see them.";
        _message.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool IsCurrent(LrclibProvider.Entry e) => _current?.StartsWith($"LRCLIB #{e.Id} ", StringComparison.Ordinal) == true;

    private static readonly Color Green = Color.FromRgb(0x2E, 0xB8, 0x5C), Orange = Color.FromRgb(0xF0, 0x8C, 0x00), Red = Color.FromRgb(0xE5, 0x48, 0x4D);

    private FrameworkElement Row(LrclibProvider.Entry e)
    {
        var synced = !string.IsNullOrEmpty(e.SyncedLyrics);
        var instrumental = e.Instrumental == true;
        var selected = IsCurrent(e);
        var accent = SystemColors.AccentColor;
        var firstLines = string.Join(" / ", (synced ? LrcParser.Parse(e.SyncedLyrics!).Select(l => l.Text) : (e.PlainLyrics ?? "").Split('\n'))
            .Where(s => s.Trim().Length > 0).Take(2));

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var mark = new TextBlock
        {
            Text = selected ? "" : "", FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 15,
            Margin = new Thickness(0, 2, 10, 0), Opacity = selected ? 1 : 0.45,
        };
        if (selected) mark.Foreground = new SolidColorBrush(accent);
        grid.Children.Add(mark);

        var text = new StackPanel();
        var title = new StackPanel { Orientation = Orientation.Horizontal };
        title.Children.Add(new TextBlock { Text = e.TrackName ?? "?", FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 300 });
        var badgeColor = instrumental ? Colors.Gray : synced ? Green : Orange;
        title.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(0x33, badgeColor.R, badgeColor.G, badgeColor.B)),
            Child = new TextBlock { Text = instrumental ? "Instrumental" : synced ? "Synced" : "Plain", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(badgeColor) },
        });
        text.Children.Add(title);
        text.Children.Add(new TextBlock
        {
            Text = string.Join(" · ", new[] { e.ArtistName, e.AlbumName }.Where(x => !string.IsNullOrEmpty(x))),
            FontSize = 12, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0),
        });
        if (firstLines.Length > 0)
            text.Children.Add(new TextBlock { Text = firstLines, FontSize = 12, Opacity = 0.45, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        // The version's length, and how far it is from the song's (when the player says how long the song is).
        if (e.Duration is { } d)
        {
            var length = new StackPanel { Margin = new Thickness(8, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            length.Children.Add(new TextBlock { Text = LyricsTiming.Clock(d), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Right, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } });
            if (_track.Duration is { } want)
            {
                var diff = d - want;
                length.Children.Add(new TextBlock
                {
                    Text = Math.Abs(diff) < 1 ? "same length" : $"{diff:+0;-0} s", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0),
                    Foreground = new SolidColorBrush(Math.Abs(diff) <= 3 ? Green : Math.Abs(diff) <= 10 ? Orange : Red),
                });
            }
            Grid.SetColumn(length, 2);
            grid.Children.Add(length);
        }

        var normal = selected ? new SolidColorBrush(Color.FromArgb(0x29, accent.R, accent.G, accent.B)) : Brushes.Transparent;
        var row = new Border
        {
            Child = grid, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 4), CornerRadius = new CornerRadius(8),
            Background = normal, Cursor = selected ? Cursors.Arrow : Cursors.Hand, ToolTip = selected ? "In use now" : "Use this version",
        };
        row.MouseEnter += (_, _) => { if (!selected) row.Background = new SolidColorBrush(Color.FromArgb(0x10, 0x80, 0x80, 0x80)); };
        row.MouseLeave += (_, _) => row.Background = normal;
        row.MouseLeftButtonUp += (_, _) => { if (!selected) _use(LrclibProvider.FromEntry(e)); };
        return row;
    }
}

/// <summary>Tray menu → Find Another Version…, the panel's button and Show All Lyrics… open this window. It follows
/// the song: a new song lists its own versions.</summary>
public sealed class LyricsVersionsWindow : Window
{
    private readonly Action<Sika.Core.Lyrics.Lyrics> _use;
    private LyricsVersionsView? _view;
    private NowPlaying _np = new();

    public LyricsVersionsWindow(Action<Sika.Core.Lyrics.Lyrics> use)
    {
        _use = use;
        Title = "Lyrics Versions";
        Width = 600; Height = 560; MinWidth = 460; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Update(_np);
    }

    public void Update(NowPlaying np)
    {
        // Only the song and its lyrics matter here; position ticks would just redraw the list.
        if (np.Track == _np.Track && np.Lyrics?.Source == _np.Lyrics?.Source && Content is not null) return;
        _np = np;
        if (np.Track is not { } track)
        {
            _view = null;
            var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            empty.Children.Add(new TextBlock { Text = "Nothing playing", FontSize = 18, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
            empty.Children.Add(new TextBlock { Text = "Play a song; its lyrics versions show here.", Opacity = 0.65, Margin = new Thickness(0, 6, 0, 0) });
            Content = empty;
        }
        else if (_view is null)
        {
            _view = new LyricsVersionsView(track, np.Lyrics?.Source, _use, Close);
            Content = _view;
        }
        else
        {
            _view.Update(track, np.Lyrics?.Source);
        }
    }
}
