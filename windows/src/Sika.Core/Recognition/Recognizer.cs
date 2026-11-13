namespace Sika.Core.Recognition;

/// <summary>A song recognised from a short audio clip.</summary>
/// <param name="Id">Stable id from the recognition service (Shazam track key).</param>
/// <param name="Offset">Position in the song (seconds) where the clip <em>started</em>.</param>
public sealed record RecognizedTrack(
    string Id, string Title, string Artist, string? Album, string? Isrc, string? ArtworkUrl, double Offset);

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
