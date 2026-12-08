using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using H.NotifyIcon;
using Sika.App.Panel;
using Sika.App.Stage;
using Sika.App.Windows;
using Sika.Core.Audio;
using Sika.Core.Player;
using Sika.Core.Playback;
using Sika.Core.Store;
using Sika.Core.Support;
using Sika.Windows;

namespace Sika.App;

/// <summary>Wires the engine to the tray icon and menu, the floating lyrics panel, and the windows
/// (the Mac's AppDelegate). The tray icon stands in for the Mac menu bar: same menu, and the current
/// line in its tooltip.</summary>
public sealed class AppController : IDisposable
{
    private readonly StartupOptions _options;
    private readonly AppPaths _paths;
    private readonly AppSettings _settings;
    private NowPlayingEngine? _engine;
    private IAudioSource? _source;
    private WinMediaSessions? _media;
    private TaskbarIcon? _tray;
    private LyricsPanelWindow _panel = null!;
    private SettingsWindow? _settingsWindow;
    private LyricsWindow? _lyricsWindow;
    private LyricsStageWindow? _stage;
    private LyricsVersionsWindow? _versionsWindow;

    // Menu items that change
    private readonly ContextMenu _menu = new();
    private readonly MenuItem _songItem = Info("Not listening");
    private readonly MenuItem _statusInfoItem = Info("");
    private readonly MenuItem _levelItem = Info("");
    private readonly MenuItem _outputItem = Info("");
    private MenuItem _soundSettingsItem = null!;
    /// <summary>Under the state lines; hidden with them, so a normal menu doesn't start with a line.</summary>
    private readonly Separator _stateSeparator = new();
    private readonly MenuItem _adjustItem = new() { Header = "Adjust Lyrics" };
    private readonly MenuItem _sourceItem = Info("");
    // Updates
    private MenuItem _updateItem = null!;
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private string? _announcedUpdate;
    private bool _updating;

    private MenuItem _earlierItem = null!, _laterItem = null!, _resetOffsetItem = null!, _instrumentalItem = null!, _reloadItem = null!;
    private MenuItem _panelToggle = null!, _stageToggle = null!, _pronunciationToggle = null!, _versionsItem = null!;
    private MenuItem _pauseItem = null!, _reidentifyItem = null!;
    /// <summary>The user paused listening: no engine runs, nothing is captured or sent. Not saved; Sika listens again at launch.</summary>
    private bool _listeningPaused;
    private readonly Dictionary<ListenMode, MenuItem> _listenItems = [];
    /// <summary>The mode the running (or last attempted) engine was started with.</summary>
    private ListenMode? _engineMode;
    private readonly MenuItem _historyMenu = new() { Header = "Recent Songs" };
    private readonly DispatcherTimer _menuTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    // Display state
    private NowPlaying _last = new();
    private string? _shownTrackId;
    private DateTime? _songShownAt;
    private readonly DispatcherTimer _titleTimer = new() { Interval = TimeSpan.FromSeconds(MenuBarText.TitleSeconds + 0.05) };
    private readonly DispatcherTimer _animationTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private int _animationFrame;
    private static readonly double[] WaveFrames = [0.0, 0.2, 0.4, 0.6, 0.8, 1.0, 0.8, 0.6, 0.4, 0.2];

    public AppController(StartupOptions options)
    {
        _options = options;
        _paths = options.Demo ? new AppPaths(Path.Combine(Path.GetTempPath(), "sika-demo")) : new AppPaths();
        _settings = AppSettings.Load(_paths);
    }

