namespace Sika.Core.Playback;

/// <summary>
/// What the OS media controls say is playing (Windows: GlobalSystemMediaTransportControls, fed by Spotify, browsers,
/// media players…). Only a hint: Shazam still decides which song it is. The engine uses it to react to a song change
/// without waiting for the next re-match, and to keep the lyrics clock running through a very quiet passage.
/// </summary>
/// <param name="App">The app that owns the session (e.g. "chrome.exe", "Spotify.exe").</param>
public sealed record MediaHint(string App, string? Title, string? Artist, bool Playing)
{
    /// <summary>Identifies "the same thing playing": a different key means the app moved on to another item.</summary>
    public string Key => $"{App}\u001f{Title}\u001f{Artist}";

    public override string ToString() =>
        $"{App}: {(string.IsNullOrEmpty(Artist) ? "" : Artist + " — ")}{Title ?? "?"} ({(Playing ? "playing" : "not playing")})";
}
