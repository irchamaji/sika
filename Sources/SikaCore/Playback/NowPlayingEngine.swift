import AVFoundation
import Foundation

/// What sika currently believes is playing.
public struct NowPlaying: Sendable, Equatable {
    public enum Status: String, Sendable {
        case idle        // engine not started
        case searching   // audio present, no song identified yet
        case tracking    // song identified, clock running
        case uncertain   // song identified earlier, but recent matches failed
        case paused      // silence
    }

    public var status: Status = .idle
    public var track: RecognizedTrack?
    public var lyrics: Lyrics?
    public var lineIndex: Int?
    /// Seconds added to the song position when picking the line (per song, saved). Positive = earlier.
    public var lyricsOffset: Double = 0
    /// The user marked this song instrumental, or the lyrics source says so.
    public var isInstrumental = false
    /// Song position when this snapshot was taken.
    public var position: Double = 0
    /// Last captured audio level (dBFS). Not part of change notifications.
    public var levelDB: Double = -120
    /// Capture has delivered only digital silence for a while: usually missing permission.
    public var audioLooksBlocked = false
    /// Where the audio comes from right now (decides the "can't hear" wording and which permission to ask for).
    public var input: AudioInput = .systemAudio
    /// sika is actively working out *which* song this is: nothing identified yet, a possible new
    /// song is being confirmed, or the user asked to re-identify. Routine background re-checks
    /// of a known song don't count. Drives the menu-bar animation.
    public var isIdentifying = false
    /// Connection to the music app Sika can follow (nil = not using one).
    public var player: PlayerLinkStatus?
    /// The song and position come from that app right now, not from Shazam.
    public var followingPlayer = false

    public init() {}

    public var currentLine: LyricLine? { lineIndex.flatMap { lyrics?.lines[$0] } }
    public var nextLine: LyricLine? {
        guard let lyrics, lyrics.isSynced else { return nil }
        let next = (lineIndex ?? -1) + 1
        return next < lyrics.lines.count ? lyrics.lines[next] : nil
    }

    /// Equality ignoring fast-changing fields; used to decide when to notify.
    func sameDisplay(as o: NowPlaying) -> Bool {
        status == o.status && track == o.track && lyrics == o.lyrics && lineIndex == o.lineIndex
            && lyricsOffset == o.lyricsOffset && isInstrumental == o.isInstrumental
            && audioLooksBlocked == o.audioLooksBlocked && isIdentifying == o.isIdentifying && input == o.input
            && player == o.player && followingPlayer == o.followingPlayer
    }
}

/// "Now playing" engine:
/// audio → ring buffer + silence gate → scheduled recognition → track switching → clock → lyrics → line.
/// With a `PlayerLink` (Pear Desktop), the song and its position come from that app while it plays,
/// and Shazam only runs when it doesn't.
public final class NowPlayingEngine: @unchecked Sendable {
    public struct Options: Sendable {
        public var scheduler = RecognitionScheduler.Config()
        public var clipSeconds: Double = 10            // Shazam accepts 3–12 s
        /// Shorter clips once a song is known: in gapless mixes a re-match then hears less of the old song,
        /// so a change is noticed sooner. 7 s still matches reliably.
        public var trackingClipSeconds: Double = 7
        public var silenceThresholdDB: Double = -50
        public var seekThreshold: Double = 0.7         // |drift| above this is logged as a seek/resync
        /// A re-match within this many seconds of the lyrics clock corrects it at once. A bigger jump must be
        /// heard twice in a row first: Shazam sometimes places a clip at a repeated part of the song (e.g. 15 s
        /// off), and one such match must not move the lyrics.
        public var maxDirectCorrection: Double = 1.0
        public var freshWindow: TimeInterval = 30      // after silence, a new song is accepted on 1 match
        public var trackEndGrace: Double = 8           // position past lyrics duration → song over
        public var uncertainAfterMisses = 3            // ≈30 s of no matches → .uncertain
        public var dropAfterMisses = 6                 // ≈60 s of no matches (no duration known) → forget song
        public var tickInterval: TimeInterval = 0.1
        /// How the "can't hear" hint learns the permission status (injectable for tests).
        /// nil = ask macOS for the permission the source's input needs.
        public var permissionCheck: (@Sendable () -> AudioCapturePermission)?
        public var blockedAfterDenied: TimeInterval = 3
        public var blockedAfterUnknown: TimeInterval = 60
        /// The followed player has been paused this long while the Mac plays something else → recognise that.
        public var playerPauseHandover: TimeInterval = 5
        public init() {}

