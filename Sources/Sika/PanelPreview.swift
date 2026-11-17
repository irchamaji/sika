import AppKit
import SikaCore
import SwiftUI

/// Renders the lyrics panel with sample content to PNG files (debug / design review).
/// Uses ImageRenderer, so no screen-recording permission is needed. The blur background
/// is an AppKit view that ImageRenderer can't draw, so previews use "solid" and "none".
enum PanelPreview {
    @MainActor
    static func render(to dir: URL) {
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let settings = AppSettings.shared
        let actions = PanelActions(reidentify: {}, earlier: {}, later: {}, hide: {}, openPrivacySettings: {})

        func np(_ title: String, _ artist: String, _ lrc: String, line: Int?) -> NowPlaying {
            var s = NowPlaying()
            s.status = .tracking
            s.track = RecognizedTrack(id: title, title: title, artist: artist, album: nil, isrc: nil, artworkURL: nil, offset: 0)
            s.lyrics = Lyrics(source: "preview", lines: LRCParser.parse(lrc), plain: nil).withPronunciation()
            s.lineIndex = line
            return s
        }
        let t0 = Date(timeIntervalSince1970: 0), later = t0.addingTimeInterval(30)
        var blocked = NowPlaying()
        blocked.status = .searching
        blocked.audioLooksBlocked = true
        var searching = NowPlaying()
        searching.status = .searching
        searching.isIdentifying = true

        let samples: [(String, NowPlaying, Date)] = [
            ("1a-english-line1", np("Viva La Vida", "Coldplay", "[00:13]I used to rule the world\n[00:17]Seas would rise when I gave the word\n[00:19]Now in the morning, I sleep alone", line: 0), later),
            ("1b-english-line2", np("Viva La Vida", "Coldplay", "[00:13]I used to rule the world\n[00:17]Seas would rise when I gave the word\n[00:19]Now in the morning, I sleep alone", line: 1), later),
            ("2-japanese-lyric", np("夜に駆ける", "YOASOBI", "[00:01]沈むように溶けてゆくように\n[00:06]\n[00:09]二人だけの空が広がる夜に", line: 0), later),
            ("3-korean-lyric", np("봄날", "BTS", "[00:17]보고 싶다, 이렇게 말하니까 더 보고 싶다\n[00:23]너희 사진을 보고 있어도 보고 싶다", line: 0), later),
            ("4-title-intro", np("夜に駆ける", "YOASOBI", "[00:01]沈むように溶けてゆくように", line: nil), t0),
            ("5-identifying", searching, t0),
            ("6-permission", blocked, t0),
        ]

        let original = (settings.panelBackground, settings.panelTextColor, settings.panelSecondaryColor,
                        settings.panelBackgroundColor, settings.panelBackgroundOpacity, settings.panelFontDesign)
        let variants: [(String, () -> Void)] = [
            ("solid", { settings.resetPanelAppearance(); settings.panelBackground = .solid }),
            ("none", { settings.resetPanelAppearance(); settings.panelBackground = .none }),
            ("custom", {   // yellow text, cyan secondary, navy at 35% opacity, serif
                settings.resetPanelAppearance()
                settings.panelBackground = .solid
                settings.panelTextColor = Color(hex: "#FFD60A")!
                settings.panelSecondaryColor = Color(hex: "#64D2FF")!
                settings.panelBackgroundColor = Color(hex: "#0A1F44")!
                settings.panelBackgroundOpacity = 0.35
                settings.panelFontDesign = .serif
            }),
        ]
        for (suffix, apply) in variants {
            apply()
            for (name, state, now) in samples {
                let model = PanelModel()
                model.content = PanelContent.make(for: state, songShownAt: t0, now: now)
                let view = ZStack {
                    // A busy "wallpaper" so the no-background variant shows how readable the text is.
                    LinearGradient(colors: [.orange, .purple, .teal], startPoint: .topLeading, endPoint: .bottomTrailing)
                    LyricsPanelView(model: model, settings: settings, actions: actions)
                        .frame(width: 760, height: 150)
                        .padding(20)
                }
                .frame(width: 800, height: 190)
                let renderer = ImageRenderer(content: view)
                renderer.scale = 2
                if let image = renderer.nsImage, let tiff = image.tiffRepresentation,
                   let png = NSBitmapImageRep(data: tiff)?.representation(using: .png, properties: [:]) {
                    try? png.write(to: dir.appendingPathComponent("\(name)-\(suffix).png"))
                }
            }
        }
        (settings.panelBackground, settings.panelTextColor, settings.panelSecondaryColor,
         settings.panelBackgroundColor, settings.panelBackgroundOpacity, settings.panelFontDesign) = original

        // The lyrics window (gradient background: ImageRenderer has no artwork to show).
        let stageOriginal = (settings.stageBackground, settings.stageAlignment)
        let viva = "[00:13]I used to rule the world\n[00:17]Seas would rise when I gave the word\n[00:19]Now in the morning, I sleep alone\n[00:23]Sweep the streets I used to own\n[00:27]\n[00:30]I used to roll the dice\n[00:33]Feel the fear in my enemy's eyes"
        let stageSamples: [(String, NowPlaying, Bool, AppSettings.PanelAlignment)] = [
            ("stage-1-intro", np("Viva La Vida", "Coldplay", viva, line: nil), true, .leading),
            ("stage-2-lyrics", np("Viva La Vida", "Coldplay", viva, line: 2), false, .leading),
            ("stage-3-japanese-center", np("夜に駆ける", "YOASOBI", "[00:01]沈むように溶けてゆくように\n[00:06]二人だけの空が広がる夜に\n[00:12]「さよなら」だけだった\n[00:16]その一言で全てが分かった", line: 1), false, .center),
            ("stage-4-identifying", searching, true, .leading),
            ("stage-5-lead-in", np("Viva La Vida", "Coldplay", "[00:00]\n" + viva, line: 0), false, .leading),
        ]
        StageLyricsView.startRevealed = true
        for (name, state, intro, align) in stageSamples {
            settings.stageBackground = .gradient
            settings.stageAlignment = align
            let model = StageModel()
            model.state = state
            model.showsIntro = intro
            let view = LyricsStageView(model: model, settings: settings,
                                       actions: StageActions(openPrivacySettings: {}, toggleFullScreen: {}))
                .frame(width: 1200, height: 760)
            let renderer = ImageRenderer(content: view)
            renderer.scale = 1
            if let image = renderer.nsImage, let tiff = image.tiffRepresentation,
               let png = NSBitmapImageRep(data: tiff)?.representation(using: .png, properties: [:]) {
                try? png.write(to: dir.appendingPathComponent("\(name).png"))
            }
        }
        (settings.stageBackground, settings.stageAlignment) = stageOriginal
        print("previews written to \(dir.path)")
    }
}
