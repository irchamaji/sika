import AVFoundation
import Foundation

/// Rolling buffer of the last N seconds of 16 kHz mono audio, plus a silence detector.
final class AudioRing: @unchecked Sendable {
    private let lock = NSLock()
    private var buf: [Int16]
    private var writePos = 0
    private var filled = 0
    private let capacity: Int

    // Silence detection
    private var quietSince: Date?
    private(set) var lastLoudAt = Date.distantPast
    private(set) var lastRMSdB: Double = -120
    let silenceThresholdDB: Double
    let silenceHold: TimeInterval

    init(seconds: Double, silenceThresholdDB: Double = -50, silenceHold: TimeInterval = 1.5) {
        capacity = Int(seconds * 16_000)
        buf = [Int16](repeating: 0, count: capacity)
        self.silenceThresholdDB = silenceThresholdDB
        self.silenceHold = silenceHold
    }

    func append(_ samples: [Int16]) {
        guard !samples.isEmpty else { return }
        var sum = 0.0
        for s in samples { let f = Double(s) / 32768; sum += f * f }
        let db = 10 * log10(max(sum / Double(samples.count), 1e-12))
        lock.lock(); defer { lock.unlock() }
        for s in samples {
            buf[writePos] = s
            writePos = (writePos + 1) % capacity
        }
        filled = min(filled + samples.count, capacity)
        lastRMSdB = db
        let now = Date()
        if db > silenceThresholdDB { lastLoudAt = now; quietSince = nil }
        else if quietSince == nil { quietSince = now }
    }

    /// True once audio has stayed below the threshold for `silenceHold`.
    var isSilent: Bool {
        lock.lock(); defer { lock.unlock() }
        guard let q = quietSince else { return filled == 0 }
        return Date().timeIntervalSince(q) >= silenceHold
    }

    /// Time when the current quiet stretch started (the moment playback likely paused).
    var quietStartedAt: Date? { lock.lock(); defer { lock.unlock() }; return quietSince }

    /// Most recent `seconds` of audio (or less if not enough), oldest first.
    func latest(seconds: Double) -> [Int16] {
        lock.lock(); defer { lock.unlock() }
        let n = min(Int(seconds * 16_000), filled)
        var out = [Int16](repeating: 0, count: n)
        for i in 0..<n { out[i] = buf[(writePos - n + i + capacity) % capacity] }
        return out
    }

    func reset() { lock.lock(); filled = 0; writePos = 0; lock.unlock() }
}

/// Playback position estimated from Shazam offsets; freezes during silence.
struct PlaybackClock {
    private var base: Double = 0
    private var baseDate = Date()
    private(set) var running = false

    func position(at now: Date = Date()) -> Double {
        running ? base + now.timeIntervalSince(baseDate) : base
    }
    mutating func set(_ pos: Double, at date: Date) { base = pos; baseDate = date; running = true }
    mutating func pause(at date: Date) { base = position(at: date); running = false }
    mutating func resume(at date: Date) { baseDate = date; running = true }
}

/// The Shazam-only listen loop.
@available(macOS 14.2, *)
final class Listener {
    struct Options {
        var interval: TimeInterval = 10      // re-match while tracking
        var searchInterval: TimeInterval = 4 // re-try while nothing is matched
        var clipSeconds: Double = 10         // Shazam accepts 3–12 s
        var minClipSeconds: Double = 4
        var onlyPID: pid_t?
        var runFor: TimeInterval?
        var showStatus = true
    }

    private let opts: Options
    private let ring = AudioRing(seconds: 12)
    private let tap = SystemAudioTap()
    private let shazam = ShazamClient()
    private let lrclib = LRCLIB()

    private var current: ShazamClient.Match?
    private var lyrics: Lyrics?
    private var clock = PlaybackClock()
    private var lastAttempt = Date.distantPast
    private var soundSince: Date?        // when audio resumed after silence
    private var wasSilent = true
    private var misses = 0
    private var shownLine: Int? = -1
    private var inFlight = false

    init(options: Options) { opts = options }