        /// Back-compat shorthands.
        public var interval: TimeInterval {
            get { scheduler.trackingInterval } set { scheduler.trackingInterval = newValue }
        }
        public var minClipSeconds: Double {
            get { scheduler.minClipSeconds } set { scheduler.minClipSeconds = newValue }
        }
    }

    /// Called on the main queue whenever the displayed state changes.
    public var onChange: ((NowPlaying) -> Void)?

    public let options: Options
    public let history: HistoryStore?
    private let source: AudioSource
    private let player: PlayerLink?
    private let recognizer: Recognizer
    private let lyricsProvider: LyricsProvider
    private let prefs: TrackPrefsStore?
    private let lyricsCache: LyricsCache?
    private let ring: AudioRing

    private let lock = NSLock()
    private var _snapshot = NowPlaying()
    private var reidentifyRequested = false
    private var lyricsReloadRequested = false
    private var pendingTrackingInterval: TimeInterval?
    private var loopTask: Task<Void, Never>?

    // Loop-owned state (only touched from the loop task)
    private var clock = PlaybackClock()
    private var scheduler: RecognitionScheduler
    private var switcher = TrackSwitcher()
    private var wasSilent = true
    private var resumedAt: Date?
    private var trackSince = Date.distantPast
    /// A re-match put the song somewhere else; jump there only if the next match agrees.
    private var resyncCandidate: (position: Double, at: Date)?
    private var misses = 0
    private var startedAt = Date()
    private var warnedBlocked = false
    private var permission: AudioCapturePermission = .unknown {
        didSet { lock.withLock { _permission = permission } }
    }
    private var _permission: AudioCapturePermission = .unknown
    /// Last known status of the permission the input needs (for diagnostics).
    public var audioPermission: AudioCapturePermission { lock.withLock { _permission } }
    private var nextPermissionCheck = Date.distantPast
    private var heardSound = false
    private var digitalSilenceSince: Date?
    /// A user-requested re-identify is waiting for its result.
    private var userReidentifyPending = false
    /// When the followed player paused (nil while it plays).
    private var playerPausedSince: Date?

    public init(source: AudioSource,
                player: PlayerLink? = nil,
                recognizer: Recognizer = ShazamRecognizer(),
                lyrics: LyricsProvider = LRCLIBProvider(),
                prefs: TrackPrefsStore? = nil,
                history: HistoryStore? = nil,
                lyricsCache: LyricsCache? = nil,
                options: Options = Options()) {
        self.source = source
        self.player = player
        self.recognizer = recognizer
        self.lyricsProvider = lyrics
        self.prefs = prefs
        self.history = history
        self.lyricsCache = lyricsCache
        self.options = options
        scheduler = RecognitionScheduler(config: options.scheduler)
        ring = AudioRing(seconds: 12, silenceThresholdDB: options.silenceThresholdDB)
    }

