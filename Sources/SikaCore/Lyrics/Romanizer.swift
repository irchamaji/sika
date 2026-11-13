import Foundation

/// Shows non-Latin lyrics as *pronunciation* in Latin letters (not translation). On-device, no network.
///
/// - Japanese: CFStringTokenizer (ja) Latin transcription: dictionary readings in context
///   (今日 → kyou), with particles fixed (は→wa, へ→e, を→o).
/// - Chinese: CFStringTransform Mandarin→Latin (pinyin with tone marks).
/// - Korean: own Revised Romanization converter (사랑해 → saranghae), because ICU's gives "salanghae".
/// - Other scripts (Cyrillic, Greek, Thai, …): CFStringTransform Any→Latin.
/// Latin words inside a line are kept as they are.
public enum Romanizer {
    public enum Hint: Sendable, Equatable {
        case japanese   // the song has kana, so kanji-only lines are Japanese too
        case chinese
        case none
    }

    struct Scripts: OptionSet {
        let rawValue: Int
        static let kana = Scripts(rawValue: 1)
        static let han = Scripts(rawValue: 2)
        static let hangul = Scripts(rawValue: 4)
        static let otherNonLatin = Scripts(rawValue: 8)
    }

    static func scripts(in s: String) -> Scripts {
        var r: Scripts = []
        for u in s.unicodeScalars {
            switch u.value {
            case 0x3040...0x30FF, 0x31F0...0x31FF, 0xFF66...0xFF9F: r.insert(.kana)
            case 0x4E00...0x9FFF, 0x3400...0x4DBF, 0xF900...0xFAFF, 0x20000...0x2FA1F: r.insert(.han)
            case 0xAC00...0xD7A3, 0x1100...0x11FF, 0x3130...0x318F: r.insert(.hangul)
            default:
                if u.properties.isAlphabetic, !Self.isLatinish(u) { r.insert(.otherNonLatin) }
            }
        }
        return r
    }

    private static func isLatinish(_ u: Unicode.Scalar) -> Bool {
        // ASCII, Latin-1 Supplement, Latin Extended A/B/Additional, IPA, combining marks, fullwidth ASCII
        switch u.value {
        case 0x0000...0x024F, 0x0250...0x02FF, 0x0300...0x036F, 0x1E00...0x1EFF, 0xFF01...0xFF5E: return true
        default: return false
        }
    }

    /// True if the text has letters that aren't Latin.
    public static func needsRomanization(_ s: String) -> Bool { !scripts(in: s).isEmpty }

    /// Song-level hint: any kana anywhere → Japanese; else Han → Chinese.
    public static func hint(for texts: [String]) -> Hint {
        var all: Scripts = []
        for t in texts { all.formUnion(scripts(in: t)) }
        if all.contains(.kana) { return .japanese }
        if all.contains(.han) { return .chinese }
        return .none
    }

