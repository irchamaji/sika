import Foundation

/// The "System Audio Recording" (kTCCServiceAudioCapture) permission, as macOS reports it.
///
/// Why this exists: without permission, a Core Audio tap delivers pure digital silence instead of an
/// error, and so does a Mac where nothing is playing. Silence alone can't tell the two apart, so we
/// ask TCC directly via its preflight call (private, but the standard approach for process taps,
/// as in Apple-sample-derived projects like AudioCap). It's resolved at runtime with dlsym, so if
/// it's ever missing we degrade to `.unknown` instead of failing.
public enum AudioCapturePermission: String, Sendable {
    case granted, denied, unknown

    private typealias Preflight = @convention(c) (CFString, CFDictionary?) -> Int

    private static let preflight: Preflight? = {
        guard let handle = dlopen("/System/Library/PrivateFrameworks/TCC.framework/Versions/A/TCC", RTLD_NOW),
              let sym = dlsym(handle, "TCCAccessPreflight") else { return nil }
        return unsafeBitCast(sym, to: Preflight.self)
    }()

    /// Status for *this* app. Cheap; safe to call every few seconds.
    public static func check() -> AudioCapturePermission {
        guard let preflight else { return .unknown }
        switch preflight("kTCCServiceAudioCapture" as CFString, nil) {
        case 0: return .granted
        case 1: return .denied
        default: return .unknown          // not decided yet, or an unexpected answer
        }
    }

    /// Whether to tell the user "sika can't hear your Mac".
    /// - silentFor: how long capture has been pure digital silence.
    /// - heardSound: capture has delivered real (non-zero) audio at some point since launch.
    public static func looksBlocked(_ p: AudioCapturePermission, silentFor: TimeInterval, heardSound: Bool,
                                    deniedAfter: TimeInterval = 3, unknownAfter: TimeInterval = 60) -> Bool {
        switch p {
        case .granted: return false                                   // silence = nothing is playing
        case .denied: return silentFor >= deniedAfter
        case .unknown: return !heardSound && silentFor >= unknownAfter  // never heard anything at all
        }
    }
}