    /// The standard setup: local .lrc files → cached LRCLIB, with prefs and history on disk.
    @available(macOS 14.2, *)
    public static func standard(paths: AppPaths = AppPaths(), source: AudioSource, player: PlayerLink? = nil,
                                options: Options = Options()) -> NowPlayingEngine {
        let cache = LyricsCache(paths: paths)
        try? FileManager.default.createDirectory(at: paths.localLyrics, withIntermediateDirectories: true)
        let lyrics = ChainLyricsProvider([LocalLyricsProvider(directory: paths.localLyrics),
                                          CachedLyricsProvider(LRCLIBProvider(), cache: cache)])
        return NowPlayingEngine(source: source, player: player, lyrics: lyrics, prefs: TrackPrefsStore(paths: paths),
                                history: HistoryStore(paths: paths), lyricsCache: cache, options: options)
    }

    public var snapshot: NowPlaying {
        lock.withLock {
            var s = _snapshot
            s.position = clock.position()
            s.levelDB = ring.levelDB
            return s
        }
    }

    /// Which kind of input the engine listens to.
    public var input: AudioInput { source.input }

    public func start() throws {
        var converter: To16kMono?
        try source.start { [ring] buffer in
            // A new converter when the format changes (e.g. the microphone was switched).
            if converter?.inFormat != buffer.format { converter = To16kMono(from: buffer.format) }
            ring.append(converter!.convert(buffer))
        }
        startedAt = Date()
        Log.info("engine: listening to \(source.label); re-match every \(Int(options.scheduler.trackingInterval))s"
                 + (player.map { "; following \($0.label) while it plays" } ?? ""))
        player?.start()
        update { $0.status = .searching; $0.input = source.input; $0.player = player.map { _ in .connecting } }
        loopTask = Task.detached(priority: .userInitiated) { [weak self] in
            while let self, !Task.isCancelled {
                await self.tick()
                try? await Task.sleep(nanoseconds: UInt64(self.options.tickInterval * 1e9))
            }
        }
    }

    /// Stops the loop. The audio source keeps running unless `stopAudio` (see SystemAudioTap.stop).
    public func stop(stopAudio: Bool = false) {
        loopTask?.cancel()
        loopTask = nil
        player?.stop()
        if stopAudio { source.stop() }
        update { $0 = NowPlaying(); $0.input = source.input }
    }

    // MARK: - User actions (any thread)

    /// Ask for a recognition as soon as there is enough audio.
    public func reidentifyNow() {
        lock.withLock { reidentifyRequested = true }
        Log.info("engine: re-identify requested")
    }

    /// Change the steady re-match interval while running (applied on the next tick).
    public func setTrackingInterval(_ seconds: TimeInterval) {
        lock.withLock { pendingTrackingInterval = max(3, seconds) }
    }

    /// Shift lyrics for the current song (saved per song). Positive = lyrics earlier.
    public func adjustOffset(by delta: Double) {
        guard let track = current.track else { return }
        let id = track.id
        var newValue = 0.0
        prefs?.update(track) { $0.lyricsOffset = (($0.lyricsOffset + delta) * 100).rounded() / 100; newValue = $0.lyricsOffset }
        if prefs == nil { newValue = current.lyricsOffset + delta }
        update { $0.lyricsOffset = newValue }
        Log.info(String(format: "engine: lyrics offset %+.2fs for %@", newValue, id))
    }

    public func resetOffset() { setOffset(0) }

    /// Set the current song's lyrics offset to an exact value (saved per song).
    public func setOffset(_ seconds: Double) {
        guard let track = current.track else { return }
        let id = track.id
        let value = LyricsTiming.rounded(seconds)
        prefs?.update(track) { $0.lyricsOffset = value }
        update { $0.lyricsOffset = value }
        Log.info(String(format: "engine: lyrics offset set to %+.2fs for %@", value, id))
    }

    /// "This line is being sung right now": shift the timing so `index` becomes the current line.
    public func syncToLine(_ index: Int) {
        let s = snapshot
        guard let lyrics = s.lyrics, lyrics.lines.indices.contains(index), s.track != nil else { return }
        setOffset(LyricsTiming.offset(toShow: lyrics.lines[index].time, at: s.position))
    }

