import AVFoundation

/// Where Sika's audio comes from.
public enum AudioInput: String, Sendable {
    /// What the Mac itself plays (Core Audio process tap).
    case systemAudio
    /// What the microphone hears: music in the room, a café, a TV.
    case microphone

    /// The macOS privacy permission this input needs, as named in System Settings.
    public var permissionName: String { self == .systemAudio ? "System Audio Recording" : "Microphone" }
}

/// Something that delivers PCM buffers (the system-audio tap, the mic, or a test file).
public protocol AudioSource: AnyObject {
    var label: String { get }
    /// Which kind of input this is (decides the permission and the "can't hear" wording).
    var input: AudioInput { get }
    /// Starts capture. `handler` is called on a background queue.
    func start(handler: @escaping (AVAudioPCMBuffer) -> Void) throws
    func stop()
}

public extension AudioSource {
    var input: AudioInput { .systemAudio }
}

/// Converts arbitrary PCM to the 16 kHz mono Int16 that the Shazam signature needs.
public final class To16kMono {
    public static let outFormat = AVAudioFormat(commonFormat: .pcmFormatInt16, sampleRate: 16_000,
                                                channels: 1, interleaved: true)!
    private let converter: AVAudioConverter
    public let inFormat: AVAudioFormat

    public init(from inFormat: AVAudioFormat) {
        self.inFormat = inFormat
        converter = AVAudioConverter(from: inFormat, to: Self.outFormat)!
        converter.downmix = true   // mix all channels instead of taking only the first
    }

    /// Streaming-safe: the converter keeps resampler state between calls.
    public func convert(_ buffer: AVAudioPCMBuffer) -> [Int16] {
        let ratio = Self.outFormat.sampleRate / inFormat.sampleRate
        let cap = AVAudioFrameCount(Double(buffer.frameLength) * ratio) + 1024
        guard let out = AVAudioPCMBuffer(pcmFormat: Self.outFormat, frameCapacity: cap) else { return [] }
        var fed = false
        var error: NSError?
        let status = converter.convert(to: out, error: &error) { _, inputStatus in
            if fed { inputStatus.pointee = .noDataNow; return nil }
            fed = true
            inputStatus.pointee = .haveData
            return buffer
        }
        guard status != .error, let ch = out.int16ChannelData else { return [] }
        return Array(UnsafeBufferPointer(start: ch[0], count: Int(out.frameLength)))
    }

    /// Reads `[start, start+length)` seconds of an audio/video file as 16 kHz mono.
    public static func readFile(_ url: URL, start: Double, length: Double) throws -> [Int16] {
        let file = try AVAudioFile(forReading: url)
        let fmt = file.processingFormat
        file.framePosition = AVAudioFramePosition(start * fmt.sampleRate)
        let n = AVAudioFrameCount(length * fmt.sampleRate)
        guard let buf = AVAudioPCMBuffer(pcmFormat: fmt, frameCapacity: n) else { return [] }
        try file.read(into: buf, frameCount: n)
        return To16kMono(from: fmt).convert(buf)
    }
}
