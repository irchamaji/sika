import CryptoKit
import Foundation
import Testing
@testable import SikaCore

/// 16 kHz mono tone(s), deterministic.
func tone(_ freqs: [Double], seconds: Double, amplitude: Double = 8000) -> [Int16] {
    let n = Int(seconds * 16_000)
    return (0..<n).map { i in
        let t = Double(i) / 16_000
        let v = freqs.reduce(0.0) { $0 + sin(2 * .pi * $1 * t) } / Double(freqs.count)
        return Int16(clamping: Int(v * amplitude))
    }
}

/// A deterministic "music-like" signal: a few tones that change every 0.5 s.
func melody(seconds: Double) -> [Int16] {
    let notes: [[Double]] = [[440, 880], [523, 1046, 2093], [659, 1318], [784, 3136], [392, 1568, 4000]]
    var out: [Int16] = []
    var k = 0
    while Double(out.count) / 16_000 < seconds {
        out += tone(notes[k % notes.count], seconds: 0.5)
        k += 1
    }
    return Array(out.prefix(Int(seconds * 16_000)))
}

@Suite struct SignatureTests {
    @Test func crc32KnownVector() {
        #expect(CRC32.checksum(Data("123456789".utf8)) == 0xCBF4_3926)
    }

    @Test func silenceHasNoPeaks() {
        let sig = ShazamSignatureGenerator.signature(from: [Int16](repeating: 0, count: 16_000 * 4))
        #expect(sig.peakCount == 0)
        #expect(sig.durationSeconds == 4)
    }

    @Test func steadyToneHasNoPeaks() {
        // Shazam keeps only peaks that stand out in time; a constant tone has none after the onset.
        let sig = ShazamSignatureGenerator.signature(from: [Int16](repeating: 0, count: 16_000) + tone([1000], seconds: 5))
        #expect((sig.peaks[.hz520_1450]?.count ?? 0) <= 3)
    }

    @Test func pluckedNotesProducePeaksAtTheirFrequency() {
        // Decaying 1 kHz "plucks" every second, like real notes: the onset stands out in time.
        let pluck: [Int16] = (0..<16_000).map { i in
            let t = Double(i) / 16_000
            return Int16(clamping: Int(sin(2 * .pi * 1000 * t) * 12_000 * exp(-t / 0.12)))
        }
        let samples = (0..<6).flatMap { _ in pluck }
        let sig = ShazamSignatureGenerator.signature(from: samples)
        let peaks = sig.peaks[.hz520_1450] ?? []
        #expect(!peaks.isEmpty)
        for p in peaks { #expect(abs(p.frequencyHz - 1000) < 15) }
        #expect(sig.peaks[.hz3500_5500] == nil)
    }

    @Test func encodingHasValidHeaderAndCRC() {
        let sig = ShazamSignatureGenerator.signature(from: melody(seconds: 6))
        let data = sig.encode()
        func u32(_ at: Int) -> UInt32 { data.subdata(in: at..<(at + 4)).withUnsafeBytes { $0.loadUnaligned(as: UInt32.self) } }
        #expect(u32(0) == 0xCAFE_2580)
        #expect(u32(12) == 0x9411_9C00)
        #expect(u32(28) == 3 << 27)                        // 16 kHz
        #expect(Int(u32(8)) == data.count - 48)            // size minus header
        #expect(u32(4) == CRC32.checksum(data.subdata(in: 8..<data.count)))
        #expect(u32(48) == 0x4000_0000)
        #expect(sig.dataURI().hasPrefix("data:audio/vnd.shazam.sig;base64,"))
    }

    @Test func encodingIsDeterministic() {
        let a = ShazamSignatureGenerator.signature(from: melody(seconds: 6)).encode()
        let b = ShazamSignatureGenerator.signature(from: melody(seconds: 6)).encode()
        #expect(a == b)
    }

    /// Golden value: guards against accidental changes to the fingerprint algorithm,
    /// which would silently break matching. Update only on purpose, after re-verifying
    /// real matches (`sika-cli recognize`).
    @Test func encodingMatchesGolden() {
        let data = ShazamSignatureGenerator.signature(from: melody(seconds: 6)).encode()
        let hex = SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
        #expect(hex == SignatureGolden.melody6s, "signature bytes changed: \(hex)")
    }
}

enum SignatureGolden {
    static let melody6s = "eb35ee66f36c70db46fd123a19da720ae69abea9fc8d364470e05e930219a3ed"
}
