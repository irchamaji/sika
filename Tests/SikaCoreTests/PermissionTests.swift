import AVFoundation
import Foundation
import Testing
@testable import SikaCore

@Suite struct PermissionRuleTests {
    @Test func grantedNeverWarnsEvenAfterLongSilence() {
        // The reported bug: nothing playing for minutes → "can't hear your Mac" although allowed.
        #expect(!AudioCapturePermission.looksBlocked(.granted, silentFor: 3600, heardSound: false))
        #expect(!AudioCapturePermission.looksBlocked(.granted, silentFor: 3600, heardSound: true))
    }

    @Test func deniedWarnsQuickly() {
        #expect(!AudioCapturePermission.looksBlocked(.denied, silentFor: 1, heardSound: false))
        #expect(AudioCapturePermission.looksBlocked(.denied, silentFor: 3, heardSound: false))
    }

    @Test func unknownOnlyWarnsIfNothingWasEverHeard() {
        #expect(!AudioCapturePermission.looksBlocked(.unknown, silentFor: 59, heardSound: false))
        #expect(AudioCapturePermission.looksBlocked(.unknown, silentFor: 60, heardSound: false))
        #expect(!AudioCapturePermission.looksBlocked(.unknown, silentFor: 3600, heardSound: true))  // a song ended
    }

    @Test func realCheckAnswers() {
        // In the test runner the answer depends on the machine; it just mustn't crash or hang.
        _ = AudioCapturePermission.check()
    }
}

@Suite(.serialized) struct EnginePermissionTests {
    func engine(_ p: AudioCapturePermission, unknownAfter: TimeInterval = 0.3) -> (NowPlayingEngine, FakeSource) {
        var o = NowPlayingEngine.Options()
        o.tickInterval = 0.02
        o.permissionCheck = { p }
        o.blockedAfterDenied = 0.2
        o.blockedAfterUnknown = unknownAfter
        let src = FakeSource()
        return (NowPlayingEngine(source: src, recognizer: ScriptedRecognizer([.noMatch]), lyrics: StaticLyrics(), options: o), src)
    }

    func stays(_ seconds: Double, _ cond: () -> Bool) async -> Bool {
        let end = Date().addingTimeInterval(seconds)
        while Date() < end {
            if !cond() { return false }
            try? await Task.sleep(nanoseconds: 20_000_000)
        }
        return true
    }

    func becomes(_ seconds: Double, _ cond: () -> Bool) async -> Bool {
        let end = Date().addingTimeInterval(seconds)
        while Date() < end {
            if cond() { return true }
            try? await Task.sleep(nanoseconds: 20_000_000)
        }
        return cond()
    }

    @Test func grantedAndSilentIsNotBlocked() async throws {
        let (e, _) = engine(.granted)
        try e.start()                                        // no audio at all = Mac is silent
        #expect(await stays(0.8) { !e.snapshot.audioLooksBlocked })
        #expect(e.audioPermission == .granted)
        e.stop()
    }

    @Test func deniedAndSilentIsBlocked() async throws {
        let (e, _) = engine(.denied)
        try e.start()
        #expect(await becomes(2) { e.snapshot.audioLooksBlocked })
        e.stop()
    }

    @Test func unknownAfterRealSoundIsNotBlocked() async throws {
        let (e, src) = engine(.unknown)
        try e.start()
        src.push(melody(seconds: 1))                         // something was heard…
        try await Task.sleep(nanoseconds: 100_000_000)
        src.push([Int16](repeating: 0, count: 16_000))      // …then the music stopped
        #expect(await stays(0.8) { !e.snapshot.audioLooksBlocked })
        e.stop()
    }

    @Test func unknownAndNeverHeardIsBlocked() async throws {
        let (e, _) = engine(.unknown)
        try e.start()
        #expect(await becomes(2) { e.snapshot.audioLooksBlocked })
        e.stop()
    }
}

@Suite(.serialized) struct MicrophoneInputTests {
    @Test func blockedWordingFollowsTheInput() {
        var s = NowPlaying()
        s.status = .searching
        s.audioLooksBlocked = true
        #expect(PanelContent.make(for: s)?.primary == "Sika can’t hear your Mac")
        s.input = .microphone
        let c = PanelContent.make(for: s)
        #expect(c?.primary == "Sika can’t hear the microphone")
        #expect(c?.secondary == "Allow Microphone access for Sika")
        #expect(c?.needsPermission == true)
    }

    @Test func permissionNames() {
        #expect(AudioInput.systemAudio.permissionName == "System Audio Recording")
        #expect(AudioInput.microphone.permissionName == "Microphone")
        _ = AudioCapturePermission.check(for: .microphone)   // mustn't crash or prompt
    }

    func engine(_ p: AudioCapturePermission) -> (NowPlayingEngine, FakeSource) {
        var o = NowPlayingEngine.Options()
        o.tickInterval = 0.02
        o.permissionCheck = { p }
        o.blockedAfterDenied = 0.2
        let src = FakeSource()
        src.input = .microphone
        return (NowPlayingEngine(source: src, recognizer: ScriptedRecognizer([.noMatch]), lyrics: StaticLyrics(), options: o), src)
    }