    /// Use these lyrics for the current song from now on (e.g. picked from LRCLIB candidates).
    /// Saved as the song's choice, so they're used again whenever the song plays (under any id).
    public func useLyrics(_ lyrics: Lyrics) {
        guard let track = current.track else { return }
        let id = track.id
        lyricsCache?.put(id, lyrics)
        lyricsCache?.putChoice(lyrics, for: track)
        let withPron = lyrics.withPronunciation()
        let userInstrumental = prefs?.prefs(for: track).instrumental ?? false
        update { $0.lyrics = withPron; $0.lineIndex = nil; $0.isInstrumental = userInstrumental || lyrics.instrumental }
        Log.info("engine: using lyrics \(lyrics.source) for \(id)")
    }

    /// Mark/unmark the current song as instrumental (saved per song).
    public func setInstrumental(_ on: Bool) {
        guard let track = current.track else { return }
        prefs?.update(track) { $0.instrumental = on }
        update { $0.isInstrumental = on || ($0.lyrics?.instrumental ?? false) }
    }

    /// Forget cached lyrics (and the lyrics the user picked) for the current song and fetch again.
    public func reloadLyrics() {
        guard let track = current.track else { return }
        lyricsCache?.remove(track.id)
        lyricsCache?.removeChoice(for: track)
        lock.withLock { lyricsReloadRequested = true }
    }

    // MARK: - Loop

    private var current: NowPlaying { lock.withLock { _snapshot } }

