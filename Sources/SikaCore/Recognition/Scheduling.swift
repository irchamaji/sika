import Foundation

/// Decides *when* to send the next recognition request. Pure value type (unit-tested with explicit dates).
public struct RecognitionScheduler: Sendable, Equatable {
    public struct Config: Sendable, Equatable {
        public var trackingInterval: TimeInterval = 10   // steady state while a song is known
        public var searchInterval: TimeInterval = 4      // nothing identified yet
        public var confirmInterval: TimeInterval = 3     // a different song was heard once; confirm quickly
        public var earlyInterval: TimeInterval = 5       // first `earlyWindow` seconds after a song is identified
        public var earlyWindow: TimeInterval = 20
        public var minClipSeconds: Double = 4
        public var backoffBase: TimeInterval = 2         // after errors: 2, 4, 8, … s
        public var backoffMax: TimeInterval = 60
        public init() {}
    }

    public enum Phase: Sendable, Equatable {
        case searching                                   // no current song
        case tracking(since: Date)                       // current song identified at `since`
        case confirming                                  // current song + a pending different candidate
    }

    public var config: Config            // may be changed while running (e.g. interval setting)
    public private(set) var lastAttempt: Date = .distantPast
    public private(set) var notBefore: Date = .distantPast   // service hint or error backoff
    public private(set) var consecutiveErrors = 0

    public init(config: Config = Config()) { self.config = config }

    public func interval(for phase: Phase, now: Date) -> TimeInterval {
        switch phase {
        case .searching: return config.searchInterval
        case .confirming: return config.confirmInterval
        case .tracking(let since):
            return now.timeIntervalSince(since) < config.earlyWindow ? config.earlyInterval : config.trackingInterval
        }
    }

    /// Should a request go out now?
    /// - `forced`: user asked to re-identify (still respects backoff and the minimum clip length).
    public func shouldAttempt(now: Date, phase: Phase, silent: Bool, audibleSeconds: Double, forced: Bool) -> Bool {
        guard !silent, audibleSeconds >= config.minClipSeconds, now >= notBefore else { return false }
        return forced || now.timeIntervalSince(lastAttempt) >= interval(for: phase, now: now)
    }

    public mutating func didAttempt(at now: Date) { lastAttempt = now }

    /// Sound resumed after silence: allow an immediate attempt (new song or a seek).
    public mutating func soundResumed() { lastAttempt = .distantPast }

    public mutating func didSucceed(retryAfter: TimeInterval?, now: Date) {
        consecutiveErrors = 0
        notBefore = retryAfter.map { now.addingTimeInterval(min($0, config.backoffMax)) } ?? .distantPast
    }

    /// Network/HTTP failure. Returns the delay applied.
    @discardableResult
    public mutating func didFail(now: Date) -> TimeInterval {
        consecutiveErrors += 1
        let delay = min(config.backoffBase * pow(2, Double(consecutiveErrors - 1)), config.backoffMax)
        notBefore = now.addingTimeInterval(delay)
        return delay
    }
}

/// Decides what a match means for the current song. Pure value type.
///
/// Rules:
/// - No current song, or the clip started right after a silence → accept a new song at once.
/// - Otherwise a *different* song must be heard twice in a row before switching
///   (protects against one-off mis-matches, talking over music, etc.).
public struct TrackSwitcher: Sendable, Equatable {
    public enum Decision: Sendable, Equatable {
        case sameTrack                    // matches the current song (use it to resync the clock)
        case switchTo(RecognizedTrack)    // new current song
        case pending(RecognizedTrack)     // heard once; waiting for confirmation
    }

    public private(set) var currentID: String?
    public private(set) var candidate: RecognizedTrack?

    public init() {}

    public var isConfirming: Bool { candidate != nil }

    public mutating func decide(_ match: RecognizedTrack, freshAfterSilence: Bool) -> Decision {
        if match.id == currentID {
            candidate = nil
            return .sameTrack
        }
        if currentID == nil || freshAfterSilence || candidate?.id == match.id {
            currentID = match.id
            candidate = nil
            return .switchTo(match)
        }
        candidate = match
        return .pending(match)
    }

    /// A no-match drops a pending candidate (it wasn't confirmed).
    public mutating func noMatch() { candidate = nil }

    public mutating func reset() { currentID = nil; candidate = nil }
}
