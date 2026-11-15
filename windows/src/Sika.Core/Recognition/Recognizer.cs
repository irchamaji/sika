namespace Sika.Core.Recognition;

/// <summary>A song recognised from a short audio clip.</summary>
/// <param name="Id">Stable id: the Shazam track key, or "yt:&lt;videoId&gt;" for a song Pear Desktop reports.</param>
/// <param name="Offset">Position in the song (seconds) where the clip <em>started</em>.</param>
/// <param name="Duration">Length of the song in seconds, when the source knows it (a music player does; Shazam doesn't).
/// Helps pick the lyrics timed for this version of the song.</param>
public sealed record RecognizedTrack(
    string Id, string Title, string Artist, string? Album, string? Isrc, string? ArtworkUrl, double Offset, double? Duration = null);

/// <summary>Result of one recognition request.</summary>
public abstract record RecognitionResult
{
    public sealed record Match(RecognizedTrack Track) : RecognitionResult;

    /// <summary>The service was reached but found nothing. <c>RetryAfter</c> (seconds) is the service's hint, if any.</summary>
    public sealed record NoMatch(double? RetryAfter) : RecognitionResult;
}

/// <summary>Identifies songs from 16 kHz mono PCM clips (3–12 s).</summary>
public interface IRecognizer
{
    Task<RecognitionResult> RecognizeAsync(short[] samples16k, CancellationToken ct = default);
}