    /// Pronunciation in Latin letters, or nil when the text is already Latin.
    public static func romanize(_ text: String, hint: Hint = .none) -> String? {
        let sc = scripts(in: text)
        guard !sc.isEmpty else { return nil }
        var out: String
        if sc.contains(.kana) || (sc.contains(.han) && hint == .japanese) {
            out = japanese(text)
        } else if sc.contains(.hangul) {
            out = korean(text)
            if sc.contains(.han) { out = transform(out, kCFStringTransformMandarinLatin) }
        } else if sc.contains(.han) {
            out = transform(text, kCFStringTransformMandarinLatin)
        } else {
            out = transform(text, kCFStringTransformToLatin)
        }
        out = asciiPunctuation(out)
        out = out.replacingOccurrences(of: #"\s+"#, with: " ", options: .regularExpression)
            .replacingOccurrences(of: #"\s+([,.!?;:)\]」』])"#, with: "$1", options: .regularExpression)
            .trimmingCharacters(in: .whitespaces)
        return out.isEmpty || out == text ? nil : out
    }

    // MARK: - Japanese

    private static let particles: [String: String] = ["は": "wa", "へ": "e", "を": "o"]

    static func japanese(_ text: String) -> String {
        let ns = text as NSString
        let cf = text as CFString
        let tokenizer = CFStringTokenizerCreate(nil, cf, CFRange(location: 0, length: CFStringGetLength(cf)),
                                                kCFStringTokenizerUnitWord, Locale(identifier: "ja") as CFLocale)
        var out = ""
        var cursor = 0
        var sokuon = false                       // a lone っ/ッ: double the next consonant
        let openers: Set<Character> = ["「", "『", "（", "(", "【", "\""]
        while CFStringTokenizerAdvanceToNextToken(tokenizer) != [] {
            let r = CFStringTokenizerGetCurrentTokenRange(tokenizer)
            if r.location > cursor {                                      // gap: spaces / punctuation
                let gap = ns.substring(with: NSRange(location: cursor, length: r.location - cursor))
                if let first = gap.first, openers.contains(first), let last = out.last, !last.isWhitespace {
                    out += " "                                            // space before an opening quote
                }
                out += gap
            }
            let token = ns.substring(with: NSRange(location: r.location, length: r.length))
            cursor = r.location + r.length
            if token == "っ" || token == "ッ" { sokuon = true; continue }
            var reading: String
            if let p = particles[token] {
                reading = p
            } else if !needsRomanization(token) {
                reading = token                                            // Latin word: keep as-is
            } else if let lat = CFStringTokenizerCopyCurrentTokenAttribute(
                tokenizer, kCFStringTokenizerAttributeLatinTranscription) as? String, !lat.isEmpty {
                reading = lat
            } else {
                reading = transform(token, kCFStringTransformToLatin)    // fallback (kana → romaji)
            }
            if sokuon {
                // だ + っ + た → "datta": attach to the previous word and double the consonant.
                sokuon = false
                if let c = reading.first, c.isLetter, !"aeiou".contains(c) {
                    reading = String(c == "c" ? "t" : c) + reading       // っち → "tchi"
                }
            } else if let last = out.last, !last.isWhitespace, !openers.contains(last) {
                out += " "
            }
            out += reading
        }
        if cursor < ns.length { out += ns.substring(from: cursor) }
        // Any kana/kanji the tokenizer skipped.
        if needsRomanization(out) { out = transform(out, kCFStringTransformToLatin) }
        return fixSmallTsu(out)
    }

    /// The transcription writes a small っ as "~tsu" ("da~tsu ta"). Make it a doubled consonant
    /// joined to the next syllable ("datta"); っち → "tchi"; a trailing っ (e.g. あっ) is dropped.
    static func fixSmallTsu(_ s: String) -> String {
        var out = s.replacingOccurrences(of: #"~tsu\s*ch"#, with: "tch", options: .regularExpression)
        out = out.replacingOccurrences(of: #"~tsu\s*([bdfghjkmnpqrstvwz])"#, with: "$1$1", options: .regularExpression)
        return out.replacingOccurrences(of: "~tsu", with: "")
    }

    // MARK: - Korean (Revised Romanization, simplified)

    private static let initials = ["g", "kk", "n", "d", "tt", "r", "m", "b", "pp", "s", "ss", "", "j", "jj", "ch", "k", "t", "p", "h"]
    private static let medials = ["a", "ae", "ya", "yae", "eo", "e", "yeo", "ye", "o", "wa", "wae", "oe", "yo", "u", "wo", "we", "wi", "yu", "eu", "ui", "i"]
    /// Final consonant (jongseong) index → (sound at end of syllable, initial index it becomes before ㅇ).
    private static let finals: [(String, Int?)] = [
        ("", nil), ("k", 0), ("k", 1), ("k", 0), ("n", 2), ("n", 2), ("n", 2), ("t", 3), ("l", 5), ("k", 0),
        ("m", 6), ("l", 7), ("l", 9), ("l", 16), ("p", 17), ("l", 5), ("m", 6), ("p", 7), ("p", 9), ("t", 9),
        ("t", 10), ("ng", nil), ("t", 12), ("t", 14), ("k", 15), ("t", 16), ("p", 17), ("t", nil),
    ]

    static func korean(_ text: String) -> String {
        // Decompose syllables first so sound changes can look at the next syllable.
        enum Piece { case syllable(i: Int, m: Int, f: Int), other(Character) }
        var pieces: [Piece] = []
        for ch in text {
            if let u = ch.unicodeScalars.first, ch.unicodeScalars.count == 1, (0xAC00...0xD7A3).contains(u.value) {
                let v = Int(u.value) - 0xAC00
                pieces.append(.syllable(i: v / (21 * 28), m: (v % (21 * 28)) / 28, f: v % 28))
            } else {
                pieces.append(.other(ch))
            }
        }

        var out = ""
        var carriedInitial: Int?            // final consonant moved onto this syllable (liaison)
        for (idx, piece) in pieces.enumerated() {
            guard case .syllable(var i, let m, var f) = piece else {
                if case .other(let c) = piece { out.append(c) }
                carriedInitial = nil
                continue
            }
            if let c = carriedInitial { i = c; carriedInitial = nil }

            var nextInitial: Int?
            if idx + 1 < pieces.count, case .syllable(let ni, _, _) = pieces[idx + 1] { nextInitial = ni }

            var finalSound = finals[f].0
            if let ni = nextInitial {
                let aspirated: [Int: Int] = [0: 15, 3: 16, 12: 14]          // ㄱ→ㅋ, ㄷ→ㅌ, ㅈ→ㅊ
                if ni == 11, f != 0, f != 21 {                 // next starts with silent ㅇ → liaison
                    if f == 27 { f = 0; finalSound = "" }       // ㅎ disappears (좋아 → joa)
                    else if let moved = finals[f].1 { carriedInitial = moved; finalSound = "" }
                } else if [27, 6, 15].contains(f), let asp = aspirated[ni] {
                    // ㅎ + ㄱ/ㄷ/ㅈ → k/t/ch (이렇게 → ireoke, 좋다 → jota, 많다 → manta)
                    carriedInitial = asp
                    finalSound = f == 6 ? "n" : f == 15 ? "l" : ""
                } else if ni == 18, let asp = ["k": 15, "t": 16, "p": 17][finalSound] {
                    // ㄱ/ㄷ/ㅂ + ㅎ → k/t/p (야속한 → yasokan, 축하 → chuka)
                    carriedInitial = asp
                    finalSound = ""
                } else if ni == 2 || ni == 6 {                  // before ㄴ/ㅁ: nasalisation
                    switch finalSound {
                    case "k": finalSound = "ng"
                    case "t": finalSound = "n"
                    case "p": finalSound = "m"
                    default: break
                    }
                } else if ni == 5, finalSound == "n" {          // ㄴ+ㄹ → ll (신라 → silla)
                    finalSound = "l"
                }
            }
            var initial = initials[i]
            // ㄹ or ㄴ right after a final "l" is "l" (빨리 ppalli, 신라 silla, 설날 seollal)
            if i == 5 || i == 2, carriedFromPrevious(out), out.last == "l" { initial = "l" }
            out += initial + medials[m] + finalSound
        }
        return out
    }

    /// The previous character came from a Hangul syllable we just wrote (not from Latin text).
    private static func carriedFromPrevious(_ out: String) -> Bool {
        guard let last = out.last else { return false }
        return last.isLetter && last.isASCII
    }

    // MARK: - Helpers

    static func transform(_ s: String, _ t: CFString) -> String {
        let m = NSMutableString(string: s)
        CFStringTransform(m, nil, t, false)
        return m as String
    }

    private static let punctuation: [Character: String] = [
        "。": ".", "、": ",", "，": ",", "．": ".", "！": "!", "？": "?", "：": ":", "；": ";",
        "「": "\"", "」": "\"", "『": "\"", "』": "\"", "（": "(", "）": ")", "【": "[", "】": "]",
        "〜": "~", "～": "~", "…": "…", "・": " ", "　": " ", "ー": "-",
    ]

    static func asciiPunctuation(_ s: String) -> String {
        var out = ""
        for ch in s { out += punctuation[ch] ?? String(ch) }
        return transform(out, kCFStringTransformFullwidthHalfwidth)
    }
}

public extension Lyrics {
    /// A copy with `pronunciation` filled for non-Latin lines (nil for lines that are already Latin).
    func withPronunciation() -> Lyrics {
        let hint = Romanizer.hint(for: lines.map(\.text) + (plain.map { [$0] } ?? []))
        guard hint != .none || lines.contains(where: { Romanizer.needsRomanization($0.text) }) else { return self }
        let romanized = lines.map { LyricLine(time: $0.time, text: $0.text,
                                              pronunciation: Romanizer.romanize($0.text, hint: hint)) }
        return Lyrics(source: source, lines: romanized, plain: plain, instrumental: instrumental, duration: duration)
    }

    /// Script hint for this song's lyrics (used for titles too).
    var romanizationHint: Romanizer.Hint { Romanizer.hint(for: lines.map(\.text) + (plain.map { [$0] } ?? [])) }
}
