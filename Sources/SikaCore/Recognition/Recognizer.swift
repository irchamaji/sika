import Foundation

/// A song recognised from a short audio clip.
public struct RecognizedTrack: Sendable, Equatable, Codable {
    /// Stable id: the Shazam track key, or "yt:<videoId>" for a song Pear Desktop reports.
    public let id: String
    public let title: String
    public let artist: String
    public let album: String?
    public let isrc: String?
    public let artworkURL: URL?
    /// Position in the song (seconds) where the clip *started*.
    public let offset: Double
    /// Length of the song in seconds, when the source knows it (a music player does; Shazam doesn't).
    /// Helps pick the lyrics timed for this version of the song.
    public let duration: Double?

    public init(id: String, title: String, artist: String, album: String?, isrc: String?,
                artworkURL: URL?, offset: Double, duration: Double? = nil) {
        self.id = id; self.title = title; self.artist = artist; self.album = album
        self.isrc = isrc; self.artworkURL = artworkURL; self.offset = offset; self.duration = duration
    }
}

public enum RecognitionResult: Sendable, Equatable {
    case match(RecognizedTrack)
    /// The service was reached but found nothing. `retryAfter` is the service's hint, if any.
    case noMatch(retryAfter: TimeInterval?)
}

/// Identifies songs from 16 kHz mono PCM clips (3–12 s).
/// The default is `ShazamRecognizer` (unofficial, free); official ShazamKit could implement this too.
public protocol Recognizer: Sendable {
    func recognize(samples16k: [Int16]) async throws -> RecognitionResult
}