    private func tick() async {
        if let interval = lock.withLock({ () -> TimeInterval? in
            defer { pendingTrackingInterval = nil }; return pendingTrackingInterval
        }), interval != scheduler.config.trackingInterval {
            scheduler.config.trackingInterval = interval
            Log.info("engine: re-match interval set to \(Int(interval))s")
        }
        let now = Date()
        let silent = ring.isSilent(at: now)
        let state = current

        // Permission hint. Pure digital silence happens both without permission AND when nothing
        // is playing, so ask macOS for the real permission status instead of guessing from silence.
        if ring.levelDB > -119 {
            heardSound = true
            digitalSilenceSince = nil
        } else if digitalSilenceSince == nil {
            digitalSilenceSince = now
        }
        // The input in use can change while running (system audio ⇄ microphone fallback).
        let inputNow = source.input
        if inputNow != state.input {
            update { $0.input = inputNow }
            nextPermissionCheck = now                       // the permission that matters changed with it
        }
        if now >= nextPermissionCheck {
            nextPermissionCheck = now.addingTimeInterval(5)
            let p = options.permissionCheck?() ?? AudioCapturePermission.check(for: source.input)
            if p != permission {
                permission = p
                Log.info("engine: \(source.input.permissionName) permission: \(p.rawValue)")
            }
        }
        // A music app that says what it plays (Pear Desktop) leads while it plays: no Shazam needed.
        let following = await followPlayer(now: now, silent: silent, state: state)
        if following { lock.withLock { reidentifyRequested = false } }

        let blocked = !following && AudioCapturePermission.looksBlocked(
            permission, silentFor: digitalSilenceSince.map { now.timeIntervalSince($0) } ?? 0, heardSound: heardSound,
            deniedAfter: options.blockedAfterDenied, unknownAfter: options.blockedAfterUnknown)
        if blocked != current.audioLooksBlocked {
            update { $0.audioLooksBlocked = blocked }
            if blocked && !warnedBlocked {
                warnedBlocked = true
                Log.info(source.input == .microphone
                    ? "engine: can't hear the microphone (permission \(permission.rawValue)). Allow Sika in "
                        + "System Settings → Privacy & Security → Microphone."
                    : "engine: can't hear the Mac (permission \(permission.rawValue)). Grant System Audio Recording " +
                        "(System Settings → Privacy & Security → Screen & System Audio Recording).")
            }
        }

        // Silence edges → pause / resume
        if following {
            // The player says when it plays and pauses.
        } else if silent && !wasSilent {
            if clock.running {
                clock.pause(at: ring.quietStartedAt ?? now)
                Log.info(String(format: "engine: silence → paused at %.1fs", clock.position()))
            }
            update { $0.status = .paused }
        } else if !silent && wasSilent {
            resumedAt = now
            scheduler.soundResumed()
            if current.track != nil {
                clock.resume(at: now)
                update { $0.status = misses >= options.uncertainAfterMisses ? .uncertain : .tracking }
                Log.info("engine: sound resumed")
            } else {
                update { $0.status = .searching }
            }
        }
        wasSilent = silent

        // Song over? (position well past the length the lyrics were timed for)
        if !following, let track = current.track, clock.running, let d = current.lyrics?.trustedDuration,
           clock.position() > d + options.trackEndGrace {
            Log.info(String(format: "engine: %@ should have ended (%.0fs > %.0fs); searching", track.title, clock.position(), d))
            forgetTrack()
        }

        // Pending lyrics reload
        if let track = current.track, lock.withLock({ () -> Bool in
            defer { lyricsReloadRequested = false }; return lyricsReloadRequested
        }) {
            await loadLyrics(for: track)
        }

        // Schedule a recognition
        let phase: RecognitionScheduler.Phase =
            current.track == nil ? .searching : (switcher.isConfirming || resyncCandidate != nil ? .confirming : .tracking(since: trackSince))
        let forced = lock.withLock { reidentifyRequested }
        if forced { userReidentifyPending = true }
        publishIdentifying(silent: silent)
        let audible = ring.audibleSeconds(at: now)
        if !following, scheduler.shouldAttempt(now: now, phase: phase, silent: silent, audibleSeconds: audible, forced: forced) {
            lock.withLock { reidentifyRequested = false }
            scheduler.didAttempt(at: now)
            let clip = current.track == nil ? options.clipSeconds : options.trackingClipSeconds
            await recognize(clipSeconds: min(clip, audible), now: now)
            if forced { userReidentifyPending = false }
            publishIdentifying(silent: ring.isSilent())
        }

        // Current lyric line
        let s = current
        if let lyrics = s.lyrics, lyrics.isSynced, clock.running || s.followingPlayer {
            let idx = lyrics.lineIndex(at: clock.position() + s.lyricsOffset)
            if idx != s.lineIndex { update { $0.lineIndex = idx } }
        }
    }

