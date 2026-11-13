import Foundation

/// Recognizer that talks to Shazam's (unofficial) discovery endpoint, the one the Shazam apps use.
/// No account or API key. Unofficial: it may change or rate-limit without notice.
public struct ShazamRecognizer: Recognizer {
    public enum Failure: Error, LocalizedError {
        case clipTooShort(Double)
        case http(Int, String)
        public var errorDescription: String? {
            switch self {
            case .clipTooShort(let s): return String(format: "clip too short (%.1fs, need ≥3s)", s)
            case .http(let code, let body): return "Shazam HTTP \(code): \(body)"
            }
        }
    }

    private let session: URLSession
    public init(session: URLSession = .shared) { self.session = session }

    public func recognize(samples16k: [Int16]) async throws -> RecognitionResult {
        let signature = ShazamSignatureGenerator.signature(from: samples16k)
        guard signature.durationSeconds >= 3 else { throw Failure.clipTooShort(signature.durationSeconds) }
        let (data, response) = try await session.data(for: Self.request(for: signature))
        let status = (response as? HTTPURLResponse)?.statusCode ?? -1
        guard status == 200 else {
            throw Failure.http(status, String(data: data.prefix(300), encoding: .utf8) ?? "")
        }
        return try Self.parse(data)
    }

    static func request(for signature: ShazamSignature, now: Date = Date()) throws -> URLRequest {
        let u1 = UUID().uuidString, u2 = UUID().uuidString
        var comps = URLComponents(string: "https://amp.shazam.com/discovery/v5/en/US/android/-/tag/\(u1)/\(u2)")!
        comps.queryItems = [
            .init(name: "sync", value: "true"), .init(name: "webv3", value: "true"),
            .init(name: "sampling", value: "true"), .init(name: "connected", value: ""),
            .init(name: "shazamapiversion", value: "v3"), .init(name: "sharehub", value: "true"),
            .init(name: "video", value: "v3"),
        ]
        var req = URLRequest(url: comps.url!)
        req.httpMethod = "POST"
        req.timeoutInterval = 15
        req.setValue("application/json", forHTTPHeaderField: "Content-Type")
        req.setValue("en-US", forHTTPHeaderField: "Content-Language")
        req.setValue("Dalvik/2.1.0 (Linux; U; Android 13; Pixel 7 Build/TQ3A.230805.001)", forHTTPHeaderField: "User-Agent")

        let nowMs = Int(now.timeIntervalSince1970 * 1000)
        let body: [String: Any] = [
            "timezone": TimeZone.current.identifier,
            "timestamp": nowMs,
            "signature": [
                "uri": signature.dataURI(),
                "samplems": Int(signature.durationSeconds * 1000),
                "timestamp": nowMs,
            ],
            "geolocation": [:] as [String: Any],
            "context": [:] as [String: Any],
        ]
        req.httpBody = try JSONSerialization.data(withJSONObject: body)
        return req
    }

    /// Parses a discovery response body.
    static func parse(_ data: Data) throws -> RecognitionResult {
        let json = try JSONSerialization.jsonObject(with: data) as? [String: Any] ?? [:]
        let matches = json["matches"] as? [[String: Any]] ?? []
        guard let first = matches.first, let track = json["track"] as? [String: Any] else {
            let retryMs = json["retryms"] as? Double
            return .noMatch(retryAfter: retryMs.map { $0 / 1000 })
        }
        var album: String?
        for section in track["sections"] as? [[String: Any]] ?? [] where section["type"] as? String == "SONG" {
            for meta in section["metadata"] as? [[String: Any]] ?? [] where meta["title"] as? String == "Album" {
                album = meta["text"] as? String
            }
        }
        let images = track["images"] as? [String: Any]
        let art = (images?["coverarthq"] as? String) ?? (images?["coverart"] as? String)
        return .match(RecognizedTrack(
            id: track["key"] as? String ?? "",
            title: track["title"] as? String ?? "?",
            artist: track["subtitle"] as? String ?? "?",
            album: album,
            isrc: track["isrc"] as? String,
            artworkURL: art.flatMap(URL.init(string:)),
            offset: (first["offset"] as? Double) ?? 0))
    }
}
