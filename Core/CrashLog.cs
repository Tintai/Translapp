using System;
using System.IO;

namespace Translapp.Core;

/// <summary>
/// Zapisuje nieobsłużone wyjątki do pliku, żeby crash dał się zdiagnozować.
///
/// Bez tego program zamyka się bez śladu: użytkownik widzi „wywala się", a w logu nie ma
/// nic. Każdy wpis zawiera pełny stack trace, bo tylko on wskazuje linię.
/// </summary>
public static class CrashLog
{
    public static string FilePath
    {
        get
        {
            try
            {
                Directory.CreateDirectory(AppInfo.DataDir);
                return Path.Combine(AppInfo.DataDir, "crash.log");
            }
            catch
            {
                return Path.Combine(Path.GetTempPath(), "translapp-crash.log");
            }
        }
    }

    /// <summary>Zapisuje wyjątek. Sam nigdy nie rzuca — inaczej crashowałby przy crashu.</summary>
    public static void Write(string source, Exception? ex)
    {
        try
        {
            var text =
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{source}]{Environment.NewLine}" +
                $"{(ex is null ? "(brak obiektu wyjątku)" : ex.ToString())}{Environment.NewLine}" +
                new string('-', 70) + Environment.NewLine;

            File.AppendAllText(FilePath, text);

            // Ten sam ślad w zwykłym logu, żeby był widoczny w panelu.
            Logger.Error($"Nieobsłużony wyjątek ({source}): {ex?.Message ?? "brak"}");
        }
        catch
        {
            // Diagnostyka nie może wywrócić programu.
        }
    }

    /// <summary>Owija akcję UI: wyjątek trafia do crash.log zamiast zamykać aplikację.</summary>
    public static void Guard(string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Write(what, ex);
        }
    }

    public static T? Guard<T>(string what, Func<T> func)
    {
        try
        {
            return func();
        }
        catch (Exception ex)
        {
            Write(what, ex);
            return default;
        }
    }
}
