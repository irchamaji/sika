using Sika.Core.Recognition;

namespace Sika.Core.Player;

/// <summary>A music app that tells Sika what it plays and exactly where, so no audio recognition is needed while it
/// plays (port of PlayerLink.swift).</summary>
public interface IPlayerLink
{
    string Label { get; }
    /// <summary>Starts connecting in the background (and keeps reconnecting).</summary>
    void Start();
    void Stop();
    PlayerSnapshot Snapshot(DateTime now);
}

public enum PlayerLinkStatus
{
    /// <summary>Not connected yet.</summary>
    Connecting,
    /// <summary>The app isn't running, or its API server is off.</summary>
    NotRunning,
    /// <summary>The app is showing its "allow Sika?" dialog.</summary>
    WaitingForApproval,
    /// <summary>The user said no in that dialog. Sika stops asking until listening restarts.</summary>
    Denied,
    /// <summary>Connected, but the app doesn't send the song position (Pear Desktop: the API server was turned on
    /// while it was running, and it needs one restart).</summary>
    NeedsRestart,
    Connected,
}

/// <summary>The song a player reports.</summary>
/// <param name="Id">Stable id, prefixed with the player ("yt:&lt;videoId&gt;"). Used for per-song offsets and the lyrics cache.</param>
/// <param name="Duration">Length in seconds, when known.</param>
public sealed record PlayerSong(string Id, string Title, string Artist, string? Album = null, double? Duration = null,
                                string? ArtworkUrl = null)
{
    public RecognizedTrack Track => new(Id, Title, Artist, Album, null, ArtworkUrl, 0, Duration);
}

/// <param name="Position">Null right after a song change, until the player first reports where it is.</param>
public sealed record PlayerSnapshot(PlayerLinkStatus Status, PlayerSong? Song = null, bool IsPlaying = false, double? Position = null)
{
    /// <summary>The player knows the song and where it is: follow it instead of recognising audio.</summary>
    public bool CanLead => Status == PlayerLinkStatus.Connected && Song is not null;
}
