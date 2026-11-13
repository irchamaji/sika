import Foundation

/// Rolling buffer of the last N seconds of 16 kHz mono audio, with a silence detector.
/// Thread-safe: audio is appended from the capture queue, read from the engine.
public final class AudioRing: @unchecked Sendable {
    public static let sampleRate = 16_000

    private let lock = NSLock()
    private var buf: [Int16]
    private var writePos = 0
    private var filled = 0
    private let capacity: Int

    private var quietSince: Date?
    private var lastLevel: Double = -120
    private var totalWritten = 0
    /// `totalWritten` at the start of the current run of sound (after a real silence).
    private var soundRunStart: Int?

    public let silenceThresholdDB: Double
    public let silenceHold: TimeInterval

    public init(seconds: Double, silenceThresholdDB: Double = -50, silenceHold: TimeInterval = 1.5) {
        capacity = Int(seconds * Double(Self.sampleRate))
        buf = [Int16](repeating: 0, count: capacity)
        self.silenceThresholdDB = silenceThresholdDB
        self.silenceHold = silenceHold
    }

    /// RMS level of a chunk in dBFS (−120 for digital silence).
    public static func levelDB(_ samples: [Int16]) -> Double {
        guard !samples.isEmpty else { return -120 }
        var sum = 0.0
        for s in samples { let f = Double(s) / 32768; sum += f * f }
        return max(-120, 10 * log10(max(sum / Double(samples.count), 1e-12)))
    }

    public func append(_ samples: [Int16], at now: Date = Date()) {
        guard !samples.isEmpty else { return }
        let db = Self.levelDB(samples)
        lock.lock(); defer { lock.unlock() }
        if db > silenceThresholdDB {
            // A new run of sound starts after a real silence (or at the very beginning).
            let wasSilent = quietSince.map { now.timeIntervalSince($0) >= silenceHold } ?? (soundRunStart == nil)
            if wasSilent { soundRunStart = totalWritten }
            quietSince = nil
        } else if quietSince == nil {
            quietSince = now
        }
        for s in samples {
            buf[writePos] = s
            writePos = (writePos + 1) % capacity
        }
        filled = min(filled + samples.count, capacity)
        totalWritten += samples.count
        lastLevel = db
    }

    /// Seconds of audio captured since sound last resumed after silence (0 while silent).
    /// Counted in samples, not wall-clock time, so bursty delivery can't shorten clips.
    public func audibleSeconds(at now: Date = Date()) -> Double {
        lock.lock(); defer { lock.unlock() }
        if let q = quietSince, now.timeIntervalSince(q) >= silenceHold { return 0 }
        guard let start = soundRunStart else { return 0 }
        return Double(totalWritten - start) / Double(Self.sampleRate)
    }

    public var levelDB: Double { lock.lock(); defer { lock.unlock() }; return lastLevel }

    /// True once audio has stayed below the threshold for `silenceHold` (or nothing arrived yet).
    public func isSilent(at now: Date = Date()) -> Bool {
        lock.lock(); defer { lock.unlock() }
        guard let q = quietSince else { return filled == 0 }
        return now.timeIntervalSince(q) >= silenceHold
    }

    /// When the current quiet stretch started (≈ the moment playback paused).
    public var quietStartedAt: Date? { lock.lock(); defer { lock.unlock() }; return quietSince }

    /// Most recent `seconds` of audio (fewer if not enough yet), oldest first.
    public func latest(seconds: Double) -> [Int16] {
        lock.lock(); defer { lock.unlock() }
        let n = min(Int(seconds * Double(Self.sampleRate)), filled)
        var out = [Int16](repeating: 0, count: n)
        for i in 0..<n { out[i] = buf[(writePos - n + i + capacity) % capacity] }
        return out
    }
}
