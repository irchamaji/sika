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

/// <summary>Updates through Velopack (the Mac roadmap's Sparkle): checks the folder or URL set in Settings → About.</summary>
internal static class Updates
{
    public static bool IsInstalled
    {
        get
        {
            try { return new UpdateManager("https://localhost/none").IsInstalled; }
            catch (Exception) { return false; }
        }
    }

    /// <summary>Returns a message for the user. Restarts the app when an update was applied.</summary>
    public static async Task<string> CheckAndApplyAsync(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return "Set an update source first.";
        try
        {
            var mgr = new UpdateManager(source.Trim());
            if (!mgr.IsInstalled) return "Updates work only in the installed app (not a development build).";
            var info = await mgr.CheckForUpdatesAsync();
            if (info is null) return "Sika is up to date.";
            await mgr.DownloadUpdatesAsync(info);
            Log.Info($"app: applying update {info.TargetFullRelease.Version}");
            mgr.ApplyUpdatesAndRestart(info);
            return "Restarting…";
        }
        catch (Exception e)
        {
            Log.Info($"app: update check failed: {e.Message}");
            return $"Update check failed: {e.Message}";
        }
    }
}
