import Foundation
import Accelerate

/// Shazam audio fingerprint ("signature"), re-implemented in Swift.
///
/// Follows the algorithm reverse-engineered by the SongRec project
/// (https://github.com/marin-m/SongRec). Input must be 16 kHz mono signed 16-bit PCM.
/// Shazam accepts signatures of roughly 3–12 seconds.
struct ShazamSignature {
    struct Peak {
        let fftPassNumber: Int
        let magnitude: Int
        let correctedBin: Int
    }

    /// Frequency band ids used in the binary format.
    enum Band: Int, CaseIterable {
        case hz250_520 = 0, hz520_1450 = 1, hz1450_3500 = 2, hz3500_5500 = 3
    }

    static let sampleRate = 16_000
    var numberOfSamples = 0
    var peaks: [Band: [Peak]] = [:]

    var durationSeconds: Double { Double(numberOfSamples) / Double(Self.sampleRate) }

    // MARK: Binary encoding

    func encode() -> Data {
        var contents = Data()
        for band in Band.allCases {
            guard let bandPeaks = peaks[band], !bandPeaks.isEmpty else { continue }
            var peaksBuf = Data()
            var pass = 0
            for p in bandPeaks {
                precondition(p.fftPassNumber >= pass)
                if p.fftPassNumber - pass >= 255 {
                    peaksBuf.append(0xFF)
                    peaksBuf.appendLE(UInt32(p.fftPassNumber))
                    pass = p.fftPassNumber
                }
                peaksBuf.append(UInt8(p.fftPassNumber - pass))
                peaksBuf.appendLE(UInt16(clamping: p.magnitude))
                peaksBuf.appendLE(UInt16(clamping: p.correctedBin))
                pass = p.fftPassNumber
            }
            contents.appendLE(UInt32(0x6003_0040 + band.rawValue))
            contents.appendLE(UInt32(peaksBuf.count))
            contents.append(peaksBuf)
            let pad = (4 - peaksBuf.count % 4) % 4
            contents.append(Data(repeating: 0, count: pad))
        }

        // 48-byte header
        var header = Data()
        header.appendLE(UInt32(0xCAFE_2580))                 // magic1
        header.appendLE(UInt32(0))                           // crc32 placeholder
        header.appendLE(UInt32(contents.count + 8))          // size minus header
        header.appendLE(UInt32(0x9411_9C00))                 // magic2
        header.appendLE(UInt32(0)); header.appendLE(UInt32(0)); header.appendLE(UInt32(0))
        header.appendLE(UInt32(3) << 27)                     // sample-rate id (16 kHz = 3)
        header.appendLE(UInt32(0)); header.appendLE(UInt32(0))
        header.appendLE(UInt32(Double(numberOfSamples) + Double(Self.sampleRate) * 0.24))
        header.appendLE(UInt32((15 << 19) + 0x40000))       // fixed value

        var message = header
        message.appendLE(UInt32(0x4000_0000))
        message.appendLE(UInt32(contents.count + 8))
        message.append(contents)

        let crc = CRC32.checksum(message.subdata(in: 8..<message.count))
        message.replaceSubrange(4..<8, with: withUnsafeBytes(of: crc.littleEndian) { Data($0) })
        return message
    }

    func dataURI() -> String {
        "data:audio/vnd.shazam.sig;base64," + encode().base64EncodedString()
    }
}

/// Turns 16 kHz mono Int16 samples into a `ShazamSignature`.
final class ShazamSignatureGenerator {
    private static let fftSize = 2048
    private static let bins = 1025          // fftSize / 2 + 1
    private static let ringSize = 256

    private var samplesRing = [Double](repeating: 0, count: fftSize)
    private var samplesPos = 0

    private var fftOutputs: [[Double]]
    private var fftPos = 0
    private var spreadOutputs: [[Double]]
    private var spreadPos = 0
    private var spreadWritten = 0

    private let window: [Double]
    private let fftSetup: FFTSetupD
    private let log2n = vDSP_Length(11)

    private(set) var signature = ShazamSignature()

    init() {
        fftOutputs = Array(repeating: [Double](repeating: 0, count: Self.bins), count: Self.ringSize)
        spreadOutputs = fftOutputs
        // numpy: np.hanning(2050)[1:-1]
        let m = 2050.0
        window = (1...Self.fftSize).map { n in 0.5 - 0.5 * cos(2 * Double.pi * Double(n) / (m - 1)) }
        fftSetup = vDSP_create_fftsetupD(log2n, FFTRadix(kFFTRadix2))!
    }

    deinit { vDSP_destroy_fftsetupD(fftSetup) }

    /// Feed samples; processed in chunks of 128.
    func process(_ samples: [Int16]) {
        var i = 0
        while i + 128 <= samples.count {
            let chunk = samples[i..<(i + 128)]
            signature.numberOfSamples += 128
            doFFT(chunk)
            doPeakSpreading()
            spreadWritten += 1
            if spreadWritten >= 46 { doPeakRecognition() }
            i += 128
        }
    }

    // MARK: - Steps

