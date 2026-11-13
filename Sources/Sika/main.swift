import AppKit

// Debug: `Sika --render-preview <dir>` renders the lyrics panel with sample content to PNGs and exits.
let arguments = ProcessInfo.processInfo.arguments
if let i = arguments.firstIndex(of: "--render-preview"), arguments.indices.contains(i + 1) {
    MainActor.assumeIsolated { PanelPreview.render(to: URL(fileURLWithPath: arguments[i + 1])) }
    exit(0)
}

// Menu-bar only app (LSUIElement in Info.plist; accessory policy as a fallback when run unbundled).
let app = NSApplication.shared
let delegate = AppDelegate()
app.delegate = delegate
app.setActivationPolicy(.accessory)
app.run()