    private func recognize(clipSeconds: Double, now: Date) async {
        let samples = ring.latest(seconds: clipSeconds)
        let clipEnd = Date()
        let clipLength = Double(samples.count) / Double(AudioRing.sampleRate)
        guard clipLength >= 3 else { return }
        // Only a clip taken soon after a silence counts as "fresh" (likely a song boundary).
        let fresh = resumedAt.map { now.timeIntervalSince($0) <= options.freshWindow } ?? false

        let result: RecognitionResult
        do {
            result = try await recognizer.recognize(samples16k: samples)
        } catch {
            let delay = scheduler.didFail(now: Date())
            let offline = (error as? URLError).map { [.notConnectedToInternet, .networkConnectionLost,
                                                       .cannotFindHost, .timedOut].contains($0.code) } ?? false
            Log.info(String(format: "engine: recognition %@: %@ (retry in %.0fs)",
                            offline ? "offline" : "error", error.localizedDescription, delay))
            return
        }

        switch result {
        case .match(let t):
            scheduler.didSucceed(retryAfter: nil, now: Date())
            misses = 0
            let posAtClipEnd = t.offset + clipLength
            switch switcher.decide(t, freshAfterSilence: fresh) {
            case .sameTrack:
                let lyricsAt = clock.position(at: clipEnd)
                let drift = posAtClipEnd - lyricsAt
                if abs(drift) <= options.maxDirectCorrection {
                    if abs(drift) > options.seekThreshold {
                        Log.info(String(format: "engine: resync %+.1fs → %.1fs", drift, posAtClipEnd))
                    }
                    clock.set(posAtClipEnd, at: clipEnd)
                    resyncCandidate = nil
                } else if let c = resyncCandidate,
                          abs(posAtClipEnd - (c.position + clipEnd.timeIntervalSince(c.at))) <= options.maxDirectCorrection {
                    Log.info(String(format: "engine: resync %+.1fs → %.1fs (heard twice)", drift, posAtClipEnd))
                    clock.set(posAtClipEnd, at: clipEnd)
                    resyncCandidate = nil
                } else {
                    Log.info(String(format: "engine: match puts the song at %.1fs, lyrics are at %.1fs (%+.1fs); "
                                    + "checking again before moving", posAtClipEnd, lyricsAt, drift))
                    resyncCandidate = (posAtClipEnd, clipEnd)
                }
                if current.status == .uncertain { update { $0.status = .tracking } }
            case .pending(let c):
                Log.info("engine: heard \(c.title) — \(c.artist) once; confirming before switching")
            case .switchTo(let t):
                clock.set(posAtClipEnd, at: clipEnd)
                trackSince = Date()
                resumedAt = nil                              // the fresh window is used up
                resyncCandidate = nil
                let p = prefs?.prefs(for: t) ?? TrackPrefs()
                update {
                    $0.track = t; $0.lyrics = nil; $0.lineIndex = nil; $0.status = .tracking
                    $0.lyricsOffset = p.lyricsOffset; $0.isInstrumental = p.instrumental
                }
                history?.record(t)
                Log.info(String(format: "engine: 🎵 %@ — %@ @ %.1fs%@", t.title, t.artist, clock.position(),
                                p.lyricsOffset != 0 ? String(format: " (offset %+.2fs)", p.lyricsOffset) : ""))
                await loadLyrics(for: t)
            }

        case .noMatch(let retryAfter):
            scheduler.didSucceed(retryAfter: retryAfter, now: Date())
            switcher.noMatch()
            resyncCandidate = nil                            // "twice in a row" means in a row
            misses += 1
            let state = current
            Log.info("engine: no match (\(misses) in a row)" +
                     (retryAfter.map { String(format: ", service asks to wait %.0fs", $0) } ?? ""))
            guard state.track != nil else { return }
            if misses >= options.dropAfterMisses, state.lyrics?.trustedDuration == nil {
                Log.info("engine: no matches for a while; forgetting \(state.track!.title)")
                forgetTrack()
            } else if misses >= options.uncertainAfterMisses, state.status == .tracking {
                update { $0.status = .uncertain }
            }
        }
    }

