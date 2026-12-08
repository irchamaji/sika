using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows.Media;
using Sika.Core.Store;

namespace Sika.App;

[JsonConverter(typeof(JsonStringEnumConverter<PanelBackground>))]
public enum PanelBackground { Blur, Solid, None }
[JsonConverter(typeof(JsonStringEnumConverter<PanelAlignment>))]
public enum PanelAlignment { Leading, Center, Trailing }
[JsonConverter(typeof(JsonStringEnumConverter<PanelFontDesign>))]
public enum PanelFontDesign { Rounded, Standard, Serif, Monospaced }
/// <summary>What Sika listens to: what the PC plays (default), the microphone, the PC while it plays, else the
/// microphone, or Pear Desktop (the YouTube Music app), which says the song and its exact position while it plays,
/// otherwise what the PC plays, through Shazam.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ListenMode>))]
public enum ListenMode { SystemAudio, Microphone, Both, PearDesktop }
[JsonConverter(typeof(JsonStringEnumConverter<StageBackground>))]
public enum StageBackground { Artwork, Gradient, Solid }
/// <summary>Where the lyrics window keeps the current line: its centre at 36 % or 50 % of the window height.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<StageLinePosition>))]
public enum StageLinePosition { Upper, Middle }
/// <summary>How the lyrics window's title card turns into the lyrics when the first line starts.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<StageIntro>))]
public enum StageIntro { Rise, Fade, Zoom, None }