    private func doFFT(_ chunk: ArraySlice<Int16>) {
        for s in chunk {
            samplesRing[samplesPos] = Double(s)
            samplesPos = (samplesPos + 1) % Self.fftSize
        }
        // Oldest-first excerpt, windowed.
        var excerpt = [Double](repeating: 0, count: Self.fftSize)
        for k in 0..<Self.fftSize {
            excerpt[k] = samplesRing[(samplesPos + k) % Self.fftSize] * window[k]
        }

        // Real FFT via vDSP (output scaled by 2 vs numpy's rfft).
        let half = Self.fftSize / 2
        var real = [Double](repeating: 0, count: half)
        var imag = [Double](repeating: 0, count: half)
        var out = [Double](repeating: 0, count: Self.bins)
        real.withUnsafeMutableBufferPointer { rp in
            imag.withUnsafeMutableBufferPointer { ip in
                var split = DSPDoubleSplitComplex(realp: rp.baseAddress!, imagp: ip.baseAddress!)
                excerpt.withUnsafeBufferPointer { ep in
                    ep.baseAddress!.withMemoryRebound(to: DSPDoubleComplex.self, capacity: half) {
                        vDSP_ctozD($0, 2, &split, 1, vDSP_Length(half))
                    }
                }
                vDSP_fft_zripD(fftSetup, &split, 1, log2n, FFTDirection(FFT_FORWARD))
                let scale = 1.0 / Double(1 << 17)
                // DC and Nyquist are packed into element 0.
                let dc = rp[0] / 2, nyq = ip[0] / 2
                out[0] = max(dc * dc * scale, 1e-10)
                out[half] = max(nyq * nyq * scale, 1e-10)
                for k in 1..<half {
                    let re = rp[k] / 2, im = ip[k] / 2
                    out[k] = max((re * re + im * im) * scale, 1e-10)
                }
            }
        }
        fftOutputs[fftPos] = out
        fftPos = (fftPos + 1) % Self.ringSize
    }

    private func doPeakSpreading() {
        var spread = fftOutputs[(fftPos - 1 + Self.ringSize) % Self.ringSize]
        for position in 0..<Self.bins {
            // Frequency-domain spreading
            if position < 1023 {
                spread[position] = max(spread[position], spread[position + 1], spread[position + 2])
            }
            // Time-domain spreading into earlier spread FFTs
            var maxValue = spread[position]
            for former in [-1, -3, -6] {
                let idx = ((spreadPos + former) % Self.ringSize + Self.ringSize) % Self.ringSize
                maxValue = max(spreadOutputs[idx][position], maxValue)
                spreadOutputs[idx][position] = maxValue
            }
        }
        spreadOutputs[spreadPos] = spread
        spreadPos = (spreadPos + 1) % Self.ringSize
    }

    private static let neighborOffsets = [-10, -7, -4, -3, 1, 2, 5, 8]
    private static let otherOffsets = [-53, -45] + Array(stride(from: 165, to: 201, by: 7)) + Array(stride(from: 214, to: 250, by: 7))

    private func doPeakRecognition() {
        let r = Self.ringSize
        let fft46 = fftOutputs[((fftPos - 46) % r + r) % r]
        let spread49 = spreadOutputs[((spreadPos - 49) % r + r) % r]

        for bin in 10..<1015 {
            let v = fft46[bin]
            guard v >= 1.0 / 64, v >= spread49[bin - 1] else { continue }

            var maxNeighbor = 0.0
            for off in Self.neighborOffsets { maxNeighbor = max(spread49[bin + off], maxNeighbor) }
            guard v > maxNeighbor else { continue }

            var maxOther = maxNeighbor
            for off in Self.otherOffsets {
                let idx = ((spreadPos + off) % r + r) % r
                maxOther = max(spreadOutputs[idx][bin - 1], maxOther)
            }
            guard v > maxOther else { continue }

            let fftNumber = spreadWritten - 46
            let mag = log(max(1.0 / 64, v)) * 1477.3 + 6144
            let before = log(max(1.0 / 64, fft46[bin - 1])) * 1477.3 + 6144
            let after = log(max(1.0 / 64, fft46[bin + 1])) * 1477.3 + 6144
            let variation1 = mag * 2 - before - after
            let variation2 = (after - before) * 32 / variation1
            let correctedBin = Double(bin) * 64 + variation2
            let hz = correctedBin * (16000.0 / 2 / 1024 / 64)

            let band: ShazamSignature.Band
            switch hz {
            case ..<250: continue
            case ..<520: band = .hz250_520
            case ..<1450: band = .hz520_1450
            case ..<3500: band = .hz1450_3500
            case ...5500: band = .hz3500_5500
            default: continue
            }
            signature.peaks[band, default: []].append(
                .init(fftPassNumber: fftNumber, magnitude: Int(mag), correctedBin: Int(correctedBin)))
        }
    }

    /// Convenience: one-shot signature from samples.
    static func signature(from samples: [Int16]) -> ShazamSignature {
        let g = ShazamSignatureGenerator()
        g.process(samples)
        return g.signature
    }
}

// MARK: - Helpers

extension Data {
    mutating func appendLE<T: FixedWidthInteger>(_ v: T) {
        Swift.withUnsafeBytes(of: v.littleEndian) { append(contentsOf: $0) }
    }
}

enum CRC32 {
    private static let table: [UInt32] = (0..<256).map { i -> UInt32 in
        var c = UInt32(i)
        for _ in 0..<8 { c = (c & 1) != 0 ? 0xEDB8_8320 ^ (c >> 1) : c >> 1 }
        return c
    }

    static func checksum(_ data: Data) -> UInt32 {
        var crc: UInt32 = 0xFFFF_FFFF
        for b in data { crc = table[Int((crc ^ UInt32(b)) & 0xFF)] ^ (crc >> 8) }
        return crc ^ 0xFFFF_FFFF
    }
}
