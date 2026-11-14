import Foundation

/// A music app that tells Sika what it plays and exactly where, so no audio recognition is needed while it plays.
public protocol PlayerLink: AnyObject, Sendable {
    var label: String { get }
    /// Starts connecting in the background (and keeps reconnecting).
    func start()
    func stop()
    func snapshot(at now: Date) -> PlayerSnapshot
}

public enum PlayerLinkStatus: String, Sendable {
    /// Not connected yet.
    case connecting
    /// The app isn't running, or its API server is off.
    case notRunning
    /// The app is showing its "allow Sika?" dialog.
    case waitingForApproval
    /// The user said no in that dialog. Sika stops asking until listening restarts.
    case denied
    /// Connected, but the app doesn't send the song position (Pear Desktop: the API server was turned on
    /// while it was running, and it needs one restart).
    case needsRestart
    case connected
}

/// The song a player reports.
public struct PlayerSong: Sendable, Equatable {
    /// Stable id, prefixed with the player ("yt:<videoId>"). Used for per-song offsets and the lyrics cache.
    public let id: String
    public let title: String
    public let artist: String
    public let album: String?
    /// Length in seconds, when known.
    public let duration: Double?
    public let artworkURL: URL?

    public init(id: String, title: String, artist: String, album: String? = nil, duration: Double? = nil,
                artworkURL: URL? = nil) {
        self.id = id; self.title = title; self.artist = artist; self.album = album
        self.duration = duration; self.artworkURL = artworkURL
    }

    public var track: RecognizedTrack {
        RecognizedTrack(id: id, title: title, artist: artist, album: album, isrc: nil, artworkURL: artworkURL,
                        offset: 0, duration: duration)
    }
}

public struct PlayerSnapshot: Sendable, Equatable {
    public var status: PlayerLinkStatus
    public var song: PlayerSong?
    public var isPlaying: Bool
    /// nil right after a song change, until the player first reports where it is.
    public var position: Double?

    public init(status: PlayerLinkStatus, song: PlayerSong? = nil, isPlaying: Bool = false, position: Double? = nil) {
        self.status = status; self.song = song; self.isPlaying = isPlaying; self.position = position
    }

    /// The player knows the song and where it is: follow it instead of recognising audio.
    public var canLead: Bool { status == .connected && song != nil }
}
