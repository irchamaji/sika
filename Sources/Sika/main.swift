import AppKit

// Menu-bar only app (LSUIElement in Info.plist; accessory policy as a fallback when run unbundled).
let app = NSApplication.shared
let delegate = AppDelegate()
app.delegate = delegate
app.setActivationPolicy(.accessory)
app.run()
