using Translapp.Core;

namespace Translapp;

/// <summary>
/// Locates bundled data folders (Presets) next to the executable.
///
/// A single-file publish extracts to a temporary folder, so <c>AppContext.BaseDirectory</c>
/// is NOT where the user put the exe. <c>Environment.ProcessPath</c> is, and that is what we
/// search from. Two layouts are supported:
///
///   Translapp.exe
///   Presets\<Nazwa>\glossary.csv           (next to the exe)
///
///   publish\win-x64\Translapp.exe
///   Presets\...                            (in the project, two levels up)
///
/// The folder name is arbitrary: every subfolder that holds a CSV is offered by name.
///
/// The second one matters during development, where the exe lives in bin/ or publish/.
/// </summary>
public static class Presets
{
    private static string? _root;

    /// <summary>Folder that contains all presets, or null when none was found.</summary>
    public static string? Root
    {
        get
        {
            if (_root is not null) return _root;

            foreach (var start in StartPoints())
            {
                var dir = start;
                for (var depth = 0; depth < 5 && !string.IsNullOrEmpty(dir); depth++)
                {
                    var candidate = Path.Combine(dir, "Presets");
                    if (Directory.Exists(candidate))
                    {
                        _root = candidate;
                        Logger.Info($"Zestawy: {candidate}");
                        return _root;
                    }

                    dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar));
                }
            }

            return null;
        }
    }

    private static IEnumerable<string> StartPoints()
    {
        // The folder the exe actually sits in (correct for single-file publish).
        var process = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(process))
        {
            var dir = Path.GetDirectoryName(process);
            if (!string.IsNullOrWhiteSpace(dir)) yield return dir!;
        }

        var baseDir = AppContext.BaseDirectory;
        if (!string.IsNullOrWhiteSpace(baseDir)) yield return baseDir.TrimEnd(Path.DirectorySeparatorChar);

        var cwd = Directory.GetCurrentDirectory();
        if (!string.IsNullOrWhiteSpace(cwd)) yield return cwd;
    }

    /// <summary>Full path of a named preset folder, or null when it does not exist.</summary>
    public static string? Find(string name)
    {
        var root = Root;
        if (root is null) return null;

        var exact = Path.Combine(root, name);
        if (Directory.Exists(exact)) return exact;

        // Case-insensitive fallback: Windows is case-insensitive, Linux is not.
        try
        {
            return Directory.EnumerateDirectories(root)
                .FirstOrDefault(d => Path.GetFileName(d).Equals(name, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Names of the preset folders that contain at least one CSV.</summary>
    public static List<string> List()
    {
        var root = Root;
        if (root is null) return new List<string>();

        try
        {
            return Directory.EnumerateDirectories(root)
                .Where(d => Directory.EnumerateFiles(d, "*.csv").Any())
                .Select(d => Path.GetFileName(d))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return new List<string>();
        }
    }

    /// <summary>Force a re-scan — used when the user drops a new preset folder in place.</summary>
    public static void Invalidate() => _root = null;
}
