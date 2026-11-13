import AVFoundation

/// Converts arbitrary PCM to the 16 kHz mono Int16 that the Shazam signature needs.
final class To16kMono {
    static let outFormat = AVAudioFormat(commonFormat: .pcmFormatInt16, sampleRate: 16_000, channels: 1, interleaved: true)!
    private let converter: AVAudioConverter
    let inFormat: AVAudioFormat

    init(from inFormat: AVAudioFormat) {
        self.inFormat = inFormat
        converter = AVAudioConverter(from: inFormat, to: Self.outFormat)!
        // Downmix all channels instead of taking only the first one.
        converter.downmix = true
    }

    func convert(_ buffer: AVAudioPCMBuffer) -> [Int16] {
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

    /// Read `[start, start+length)` seconds of an audio/video file.
    static func readFile(_ url: URL, start: Double, length: Double) throws -> [Int16] {
        let file = try AVAudioFile(forReading: url)
        let fmt = file.processingFormat
        file.framePosition = AVAudioFramePosition(start * fmt.sampleRate)
        let n = AVAudioFrameCount(length * fmt.sampleRate)
        guard let buf = AVAudioPCMBuffer(pcmFormat: fmt, frameCapacity: n) else { return [] }
        try file.read(into: buf, frameCount: n)
        return To16kMono(from: fmt).convert(buf)
    }
}
