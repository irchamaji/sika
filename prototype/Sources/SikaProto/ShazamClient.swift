import Foundation

/// Minimal client for Shazam's (unofficial) discovery endpoint, the one the Shazam apps use.
/// No account or API key needed. Unofficial: it may change or rate-limit without notice.
struct ShazamClient {
    struct Match {
        let title: String
        let artist: String
        let album: String?
        let isrc: String?
        let shazamKey: String
        let coverArt: URL?
        /// Position in the song (seconds) where the *sample started*, as reported by Shazam.
        let offset: Double
        let timeSkew: Double?
        let frequencySkew: Double?
    }

    enum Result {
        case match(Match)
        case noMatch(retryAfterMs: Int?)
    }

    var session: URLSession = .shared

    func recognize(_ signature: ShazamSignature) async throws -> Result {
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

        let nowMs = Int(Date().timeIntervalSince1970 * 1000)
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

        let (data, resp) = try await session.data(for: req)
        guard let http = resp as? HTTPURLResponse, http.statusCode == 200 else {
            let code = (resp as? HTTPURLResponse)?.statusCode ?? -1
            throw NSError(domain: "Shazam", code: code, userInfo: [NSLocalizedDescriptionKey:
                "HTTP \(code): \(String(data: data.prefix(300), encoding: .utf8) ?? "")"])
        }
        let json = try JSONSerialization.jsonObject(with: data) as? [String: Any] ?? [:]
        let matches = json["matches"] as? [[String: Any]] ?? []
        guard let first = matches.first, let track = json["track"] as? [String: Any] else {
            return .noMatch(retryAfterMs: json["retryms"] as? Int)
        }

        var album: String?
        for section in track["sections"] as? [[String: Any]] ?? [] where section["type"] as? String == "SONG" {
            for meta in section["metadata"] as? [[String: Any]] ?? [] where meta["title"] as? String == "Album" {
                album = meta["text"] as? String
            }
        }
        let images = track["images"] as? [String: Any]
        return .match(Match(
            title: track["title"] as? String ?? "?",
            artist: track["subtitle"] as? String ?? "?",
            album: album,
            isrc: track["isrc"] as? String,
            shazamKey: track["key"] as? String ?? "",
            coverArt: (images?["coverarthq"] as? String ?? images?["coverart"] as? String).flatMap(URL.init(string:)),
            offset: (first["offset"] as? Double) ?? 0,
            timeSkew: first["timeskew"] as? Double,
            frequencySkew: first["frequencyskew"] as? Double))
    }
}