    public void Start()
    {
        Log.Info($"app: Sika {Version} starting{(_options.Demo ? " (demo)" : "")}");
        var actions = new PanelActions
        {
            Reidentify = Reidentify,
            Earlier = () => _engine?.AdjustOffset(0.25),
            Later = () => _engine?.AdjustOffset(-0.25),
            Hide = () => _settings.PanelVisible = false,
            OpenSoundSettings = OpenFixSettings,
            OpenSettings = () => ShowSettings(SettingsWindow.Tab.Panel),
            OpenLyricsWindow = ShowLyricsWindow,
            FindVersions = ShowVersions,
        };
        _panel = new LyricsPanelWindow(_settings, actions);

        BuildMenu();
        _tray = new TaskbarIcon
        {
            Icon = TrayIcons.Note(false),
            ToolTipText = "Sika",
            ContextMenu = _menu,
            MenuActivation = H.NotifyIcon.Core.PopupActivationMode.LeftOrRightClick,
            NoLeftClickDelay = true,
        };
        _tray.ForceCreate(enablesEfficiencyMode: false);   // efficiency mode would throttle audio and animations

        _titleTimer.Tick += (_, _) => { _titleTimer.Stop(); Refresh(); };
        _animationTimer.Tick += (_, _) => AdvanceAnimation();
        _menuTimer.Tick += (_, _) => RefreshLiveMenuItems();
        _settings.PropertyChanged += SettingsChanged;
        SystemEvents_ThemeChanged();

        StartEngine();
        Render(_engine?.Snapshot ?? new NowPlaying());
        SetStageVisible(_settings.StageVisible);

        // Shortly after start, then once a day.
        _updateTimer.Tick += async (_, _) => { _updateTimer.Interval = TimeSpan.FromDays(1); await CheckInBackgroundAsync(); };
        if (Updates.IsInstalled && !_options.AllowSecondInstance) _updateTimer.Start();

        foreach (var w in _options.Show)
        {
            if (w == "settings") ShowSettings(SettingsWindow.Tab.Panel);
            if (w == "lyrics") ShowLyricsWindow();
            if (w == "stage") _settings.StageVisible = true;
            if (w == "stage-full-screen") { _settings.StageVisible = true; _stage?.SetFullScreen(true, animated: false); }
            if (w is "stage-appearance" or "stage-versions") { _settings.StageVisible = true; _stage?.OpenPopup(w == "stage-versions"); }
            if (w == "settings-stage") ShowSettings(SettingsWindow.Tab.Stage);
            if (w == "versions") ShowVersions();
        }
        if (_options.ScreenshotDir is { } dir) _ = Screenshots.RunAsync(dir, _options, _panel, () => _engine?.Snapshot);
    }

