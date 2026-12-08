import AppKit
import ServiceManagement
import SikaCore
import SwiftUI

/// The Settings window (⌘,). A plain NSWindow hosting SwiftUI, since the app has no SwiftUI App scene.
final class SettingsWindowController {
    enum Tab: Hashable { case general, panel, stage, shortcuts, about }
    final class Selection: ObservableObject { @Published var tab: Tab = .general }

    private var window: NSWindow?
    private let settings: AppSettings
    private let paths: AppPaths
    private let updater: AppUpdater
    private let selection = Selection()
    /// Builds the diagnostics text (set by AppDelegate).
    var diagnostics: () -> String = { "" }
    /// Plays the lyrics window's intro animation again (set by AppDelegate).
    var replayStageIntro: () -> Void = {}

    init(settings: AppSettings, paths: AppPaths, updater: AppUpdater) {
        self.settings = settings
        self.paths = paths
        self.updater = updater
    }

    func show(_ tab: Tab? = nil) {
        if let tab { selection.tab = tab }
        if window == nil {
            let view = SettingsView(settings: settings, paths: paths, updater: updater, selection: selection,
                                    diagnostics: { [weak self] in self?.diagnostics() ?? "" },
                                    replayStageIntro: { [weak self] in self?.replayStageIntro() })
            let w = NSWindow(contentViewController: NSHostingController(rootView: view))
            w.title = "Sika Settings"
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
    let updater: AppUpdater
    @ObservedObject var selection: SettingsWindowController.Selection
    let diagnostics: () -> String
    let replayStageIntro: () -> Void

    var body: some View {
        TabView(selection: $selection.tab) {
            GeneralTab(settings: settings).tabItem { Label("General", systemImage: "gearshape") }.tag(SettingsWindowController.Tab.general)
            PanelTab(settings: settings).tabItem { Label("Lyrics Panel", systemImage: "text.bubble") }.tag(SettingsWindowController.Tab.panel)
            StageTab(settings: settings, replayIntro: replayStageIntro).tabItem { Label("Lyrics Window", systemImage: "music.note.tv") }.tag(SettingsWindowController.Tab.stage)
            ShortcutsTab().tabItem { Label("Shortcuts", systemImage: "keyboard") }.tag(SettingsWindowController.Tab.shortcuts)
            AboutTab(settings: settings, paths: paths, updater: updater, diagnostics: diagnostics).tabItem { Label("About", systemImage: "info.circle") }.tag(SettingsWindowController.Tab.about)
        }
        .frame(width: 560, height: 640)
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
                Picker("Listen to", selection: $settings.listenMode) {
                    ForEach(AppSettings.ListenMode.allCases) { Text($0.label).tag($0) }
                }
                Text(listenCaption).font(.caption).foregroundStyle(.secondary)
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
                Toggle("Open Sika at login", isOn: Binding(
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

    private var listenCaption: String {
        switch settings.listenMode {
        case .systemAudio:
            return "Sika recognises what your Mac plays. Choose the microphone to recognise music playing around you: in a café, the office, on TV."
        case .microphone:
            return "Sika recognises music playing around you through the microphone. It doesn’t hear what the Mac plays through headphones."
        case .both:
            return "While the Mac plays something, Sika listens to that. When the Mac has been quiet for 3 seconds, it listens to the microphone instead. The microphone stays on the whole time."
        case .pearDesktop:
            return "While the YouTube Music app Pear Desktop plays, Sika takes the song and its exact position from it: no Shazam, and the lyrics stay in time through seeks and pauses. In Pear Desktop turn on Plugins → API Server, then quit and reopen it once. The first time, it asks you to allow “sika”. When it isn’t playing, Sika listens to what the Mac plays."
        }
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
        VStack(spacing: 0) {
            PanelLivePreview(settings: settings)
                .padding(.horizontal, 20)
                .padding(.top, 12)
            Form {
                Section("Text") {
                    LabeledContent("Size") {
                        HStack {
                            Slider(value: $settings.panelFontSize, in: 14...56, step: 1)
                            Text("\(Int(settings.panelFontSize)) pt").monospacedDigit().frame(width: 44, alignment: .trailing)
                        }
                    }
                    Picker("Font", selection: $settings.panelFontDesign) {
                        ForEach(AppSettings.PanelFontDesign.allCases) { Text($0.label).tag($0) }
                    }
                    .pickerStyle(.segmented)
                    Toggle("Bold", isOn: $settings.panelBold)
                    ColorPicker("Current line", selection: $settings.panelTextColor, supportsOpacity: false)
                    ColorPicker("Next line & pronunciation", selection: $settings.panelSecondaryColor, supportsOpacity: false)
                    Picker("Alignment", selection: $settings.panelAlignment) {
                        ForEach(AppSettings.PanelAlignment.allCases) { Text($0.label).tag($0) }
                    }
                    .pickerStyle(.segmented)
                }
                Section("Background") {
                    Picker("Style", selection: $settings.panelBackground) {
                        ForEach(AppSettings.PanelBackground.allCases) { Text($0.label).tag($0) }
                    }
                    .pickerStyle(.segmented)
                    ColorPicker("Colour", selection: $settings.panelBackgroundColor, supportsOpacity: false)
                        .disabled(settings.panelBackground == .none)
                    LabeledContent("Opacity") {
                        HStack {
                            Slider(value: $settings.panelBackgroundOpacity, in: 0...1)
                            Text("\(Int(settings.panelBackgroundOpacity * 100))%").monospacedDigit().frame(width: 44, alignment: .trailing)
                        }
                    }
                    .disabled(settings.panelBackground == .none)
                }
                Section("Behaviour") {
                    Toggle("Show the lyrics panel", isOn: $settings.panelVisible)
                    Toggle("Show the next line", isOn: $settings.panelShowNextLine)
                    Toggle("Show pronunciation for Japanese / Korean / Chinese lines", isOn: $settings.panelShowPronunciation)
                    Toggle("Show controls when the pointer is over the panel", isOn: $settings.panelShowControls)
                    Toggle("Hide when music pauses", isOn: $settings.panelHideWhenPaused)
                    Toggle("Click-through (the panel ignores the mouse)", isOn: $settings.panelClickThrough)
                }
                Section {
                    Button("Reset Appearance") { settings.resetPanelAppearance() }
                    Text("Drag the panel to move it. Drag any edge, or the bottom-right corner, to resize.")
                        .font(.caption).foregroundStyle(.secondary)
                }
            }
            .formStyle(.grouped)
        }
    }
}

/// The real panel view with sample lyrics, over a colourful backdrop so transparency is visible.
private struct PanelLivePreview: View {
    @ObservedObject var settings: AppSettings
    @StateObject private var model = PanelModel()

    var body: some View {
        ZStack {
            LinearGradient(colors: [.orange, .pink, .purple, .teal], startPoint: .topLeading, endPoint: .bottomTrailing)
            LyricsPanelView(model: model, settings: settings,
                            actions: PanelActions(reidentify: {}, earlier: {}, later: {}, hide: {}, openPrivacySettings: {}))
                .padding(14)
        }
        .frame(height: max(120, settings.panelFontSize * 4.6))
        .clipShape(RoundedRectangle(cornerRadius: 10))
        .onAppear { model.content = Self.sample }
    }

    static let sample: PanelContent? = {
        var np = NowPlaying()
        np.status = .tracking
        np.track = RecognizedTrack(id: "preview", title: "夜に駆ける", artist: "YOASOBI", album: nil, isrc: nil,
                                   artworkURL: nil, offset: 0)
        np.lyrics = Lyrics(source: "preview", lines: LRCParser.parse("[00:01]沈むように溶けてゆくように\n[00:09]二人だけの空が広がる夜に"),
                           plain: nil).withPronunciation()
        np.lineIndex = 0
        return PanelContent.make(for: np, songShownAt: nil)
    }()
}

private struct StageTab: View {
    @ObservedObject var settings: AppSettings
    let replayIntro: () -> Void

    var body: some View {
        VStack(spacing: 0) {
            Form {
                Toggle("Show the lyrics window", isOn: $settings.stageVisible)
                Text("Every line of the song, large. Full screen: the green button, double-click, F or ⌃⌘F; Esc leaves it. "
                     + "The Aa button in the window changes the look while you watch.")
                    .font(.caption).foregroundStyle(.secondary)
            }
            .formStyle(.grouped)
            .frame(height: 110)
            .scrollDisabled(true)
            StageAppearanceForm(settings: settings, replayIntro: settings.stageVisible ? replayIntro : nil)
        }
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
    @ObservedObject var settings: AppSettings
    let paths: AppPaths
    let updater: AppUpdater
    let diagnostics: () -> String
    @State private var copied = false

    var body: some View {
        Form {
            Section("Sika") {
                LabeledContent("Recognition", value: ["systemAudio": "Shazam (system audio)", "microphone": "Shazam (microphone)",
                                                      "both": "Shazam (system audio, else microphone)",
                                                      "pearDesktop": "Pear Desktop, else Shazam (system audio)"][settings.listenMode.rawValue]!)
                LabeledContent("Lyrics", value: "LRCLIB + your own .lrc files")
                LabeledContent("Version", value: Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "dev")
            }
            if updater.isAvailable {
                Section("Updates") {
                    Toggle("Check for updates automatically", isOn: Binding(
                        get: { updater.checksAutomatically }, set: { updater.checksAutomatically = $0 }))
                    Button("Check for Updates…") { updater.checkForUpdates() }
                }
            }
            Section("Folders") {
                Button("Open My Lyrics Folder") { open(paths.localLyrics) }
                Button("Open Data Folder") { open(paths.root) }
                Button("Open Log") { NSWorkspace.shared.open(Log.fileURL) }
            }
            Section("Permission") {
                Button("Open Screen & System Audio Recording Settings") { PrivacySettings.open(.systemAudio) }
                Text("Sika needs “System Audio Recording” to hear what your Mac plays.")
                    .font(.caption).foregroundStyle(.secondary)
                Button("Open Microphone Settings") { PrivacySettings.open(.microphone) }
                Text("Only needed when Sika listens to the microphone (Settings → General → Listen to).")
                    .font(.caption).foregroundStyle(.secondary)
            }
            Section("Troubleshooting") {
                Button(copied ? "Copied ✓" : "Copy Diagnostics") {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(diagnostics(), forType: .string)
                    copied = true
                }
                Text("Copies the app state and the last 80 log lines. No audio is ever included.")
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
    /// Privacy & Security → Screen & System Audio Recording, or → Microphone.
    static func open(_ input: AudioInput) {
        let pane = input == .microphone ? "Privacy_Microphone" : "Privacy_ScreenCapture"
        NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?\(pane)")!)
    }
}
