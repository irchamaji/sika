using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sika.Core.Recognition;

/// <summary>
/// Recognizer that talks to Shazam's (unofficial) discovery endpoint, the one the Shazam apps use.
/// No account or API key. Unofficial: it may change or rate-limit without notice.
/// </summary>
public sealed class ShazamRecognizer : IRecognizer
{
    public sealed class ShazamException(string message, int? status = null) : Exception(message)
    {
        public int? Status { get; } = status;
    }

    private static readonly HttpClient SharedClient = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly HttpClient _client;

    public ShazamRecognizer(HttpClient? client = null) => _client = client ?? SharedClient;

    public async Task<RecognitionResult> RecognizeAsync(short[] samples16k, CancellationToken ct = default)
    {
        var signature = ShazamSignatureGenerator.SignatureFrom(samples16k);
        if (signature.DurationSeconds < 3)
            throw new ShazamException($"clip too short ({signature.DurationSeconds:0.0}s, need ≥3s)");
        using var request = Request(signature, DateTimeOffset.UtcNow);
        using var response = await _client.SendAsync(request, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if ((int)response.StatusCode != 200)
        {
            var text = Encoding.UTF8.GetString(body, 0, Math.Min(300, body.Length));
            throw new ShazamException($"Shazam HTTP {(int)response.StatusCode}: {text}", (int)response.StatusCode);
        }
        return Parse(body);
    }

    internal static HttpRequestMessage Request(ShazamSignature signature, DateTimeOffset now)
    {
        var u1 = Guid.NewGuid().ToString().ToUpperInvariant();
        var u2 = Guid.NewGuid().ToString().ToUpperInvariant();
        var url = $"https://amp.shazam.com/discovery/v5/en/US/android/-/tag/{u1}/{u2}" +
                  "?sync=true&webv3=true&sampling=true&connected=&shazamapiversion=v3&sharehub=true&video=v3";
        var nowMs = now.ToUnixTimeMilliseconds();
        var body = new JsonObject
        {
            ["timezone"] = TimeZoneId(),
            ["timestamp"] = nowMs,
            ["signature"] = new JsonObject
            {
                ["uri"] = signature.DataUri(),
                ["samplems"] = (long)(signature.DurationSeconds * 1000),
                ["timestamp"] = nowMs,
            },
            ["geolocation"] = new JsonObject(),
            ["context"] = new JsonObject(),
        };
        var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        req.Headers.TryAddWithoutValidation("Content-Language", "en-US");
        req.Headers.TryAddWithoutValidation("User-Agent", "Dalvik/2.1.0 (Linux; U; Android 13; Pixel 7 Build/TQ3A.230805.001)");
        return req;
    }

    /// <summary>IANA zone id ("Asia/Jakarta"); Windows ids are converted when possible.</summary>
    private static string TimeZoneId()
    {
        var tz = TimeZoneInfo.Local;
        if (tz.HasIanaId) return tz.Id;
        return TimeZoneInfo.TryConvertWindowsIdToIanaId(tz.Id, out var iana) ? iana : "UTC";
    }

    /// <summary>Parses a discovery response body.</summary>
    internal static RecognitionResult Parse(ReadOnlySpan<byte> data)
    {
        var json = JsonNode.Parse(data.ToArray()) as JsonObject ?? new JsonObject();
        var matches = json["matches"] as JsonArray;
        var track = json["track"] as JsonObject;
        if (matches is null || matches.Count == 0 || track is null)
        {
            var retryMs = Number(json["retryms"]);
            return new RecognitionResult.NoMatch(retryMs is { } ms ? ms / 1000 : null);
        }
        string? album = null;
        if (track["sections"] is JsonArray sections)
        {
            foreach (var section in sections.OfType<JsonObject>())
            {
                if (Str(section["type"]) != "SONG" || section["metadata"] is not JsonArray meta) continue;
                foreach (var m in meta.OfType<JsonObject>())
                    if (Str(m["title"]) == "Album") album = Str(m["text"]);
            }
        }
        var images = track["images"] as JsonObject;
        var art = Str(images?["coverarthq"]) ?? Str(images?["coverart"]);
        var first = matches[0] as JsonObject;
        return new RecognitionResult.Match(new RecognizedTrack(
            Id: Str(track["key"]) ?? "",
            Title: Str(track["title"]) ?? "?",
            Artist: Str(track["subtitle"]) ?? "?",
            Album: album,
            Isrc: Str(track["isrc"]),
            ArtworkUrl: art,
            Offset: Number(first?["offset"]) ?? 0));
    }

    private static string? Str(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static double? Number(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.GetValueKind() != JsonValueKind.Number) return null;
        return v.GetValue<double>();
    }
}
