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
