import AppKit
import ServiceManagement
import SikaCore
import SwiftUI

/// The Settings window (⌘,). A plain NSWindow hosting SwiftUI, since the app has no SwiftUI App scene.
final class SettingsWindowController {
    private var window: NSWindow?
    private let settings: AppSettings
    private let paths: AppPaths

    init(settings: AppSettings, paths: AppPaths) {
        self.settings = settings
        self.paths = paths
    }

    func show() {
        if window == nil {
            let w = NSWindow(contentViewController: NSHostingController(rootView: SettingsView(settings: settings, paths: paths)))
            w.title = "sika Settings"
            w.styleMask = [.titled, .closable]
            w.isReleasedWhenClosed = false
            w.center()
            window = w
        }
        NSApp.activate(ignoringOtherApps: true)
        window?.makeKeyAndOrderFront(nil)
    }
}

struct SettingsView: View {
    @ObservedObject var settings: AppSettings
    let paths: AppPaths

    var body: some View {
        TabView {
            GeneralTab(settings: settings).tabItem { Label("General", systemImage: "gearshape") }
            PanelTab(settings: settings).tabItem { Label("Lyrics Panel", systemImage: "text.bubble") }
            ShortcutsTab().tabItem { Label("Shortcuts", systemImage: "keyboard") }
            AboutTab(paths: paths).tabItem { Label("About", systemImage: "info.circle") }
        }
        .frame(width: 520, height: 420)
        .padding(.top, 8)
    }
}

private struct GeneralTab: View {
    @ObservedObject var settings: AppSettings
    @State private var loginStatus = SMAppService.mainApp.status
    @State private var loginError: String?

    var body: some View {
        Form {
            Section("Recognition") {
                Picker("Re-check the song every", selection: $settings.recognitionInterval) {
                    Text("5 seconds").tag(5.0)
                    Text("10 seconds").tag(10.0)
                    Text("20 seconds").tag(20.0)
                    Text("30 seconds").tag(30.0)
                }
                Text("Shorter catches song changes sooner; longer sends fewer requests to Shazam.")
                    .font(.caption).foregroundStyle(.secondary)
            }
            Section("Menu bar") {
                Toggle("Show lyrics in the menu bar", isOn: $settings.menuBarLyrics)
                Stepper("Max length: \(settings.menuBarChars) characters", value: $settings.menuBarChars, in: 20...100, step: 4)
                    .disabled(!settings.menuBarLyrics)
                Toggle("Show pronunciation instead of Japanese / Korean / Chinese script", isOn: $settings.showPronunciation)
            }
            Section("Startup") {
                Toggle("Open sika at login", isOn: Binding(
                    get: { loginStatus == .enabled || loginStatus == .requiresApproval },
                    set: { setLogin($0) }))
                if loginStatus == .requiresApproval {
                    Button("Approve in System Settings → Login Items") { SMAppService.openSystemSettingsLoginItems() }
                }
                if let loginError { Text(loginError).font(.caption).foregroundStyle(.red) }
            }
        }
        .formStyle(.grouped)
    }

    private func setLogin(_ on: Bool) {
        do {
            if on { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() }
            loginError = nil
        } catch {
            loginError = error.localizedDescription
        }
        loginStatus = SMAppService.mainApp.status
    }
}

private struct PanelTab: View {
    @ObservedObject var settings: AppSettings

    var body: some View {
        Form {
            Section("Show") {
                Toggle("Show the lyrics panel", isOn: $settings.panelVisible)
                Toggle("Show the next line", isOn: $settings.panelShowNextLine)
                Toggle("Show pronunciation under Japanese / Korean / Chinese lines", isOn: $settings.panelShowPronunciation)
                Toggle("Hide when music pauses", isOn: $settings.panelHideWhenPaused)
                Toggle("Click-through (the panel ignores the mouse)", isOn: $settings.panelClickThrough)
            }
            Section("Look") {
                HStack {
                    Text("Text size")
                    Slider(value: $settings.panelFontSize, in: 14...48, step: 1)
                    Text("\(Int(settings.panelFontSize))").monospacedDigit().frame(width: 28)
                }
                Toggle("Bold", isOn: $settings.panelBold)
                ColorPicker("Text colour", selection: $settings.panelTextColor, supportsOpacity: false)
                Picker("Background", selection: $settings.panelBackground) {
                    ForEach(AppSettings.PanelBackground.allCases) { Text($0.label).tag($0) }
                }
                Picker("Alignment", selection: $settings.panelAlignment) {
                    ForEach(AppSettings.PanelAlignment.allCases) { Text($0.label).tag($0) }
                }
                .pickerStyle(.segmented)
            }
            Text("Drag the panel to move it and drag its edges to resize. Hover it for quick controls.")
                .font(.caption).foregroundStyle(.secondary)
        }
        .formStyle(.grouped)
    }
}

private struct ShortcutsTab: View {
    var body: some View {
        Form {
            Section("Global shortcuts (work in any app)") {
                ForEach(HotKeyCenter.defaults(), id: \.1) { _, keys, action in
                    LabeledContent(action) { Text(keys).font(.system(.body, design: .monospaced)) }
                }
            }
            Text("Customisable shortcuts are planned. If one doesn't work, another app is probably using it; see the log.")
                .font(.caption).foregroundStyle(.secondary)
        }
        .formStyle(.grouped)
    }
}

private struct AboutTab: View {
    let paths: AppPaths
    var body: some View {
        Form {
            Section("sika") {
                LabeledContent("Recognition", value: "Shazam (system audio, no microphone)")
                LabeledContent("Lyrics", value: "LRCLIB + your own .lrc files")
                LabeledContent("Version", value: Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "dev")
            }
            Section("Folders") {
                Button("Open My Lyrics Folder") { open(paths.localLyrics) }
                Button("Open Data Folder") { open(paths.root) }
                Button("Open Log") { NSWorkspace.shared.open(Log.fileURL) }
            }
            Section("Permission") {
                Button("Open Screen & System Audio Recording Settings") { PrivacySettings.open() }
                Text("sika needs “System Audio Recording” to hear what your Mac plays.")
                    .font(.caption).foregroundStyle(.secondary)
            }
        }
        .formStyle(.grouped)
    }

    private func open(_ url: URL) {
        try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        NSWorkspace.shared.open(url)
    }
}

enum PrivacySettings {
    /// Privacy & Security → Screen & System Audio Recording.
    static func open() {
        let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture")!
        NSWorkspace.shared.open(url)
    }
}