/// <summary>All user preferences (the Mac's AppSettings), saved as JSON in %APPDATA%\Sika\settings.json.
/// Observed by the panel and the Settings window; every change is saved and applied live.</summary>
public sealed class AppSettings : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    [JsonIgnore] public string? FilePath { get; set; }
    private bool _loading;

    // General
    private double _recognitionInterval = 10;
    public double RecognitionInterval { get => _recognitionInterval; set => Set(ref _recognitionInterval, value); }
    /// <summary>Tray tooltip shows pronunciation instead of Japanese / Korean / Chinese script.</summary>
    private bool _showPronunciation = true;
    public bool ShowPronunciation { get => _showPronunciation; set => Set(ref _showPronunciation, value); }
    /// <summary>Use what Windows' media controls say is playing as a hint (faster song changes, quiet passages).</summary>
    private bool _useMediaControls = true;
    public bool UseMediaControls { get => _useMediaControls; set => Set(ref _useMediaControls, value); }
    /// <summary>What Sika listens to. The microphone is off by default.</summary>
    private ListenMode _listenMode = ListenMode.SystemAudio;
    public ListenMode ListenMode { get => _listenMode; set => Set(ref _listenMode, value); }

    // Floating panel
    private bool _panelVisible = true;
    public bool PanelVisible { get => _panelVisible; set => Set(ref _panelVisible, value); }
    private bool _panelShowNextLine = true;
    public bool PanelShowNextLine { get => _panelShowNextLine; set => Set(ref _panelShowNextLine, value); }
    private bool _panelShowPronunciation = true;
    public bool PanelShowPronunciation { get => _panelShowPronunciation; set => Set(ref _panelShowPronunciation, value); }
    private double _panelFontSize = 24;
    public double PanelFontSize { get => _panelFontSize; set => Set(ref _panelFontSize, Math.Clamp(value, 14, 56)); }
    private bool _panelBold = true;
    public bool PanelBold { get => _panelBold; set => Set(ref _panelBold, value); }
    private string _panelTextColor = "#FFFFFFFF";
    public string PanelTextColor { get => _panelTextColor; set => Set(ref _panelTextColor, value); }
    /// <summary>Colour of the next line and the pronunciation.</summary>
    private string _panelSecondaryColor = "#FFD9D9D9";
    public string PanelSecondaryColor { get => _panelSecondaryColor; set => Set(ref _panelSecondaryColor, value); }
    private PanelBackground _panelBackground = PanelBackground.Blur;
    public PanelBackground PanelBackground { get => _panelBackground; set => Set(ref _panelBackground, value); }
    private string _panelBackgroundColor = "#FF000000";
    public string PanelBackgroundColor { get => _panelBackgroundColor; set => Set(ref _panelBackgroundColor, value); }
    /// <summary>0 = fully transparent, 1 = opaque. Applies to the blur and solid backgrounds.</summary>
    private double _panelBackgroundOpacity = 0.55;
    public double PanelBackgroundOpacity { get => _panelBackgroundOpacity; set => Set(ref _panelBackgroundOpacity, Math.Clamp(value, 0, 1)); }
    private PanelAlignment _panelAlignment = PanelAlignment.Center;
    public PanelAlignment PanelAlignment { get => _panelAlignment; set => Set(ref _panelAlignment, value); }
    private bool _panelClickThrough;
    public bool PanelClickThrough { get => _panelClickThrough; set => Set(ref _panelClickThrough, value); }
    private bool _panelHideWhenPaused = true;
    public bool PanelHideWhenPaused { get => _panelHideWhenPaused; set => Set(ref _panelHideWhenPaused, value); }
    private PanelFontDesign _panelFontDesign = PanelFontDesign.Rounded;
    public PanelFontDesign PanelFontDesign { get => _panelFontDesign; set => Set(ref _panelFontDesign, value); }
    /// <summary>The small buttons that appear when the pointer is over the panel.</summary>
    private bool _panelShowControls = true;
    public bool PanelShowControls { get => _panelShowControls; set => Set(ref _panelShowControls, value); }

    // Lyrics window (every line, large, full screen capable; the Mac's "stage")
    /// <summary>Off by default; the window's own close button turns it off again.</summary>
    private bool _stageVisible;
    public bool StageVisible { get => _stageVisible; set => Set(ref _stageVisible, value); }
    private double _stageFontSize = 44;
    public double StageFontSize { get => _stageFontSize; set => Set(ref _stageFontSize, Math.Clamp(value, 20, 120)); }
    private PanelFontDesign _stageFontDesign = PanelFontDesign.Standard;
    public PanelFontDesign StageFontDesign { get => _stageFontDesign; set => Set(ref _stageFontDesign, value); }
    private bool _stageBold = true;
    public bool StageBold { get => _stageBold; set => Set(ref _stageBold, value); }
    private PanelAlignment _stageAlignment = PanelAlignment.Leading;
    public PanelAlignment StageAlignment { get => _stageAlignment; set => Set(ref _stageAlignment, value); }
    /// <summary>Space between lines, as a multiple of the font size.</summary>
    private double _stageLineSpacing = 0.55;
    public double StageLineSpacing { get => _stageLineSpacing; set => Set(ref _stageLineSpacing, Math.Clamp(value, 0.15, 1.5)); }
    private string _stageTextColor = "#FFFFFFFF";
    public string StageTextColor { get => _stageTextColor; set => Set(ref _stageTextColor, value); }
    /// <summary>How visible the lines that aren't being sung are (0…1).</summary>
    private double _stageInactiveOpacity = 0.35;
    public double StageInactiveOpacity { get => _stageInactiveOpacity; set => Set(ref _stageInactiveOpacity, Math.Clamp(value, 0.1, 0.8)); }
    /// <summary>Blur the other lines, more the further they are from the current one.</summary>
    private bool _stageBlurInactive = true;
    public bool StageBlurInactive { get => _stageBlurInactive; set => Set(ref _stageBlurInactive, value); }
    private StageLinePosition _stageLinePosition = StageLinePosition.Upper;
    public StageLinePosition StageLinePosition { get => _stageLinePosition; set => Set(ref _stageLinePosition, value); }
    private bool _stageShowPronunciation = true;
    public bool StageShowPronunciation { get => _stageShowPronunciation; set => Set(ref _stageShowPronunciation, value); }
    /// <summary>Song title, artist and artwork in the top-left corner.</summary>
    private bool _stageShowHeader = true;
    public bool StageShowHeader { get => _stageShowHeader; set => Set(ref _stageShowHeader, value); }
    private StageBackground _stageBackground = StageBackground.Artwork;
    public StageBackground StageBackground { get => _stageBackground; set => Set(ref _stageBackground, value); }
    private string _stageBackgroundColor = "#FF1C1C2E";
    public string StageBackgroundColor { get => _stageBackgroundColor; set => Set(ref _stageBackgroundColor, value); }
    /// <summary>Darkens the artwork / gradient so the text stays readable (0…0.9).</summary>
    private double _stageBackgroundDim = 0.35;
    public double StageBackgroundDim { get => _stageBackgroundDim; set => Set(ref _stageBackgroundDim, Math.Clamp(value, 0, 0.9)); }
    private StageIntro _stageIntro = StageIntro.Rise;
    public StageIntro StageIntro { get => _stageIntro; set => Set(ref _stageIntro, value); }

    // Window positions (device-independent pixels); null = default place.
    public double[]? PanelBounds { get; set; }
    public double[]? LyricsWindowBounds { get; set; }
    /// <summary>The lyrics window (stage) in a window; its full-screen frame is never saved.</summary>
    public double[]? StageBounds { get; set; }

    /// <summary>Where Velopack looks for updates (a folder or URL with the releases); empty = GitHub releases.</summary>
    private string _updateSource = "";
    public string UpdateSource { get => _updateSource; set => Set(ref _updateSource, value ?? ""); }
    /// <summary>Look for a new version at start and once a day (the installed app only).</summary>
    private bool _checkUpdatesAutomatically = true;
    public bool CheckUpdatesAutomatically { get => _checkUpdatesAutomatically; set => Set(ref _checkUpdatesAutomatically, value); }

    /// <summary>Back to the default look (keeps size and position of the panel window).</summary>
    public void ResetPanelAppearance()
    {
        PanelFontSize = 24; PanelBold = true; PanelFontDesign = PanelFontDesign.Rounded;
        PanelTextColor = "#FFFFFFFF"; PanelSecondaryColor = "#FFD9D9D9";
        PanelBackground = PanelBackground.Blur; PanelBackgroundColor = "#FF000000"; PanelBackgroundOpacity = 0.55;
        PanelAlignment = PanelAlignment.Center;
    }

    /// <summary>The lyrics window back to its default look (keeps its size and position).</summary>
    public void ResetStageAppearance()
    {
        StageFontSize = 44; StageFontDesign = PanelFontDesign.Standard; StageBold = true; StageAlignment = PanelAlignment.Leading;
        StageLineSpacing = 0.55; StageTextColor = "#FFFFFFFF"; StageInactiveOpacity = 0.35; StageBlurInactive = true;
        StageLinePosition = StageLinePosition.Upper; StageShowPronunciation = true; StageShowHeader = true;
        StageBackground = StageBackground.Artwork; StageBackgroundColor = "#FF1C1C2E"; StageBackgroundDim = 0.35;
        StageIntro = StageIntro.Rise;
    }

    public static AppSettings Load(AppPaths paths)
    {
        var s = JsonFile.Load<AppSettings>(paths.Settings) ?? new AppSettings();
        s._loading = false;
        s.FilePath = paths.Settings;
        return s;
    }

    /// <summary>A copy that is never saved (render previews).</summary>
    public AppSettings Detached()
    {
        var c = (AppSettings)MemberwiseClone();
        c.FilePath = null;
        c.PropertyChanged = null;
        return c;
    }

    public void Save()
    {
        if (FilePath is { } p && !_loading) JsonFile.Save(this, p);
    }

    /// <summary>Raise a change for window bounds (they are plain properties, saved without notifying).</summary>
    public void SaveBounds() => Save();

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Save();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>JSON loading sets every property; don't save while that happens.</summary>
    [JsonConstructor]
    public AppSettings() => _loading = true;

    // MARK: Colour helpers

    public static Color ParseColor(string hex, Color fallback)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch (FormatException) { return fallback; }
    }

    public static string ToHex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    [JsonIgnore] public Color TextColor => ParseColor(PanelTextColor, Colors.White);
    [JsonIgnore] public Color SecondaryColor => ParseColor(PanelSecondaryColor, Color.FromRgb(0xD9, 0xD9, 0xD9));
    [JsonIgnore] public Color BackgroundColor => ParseColor(PanelBackgroundColor, Colors.Black);

    [JsonIgnore] public FontFamily StageFontFamily => FamilyFor(StageFontDesign);
    [JsonIgnore] public Color StageText => ParseColor(StageTextColor, Colors.White);
    [JsonIgnore] public Color StageBackdrop => ParseColor(StageBackgroundColor, Color.FromRgb(0x1C, 0x1C, 0x2E));

    /// <summary>Fallback lists cover Japanese, Korean and Chinese. Windows has no rounded system font, so
    /// "Rounded" uses Segoe UI Variable Display (the closest built-in look).</summary>
    [JsonIgnore] public FontFamily FontFamily => FamilyFor(PanelFontDesign);

    public static FontFamily FamilyFor(PanelFontDesign design) => new(design switch
    {
        PanelFontDesign.Serif => "Georgia, Cambria, Yu Mincho, Batang, SimSun",
        PanelFontDesign.Monospaced => "Cascadia Mono, Consolas, MS Gothic, GulimChe, NSimSun",
        PanelFontDesign.Standard => "Segoe UI, Yu Gothic UI, Malgun Gothic, Microsoft YaHei UI",
        _ => "Segoe UI Variable Display, Segoe UI, Yu Gothic UI, Malgun Gothic, Microsoft YaHei UI",
    });
}
