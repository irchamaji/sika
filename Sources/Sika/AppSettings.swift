import AppKit
import SwiftUI

/// All user preferences, persisted in UserDefaults. Observed by the panel and the settings window.
final class AppSettings: ObservableObject {
    static let shared = AppSettings()
    private let d = UserDefaults.standard

    enum PanelBackground: String, CaseIterable, Identifiable {
        case blur, solid, none
        var id: String { rawValue }
        var label: String { ["blur": "Blur", "solid": "Solid", "none": "None"][rawValue]! }
    }

    enum PanelAlignment: String, CaseIterable, Identifiable {
        case leading, center, trailing
        var id: String { rawValue }
        var label: String { ["leading": "Left", "center": "Center", "trailing": "Right"][rawValue]! }
        var text: TextAlignment { [.leading: .leading, .center: .center, .trailing: .trailing][self]! }
        var horizontal: HorizontalAlignment { [.leading: .leading, .center: .center, .trailing: .trailing][self]! }
    }

    // MARK: General
    @Published var recognitionInterval: Double { didSet { d.set(recognitionInterval, forKey: "recognitionInterval") } }
    @Published var showPronunciation: Bool { didSet { d.set(showPronunciation, forKey: "showPronunciation") } }
    /// What Sika listens to. The microphone is off by default.
    @Published var listenMode: ListenMode { didSet { d.set(listenMode.rawValue, forKey: "listenMode") } }

    enum ListenMode: String, CaseIterable, Identifiable {
        /// What the Mac plays (the default).
        case systemAudio
        /// The microphone only: music in the room, a café, a TV.
        case microphone
        /// Both: what the Mac plays while it plays, otherwise the microphone.
        case both
        /// Pear Desktop (YouTube Music app) says the song and its exact position while it plays;
        /// otherwise what the Mac plays, through Shazam.
        case pearDesktop
        var id: String { rawValue }
        var label: String {
            ["systemAudio": "What the Mac plays", "microphone": "The microphone",
             "both": "The Mac, else the microphone",
             "pearDesktop": "YouTube Music app (Pear Desktop), else the Mac"][rawValue]!
        }
        var menuTitle: String {
            ["systemAudio": "Mac Audio", "microphone": "Microphone",
             "both": "Mac Audio, Then Microphone",
             "pearDesktop": "YouTube Music App (Pear Desktop), Then Mac Audio"][rawValue]!
        }
        var usesMicrophone: Bool { self == .microphone || self == .both }
    }

    // MARK: Menu bar
    @Published var menuBarLyrics: Bool { didSet { d.set(menuBarLyrics, forKey: "menuBarLyrics") } }
    @Published var menuBarChars: Int { didSet { d.set(menuBarChars, forKey: "menuBarChars") } }

    // MARK: Floating panel
    @Published var panelVisible: Bool { didSet { d.set(panelVisible, forKey: "panelVisible") } }
    @Published var panelShowNextLine: Bool { didSet { d.set(panelShowNextLine, forKey: "panelShowNextLine") } }
    @Published var panelShowPronunciation: Bool { didSet { d.set(panelShowPronunciation, forKey: "panelShowPronunciation") } }
    @Published var panelFontSize: Double { didSet { d.set(panelFontSize, forKey: "panelFontSize") } }
    @Published var panelBold: Bool { didSet { d.set(panelBold, forKey: "panelBold") } }
    @Published var panelTextColor: Color { didSet { d.set(panelTextColor.hex, forKey: "panelTextColor") } }
    @Published var panelBackground: PanelBackground { didSet { d.set(panelBackground.rawValue, forKey: "panelBackground") } }
    @Published var panelAlignment: PanelAlignment { didSet { d.set(panelAlignment.rawValue, forKey: "panelAlignment") } }
    @Published var panelClickThrough: Bool { didSet { d.set(panelClickThrough, forKey: "panelClickThrough") } }
    @Published var panelHideWhenPaused: Bool { didSet { d.set(panelHideWhenPaused, forKey: "panelHideWhenPaused") } }
    /// Colour of the next line and the pronunciation.
    @Published var panelSecondaryColor: Color { didSet { d.set(panelSecondaryColor.hex, forKey: "panelSecondaryColor") } }
    @Published var panelBackgroundColor: Color { didSet { d.set(panelBackgroundColor.hex, forKey: "panelBackgroundColor") } }
    /// 0 = fully transparent, 1 = opaque. Applies to the blur and solid backgrounds.
    @Published var panelBackgroundOpacity: Double { didSet { d.set(panelBackgroundOpacity, forKey: "panelBackgroundOpacity") } }
    @Published var panelFontDesign: PanelFontDesign { didSet { d.set(panelFontDesign.rawValue, forKey: "panelFontDesign") } }
    /// The small buttons that appear when the pointer is over the panel.
    @Published var panelShowControls: Bool { didSet { d.set(panelShowControls, forKey: "panelShowControls") } }

