import Foundation

let usage = """
sika-proto: Shazam-only lyrics prototype (free, no Apple Developer account)

  sika-proto recognize <audio-file> [startSec=30] [lengthSec=10]
      Fingerprint a clip of a file and ask Shazam what it is.

  sika-proto listen [--interval 10] [--pid PID] [--seconds N]
      Listen to system audio, identify songs with Shazam every N seconds,
      and print the current LRCLIB lyric line in sync.
      --pid     tap only this process (muted), for testing
      --seconds stop after N seconds

  sika-proto lyrics "<title>" "<artist>"
      Look up lyrics on LRCLIB.

"""

let args = Array(CommandLine.arguments.dropFirst())

func runRecognize(_ a: [String]) async {
    guard let path = a.first else { print(usage); exit(2) }
    let start = a.count > 1 ? Double(a[1]) ?? 30 : 30
    let length = a.count > 2 ? Double(a[2]) ?? 10 : 10
    do {
        let samples = try To16kMono.readFile(URL(fileURLWithPath: path), start: start, length: length)
        let t0 = Date()
        let sig = ShazamSignatureGenerator.signature(from: samples)
        let peakCount = sig.peaks.values.reduce(0) { $0 + $1.count }
        print(String(format: "signature: %.1fs, %d peaks, %d bytes (%.0f ms)",
                     sig.durationSeconds, peakCount, sig.encode().count, Date().timeIntervalSince(t0) * 1000))
        let t1 = Date()
        let result = try await ShazamClient().recognize(sig)
        let ms = Int(Date().timeIntervalSince(t1) * 1000)
        switch result {
        case .match(let m):
            print("MATCH (\(ms) ms): \(m.title) — \(m.artist)\(m.album.map { " [\($0)]" } ?? "")")
            print(String(format: "  isrc=%@ key=%@  clip started at %.1fs, Shazam offset=%.2fs (Δ %+.2fs)",
                         m.isrc ?? "-", m.shazamKey, start, m.offset, m.offset - start))
        case .noMatch(let retry):
            print("noMatch (\(ms) ms)\(retry.map { " retryms=\($0)" } ?? "")")
        }
    } catch {
        print("error: \(error.localizedDescription)")
        exit(1)
    }
}

func runListen(_ a: [String]) async {
    guard #available(macOS 14.2, *) else { print("needs macOS 14.2+"); exit(1) }
    var o = Listener.Options()
    var i = 0
    while i < a.count {
        let v = i + 1 < a.count ? a[i + 1] : ""
        switch a[i] {
        case "--interval": o.interval = Double(v) ?? 10; i += 1
        case "--pid": o.onlyPID = pid_t(v); i += 1
        case "--seconds": o.runFor = Double(v); i += 1
        default: print(usage); exit(2)
        }
        i += 1
    }
    do { try await Listener(options: o).run() }
    catch { print("error: \(error)"); exit(1) }
}

func runLyrics(_ a: [String]) async {
    guard a.count >= 2 else { print(usage); exit(2) }
    do {
        guard let l = try await LRCLIB().lyrics(title: a[0], artist: a[1]) else { print("not found"); return }
        print(l.source, l.isSynced ? "(synced, \(l.lines.count) lines)" : "(plain only)")
        for line in l.lines.prefix(8) { print(String(format: "  %6.2f  %@", line.time, line.text)) }
    } catch { print("error: \(error.localizedDescription)") }
}

switch args.first {
case "recognize": await runRecognize(Array(args.dropFirst()))
case "listen": await runListen(Array(args.dropFirst()))
case "lyrics": await runLyrics(Array(args.dropFirst()))
default: print(usage)
}
