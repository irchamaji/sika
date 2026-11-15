import Foundation

// Pear Desktop (https://github.com/pear-devs/pear-desktop), the YouTube Music desktop app, has an
// "API Server" plugin: REST + a WebSocket on port 26538 that pushes the song and its position.
// Sika asks for a token once (Pear Desktop shows an Allow/Deny dialog), then follows the WebSocket.

/// One WebSocket message from Pear Desktop's API server (`/api/v1/ws`).
public enum PearEvent: Sendable, Equatable {
    /// Sent on connect (and sometimes on a song change): the current state. Its position is the video
    /// element's time, like `.state`'s: not trusted.
    case info(song: PearSong?, isPlaying: Bool, position: Double)
    /// A new song started (position 0).
    case videoChanged(PearSong)
    /// Play or pause, with the position rounded down to the second. That position is the YouTube Music
    /// video element's time, which can run on past earlier songs: not trusted.
    case state(isPlaying: Bool, position: Double)
    /// Whole seconds while playing (the progress bar: song time). Fractional after a seek (the video
    /// element's time again: not trusted).
    case position(Double)

    public static func parse(_ data: Data) -> PearEvent? {
        guard let msg = try? JSONDecoder().decode(Message.self, from: data) else { return nil }
        switch msg.type {
        case "PLAYER_INFO":
            return .info(song: msg.song, isPlaying: msg.isPlaying ?? false, position: msg.position ?? 0)
        case "VIDEO_CHANGED":
            return msg.song.map { .videoChanged($0) }
        case "PLAYER_STATE_CHANGED":
            guard let playing = msg.isPlaying else { return nil }
            return .state(isPlaying: playing, position: msg.position ?? 0)
        case "POSITION_CHANGED":
            return msg.position.map { .position($0) }
        default:
            return nil                                  // volume, repeat, shuffle
        }
    }

    private struct Message: Decodable {
        let type: String
        let song: PearSong?
        let isPlaying: Bool?
        let position: Double?
    }
}

/// Pear Desktop's `SongInfo` (only the fields Sika uses).
public struct PearSong: Decodable, Sendable, Equatable {
    public let title: String
    public let artist: String
    public let album: String?
    public let songDuration: Double?
    public let videoId: String
    public let imageSrc: String?
    public let isPaused: Bool?

    public init(title: String, artist: String, album: String? = nil, songDuration: Double? = nil, videoId: String,
                imageSrc: String? = nil, isPaused: Bool? = nil) {
        self.title = title; self.artist = artist; self.album = album; self.songDuration = songDuration
        self.videoId = videoId; self.imageSrc = imageSrc; self.isPaused = isPaused
    }

    public var playerSong: PlayerSong {
        PlayerSong(id: "yt:\(videoId)", title: title, artist: artist, album: album,
                   duration: songDuration.flatMap { $0 > 0 ? $0 : nil },
                   artworkURL: imageSrc.flatMap(URL.init(string:)))
    }
}

/// What Pear Desktop is playing, built from its events. Pure value type.
///
/// Only the whole-second ticks are song time. Seek and play/pause reports carry the YouTube Music video
/// element's `currentTime`, which can keep counting across songs (measured: 266.6 s into a 195 s song,
/// 135.6 s = the length of the song before). So those only say *that* something happened; the next tick
/// (within a second) says where.
public struct PearDesktopModel: Sendable, Equatable {
    /// Playing, but no position for this long → Pear Desktop isn't sending positions (needs a restart).
    public var staleAfter: TimeInterval = 4

    public private(set) var song: PearSong?
    public private(set) var clock = TickLock()
    private var lastReport: Date?

    public init() {}

    public mutating func apply(_ event: PearEvent, at date: Date) {
        switch event {
        case .info(let s, let playing, _):
            guard let s else { song = nil; clock = TickLock(); return }
            if s.videoId != song?.videoId { clock.newSong(playing: playing) }
            song = s
            // Its position is video-element time too (seen on Windows: 822.1 s into a 245 s song after a song
            // change), so it only says playing or paused; the next tick (within a second) says where.
            clock.setPlaying(playing, position: nil, at: date)
            lastReport = date
        case .videoChanged(let s):
            song = s
            // Pear Desktop sends "position 0" before the song really starts: wait for the first tick.
            clock.newSong(playing: !(s.isPaused ?? false))
            lastReport = date
        case .state(let playing, _):
            guard song != nil else { return }
            clock.setPlaying(playing, position: nil, at: date)
            lastReport = date
        case .position(let p):
            guard song != nil else { return }
            if p == p.rounded() { clock.report(p, at: date) }   // a tick; fractional = seek in video time
            lastReport = date
        }
    }

    /// Playing, yet no position has come for a while.
    public func positionsMissing(at now: Date) -> Bool {
        guard song != nil, clock.isPlaying, let last = lastReport else { return false }
        return now.timeIntervalSince(last) > staleAfter
    }

    public func snapshot(status: PlayerLinkStatus, at now: Date) -> PlayerSnapshot {
        let s = status == .connected && positionsMissing(at: now) ? .needsRestart : status
        return PlayerSnapshot(status: s, song: song?.playerSong, isPlaying: clock.isPlaying,
                              position: clock.position(at: now))
    }
}

/// Connects to Pear Desktop's API server and keeps a `PearDesktopModel` up to date.
public final class PearDesktopLink: PlayerLink, @unchecked Sendable {
    public static let defaultPort = 26538
    public let label = "Pear Desktop"

    private let host: String
    private let port: Int
    private let clientID: String
    private let tokenFile: URL
    private let session: URLSession
    private let retryDelay: TimeInterval

