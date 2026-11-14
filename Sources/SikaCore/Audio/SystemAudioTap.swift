import AVFoundation
import CoreAudio

/// Captures what the Mac is playing using a Core Audio process tap (macOS 14.2+).
/// No microphone involved, so it works with headphones. Needs "System Audio Recording" permission.
/// Without permission macOS delivers digital silence (−120 dBFS) rather than an error.
@available(macOS 14.2, *)
public final class SystemAudioTap: AudioSource {
    public enum TapError: Error, LocalizedError {
        case status(String, OSStatus)
        public var errorDescription: String? {
            switch self { case .status(let what, let s): return "\(what) failed (OSStatus \(s))" }
        }
    }

    /// `nil` = everything the Mac plays. A PID = only that process, muted (for tests).
    public let onlyPID: pid_t?
    public var label: String { onlyPID.map { "process \($0) (muted test tap)" } ?? "system audio" }
    public private(set) var format: AVAudioFormat?

    private var tapID = AudioObjectID(kAudioObjectUnknown)
    private var aggregateID = AudioObjectID(kAudioObjectUnknown)
    private var procID: AudioDeviceIOProcID?
    private let queue = DispatchQueue(label: "sika.tap", qos: .userInteractive)

    public init(onlyPID: pid_t? = nil) { self.onlyPID = onlyPID }

    public func start(handler: @escaping (AVAudioPCMBuffer) -> Void) throws {
        let desc: CATapDescription
        if let pid = onlyPID {
            desc = CATapDescription(stereoMixdownOfProcesses: [try Self.processObject(for: pid)])
            desc.muteBehavior = .mutedWhenTapped
        } else {
            desc = CATapDescription(stereoGlobalTapButExcludeProcesses: [])
            desc.muteBehavior = .unmuted
        }
        desc.uuid = UUID()
        desc.isPrivate = true
        desc.name = "sika-tap"
        try check("AudioHardwareCreateProcessTap", AudioHardwareCreateProcessTap(desc, &tapID))

        var asbd = AudioStreamBasicDescription()
        var size = UInt32(MemoryLayout<AudioStreamBasicDescription>.size)
        var addr = AudioObjectPropertyAddress(mSelector: kAudioTapPropertyFormat,
                                              mScope: kAudioObjectPropertyScopeGlobal,
                                              mElement: kAudioObjectPropertyElementMain)
        try check("read tap format", AudioObjectGetPropertyData(tapID, &addr, 0, nil, &size, &asbd))
        guard let fmt = AVAudioFormat(streamDescription: &asbd) else { throw TapError.status("AVAudioFormat", -1) }
        format = fmt

        let outputUID = try Self.defaultOutputUID()
        let dict: [String: Any] = [
            kAudioAggregateDeviceNameKey: "sika-aggregate",
            kAudioAggregateDeviceUIDKey: UUID().uuidString,
            kAudioAggregateDeviceMainSubDeviceKey: outputUID,
            kAudioAggregateDeviceIsPrivateKey: true,
            kAudioAggregateDeviceIsStackedKey: false,
            kAudioAggregateDeviceTapAutoStartKey: true,
            kAudioAggregateDeviceSubDeviceListKey: [[kAudioSubDeviceUIDKey: outputUID]],
            kAudioAggregateDeviceTapListKey: [[kAudioSubTapDriftCompensationKey: true,
                                               kAudioSubTapUIDKey: desc.uuid.uuidString]],
        ]
        try check("AudioHardwareCreateAggregateDevice",
                  AudioHardwareCreateAggregateDevice(dict as CFDictionary, &aggregateID))
        try check("AudioDeviceCreateIOProcIDWithBlock",
                  AudioDeviceCreateIOProcIDWithBlock(&procID, aggregateID, queue) { _, inInput, _, _, _ in
            guard let buf = AVAudioPCMBuffer(pcmFormat: fmt, bufferListNoCopy: inInput, deallocator: nil) else { return }
            handler(buf)
        })
        try check("AudioDeviceStart", AudioDeviceStart(aggregateID, procID))
    }

    /// Tears the tap down. Can block inside CoreAudio, so don't call it on the main thread at
    /// quit; the private tap and aggregate device are freed automatically when the process exits.
    public func stop() {
        if aggregateID != kAudioObjectUnknown {
            AudioDeviceStop(aggregateID, procID)
            if let procID { AudioDeviceDestroyIOProcID(aggregateID, procID) }
            AudioHardwareDestroyAggregateDevice(aggregateID)
            aggregateID = AudioObjectID(kAudioObjectUnknown)
        }
        if tapID != kAudioObjectUnknown {
            AudioHardwareDestroyProcessTap(tapID)
            tapID = AudioObjectID(kAudioObjectUnknown)
        }
    }

    private func check(_ what: String, _ s: OSStatus) throws {
        if s != noErr { throw TapError.status(what, s) }
    }

    private static func defaultOutputUID() throws -> String {
        var dev = AudioDeviceID(kAudioObjectUnknown)
        var size = UInt32(MemoryLayout<AudioDeviceID>.size)
        var addr = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDefaultSystemOutputDevice,
                                              mScope: kAudioObjectPropertyScopeGlobal,
                                              mElement: kAudioObjectPropertyElementMain)
        var s = AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &addr, 0, nil, &size, &dev)
        if s != noErr { throw TapError.status("default output device", s) }
        var uid: Unmanaged<CFString>?
        size = UInt32(MemoryLayout<Unmanaged<CFString>?>.size)
        addr.mSelector = kAudioDevicePropertyDeviceUID
        s = AudioObjectGetPropertyData(dev, &addr, 0, nil, &size, &uid)
        guard s == noErr, let uid else { throw TapError.status("device UID", s) }
        return uid.takeRetainedValue() as String
    }

    /// A process that was just launched isn't known to Core Audio for a moment, so keep
    /// asking for up to `timeout` seconds before giving up (only used by `--pid` tests).
    static func processObject(for pid: pid_t, timeout: TimeInterval = 3) throws -> AudioObjectID {
        let deadline = Date().addingTimeInterval(timeout)
        while true {
            do { return try lookUpProcessObject(for: pid) } catch {
                guard Date() < deadline, kill(pid, 0) == 0 else { throw error }
                Thread.sleep(forTimeInterval: 0.1)
            }
        }
    }

    private static func lookUpProcessObject(for pid: pid_t) throws -> AudioObjectID {
        var pid = pid
        var obj = AudioObjectID(kAudioObjectUnknown)
        var size = UInt32(MemoryLayout<AudioObjectID>.size)
        var addr = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyTranslatePIDToProcessObject,
                                              mScope: kAudioObjectPropertyScopeGlobal,
                                              mElement: kAudioObjectPropertyElementMain)
        let s = AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &addr,
                                           UInt32(MemoryLayout<pid_t>.size), &pid, &size, &obj)
        if s != noErr || obj == kAudioObjectUnknown { throw TapError.status("pid \(pid) → audio process", s) }
        return obj
    }
}
