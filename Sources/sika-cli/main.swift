import Foundation
import SikaCore

let usage = """
sika-cli: debug tool for the sika engine

  sika-cli recognize <audio-file> [startSec=30] [lengthSec=10]
  sika-cli lyrics "<title>" "<artist>"     (shows pronunciation for non-Latin lyrics)
  sika-cli romanize "<text>" [ja|zh]      (pronunciation in Latin letters)
  sika-cli listen [--interval 10] [--pid PID] [--seconds N] [--mic | --both | --pear]
      (--both: the Mac while it plays, else the microphone. Needs System Audio Recording, and Microphone with --mic/--both:
       run it from the app bundle, see scripts/run.sh)
      (--pear: follow Pear Desktop's API Server while it plays, else the Mac. Shares the app's token.)

"""

let args = Array(CommandLine.arguments.dropFirst())

func recognizeFile(_ a: [String]) async {
    guard let path = a.first else { print(usage); exit(2) }
    let start = a.count > 1 ? Double(a[1]) ?? 30 : 30
    let length = a.count > 2 ? Double(a[2]) ?? 10 : 10
    do {
        let samples = try To16kMono.readFile(URL(fileURLWithPath: path), start: start, length: length)
        let t0 = Date()
        let result = try await ShazamRecognizer().recognize(samples16k: samples)
        let ms = Int(Date().timeIntervalSince(t0) * 1000)
        switch result {
        case .match(let t):
            print("MATCH (\(ms) ms): \(t.title) — \(t.artist)\(t.album.map { " [\($0)]" } ?? "")")
            print(String(format: "  id=%@ isrc=%@ clip start %.1fs, offset %.2fs (Δ %+.2fs)",
                         t.id, t.isrc ?? "-", start, t.offset, t.offset - start))
        case .noMatch(let retry):
            print("noMatch (\(ms) ms)\(retry.map { String(format: " retry in %.0fs", $0) } ?? "")")
        }
    } catch {
        print("error: \(error.localizedDescription)"); exit(1)
    }
}

func lookupLyrics(_ a: [String]) async {
    guard a.count >= 2 else { print(usage); exit(2) }
    let track = RecognizedTrack(id: "cli", title: a[0], artist: a[1], album: nil, isrc: nil, artworkURL: nil, offset: 0)
    do {
        guard let l = try await LRCLIBProvider().lyrics(for: track)?.withPronunciation() else { print("not found"); return }
        print(l.source, l.isSynced ? "(synced, \(l.lines.count) lines)" : "(plain only)")
        let count = a.count > 2 ? Int(a[2]) ?? 8 : 8
        for line in l.lines.prefix(count) {
            print(String(format: "  %6.2f  %@", line.time, line.text))
            if let p = line.pronunciation { print("          ↳ \(p)") }
        }
    } catch { print("error: \(error.localizedDescription)"); exit(1) }
}

func listen(_ a: [String]) async {
    guard #available(macOS 14.2, *) else { print("needs macOS 14.2+"); exit(1) }
    var options = NowPlayingEngine.Options()
    var pid: pid_t?
    var seconds: Double?
    var mic = false, both = false, pear = false
    var i = 0
    while i < a.count {
        if a[i] == "--mic" { mic = true; i += 1; continue }
        if a[i] == "--both" { both = true; i += 1; continue }
        if a[i] == "--pear" { pear = true; i += 1; continue }
        let v = i + 1 < a.count ? a[i + 1] : ""
        switch a[i] {
        case "--interval": options.interval = Double(v) ?? 10
        case "--pid": pid = pid_t(v)
        case "--seconds": seconds = Double(v)
        default: print(usage); exit(2)
        }
        i += 2
    }
    let source: AudioSource
    if both { source = FallbackAudioSource(primary: SystemAudioTap(onlyPID: pid), fallback: MicrophoneSource()) }
    else if mic { source = MicrophoneSource() }
    else { source = SystemAudioTap(onlyPID: pid) }
    let player: PlayerLink? = pear ? PearDesktopLink(tokenFile: AppPaths().pearDesktopToken) : nil
    let engine = NowPlayingEngine(source: source, player: player, options: options)
    var lastSong: String?
    engine.onChange = { np in
        if let t = np.track, t.id != lastSong {
            lastSong = t.id
            print("🎵 \(t.title) — \(t.artist)\(np.followingPlayer ? " (Pear Desktop)" : "")")
        }
        if let line = np.currentLine {
            print(String(format: "   %d:%04.1f  %@", Int(line.time) / 60,
                         line.time.truncatingRemainder(dividingBy: 60), line.text.isEmpty ? "♪" : line.text))
        }
    }
    do { try engine.start() } catch { print("error: \(error.localizedDescription)"); exit(1) }
    if let seconds { try? await Task.sleep(nanoseconds: UInt64(seconds * 1e9)); exit(0) }
    while true { try? await Task.sleep(nanoseconds: 3_600_000_000_000) }
}

// Run inside the main run loop so DispatchQueue.main callbacks are delivered.
Task {
    switch args.first {
    case "recognize": await recognizeFile(Array(args.dropFirst()))
    case "lyrics": await lookupLyrics(Array(args.dropFirst()))
    case "listen": await listen(Array(args.dropFirst()))
    case "romanize":
        let text = args.count > 1 ? args[1] : ""
        let hint: Romanizer.Hint = args.count > 2 ? (args[2] == "ja" ? .japanese : args[2] == "zh" ? .chinese : .none) : .none
        print(Romanizer.romanize(text, hint: hint) ?? "(already Latin)")
    default: print(usage)
    }
    exit(0)
}
dispatchMain()