    public static string Version =>
        typeof(AppController).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build} ({v.Revision})" : "dev";

    // MARK: Menu

    private static MenuItem Info(string text) =>
        new() { Header = new TextBlock { Text = text }, IsEnabled = false };   // TextBlock: no "_" access keys in song titles

    private static void SetText(MenuItem item, string text)
    {
        if (item.Header is TextBlock tb) tb.Text = text; else item.Header = new TextBlock { Text = text };
        item.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static MenuItem Item(string title, Action action, bool checkable = false)
    {
        var i = new MenuItem { Header = new TextBlock { Text = title }, IsCheckable = checkable };
        i.Click += (_, _) => action();
        return i;
    }

    /// <summary>Now playing (read-only) → this song → what to show → app. Rarely used things live in submenus.</summary>
    private void BuildMenu()
    {
        // State (the song and its lyrics are in the tooltip and the panel, not repeated here)
        foreach (var i in new[] { _songItem, _statusInfoItem }) _menu.Items.Add(i);
        _soundSettingsItem = Item("Open Sound Settings…", OpenFixSettings);
        _menu.Items.Add(_soundSettingsItem);
        _menu.Items.Add(_stateSeparator);

        // This song
        _menu.Items.Add(Item("Show All Lyrics…", ShowLyricsWindow));
        _versionsItem = Item("Find Another Version…", ShowVersions);
        _versionsItem.ToolTip = "Wrong lyrics or timing? Pick another version from LRCLIB";
        _menu.Items.Add(_versionsItem);
        _reidentifyItem = Item("Re-identify Song", Reidentify);
        _menu.Items.Add(_reidentifyItem);
        _earlierItem = Item("Lyrics Earlier (+0.25 s)", () => _engine?.AdjustOffset(0.25));
        _laterItem = Item("Lyrics Later (−0.25 s)", () => _engine?.AdjustOffset(-0.25));
        _resetOffsetItem = Item("Reset Timing", () => _engine?.ResetOffset());
        _instrumentalItem = Item("Instrumental (No Lyrics)", () => { if (_engine is { } e) e.SetInstrumental(!e.Snapshot.IsInstrumental); }, checkable: true);
        _reloadItem = Item("Reload Lyrics", () => _engine?.ReloadLyrics());
        foreach (var i in new Control[] { _earlierItem, _laterItem, _resetOffsetItem, new Separator(), _instrumentalItem, _reloadItem, new Separator(), _sourceItem })
            _adjustItem.Items.Add(i);
        _menu.Items.Add(_adjustItem);
        _menu.Items.Add(new Separator());

        // Show lyrics in…
        _panelToggle = Item("Show Lyrics Panel", () => _settings.PanelVisible = !_settings.PanelVisible, checkable: true);
        _pronunciationToggle = Item("Show Pronunciation", () =>
        {
            var on = !(_settings.ShowPronunciation && _settings.PanelShowPronunciation);
            _settings.ShowPronunciation = on;
            _settings.PanelShowPronunciation = on;
        }, checkable: true);
        _pronunciationToggle.ToolTip = "Romanised Japanese, Korean and Chinese lyrics";
        _stageToggle = Item("Show Lyrics Window", () => _settings.StageVisible = !_settings.StageVisible, checkable: true);
        _stageToggle.ToolTip = "Every line, large, in a window you can make full screen";
        _menu.Items.Add(_panelToggle);
        _menu.Items.Add(_stageToggle);
        _menu.Items.Add(_pronunciationToggle);
        _menu.Items.Add(new Separator());

        // Listen to…
        _pauseItem = Item("Pause Listening", TogglePauseListening);
        _pauseItem.ToolTip = "Stop capturing audio, e.g. during a call. Nothing is sent to Shazam while paused.";
        _menu.Items.Add(_pauseItem);
        var listen = new MenuItem { Header = "Listen To" };
        foreach (var (mode, title) in new[]
                 {
                     (ListenMode.SystemAudio, "PC Audio"), (ListenMode.Microphone, "Microphone"), (ListenMode.Both, "PC Audio, Then Microphone"),
                     (ListenMode.PearDesktop, "YouTube Music App (Pear Desktop), Then PC Audio"),
                 })
        {
            var m = mode;
            var i = Item(title, () => _settings.ListenMode = m, checkable: true);
            _listenItems[mode] = i;
            listen.Items.Add(i);
        }
        _listenItems[ListenMode.Microphone].ToolTip = "Recognise music playing around you (café, office, TV)";
        _listenItems[ListenMode.Both].ToolTip = "What the PC plays while it plays; the microphone when the PC is quiet";
        _listenItems[ListenMode.PearDesktop].ToolTip = "Exact song and position from the Pear Desktop app (turn on its API Server "
            + "plugin); Shazam on what the PC plays when it isn't playing";
        _menu.Items.Add(listen);
        _menu.Items.Add(new Separator());

        // App
        _menu.Items.Add(_historyMenu);
        var troubleshooting = new MenuItem { Header = "Troubleshooting" };
        foreach (var i in new Control[]
                 {
                     _levelItem, _outputItem, new Separator(),
                     Item("Copy Diagnostics", CopyDiagnostics), Item("Open Lyrics Folder", () => OpenFolder(_paths.LocalLyrics)),
                     Item("Open Log", () => OpenPath(Log.FilePath)), Item("Open Sound Settings…", OpenSoundSettings),
                 })
            troubleshooting.Items.Add(i);
        _menu.Items.Add(troubleshooting);
        _updateItem = Item("Check for Updates…", () => _ = CheckForUpdatesAsync());
        if (!Updates.IsInstalled) _updateItem.Visibility = Visibility.Collapsed;
        _menu.Items.Add(_updateItem);
        _menu.Items.Add(Item("Settings…", () => ShowSettings(null)));
        _menu.Items.Add(new Separator());
        _menu.Items.Add(Item("Quit Sika", Quit));

        _menu.Opened += (_, _) => { RefreshLiveMenuItems(); RefreshHistory(); _menuTimer.Start(); };
        _menu.Closed += (_, _) => _menuTimer.Stop();
        SyncToggles();
    }

    private void SyncToggles()
    {
        _panelToggle.IsChecked = _settings.PanelVisible;
        _stageToggle.IsChecked = _settings.StageVisible;
        _pronunciationToggle.IsChecked = _settings.ShowPronunciation && _settings.PanelShowPronunciation;
        foreach (var (mode, i) in _listenItems) i.IsChecked = _settings.ListenMode == mode;
    }

    /// <summary>Live bits (level, position, output device) while the menu is open.</summary>
    private void RefreshLiveMenuItems()
    {
        if (_engine is not { } engine)
        {
            SetText(_levelItem, _listeningPaused ? "Audio level: paused" : "Audio level: no signal");
            SetText(_outputItem, "");
            return;
        }
        var s = engine.Snapshot;
        SetText(_levelItem, $"Audio level: {s.LevelDb:0} dB{(s.LevelDb <= -119 ? " (no signal)" : "")}");
        var output = CaptureInUse()?.Output();
        var what = _source?.Input == AudioInput.Microphone ? "Microphone" : "Output";
        SetText(_outputItem, output is null ? $"{what}: —" : $"{what}: {output.Device}{(output.Muted ? " (muted)" : "")}");
    }

    private void RefreshHistory()
    {
        _historyMenu.Items.Clear();
        var entries = (_engine?.History ?? new HistoryStore(_paths)).All.Take(15).ToList();
        if (entries.Count == 0) _historyMenu.Items.Add(Info("Nothing yet"));
        foreach (var e in entries)
            _historyMenu.Items.Add(Info($"{e.Date.ToLocalTime():HH:mm}  {e.Track.Title} — {e.Track.Artist}"));
    }

    // MARK: Engine

    private void StartEngine()
    {
        var options = new NowPlayingEngine.Options();
        options.Scheduler.TrackingInterval = _settings.RecognitionInterval;
        try
        {
            if (_options.Demo)
            {
                var demo = DemoMode.Create(_paths, options);
                _engine = demo.Engine;
                _source = demo.Source;
            }
            else
            {
                var mode = _settings.ListenMode;
                _engineMode = mode;
                IAudioSource source = mode switch
                {
                    ListenMode.Microphone => new WasapiMicrophoneSource(),
                    ListenMode.Both => new FallbackAudioSource(new WasapiLoopbackSource(), new WasapiMicrophoneSource()),
                    _ => new WasapiLoopbackSource(),
                };
                _source = source;
                // Pear Desktop leads while it plays (the engine ignores the media controls meanwhile); the PC otherwise.
                IPlayerLink? player = mode == ListenMode.PearDesktop ? new PearDesktopLink(_paths.PearDesktopToken) : null;
                if (mode != ListenMode.Microphone)
                {
                    // The PC's media controls say nothing about music in the room: no hint while on the microphone.
                    _media ??= new WinMediaSessions();
                    var media = _media;
                    options.MediaHint = () => _settings.UseMediaControls && source.Input == AudioInput.SystemAudio ? media.Current : null;
                }
                _engine = NowPlayingEngine.Standard(_paths, _source, options, player);
            }
            _engine.Changed += Render;
            _engine.Start();
        }
        catch (Exception e)
        {
            Log.Info($"app: failed to start audio capture: {e.Message}");
            SetText(_songItem, $"Audio capture failed: {e.Message}");
        }
    }

    /// <summary>Switch between system audio and the microphone: a new engine on the new source.</summary>
    private void RestartEngine()
    {
        StopEngine();
        Log.Info($"app: listen to {_settings.ListenMode} now");
        StartEngine();
        Render(_engine?.Snapshot ?? new NowPlaying());
    }

    /// <summary>Stops capture completely (loopback / microphone closed, Pear Desktop link closed).</summary>
    private void StopEngine()
    {
        if (_engine is { } old)
        {
            old.Changed -= Render;
            old.Stop(stopAudio: true);
        }
        (_source as IDisposable)?.Dispose();
        _engine = null;
        _source = null;
    }

    /// <summary>Pause / Resume Listening: no engine runs while paused, so nothing is captured or sent to Shazam.
    /// Not saved; Sika always listens at launch.</summary>
    private void TogglePauseListening()
    {
        _listeningPaused = !_listeningPaused;
        if (_listeningPaused)
        {
            StopEngine();
            Log.Info("app: listening paused by the user");
            Render(new NowPlaying());
        }
        else
        {
            Log.Info("app: listening resumed by the user");
            StartEngine();
            Render(_engine?.Snapshot ?? new NowPlaying());
        }
    }

    private void SettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        // While paused the new mode just waits for Resume.
        if (e.PropertyName == nameof(AppSettings.ListenMode) && !_listeningPaused && _engineMode is not null && !_options.Demo
            && _engineMode != _settings.ListenMode)
            RestartEngine();
        _engine?.SetTrackingInterval(_settings.RecognitionInterval);
        _panel.ApplySettings();
        SetStageVisible(_settings.StageVisible);
        if (e.PropertyName is { } name && name.StartsWith("Stage", StringComparison.Ordinal) && name is not (nameof(AppSettings.StageVisible) or nameof(AppSettings.StageBounds)))
            _stage?.ApplySettings();
        // Picking another intro animation plays it right away, so the choice is visible.
        if (e.PropertyName == nameof(AppSettings.StageIntro)) Application.Current.Dispatcher.BeginInvoke(() => _stage?.ReplayIntro());
        SyncToggles();
        Refresh();
        _lyricsWindow?.Update(_last);
    }

    // MARK: Rendering

    private void Render(NowPlaying np)
    {
        // Only while no song is known: what Sika is doing.
        SetText(_songItem, _listeningPaused ? "Listening paused" : np.Track is not null ? ""
            : np.Status == PlaybackStatus.Idle ? "Not listening" : np.IsIdentifying ? "Identifying song…" : "Listening…");
        SetText(_pauseItem, _listeningPaused ? "Resume Listening" : "Pause Listening");
        _reidentifyItem.IsEnabled = !_listeningPaused;

        // Only say something here when it isn't the normal "playing with synced lyrics" case.
        var problem = PlayerProblem(np.Player);
        SetText(_statusInfoItem, (np.Status, np.AudioLooksBlocked) switch
        {
            _ when problem is not null && !(np.Status == PlaybackStatus.Tracking && !np.FollowingPlayer) => "⚠️ " + problem,
            (PlaybackStatus.Paused, _) when np.FollowingPlayer => "Paused in YouTube Music",
            (_, true) => np.Input == AudioInput.Microphone ? "⚠️ Sika can’t hear the microphone" : "⚠️ Sika can’t hear your PC",
            (PlaybackStatus.Paused, _) => "Paused (silence)",
            (PlaybackStatus.Searching, _) when np.Player == PlayerLinkStatus.NotRunning && !np.IsIdentifying =>
                "Waiting for music (Pear Desktop isn’t running)",
            (PlaybackStatus.Searching, _) => (np.IsIdentifying ? "Identifying…" : "Waiting for music")
                + (_settings.ListenMode == ListenMode.Both ? (np.Input == AudioInput.Microphone ? " (microphone)" : " (PC audio)") : ""),
            (PlaybackStatus.Uncertain, _) => "Not sure this song is still playing…",
            (PlaybackStatus.Tracking, _) => np.IsInstrumental ? "" : np.Lyrics is { } ly ? (ly.IsSynced ? "" : "No synced lyrics for this song") : "No lyrics found",
            (PlaybackStatus.Idle, _) when _listeningPaused => "Nothing is captured or sent to Shazam",
            _ => "",
        });
        SetText(_soundSettingsItem, np.Input == AudioInput.Microphone ? "Open Microphone Settings…" : "Open Sound Settings…");
        _soundSettingsItem.Visibility = np.AudioLooksBlocked ? Visibility.Visible : Visibility.Collapsed;
        _stateSeparator.Visibility = _songItem.Visibility == Visibility.Collapsed && _statusInfoItem.Visibility == Visibility.Collapsed
                                     && _soundSettingsItem.Visibility == Visibility.Collapsed ? Visibility.Collapsed : Visibility.Visible;

        var hasTrack = np.Track is not null;
        _adjustItem.Header = np.LyricsOffset == 0 ? "Adjust Lyrics" : $"Adjust Lyrics ({np.LyricsOffset:+0.00;-0.00} s)";
        _adjustItem.IsEnabled = hasTrack;
        SetText(_sourceItem, np.Lyrics is { } src ? $"Source: {src.Source}" : "No lyrics source");
        foreach (var i in new[] { _earlierItem, _laterItem, _instrumentalItem, _reloadItem, _versionsItem }) i.IsEnabled = hasTrack;
        _resetOffsetItem.IsEnabled = hasTrack && np.LyricsOffset != 0;
        _instrumentalItem.IsChecked = np.IsInstrumental;

        // New song → its title shows first (see MenuBarText / PanelContent for the rules).
        if (np.Track?.Id != _shownTrackId)
        {
            _shownTrackId = np.Track?.Id;
            _songShownAt = np.Track is null ? null : DateTime.UtcNow;
            _titleTimer.Stop();
            if (np.Track is not null) _titleTimer.Start();
        }
        _last = np;
        Refresh();
        _lyricsWindow?.Update(np);
        _versionsWindow?.Update(np);
        SetAnimating(np.IsIdentifying);
    }

    /// <summary>Something the user must do in Pear Desktop before Sika can follow it.</summary>
    public static string? PlayerProblem(PlayerLinkStatus? status) => status switch
    {
        PlayerLinkStatus.WaitingForApproval => "Click Allow in YouTube Music (Pear Desktop)",
        PlayerLinkStatus.Denied => "Pear Desktop denied access. Pause and resume listening to ask again",
        PlayerLinkStatus.NeedsRestart => "Quit and reopen YouTube Music (Pear Desktop) once to get the song position",
        _ => null,
    };

    private void Refresh()
    {
        // Tray tooltip = the Mac's menu-bar line (Windows limits tooltips to 127 characters).
        var text = MenuBarText.Text(_last, _songShownAt, DateTime.UtcNow, maxChars: 110, pronunciation: _settings.ShowPronunciation);
        if (_tray is not null)
        {
            _tray.ToolTipText = _listeningPaused ? "Sika: listening paused" : text.Length > 0 ? text : _last.Status switch
            {
                PlaybackStatus.Paused => "Sika: paused",
                PlaybackStatus.Searching => _last.IsIdentifying ? "Sika: identifying…" : "Sika: waiting for music",
                _ => "Sika",
            };
            if (!_animationTimer.IsEnabled)
                _tray.Icon = _listeningPaused ? TrayIcons.NoteSlash()
                    : TrayIcons.Note(_last.Status is PlaybackStatus.Paused or PlaybackStatus.Uncertain);
        }
        var o = new PanelContent.Options { ShowNextLine = _settings.PanelShowNextLine, ShowPronunciation = _settings.PanelShowPronunciation };
        _panel.Update(PanelContent.Make(_last, o, _songShownAt));
        _stage?.Update(_last, _songShownAt, _listeningPaused);
    }

    /// <summary>Pulsing waveform while identifying; a plain note otherwise.</summary>
    private void SetAnimating(bool on)
    {
        if (on == _animationTimer.IsEnabled) return;
        if (on)
        {
            _animationFrame = 0;
            _animationTimer.Start();
            AdvanceAnimation();
        }
        else
        {
            _animationTimer.Stop();
            Refresh();
        }
    }

    private void AdvanceAnimation()
    {
        if (_tray is null) return;
        _tray.Icon = TrayIcons.Wave(WaveFrames[_animationFrame++ % WaveFrames.Length]);
    }

    private void SystemEvents_ThemeChanged()
    {
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category != Microsoft.Win32.UserPreferenceCategory.General) return;
            Application.Current.Dispatcher.BeginInvoke(() => { TrayIcons.ClearCache(); Refresh(); });
        };
    }

    // MARK: Diagnostics

    /// <summary>App state + recent log for bug reports. Never includes audio.</summary>
    public string DiagnosticsText()
    {
        var s = _engine?.Snapshot ?? new NowPlaying();
        var output = CaptureInUse()?.Output();
        var mic = s.Input == AudioInput.Microphone;
        var lines = new List<string>
        {
            $"Sika {Version} (Windows)",
            $"{Environment.OSVersion.VersionString} ({System.Runtime.InteropServices.RuntimeInformation.OSArchitecture})",
            $"status: {(_listeningPaused ? "paused by the user" : s.Status.ToString())}{(s.IsIdentifying ? " (identifying)" : "")}{(s.AudioLooksBlocked ? (mic ? " — CAN'T HEAR THE MICROPHONE" : " — CAN'T HEAR THE PC") : "")}",
            $"listen to: {_settings.ListenMode}; in use now: {(s.FollowingPlayer ? "Pear Desktop" : mic ? "microphone" : "system audio")}{(s.Player is { } ps ? $" (Pear Desktop: {ps})" : "")}{(mic &&MicrophoneAccess.IsBlocked() ? " (blocked in Windows privacy settings)" : "")}",
            $"audio capture: {_engine?.CaptureStatus.ToString() ?? "-"}; {(mic ? "microphone" : "output")}: {(output is null ? "-" : $"{output.Device}, {output.Format}, muted={output.Muted}, volume={output.Volume:0.00}")}",
            $"audio level: {s.LevelDb:0} dBFS",
            $"track: {(s.Track is { } t ? $"{t.Title} — {t.Artist} [{t.Id}] isrc={t.Isrc ?? "-"}" : "none")}",
            $"position: {s.Position:0.0} s, offset {s.LyricsOffset:+0.00;-0.00;+0.00} s",
            $"lyrics: {(s.Lyrics is { } l ? $"{l.Source}, {l.Lines.Count} lines, synced={l.IsSynced}" : "none")}{(s.IsInstrumental ? ", instrumental" : "")}",
            $"pronunciation: ICU {Sika.Core.Lyrics.Icu.LibraryName ?? "missing"}",
            $"media controls: {(_settings.ListenMode == ListenMode.Microphone ? "not used (microphone)" : _settings.UseMediaControls ? _media?.Current?.ToString() ?? "no session" : "off")}",
            $"settings: interval {(int)_settings.RecognitionInterval} s, panel {(_settings.PanelVisible ? "on" : "off")}, lyrics window {(_settings.StageVisible ? "on" : "off")}, pronunciation {(_settings.ShowPronunciation ? "on" : "off")}",
            "",
            "--- last log lines ---",
            "",
        };
        lines.AddRange(Log.Tail(80));
        return string.Join(Environment.NewLine, lines);
    }

    private void CopyDiagnostics()
    {
        try { Clipboard.SetText(DiagnosticsText()); } catch (System.Runtime.InteropServices.COMException) { }
        Log.Info("app: diagnostics copied to clipboard");
    }

    /// <summary>The WASAPI capture that feeds the engine right now (with the fallback source: the one in use).</summary>
    private WasapiCaptureSource? CaptureInUse() => _source switch
    {
        FallbackAudioSource f => (f.Input == AudioInput.SystemAudio ? f.Primary : f.Fallback) as WasapiCaptureSource,
        var s => s as WasapiCaptureSource,
    };

    // MARK: Windows

    private void ShowSettings(SettingsWindow.Tab? tab)
    {
        _settingsWindow ??= new SettingsWindow(_settings, _paths, DiagnosticsText, () => CaptureInUse()?.Output(), () => _stage?.ReplayIntro(),
            CheckForUpdatesAsync);
        _settingsWindow.ShowTab(tab);
    }

    private void ShowLyricsWindow()
    {
        if (_lyricsWindow is null)
        {
            _lyricsWindow = new LyricsWindow(_settings, new LyricsWindowActions
            {
                SyncToLine = i => _engine?.SyncToLine(i),
                SetOffset = v => _engine?.SetOffset(v),
                UseLyrics = l => _engine?.UseLyrics(l),
                Reload = () => _engine?.ReloadLyrics(),
                SetInstrumental = on => _engine?.SetInstrumental(on),
                Reidentify = Reidentify,
                FindVersions = ShowVersions,
            }, () => _engine?.Snapshot.Position ?? 0);
            _lyricsWindow.Closed += (_, _) => _lyricsWindow = null;
        }
        _lyricsWindow.Update(_last);
        _lyricsWindow.Show();
        _lyricsWindow.Activate();
    }

    /// <summary>The tray toggle (AppSettings.StageVisible) is the one switch: closing the lyrics window turns the
    /// setting off, and the setting shows or hides the window.</summary>
    private void SetStageVisible(bool on)
    {
        if (!on)
        {
            if (_stage is { IsVisible: true } s) s.HideStage();
            return;
        }
        if (_stage is null)
        {
            _stage = new LyricsStageWindow(_settings, new StageActions
            {
                OpenFixSettings = OpenFixSettings,
                Earlier = () => _engine?.AdjustOffset(0.25),
                Later = () => _engine?.AdjustOffset(-0.25),
                UseLyrics = l => _engine?.UseLyrics(l),
                Close = () => _settings.StageVisible = false,
            }, () => _engine?.Snapshot.Position ?? 0);
            _stage.Update(_last, _songShownAt, _listeningPaused);
        }
        if (_stage.IsVisible) return;
        _stage.Show();
        _stage.Activate();
    }

    /// <summary>Find Another Version… (tray menu, the panel's button, Show All Lyrics…).</summary>
    private void ShowVersions()
    {
        if (_versionsWindow is null)
        {
            _versionsWindow = new LyricsVersionsWindow(l => _engine?.UseLyrics(l));
            _versionsWindow.Closed += (_, _) => _versionsWindow = null;
        }
        _versionsWindow.Update(_last);
        _versionsWindow.Show();
        if (_versionsWindow.WindowState == WindowState.Minimized) _versionsWindow.WindowState = WindowState.Normal;
        _versionsWindow.Activate();
    }

    // MARK: Updates

    /// <summary>Quiet: a new version shows as a notification (once) and in the tray menu.</summary>
    private async Task CheckInBackgroundAsync()
    {
        if (!_settings.CheckUpdatesAutomatically || _updating) return;
        try
        {
            if (await Updates.CheckAsync(_settings.UpdateSource) is not { } update) return;
            var version = Updates.Display(update);
            SetText(_updateItem, $"Update to Sika {version}…");
            if (_announcedUpdate == version) return;
            _announcedUpdate = version;
            Log.Info($"app: update {version} is available");
            _tray?.ShowNotification("Sika update available", $"Version {version}. Open the Sika tray menu to install it.");
        }
        catch (Exception e) { Log.Info($"app: update check failed: {e.Message}"); }
    }

    /// <summary>Asked for by the user (tray menu or Settings): offers to install. Returns what to tell them.</summary>
    private async Task<string> CheckForUpdatesAsync()
    {
        if (!Updates.IsInstalled) return "Updates work only in the installed app (not a development build).";
        if (_updating) return "Already checking…";
        _updating = true;
        var source = _settings.UpdateSource;
        try
        {
            if (await Updates.CheckAsync(source) is not { } update)
            {
                SetText(_updateItem, "Check for Updates…");
                return Tell("Sika is up to date.");
            }
            var version = Updates.Display(update);
            SetText(_updateItem, $"Update to Sika {version}…");
            if (MessageBox.Show($"Sika {version} is available. Install it and restart Sika now?", "Sika",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return $"Sika {version} is available.";
            await Updates.InstallAsync(source, update);
            return "Restarting…";
        }
        catch (Exception e)
        {
            Log.Info($"app: update failed: {e.Message}");
            return Tell($"Update failed: {e.Message}");
        }
        finally { _updating = false; }

        // The Settings window shows the answer itself; from the tray menu a box does.
        string Tell(string message)
        {
            if (_settingsWindow is not { IsActive: true }) MessageBox.Show(message, "Sika");
            return message;
        }
    }

    // MARK: Actions

    private void Reidentify() => _engine?.ReidentifyNow();

    public static void OpenSoundSettings() => OpenPath("ms-settings:sound");
    public static void OpenMicrophoneSettings() => OpenPath("ms-settings:privacy-microphone");

    /// <summary>The settings page that fixes "can't hear": microphone privacy, or the sound devices.</summary>
    private void OpenFixSettings()
    {
        if (_source?.Input == AudioInput.Microphone) OpenMicrophoneSettings(); else OpenSoundSettings();
    }

    public static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        OpenPath(path);
    }

    public static void OpenPath(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception e) when (e is Win32Exception or FileNotFoundException) { Log.Info($"app: can't open {path}: {e.Message}"); }
    }

    private void Quit()
    {
        Log.Info("app: quit");
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        _engine?.Stop(stopAudio: true);
        (_source as IDisposable)?.Dispose();
        _media?.Dispose();
        _tray?.Dispose();
    }
}
