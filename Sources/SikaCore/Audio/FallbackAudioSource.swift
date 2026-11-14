import AVFoundation

/// Decides which input to use while both run: what the Mac plays wins whenever it is audible; the microphone
/// takes over once the Mac has been quiet for `hold` seconds. The hold is longer than the engine's silence
/// hold (1.5 s), so a switch to the microphone always comes after a short silence, which the engine treats
/// as a song boundary (pause, then a fresh match). Pure value type, unit-tested with explicit dates.
public struct InputArbiter: Sendable, Equatable {
    public var thresholdDB: Double
    public var hold: TimeInterval
    /// When the Mac was last audible.
    public private(set) var systemHeardAt: Date?

    public init(thresholdDB: Double = -50, hold: TimeInterval = 3) {
        self.thresholdDB = thresholdDB
        self.hold = hold
    }

    /// A chunk of system audio arrived with this level.
    public mutating func systemAudio(levelDB: Double, at now: Date) {
        if levelDB > thresholdDB { systemHeardAt = now }
    }

    public func active(at now: Date) -> AudioInput {
        guard let t = systemHeardAt, now.timeIntervalSince(t) < hold else { return .microphone }
        return .systemAudio
    }
}

/// Runs the system-audio tap and the microphone together and passes on one of them (see `InputArbiter`):
/// the Mac while it plays, otherwise the microphone. Delivers 16 kHz mono, so the engine sees one steady stream.
public final class FallbackAudioSource: AudioSource {
    public let primary: AudioSource
    public let fallback: AudioSource

    private let lock = NSLock()
    private var arbiter: InputArbiter
    private let now: @Sendable () -> Date
    private var lastActive: AudioInput?
    private var primaryConverter: To16kMono?
    private var fallbackConverter: To16kMono?
    private var fallbackDeliveredAt = Date.distantPast

    public var label: String { "\(primary.label), else \(fallback.label)" }
    /// The input in use right now.
    public var input: AudioInput { lock.withLock { arbiter.active(at: now()) } }

    public init(primary: AudioSource, fallback: AudioSource, arbiter: InputArbiter = InputArbiter(),
                now: @escaping @Sendable () -> Date = { Date() }) {
        self.primary = primary
        self.fallback = fallback
        self.arbiter = arbiter
        self.now = now
    }

    /// Starts both. One of them failing is logged and the other carries on; only both failing throws.
    public func start(handler: @escaping (AVAudioPCMBuffer) -> Void) throws {
        var firstError: Error?
        do {
            try primary.start { [weak self] in self?.receive($0, from: .systemAudio, handler) }
        } catch {
            Log.info("audio: \(primary.label) failed (\(error.localizedDescription)); microphone only")
            firstError = error
        }
        do {
            try fallback.start { [weak self] in self?.receive($0, from: .microphone, handler) }
        } catch {
            Log.info("audio: \(fallback.label) failed (\(error.localizedDescription)); system audio only")
            if let firstError { throw firstError }
        }
    }

    public func stop() {
        primary.stop()
        fallback.stop()
    }

    private func receive(_ buffer: AVAudioPCMBuffer, from source: AudioInput, _ handler: (AVAudioPCMBuffer) -> Void) {
        lock.lock(); defer { lock.unlock() }
        let samples: [Int16]
        let t = now()
        if source == .systemAudio {
            if primaryConverter?.inFormat != buffer.format { primaryConverter = To16kMono(from: buffer.format) }
            samples = primaryConverter!.convert(buffer)
            arbiter.systemAudio(levelDB: AudioRing.levelDB(samples), at: t)
        } else {
            if fallbackConverter?.inFormat != buffer.format { fallbackConverter = To16kMono(from: buffer.format) }
            samples = fallbackConverter!.convert(buffer)
            fallbackDeliveredAt = t
        }
        let active = arbiter.active(at: t)
        if active != lastActive {
            if lastActive != nil { Log.info("audio: now listening to \(active == .systemAudio ? "the Mac" : "the microphone")") }
            lastActive = active
        }
        guard !samples.isEmpty else { return }
        if active == source {
            handler(Self.buffer(samples))
        } else if active == .microphone, t.timeIntervalSince(fallbackDeliveredAt) > 0.5 {
            // The microphone delivers nothing (no permission yet, no device): keep the stream going with
            // digital silence, so the engine pauses and can show its "can't hear the microphone" hint.
            handler(Self.buffer([Int16](repeating: 0, count: samples.count)))
        }
    }

    private static func buffer(_ samples: [Int16]) -> AVAudioPCMBuffer {
        let buf = AVAudioPCMBuffer(pcmFormat: To16kMono.outFormat, frameCapacity: AVAudioFrameCount(samples.count))!
        buf.frameLength = AVAudioFrameCount(samples.count)
        samples.withUnsafeBufferPointer { buf.int16ChannelData![0].update(from: $0.baseAddress!, count: samples.count) }
        return buf
    }
}
