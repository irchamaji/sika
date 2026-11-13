using System.Collections.Concurrent;
using System.Text;

namespace Sika.Core.Support;

/// <summary>Tiny logger: stdout + %LOCALAPPDATA%\Sika\Logs\sika.log (rotated at 2 MB).
/// Tests turn it off (<see cref="Enabled"/>) so fake songs never reach the real log.</summary>
public static class Log
{
    public static string FilePath { get; set; } = DefaultPath();
    public static bool Enabled { get; set; } = true;
    public static bool EchoToStdout { get; set; } = true;

    private static readonly BlockingCollection<string> Queue = new();
    private static readonly object StartLock = new();
    private static Thread? _writer;

    public static string DefaultPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sika", "Logs", "sika.log");

    public static void Info(string message)
    {
        if (!Enabled) return;
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}";
        if (EchoToStdout) Console.WriteLine(line);
        EnsureWriter();
        Queue.Add(line);
    }

    /// <summary>The last <paramref name="count"/> lines of the log file.</summary>
    public static IReadOnlyList<string> Tail(int count)
    {
        try
        {
            using var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            var lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            return lines.TakeLast(count).Select(l => l.TrimEnd('\r')).ToList();
        }
        catch (IOException) { return []; }
    }

    private static void EnsureWriter()
    {
        if (_writer is not null) return;
        lock (StartLock)
        {
            if (_writer is not null) return;
            _writer = new Thread(WriteLoop) { IsBackground = true, Name = "sika-log" };
            _writer.Start();
        }
    }

    private static void WriteLoop()
    {
        foreach (var line in Queue.GetConsumingEnumerable())
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                RotateIfNeeded();
                File.AppendAllText(FilePath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void RotateIfNeeded()
    {
        var info = new FileInfo(FilePath);
        if (!info.Exists || info.Length <= 2_000_000) return;
        var old = Path.ChangeExtension(FilePath, ".1.log");
        File.Move(FilePath, old, overwrite: true);
    }
}
