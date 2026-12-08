using Microsoft.Win32;
using Sika.Core.Support;
using Velopack;

namespace Sika.App;

/// <summary>"Open Sika at login" (the Mac's SMAppService): a value under HKCU\…\Run, no admin rights needed.</summary>
internal static class LoginItem
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "Sika";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(Name) is string;
        }
    }

    public static void Set(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on && Environment.ProcessPath is { } exe) key.SetValue(Name, $"\"{exe}\"");
        else key.DeleteValue(Name, throwOnMissingValue: false);
        Log.Info($"app: open at login {(on ? "on" : "off")}");
    }
}

/// <summary>Updates through Velopack (the Mac uses Sparkle): from the latest GitHub release, or the folder
/// or web address set in Settings → About. Nothing is installed without the user saying so.</summary>
internal static class Updates
{
    /// <summary>The newest release's assets: releases.win.json and its package (scripts/release-github.sh).</summary>
    private const string GitHubFeed = "https://github.com/irchamaji/sika/releases/latest/download";

    private static UpdateManager Manager(string source) =>
        new(string.IsNullOrWhiteSpace(source) ? GitHubFeed : source.Trim());

    /// <summary>False for development builds, which have nothing to replace.</summary>
    public static bool IsInstalled
    {
        get
        {
            try { return Manager("").IsInstalled; }
            catch (Exception) { return false; }
        }
    }

    /// <summary>The newer version, or null when this one is the newest. Throws when the source can't be read.</summary>
    public static async Task<UpdateInfo?> CheckAsync(string source) => await Manager(source).CheckForUpdatesAsync();

    /// <summary>Downloads the update, then closes Sika, installs it and starts it again.</summary>
    public static async Task InstallAsync(string source, UpdateInfo update)
    {
        var mgr = Manager(source);
        await mgr.DownloadUpdatesAsync(update);
        Log.Info($"app: applying update {update.TargetFullRelease.Version}");
        mgr.ApplyUpdatesAndRestart(update);
    }

    /// <summary>"0.9.11-build.24" → "0.9.11 (24)", as shown in Settings and the Mac app.</summary>
    public static string Display(UpdateInfo update)
    {
        var v = update.TargetFullRelease.Version.ToString();
        var i = v.IndexOf("-build.", StringComparison.Ordinal);
        return i < 0 ? v : $"{v[..i]} ({v[(i + "-build.".Length)..]})";
    }
}
