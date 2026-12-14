namespace Translapp.Core;

public enum LogLevel { Info, Success, Warn, Error }

public sealed class LogEntry
{
    public DateTime Time { get; init; } = DateTime.Now;
    public LogLevel Level { get; init; }
    public string Message { get; init; } = "";

    public string TimeText => Time.ToString("HH:mm:ss");
    public string LevelText => Level switch
    {
        LogLevel.Success => "OK",
        LogLevel.Warn => "UWAGA",
        LogLevel.Error => "BŁĄD",
        _ => "INFO"
    };
}

/// <summary>
/// Process-wide logger. The UI subscribes to <see cref="Entry"/>; the file copy is
/// written synchronously but failures there never break translation.
/// </summary>
public static class Logger
{
    private static readonly object Gate = new();
    private static readonly List<LogEntry> Buffer = new();
    private const int MaxBuffer = 4000;

    public static event Action<LogEntry>? Entry;

    public static IReadOnlyList<LogEntry> Snapshot()
    {
        lock (Gate) return Buffer.ToArray();
    }

    public static void Info(string m) => Write(LogLevel.Info, m);
    public static void Success(string m) => Write(LogLevel.Success, m);
    public static void Warn(string m) => Write(LogLevel.Warn, m);
    public static void Error(string m) => Write(LogLevel.Error, m);

    public static void Error(string m, Exception ex) => Write(LogLevel.Error, m + " — " + ex.Message);

    private static void Write(LogLevel level, string message)
    {
        // Log lines are user-facing text too: they appear in the visible panel. The translation
        // is best-effort — a message not in the dictionary stays Polish rather than disappearing.
        var shown = T.S(message);
        var entry = new LogEntry { Level = level, Message = shown };
        lock (Gate)
        {
            Buffer.Add(entry);
            if (Buffer.Count > MaxBuffer) Buffer.RemoveRange(0, Buffer.Count - MaxBuffer);
        }

        try
        {
            AppInfo.EnsureDirs();
            var file = Path.Combine(AppInfo.LogDir, $"translapp-{DateTime.Now:yyyyMMdd}.log");
            File.AppendAllText(file, $"{entry.Time:yyyy-MM-dd HH:mm:ss} [{entry.LevelText}] {shown}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never throw into the translation path.
        }

        Entry?.Invoke(entry);
    }
}
