import Foundation

/// Song position estimated from recognition offsets. It runs in real time and freezes during silence.
public struct PlaybackClock: Sendable, Equatable {
    private var base: Double = 0
    private var baseDate = Date(timeIntervalSince1970: 0)
    public private(set) var running = false

    public init() {}

    public func position(at now: Date = Date()) -> Double {
        running ? base + now.timeIntervalSince(baseDate) : base
    }

    /// Position `pos` was true at `date`; keep running from there.
    public mutating func set(_ pos: Double, at date: Date) {
        base = pos; baseDate = date; running = true
    }

    /// Freeze at the position reached at `date`.
    public mutating func pause(at date: Date) {
        guard running else { return }
        base = position(at: date); running = false
    }

    public mutating func resume(at date: Date) {
        guard !running else { return }
        baseDate = date; running = true
    }
}
