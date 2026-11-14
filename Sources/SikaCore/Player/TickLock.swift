import Foundation

/// Song position from a music player that reports it in coarse ticks (e.g. Pear Desktop's whole seconds).
///
/// Each report says "the song was at least at `position` when this arrived": reports come late (the
/// player updates its progress bar about every 250 ms, then IPC and the socket add a little), never early.
/// So every report gives an upper bound on when the song was at 0, and the earliest of the recent ones is
/// the best estimate. Keeping only the last few lets a slow drift between the two clocks through.
/// A report far from the estimate is a seek (or a fresh start) and starts over. Pure value type.
public struct TickLock: Sendable, Equatable {
    /// Reports kept for the estimate. The player's 250 ms steps cycle every ~4 s, so 8 covers two cycles.
    public var window = 8
    /// A report this far from the estimate is a seek, not a late tick.
    public var seekThreshold: Double = 1.5

    /// When the song was at 0 s, one per recent report (`arrival - position`).
    private var zeros: [Date] = []
    public private(set) var isPlaying = false
    private var frozen: Double?

    public init() {}

    /// Best estimate of the song position, or nil before the first report.
    public func position(at now: Date = Date()) -> Double? {
        if !isPlaying { return frozen }
        guard let zero = zeros.min() else { return nil }
        return now.timeIntervalSince(zero)
    }

    /// The player says the song is at `position` (a tick, a seek or a play/pause report).
    public mutating func report(_ position: Double, at date: Date) {
        guard isPlaying else { frozen = position; return }
        if let est = self.position(at: date), abs(position - est) > seekThreshold { zeros.removeAll() }
        zeros.append(date.addingTimeInterval(-position))
        if zeros.count > window { zeros.removeFirst(zeros.count - window) }
    }

    /// Playing or paused. `position` is what the player said along with it, if it can be trusted
    /// (nil: keep the estimate, and let the next report correct it).
    public mutating func setPlaying(_ playing: Bool, position: Double?, at date: Date) {
        if playing == isPlaying {
            if let position { report(position, at: date) }
            return
        }
        if playing {
            // The player's number is rounded down; the frozen estimate is finer when they agree.
            let start = Self.pick(estimate: frozen, reported: position, threshold: seekThreshold)
            isPlaying = true
            zeros = start.map { [date.addingTimeInterval(-$0)] } ?? []
        } else {
            frozen = Self.pick(estimate: self.position(at: date), reported: position, threshold: seekThreshold)
            isPlaying = false
            zeros.removeAll()
        }
    }

    /// The estimate when it agrees with the report (it's finer), the report when they disagree (a seek).
    private static func pick(estimate: Double?, reported: Double?, threshold: Double) -> Double? {
        guard let reported else { return estimate }
        guard let estimate else { return reported }
        return abs(estimate - reported) <= threshold ? estimate : reported
    }

    /// A new song: nothing known until its first report.
    public mutating func newSong(playing: Bool) {
        zeros.removeAll()
        frozen = playing ? nil : 0
        isPlaying = playing
    }
}
