using System.Windows;
using System.Windows.Media;
using Sika.Core.Lyrics;
using Sika.Core.Recognition;

namespace Sika.App.Windows;

/// <summary>Choose Other Lyrics… (the Mac's ChooseLyricsView): LRCLIB candidates ranked best-first, with a
/// Synced / Plain / Instrumental badge, duration and first lines, and a free-text search.</summary>
public partial class ChooseLyricsWindow : Window
{
    public sealed record Candidate(
        LrclibProvider.Entry Entry, string Name, string Badge, Brush BadgeBackground, Brush BadgeForeground,
        bool IsCurrent, string Details, string FirstLines)
    {
        public bool CanUse => !IsCurrent;
    }

    private readonly RecognizedTrack _track;
    private readonly string? _currentSource;
    private CancellationTokenSource? _search;

    /// <summary>The lyrics the user picked (DialogResult = true).</summary>
    public Sika.Core.Lyrics.Lyrics? Chosen { get; private set; }

    public ChooseLyricsWindow(RecognizedTrack track, string? currentSource)
    {
        InitializeComponent();
        _track = track;
        _currentSource = currentSource;
        Heading.Text = $"Choose lyrics for “{track.Title}”";
        QueryBox.Text = $"{LrclibProvider.CleanTitle(track.Title)} {LrclibProvider.PrimaryArtist(track.Artist)}";
        Loaded += async (_, _) => await Search(useTrack: true);
    }

    private async void Search_Click(object sender, RoutedEventArgs e) => await Search(useTrack: false);

    private async Task Search(bool useTrack)
    {
        _search?.Cancel();
        var cts = _search = new CancellationTokenSource();
        Results.ItemsSource = null;
        StatusText.Text = "Searching LRCLIB…";
        StatusText.Visibility = Visibility.Visible;
        try
        {
            var entries = await new LrclibProvider().CandidatesAsync(_track, useTrack ? null : QueryBox.Text, cts.Token);
            if (cts.IsCancellationRequested) return;
            Results.ItemsSource = entries.Select(Make).ToList();
            StatusText.Text = entries.Count == 0 ? "No results. Try a shorter title, or the title in its original language." : "";
            StatusText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
            StatusText.Foreground = Brushes.IndianRed;
        }
    }

    private Candidate Make(LrclibProvider.Entry e)
    {
        var synced = !string.IsNullOrEmpty(e.SyncedLyrics);
        var instrumental = e.Instrumental == true;
        var isCurrent = _currentSource?.StartsWith($"LRCLIB #{e.Id} ", StringComparison.Ordinal) == true;
        var first = (synced ? LrcParser.Parse(e.SyncedLyrics!).Select(l => l.Text) : (e.PlainLyrics ?? "").Split('\n'))
            .Where(s => s.Trim().Length > 0).Take(2);
        var color = instrumental ? Colors.Gray : synced ? Color.FromRgb(0x2E, 0x9D, 0x4A) : Color.FromRgb(0xE6, 0x8A, 0x00);
        var details = new[] { e.ArtistName, e.AlbumName, e.Duration is { } d ? LyricsTiming.Clock(d) : null }.Where(x => !string.IsNullOrEmpty(x));
        return new Candidate(e, e.TrackName ?? "?", instrumental ? "Instrumental" : synced ? "Synced" : "Plain",
            new SolidColorBrush(Color.FromArgb(0x33, color.R, color.G, color.B)), new SolidColorBrush(color),
            isCurrent, string.Join(" · ", details), string.Join(" / ", first));
    }

    private void Use_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not Candidate c) return;
        Chosen = LrclibProvider.FromEntry(c.Entry);
        DialogResult = true;
    }
}