    @Test func snapshotSaysMicrophone() async throws {
        let (e, _) = engine(.granted)
        #expect(e.input == .microphone)
        try e.start()
        #expect(e.snapshot.input == .microphone)
        e.stop()
        #expect(e.snapshot.input == .microphone)            // still known after stopping
    }

    @Test func deniedMicrophoneIsBlocked() async throws {
        let (e, _) = engine(.denied)
        try e.start()
        let end = Date().addingTimeInterval(2)
        while Date() < end, !e.snapshot.audioLooksBlocked { try await Task.sleep(nanoseconds: 20_000_000) }
        #expect(e.snapshot.audioLooksBlocked)
        #expect(PanelContent.make(for: e.snapshot)?.primary == "Sika can’t hear the microphone")
        e.stop()
    }

    @Test func formatChangeMidStreamIsConverted() async throws {
        let (e, src) = engine(.granted)
        try e.start()
        src.push(melody(seconds: 0.5))                      // 16 kHz mono first…
        // …then the input switches to a 48 kHz stereo float device: a 1 kHz tone at about −9 dBFS.
        let fmt = AVAudioFormat(standardFormatWithSampleRate: 48_000, channels: 2)!
        let n = AVAudioFrameCount(48_000)
        let buf = AVAudioPCMBuffer(pcmFormat: fmt, frameCapacity: n)!
        buf.frameLength = n
        for ch in 0..<2 {
            for i in 0..<Int(n) { buf.floatChannelData![ch][i] = 0.5 * sin(2 * .pi * 1000 * Float(i) / 48_000) }
        }
        src.push(buf)
        #expect(e.snapshot.levelDB > -20)
        e.stop()
    }
}

/// "The Mac, else the microphone": system audio wins while audible, the microphone after 3 s of quiet.
@Suite(.serialized) struct FallbackSourceTests {
    let t0 = Date(timeIntervalSince1970: 1_000)

    @Test func arbiterPrefersTheMacWhileItIsAudible() {
        var a = InputArbiter()
        #expect(a.active(at: t0) == .microphone)                     // nothing heard from the Mac yet
        a.systemAudio(levelDB: -70, at: t0)
        #expect(a.active(at: t0) == .microphone)                     // quiet Mac doesn't count
        a.systemAudio(levelDB: -20, at: t0)
        #expect(a.active(at: t0) == .systemAudio)                    // switches back at once
        #expect(a.active(at: t0.addingTimeInterval(2.9)) == .systemAudio)
        #expect(a.active(at: t0.addingTimeInterval(3)) == .microphone)
    }

    final class TestClock: @unchecked Sendable {
        private let lock = NSLock()
        private var t: Date
        init(_ t: Date) { self.t = t }
        var now: Date { get { lock.withLock { t } } set { lock.withLock { t = newValue } } }
    }

    @Test func passesOnOneSourceAtATime() throws {
        let clock = TestClock(t0)
        let mac = FakeSource(), mic = FakeSource()
        mic.input = .microphone
        let src = FallbackAudioSource(primary: mac, fallback: mic, now: { clock.now })
        var out: [Double] = []                                          // level of each delivered chunk
        try src.start { buf in
            let n = Int(buf.frameLength)
            out.append(AudioRing.levelDB(Array(UnsafeBufferPointer(start: buf.int16ChannelData![0], count: n))))
        }
        let loud = melody(seconds: 0.2)

        mac.push(loud)                                                  // the Mac plays → passed on
        mic.push(loud)                                                  // the room → ignored meanwhile
        #expect(out.count == 1 && out[0] > -50)
        #expect(src.input == .systemAudio)

        clock.now = t0.addingTimeInterval(4)                            // the Mac has been quiet for 4 s
        mac.push([Int16](repeating: 0, count: 3_200))
        #expect(src.input == .microphone)
        #expect(out.count == 2 && out[1] <= -119)                       // mic silent so far → digital silence
        mic.push(loud)
        #expect(out.count == 3 && out[2] > -50)                         // the room is passed on now
        mac.push([Int16](repeating: 0, count: 3_200))
        #expect(out.count == 3)                                         // the mic delivers, so no filler

        mac.push(loud)                                                  // the Mac plays again → back at once
        #expect(src.input == .systemAudio)
        #expect(out.count == 4 && out[3] > -50)
        src.stop()
    }

    @Test func engineFollowsTheInputInUse() async throws {
        var o = NowPlayingEngine.Options()
        o.tickInterval = 0.02
        o.permissionCheck = { .granted }
        let src = FakeSource()
        let e = NowPlayingEngine(source: src, recognizer: ScriptedRecognizer([.noMatch]), lyrics: StaticLyrics(), options: o)
        try e.start()
        #expect(e.snapshot.input == .systemAudio)
        src.input = .microphone
        let end = Date().addingTimeInterval(2)
        while Date() < end, e.snapshot.input != .microphone { try await Task.sleep(nanoseconds: 20_000_000) }
        #expect(e.snapshot.input == .microphone)
        e.stop()
    }
}
