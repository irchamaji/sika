import AVFoundation
import Foundation
import Testing
@testable import SikaCore

@Suite struct PlaybackClockTests {
    let t0 = Date(timeIntervalSince1970: 1000)

    @Test func runsInRealTime() {
        var c = PlaybackClock()
        c.set(10, at: t0)
        #expect(c.position(at: t0.addingTimeInterval(2.5)) == 12.5)
    }

    @Test func pauseFreezesAndResumeContinues() {
        var c = PlaybackClock()
        c.set(10, at: t0)
        c.pause(at: t0.addingTimeInterval(3))                     // 13
        #expect(c.position(at: t0.addingTimeInterval(60)) == 13)
        c.resume(at: t0.addingTimeInterval(60))
        #expect(c.position(at: t0.addingTimeInterval(62)) == 15)
    }

    @Test func doublePauseAndResumeAreNoOps() {
        var c = PlaybackClock()
        c.set(0, at: t0)
        c.pause(at: t0.addingTimeInterval(1))
        c.pause(at: t0.addingTimeInterval(5))
        #expect(c.position() == 1)
        c.resume(at: t0.addingTimeInterval(10))
        c.resume(at: t0.addingTimeInterval(20))
        #expect(c.position(at: t0.addingTimeInterval(11)) == 2)
    }
}

@Suite struct AudioRingTests {
    @Test func latestReturnsNewestInOrderAcrossWrap() {
        let ring = AudioRing(seconds: 1)                           // 16 000 samples
        ring.append((0..<10_000).map { Int16($0 % 30_000) })
        ring.append((10_000..<20_000).map { Int16($0 % 30_000) }) // wraps
        let last = ring.latest(seconds: 0.25)                      // 4 000 samples
        #expect(last.count == 4_000)
        #expect(last.first == 16_000)
        #expect(last.last == 19_999)
    }

    @Test func latestIsShorterWhenNotFilled() {
        let ring = AudioRing(seconds: 10)
        ring.append([Int16](repeating: 1, count: 8_000))
        #expect(ring.latest(seconds: 5).count == 8_000)
    }

    @Test func silenceNeedsHoldTime() {
        let ring = AudioRing(seconds: 2, silenceThresholdDB: -50, silenceHold: 1.5)
        let t = Date(timeIntervalSince1970: 0)
        #expect(ring.isSilent(at: t))                              // nothing yet
        ring.append(tone([440], seconds: 0.1), at: t)
        #expect(!ring.isSilent(at: t))
        ring.append([Int16](repeating: 0, count: 1_600), at: t.addingTimeInterval(1))
        #expect(!ring.isSilent(at: t.addingTimeInterval(2)))       // quiet for 1.0 s
        #expect(ring.isSilent(at: t.addingTimeInterval(2.6)))      // quiet for 1.6 s
        #expect(ring.quietStartedAt == t.addingTimeInterval(1))
        ring.append(tone([440], seconds: 0.1), at: t.addingTimeInterval(3))
        #expect(!ring.isSilent(at: t.addingTimeInterval(3)))
    }

    @Test func audibleSecondsCountsSamplesNotWallClock() {
        let ring = AudioRing(seconds: 12, silenceThresholdDB: -50, silenceHold: 1.5)
        let t = Date(timeIntervalSince1970: 0)
        ring.append(tone([440], seconds: 5), at: t)                // 5 s delivered at once
        #expect(abs(ring.audibleSeconds(at: t) - 5) < 0.001)
        ring.append([Int16](repeating: 0, count: 1_600), at: t.addingTimeInterval(1))
        #expect(ring.audibleSeconds(at: t.addingTimeInterval(1.2)) > 5)   // short gap keeps the run
        #expect(ring.audibleSeconds(at: t.addingTimeInterval(3)) == 0)    // real silence
        ring.append(tone([440], seconds: 2), at: t.addingTimeInterval(4)) // new run
        #expect(abs(ring.audibleSeconds(at: t.addingTimeInterval(4)) - 2) < 0.001)
    }

    @Test func levels() {
        #expect(AudioRing.levelDB([Int16](repeating: 0, count: 100)) == -120)
        let full = AudioRing.levelDB([Int16](repeating: 32_767, count: 100))
        #expect(abs(full) < 0.01)
        let sine = AudioRing.levelDB(tone([1000], seconds: 0.5, amplitude: 16_384))
        #expect(abs(sine - (-9.03)) < 0.2)                         // −6 dB amplitude, −3 dB sine RMS
    }
}

// MARK: - Engine integration with fakes

final class FakeSource: AudioSource {
    var label: String { "fake" }
    var input: AudioInput = .systemAudio
    private var handler: ((AVAudioPCMBuffer) -> Void)?
    func start(handler: @escaping (AVAudioPCMBuffer) -> Void) throws { self.handler = handler }
    func stop() {}

    func push(_ samples: [Int16]) {
        let fmt = To16kMono.outFormat
        let buf = AVAudioPCMBuffer(pcmFormat: fmt, frameCapacity: AVAudioFrameCount(samples.count))!
        buf.frameLength = AVAudioFrameCount(samples.count)
        samples.withUnsafeBufferPointer { buf.int16ChannelData![0].update(from: $0.baseAddress!, count: samples.count) }
        handler?(buf)
    }

    /// Delivers a buffer in another format (a microphone at 48 kHz stereo float, say).
    func push(_ buffer: AVAudioPCMBuffer) { handler?(buffer) }
}

struct FakeRecognizer: Recognizer {
    let track: RecognizedTrack
    func recognize(samples16k: [Int16]) async throws -> RecognitionResult { .match(track) }
}

struct FakeLyrics: LyricsProvider {
    func lyrics(for track: RecognizedTrack) async throws -> Lyrics? {
        Lyrics(source: "fake", lines: LRCParser.parse("[00:00]intro\n[00:12]first\n[00:30]second"), plain: nil)
    }
}

@Suite struct EngineTests {
    func waitUntil(_ timeout: TimeInterval, _ cond: () -> Bool) async -> Bool {
        let end = Date().addingTimeInterval(timeout)
        while Date() < end {
            if cond() { return true }
            try? await Task.sleep(nanoseconds: 50_000_000)
        }
        return cond()
    }

    @Test func identifiesLoadsLyricsTracksAndPausesOnSilence() async throws {
        let source = FakeSource()
        let track = RecognizedTrack(id: "k1", title: "Song", artist: "Artist", album: nil, isrc: nil,
                                    artworkURL: nil, offset: 10)
        var opts = NowPlayingEngine.Options()
        opts.minClipSeconds = 0.2
        let engine = NowPlayingEngine(source: source, recognizer: FakeRecognizer(track: track),
                                      lyrics: FakeLyrics(), options: opts)
        try engine.start()
        source.push(melody(seconds: 5))      // 5 s clip → offset 10 + 5 = position 15

        #expect(await waitUntil(3) { engine.snapshot.lyrics != nil })
        let s = engine.snapshot
        #expect(s.status == .tracking)
        #expect(s.track == track)
        #expect(abs(s.position - 15) < 1.0)
        #expect(await waitUntil(1) { engine.snapshot.currentLine?.text == "first" })

        // Silence for longer than the 1.5 s hold → paused, clock frozen.
        source.push([Int16](repeating: 0, count: 1_600))
        #expect(await waitUntil(3) { engine.snapshot.status == .paused })
        let frozen = engine.snapshot.position
        try await Task.sleep(nanoseconds: 300_000_000)
        #expect(engine.snapshot.position == frozen)
        engine.stop()
    }
}