    private let lock = NSLock()
    private var model = PearDesktopModel()
    private var status: PlayerLinkStatus = .connecting
    private var task: Task<Void, Never>?
    private var socket: URLSessionWebSocketTask?

    public init(host: String = "127.0.0.1", port: Int = PearDesktopLink.defaultPort, clientID: String = "sika",
                tokenFile: URL, session: URLSession = .shared, retryDelay: TimeInterval = 5) {
        self.host = host; self.port = port; self.clientID = clientID; self.tokenFile = tokenFile
        self.session = session; self.retryDelay = retryDelay
    }

    public func start() {
        lock.withLock {
            guard task == nil else { return }
            task = Task.detached(priority: .utility) { [weak self] in await self?.run() }
        }
    }

    public func stop() {
        lock.withLock {
            task?.cancel(); task = nil
            socket?.cancel(with: .goingAway, reason: nil); socket = nil
            model = PearDesktopModel()
            status = .connecting
        }
    }

    public func snapshot(at now: Date) -> PlayerSnapshot {
        lock.withLock { model.snapshot(status: status, at: now) }
    }

    // MARK: Connection loop

    private func run() async {
        while !Task.isCancelled {
            let ended = await connectOnce()
            guard !Task.isCancelled else { return }
            lock.withLock { model = PearDesktopModel() }
            setStatus(ended)
            if ended == .denied { return }                       // don't ask again until restarted
            if ended == .connecting { continue }                 // token was refused: ask for a new one now
            try? await Task.sleep(nanoseconds: UInt64(retryDelay * 1e9))
        }
    }

    /// One connection, from token to closed socket. Returns the status to show afterwards.
    private func connectOnce() async -> PlayerLinkStatus {
        do {
            var token = loadToken()
            if let t = token, !(try await tokenWorks(t)) {
                Log.info("player: Pear Desktop no longer accepts Sika's token")
                token = nil
            }
            if token == nil {
                Log.info("player: asking Pear Desktop for access")
                // An app it already knows gets a token at once; only a slow answer means a dialog is up.
                let hint = Task { [weak self] in
                    try? await Task.sleep(nanoseconds: 1_000_000_000)
                    if !Task.isCancelled { self?.setStatus(.waitingForApproval) }
                }
                defer { hint.cancel() }
                guard let fresh = try await requestToken() else {
                    Log.info("player: Pear Desktop denied access")
                    return .denied
                }
                saveToken(fresh)
                token = fresh
            }
            return try await listen(token: token!)
        } catch {
            return .notRunning
        }
    }

    private func url(_ path: String) -> URL { URL(string: "http://\(host):\(port)\(path)")! }

    /// 401 = bad token; anything else from the server means it works.
    private func tokenWorks(_ token: String) async throws -> Bool {
        var req = URLRequest(url: url("/api/v1/song"))
        req.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        req.timeoutInterval = 5
        let (_, response) = try await session.data(for: req)
        return (response as? HTTPURLResponse)?.statusCode != 401
    }

    /// Pear Desktop shows an Allow/Deny dialog and answers when the user clicks. nil = denied.
    private func requestToken() async throws -> String? {
        var req = URLRequest(url: url("/auth/\(clientID)"))
        req.httpMethod = "POST"
        req.timeoutInterval = 600
        let (data, response) = try await session.data(for: req)
        switch (response as? HTTPURLResponse)?.statusCode {
        case 200:
            struct Auth: Decodable { let accessToken: String }
            return try JSONDecoder().decode(Auth.self, from: data).accessToken
        case 403: return nil
        default: throw URLError(.badServerResponse)
        }
    }

    private func listen(token: String) async throws -> PlayerLinkStatus {
        var c = URLComponents(string: "ws://\(host):\(port)/api/v1/ws")!
        c.queryItems = [URLQueryItem(name: "token", value: token)]
        let ws = session.webSocketTask(with: c.url!)
        lock.withLock { socket = ws }
        ws.resume()
        defer { ws.cancel(with: .goingAway, reason: nil) }
        var first = true
        while !Task.isCancelled {
            let message: URLSessionWebSocketTask.Message
            do {
                message = try await ws.receive()
            } catch {
                if ws.closeCode == .policyViolation {            // 1008 = token refused
                    Log.info("player: Pear Desktop refused the token")
                    removeToken()
                    return .connecting
                }
                Log.info("player: Pear Desktop disconnected")
                return .notRunning
            }
            let data: Data?
            switch message {
            case .string(let s): data = s.data(using: .utf8)
            case .data(let d): data = d
            @unknown default: data = nil
            }
            guard let data, let event = PearEvent.parse(data) else { continue }
            let now = Date()
            lock.withLock { model.apply(event, at: now) }
            if first {
                first = false
                setStatus(.connected)
                Log.info("player: connected to Pear Desktop")
            }
        }
        return .connecting
    }

    private func setStatus(_ s: PlayerLinkStatus) { lock.withLock { status = s } }

    // MARK: Token (a file only Sika's user can read)

    private func loadToken() -> String? {
        (try? String(contentsOf: tokenFile, encoding: .utf8))?.trimmingCharacters(in: .whitespacesAndNewlines)
            .nilIfEmpty
    }

    private func saveToken(_ token: String) {
        do {
            try FileManager.default.createDirectory(at: tokenFile.deletingLastPathComponent(),
                                                    withIntermediateDirectories: true)
            try Data(token.utf8).write(to: tokenFile, options: .atomic)
            try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: tokenFile.path)
        } catch {
            Log.info("player: couldn't save the Pear Desktop token: \(error.localizedDescription)")
        }
    }

    private func removeToken() { try? FileManager.default.removeItem(at: tokenFile) }
}

private extension String {
    var nilIfEmpty: String? { isEmpty ? nil : self }
}
