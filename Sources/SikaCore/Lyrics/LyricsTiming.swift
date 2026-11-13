import Foundation

/// Timing helpers for the offset editor and click-to-sync. Pure.
public enum LyricsTiming {
    /// Offsets are kept to 0.05 s steps (finer is below what anyone can see).
    public static func rounded(_ seconds: Double) -> Double {
        ((seconds * 20).rounded() / 20 * 100).rounded() / 100
    }

    /// Offset that makes a line starting at `lineTime` the current line when the song is at `position`.
    /// A small lead (0.1 s) makes the clicked line show immediately instead of flickering on the boundary.
    public static func offset(toShow lineTime: Double, at position: Double) -> Double {
        rounded(lineTime - position + 0.1)
    }

    /// "1:23" style.
    public static func clock(_ seconds: Double) -> String {
        let s = max(0, Int(seconds.rounded(.down)))
        return "\(s / 60):\(String(format: "%02d", s % 60))"
    }
}
