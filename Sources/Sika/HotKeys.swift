import Carbon
import Foundation
import SikaCore

/// System-wide shortcuts via Carbon's RegisterEventHotKey (no Accessibility permission needed).
final class HotKeyCenter {
    struct Shortcut {
        let keyCode: UInt32
        let modifiers: UInt32
        let display: String
        let action: String
    }

    static let shared = HotKeyCenter()
    private var handlers: [UInt32: () -> Void] = [:]
    private var refs: [EventHotKeyRef] = []
    private var nextID: UInt32 = 1
    private var installed = false
    private(set) var registered: [Shortcut] = []

    static let mods = UInt32(controlKey | optionKey | cmdKey)

    /// The default set, shown in Settings.
    static func defaults() -> [(UInt32, String, String)] {
        [(UInt32(kVK_ANSI_L), "⌃⌥⌘L", "Show / hide lyrics panel"),
         (UInt32(kVK_ANSI_R), "⌃⌥⌘R", "Re-identify song"),
         (UInt32(kVK_ANSI_RightBracket), "⌃⌥⌘]", "Lyrics earlier (+0.25 s)"),
         (UInt32(kVK_ANSI_LeftBracket), "⌃⌥⌘[", "Lyrics later (−0.25 s)"),
         (UInt32(kVK_ANSI_P), "⌃⌥⌘P", "Pronunciation on / off")]
    }

    func register(keyCode: UInt32, modifiers: UInt32 = HotKeyCenter.mods, display: String, action: String,
                  _ handler: @escaping () -> Void) {
        installHandlerIfNeeded()
        let id = nextID
        nextID += 1
        var ref: EventHotKeyRef?
        let status = RegisterEventHotKey(keyCode, modifiers, EventHotKeyID(signature: OSType(0x534B_4C41), id: id), // 'SKLA'
                                         GetApplicationEventTarget(), 0, &ref)
        guard status == noErr, let ref else {
            Log.info("hotkeys: \(display) is taken by another app (status \(status))")
            return
        }
        refs.append(ref)
        handlers[id] = handler
        registered.append(Shortcut(keyCode: keyCode, modifiers: modifiers, display: display, action: action))
    }

    fileprivate func fire(_ id: UInt32) {
        DispatchQueue.main.async { self.handlers[id]?() }
    }

    private func installHandlerIfNeeded() {
        guard !installed else { return }
        installed = true
        var spec = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
        InstallEventHandler(GetApplicationEventTarget(), { _, event, _ in
            var hk = EventHotKeyID()
            let s = GetEventParameter(event, EventParamName(kEventParamDirectObject), EventParamType(typeEventHotKeyID),
                                      nil, MemoryLayout<EventHotKeyID>.size, nil, &hk)
            if s == noErr { HotKeyCenter.shared.fire(hk.id) }
            return noErr
        }, 1, &spec, nil, nil)
    }
}