    /// Follows the player while it plays (and while it stays paused in silence). Returns whether it leads.
    private func followPlayer(now: Date, silent: Bool, state: NowPlaying) async -> Bool {
        guard let player else { return false }
        let p = player.snapshot(at: now)
        if p.status != state.player {
            Log.info("engine: \(player.label): \(p.status.rawValue)")
            update { $0.player = p.status }
        }
        playerPausedSince = p.canLead && !p.isPlaying ? (playerPausedSince ?? now) : nil
        let pausedLong = playerPausedSince.map { now.timeIntervalSince($0) > options.playerPauseHandover } ?? false
        // Once paused, keep showing its song while the Mac is quiet. Something else playing for a while
        // (another app, a video) goes back to Shazam.
        let leads = p.canLead && (p.isPlaying || (state.followingPlayer && (silent || !pausedLong)))
        guard leads, let song = p.song else {
            if state.followingPlayer {
                Log.info("engine: \(player.label) " + (p.canLead ? "is paused and something else plays" : "is gone")
                         + "; recognising audio again")
                update { $0.followingPlayer = false }
                forgetTrack()
            }
            return false
        }

        let before = clock.position(at: now)
        if let pos = p.position { clock.set(pos, at: now) } else { clock.set(0, at: now) }
        if !p.isPlaying || p.position == nil { clock.pause(at: now) }

        if state.track?.id != song.id {
            switcher.reset()
            misses = 0
            resyncCandidate = nil
            userReidentifyPending = false
            let t = song.track
            let prefs = prefs?.prefs(for: t) ?? TrackPrefs()
            update {
                $0.track = t; $0.lyrics = nil; $0.lineIndex = nil; $0.followingPlayer = true
                $0.lyricsOffset = prefs.lyricsOffset; $0.isInstrumental = prefs.instrumental
                $0.status = p.isPlaying ? .tracking : .paused; $0.audioLooksBlocked = false; $0.isIdentifying = false
            }
            history?.record(t)
            Log.info(String(format: "engine: 🎵 %@ — %@ @ %.1fs from %@%@", t.title, t.artist, clock.position(at: now),
                            player.label, t.duration.map { String(format: " (%.0fs long)", $0) } ?? ""))
            await loadLyrics(for: t)
        } else {
            if let pos = p.position, p.isPlaying, abs(pos - before) > 1.5 {
                Log.info(String(format: "engine: %@ moved to %.1fs", player.label, pos))
            }
            if (state.status == .tracking) != p.isPlaying || !state.followingPlayer {
                Log.info(String(format: "engine: %@ %@ at %.1fs", player.label, p.isPlaying ? "playing" : "paused",
                                clock.position(at: now)))
            }
            update {
                $0.followingPlayer = true; $0.status = p.isPlaying ? .tracking : .paused
                $0.audioLooksBlocked = false; $0.isIdentifying = false
            }
        }
        return true
    }

    private func publishIdentifying(silent: Bool) {
        if current.followingPlayer { return }
        let identifying = !silent && (current.track == nil || switcher.isConfirming || userReidentifyPending)
        if identifying != current.isIdentifying { update { $0.isIdentifying = identifying } }
    }

    private func forgetTrack() {
        switcher.reset()
        clock = PlaybackClock()
        misses = 0
        resyncCandidate = nil
        resumedAt = Date()                 // treat what comes next as a fresh song
        scheduler.soundResumed()
        update {
            $0.track = nil; $0.lyrics = nil; $0.lineIndex = nil; $0.lyricsOffset = 0
            $0.isInstrumental = false; $0.status = .searching
        }
    }

    private func loadLyrics(for track: RecognizedTrack) async {
        do {
            // Pronunciation for Japanese/Chinese/Korean/etc. lines (on-device, a few ms).
            let lyrics = try await lyricsProvider.lyrics(for: track)?.withPronunciation()
            guard current.track?.id == track.id else { return }        // song changed meanwhile
            let userInstrumental = prefs?.prefs(for: track).instrumental ?? false
            update { $0.lyrics = lyrics; $0.lineIndex = nil; $0.isInstrumental = userInstrumental || (lyrics?.instrumental ?? false) }
            if let lyrics {
                Log.info("engine: lyrics from \(lyrics.source): " +
                         (lyrics.isSynced ? "\(lyrics.lines.count) synced lines" : lyrics.instrumental ? "instrumental" : "plain only"))
            } else {
                Log.info("engine: no lyrics found")
            }
        } catch {
            Log.info("engine: lyrics error: \(error.localizedDescription)")
        }
    }

    // MARK: - State publishing

    private func update(_ change: (inout NowPlaying) -> Void) {
        let (old, new): (NowPlaying, NowPlaying) = lock.withLock {
            let old = _snapshot
            change(&_snapshot)
            var new = _snapshot
            new.position = clock.position()
            new.levelDB = ring.levelDB
            return (old, new)
        }
        guard !new.sameDisplay(as: old), let onChange else { return }
        DispatchQueue.main.async { onChange(new) }
    }
}