    func run() async throws {
        var converter: To16kMono?
        try tap.start(onlyPID: opts.onlyPID) { [ring] buffer in
            if converter == nil { converter = To16kMono(from: buffer.format) }
            ring.append(converter!.convert(buffer))
        }
        log("listening to \(opts.onlyPID.map { "pid \($0) (muted test mode)" } ?? "system audio") — " +
            "format \(tap.format.map { "\(Int($0.sampleRate)) Hz × \($0.channelCount)ch" } ?? "?"), " +
            "re-match every \(Int(opts.interval))s")

        let started = Date()
        var lastLevelLog = Date.distantPast
        while true {
            if let limit = opts.runFor, Date().timeIntervalSince(started) > limit { break }
            let now = Date()
            let silent = ring.isSilent

            // Silence edges → pause / resume
            if silent && !wasSilent {
                clock.pause(at: ring.quietStartedAt ?? now)
                log(String(format: "⏸  silence → paused at %@", fmt(clock.position())))
            } else if !silent && wasSilent {
                soundSince = now
                if current != nil {
                    clock.resume(at: now)
                    log("▶️  sound resumed → will re-match shortly")
                }
                lastAttempt = .distantPast   // re-match soon after resume (new song or seek?)
            }
            wasSilent = silent

            if opts.showStatus, now.timeIntervalSince(lastLevelLog) > 30, current == nil {
                log(String(format: "level %.0f dBFS%@", ring.lastRMSdB, silent ? " (silent)" : ""))
                if ring.lastRMSdB <= -119, now.timeIntervalSince(started) > 20 { log("ℹ️  " + permissionHint) }
                lastLevelLog = now
            }

            // Schedule a match
            let audible = soundSince.map { now.timeIntervalSince($0) } ?? 0
            let wait = current == nil ? opts.searchInterval : opts.interval
            if !silent, !inFlight, audible >= opts.minClipSeconds, now.timeIntervalSince(lastAttempt) >= wait {
                lastAttempt = now
                let clipLen = min(opts.clipSeconds, audible)
                await match(clipSeconds: clipLen)
            }

            render()
            try await Task.sleep(nanoseconds: 100_000_000)
        }
        // Don't call tap.stop() here: AudioDeviceStop can block at shutdown, and the tap
        // and aggregate device are private, so the OS frees them when the process exits.
    }

    /// Warn when the tap only ever delivers digital silence: that's what macOS does
    /// when "System Audio Recording" permission hasn't been granted.
    var permissionHint: String {
        "If the level stays at -120 dBFS while music plays, grant permission in System Settings → " +
        "Privacy & Security → Screen & System Audio Recording → System Audio Recording Only → SikaProto " +
        "(re-grant after every rebuild, since the ad-hoc signature changes)."
    }

    private func match(clipSeconds: Double) async {
        let samples = ring.latest(seconds: clipSeconds)
        let clipEnd = Date()
        guard Double(samples.count) / 16_000 >= 3 else { return }
        inFlight = true; defer { inFlight = false }
        let sig = ShazamSignatureGenerator.signature(from: samples)
        do {
            switch try await shazam.recognize(sig) {
            case .match(let m):
                misses = 0
                let posAtClipEnd = m.offset + sig.durationSeconds
                if m.shazamKey != current?.shazamKey {
                    current = m
                    clock.set(posAtClipEnd, at: clipEnd)
                    shownLine = -1
                    log("🎵 \(m.title) — \(m.artist)\(m.album.map { "  [\($0)]" } ?? "")  @ \(fmt(clock.position()))")
                    await loadLyrics(for: m)
                } else {
                    let predicted = clock.position(at: clipEnd)
                    let drift = posAtClipEnd - predicted
                    if abs(drift) > 0.7 {
                        log(String(format: "⏩ seek/drift %+.1fs → resync to %@", drift, fmt(posAtClipEnd)))
                        shownLine = -1
                    }
                    clock.set(posAtClipEnd, at: clipEnd)   // small corrections applied silently
                }
            case .noMatch:
                misses += 1
                if current != nil, misses >= 2 { log("❔ no match ×\(misses) (keeping clock)") }
                else if current == nil { log("… no match yet") }
            }
        } catch {
            log("⚠️ shazam error: \(error.localizedDescription)")
        }
    }

    private func loadLyrics(for m: ShazamClient.Match) async {
        lyrics = nil
        do {
            if let l = try await lrclib.lyrics(title: m.title, artist: m.artist) {
                lyrics = l
                log(l.isSynced ? "📝 synced lyrics: \(l.source), \(l.lines.count) lines"
                               : "📝 only plain lyrics (no timing): \(l.source)")
            } else {
                log("📝 no lyrics on LRCLIB")
            }
        } catch { log("⚠️ lrclib error: \(error.localizedDescription)") }
    }

    private func render() {
        guard let lyrics, lyrics.isSynced, clock.running else { return }
        let idx = lyrics.lineIndex(at: clock.position())
        guard idx != shownLine else { return }
        // Only move forward; backward jumps (real seeks) reset shownLine to -1 elsewhere.
        // This hides the small rewind when a pause is detected 1.5 s after it happened.
        if let s = shownLine, s >= 0, let i = idx, i < s { return }
        shownLine = idx
        guard let idx else { return }
        let line = lyrics.lines[idx]
        print("   \(fmt(line.time))  \(line.text.isEmpty ? "♪" : line.text)")
        fflush(stdout)
    }

    private func fmt(_ t: Double) -> String {
        let s = max(0, t)
        return String(format: "%d:%04.1f", Int(s) / 60, s.truncatingRemainder(dividingBy: 60))
    }

    private func log(_ s: String) {
        let ts = DateFormatter.localizedString(from: Date(), dateStyle: .none, timeStyle: .medium)
        print("[\(ts)] \(s)")
        fflush(stdout)
    }
}