    enum PanelFontDesign: String, CaseIterable, Identifiable {
        case rounded, standard, serif, monospaced
        var id: String { rawValue }
        var label: String { ["rounded": "Rounded", "standard": "Default", "serif": "Serif", "monospaced": "Mono"][rawValue]! }
        var design: Font.Design {
            switch self { case .rounded: .rounded; case .standard: .default; case .serif: .serif; case .monospaced: .monospaced }
        }
    }

    /// Back to the default look (keeps size and position of the panel window).
    func resetPanelAppearance() {
        panelFontSize = 24; panelBold = true; panelFontDesign = .rounded
        panelTextColor = .white; panelSecondaryColor = Color(hex: "#D9D9D9")!
        panelBackground = .blur; panelBackgroundColor = .black; panelBackgroundOpacity = 0.55
        panelAlignment = .center
    }

    private init() {
        let ud = UserDefaults.standard
        func bool(_ k: String, _ def: Bool) -> Bool { ud.object(forKey: k) as? Bool ?? def }
        func dbl(_ k: String, _ def: Double) -> Double { ud.object(forKey: k) as? Double ?? def }
        recognitionInterval = dbl("recognitionInterval", 10)
        showPronunciation = bool("showPronunciation", true)
        listenMode = ListenMode(rawValue: ud.string(forKey: "listenMode") ?? "") ?? .systemAudio
        menuBarLyrics = bool("menuBarLyrics", true)
        menuBarChars = ud.object(forKey: "menuBarChars") as? Int ?? 48
        panelVisible = bool("panelVisible", true)
        panelShowNextLine = bool("panelShowNextLine", true)
        panelShowPronunciation = bool("panelShowPronunciation", true)
        panelFontSize = dbl("panelFontSize", 24)
        panelBold = bool("panelBold", true)
        panelTextColor = Color(hex: ud.string(forKey: "panelTextColor") ?? "") ?? .white
        panelBackground = PanelBackground(rawValue: ud.string(forKey: "panelBackground") ?? "") ?? .blur
        panelAlignment = PanelAlignment(rawValue: ud.string(forKey: "panelAlignment") ?? "") ?? .center
        panelClickThrough = bool("panelClickThrough", false)
        panelHideWhenPaused = bool("panelHideWhenPaused", true)
        panelSecondaryColor = Color(hex: ud.string(forKey: "panelSecondaryColor") ?? "") ?? Color(hex: "#D9D9D9")!
        panelBackgroundColor = Color(hex: ud.string(forKey: "panelBackgroundColor") ?? "") ?? .black
        panelBackgroundOpacity = dbl("panelBackgroundOpacity", 0.55)
        panelFontDesign = PanelFontDesign(rawValue: ud.string(forKey: "panelFontDesign") ?? "") ?? .rounded
        panelShowControls = bool("panelShowControls", true)
    }
}

extension Color {
    init?(hex: String) {
        var s = hex.trimmingCharacters(in: .whitespaces)
        if s.hasPrefix("#") { s.removeFirst() }
        guard s.count == 6 || s.count == 8, let v = UInt64(s, radix: 16) else { return nil }
        let a = s.count == 8 ? Double(v & 0xFF) / 255 : 1
        let rgb = s.count == 8 ? v >> 8 : v
        self.init(.sRGB, red: Double((rgb >> 16) & 0xFF) / 255, green: Double((rgb >> 8) & 0xFF) / 255,
                  blue: Double(rgb & 0xFF) / 255, opacity: a)
    }

    var hex: String {
        let c = NSColor(self).usingColorSpace(.sRGB) ?? .white
        return String(format: "#%02X%02X%02X%02X", Int(c.redComponent * 255), Int(c.greenComponent * 255),
                      Int(c.blueComponent * 255), Int(c.alphaComponent * 255))
    }
}
