namespace Translapp.Core.Game;

/// <summary>
/// One line of a game/mod text file. The original script keeps everything before the
/// FIRST comma as the key and the rest as the translatable text — commas inside the
/// text are normal and must not split it. Lines without a comma are keys with empty text.
/// </summary>
public sealed class TextLine
{
    public int Index { get; init; }
    public string Key { get; init; } = "";
    public string Text { get; set; } = "";

    /// <summary>True when the source line had no text at all (key only).</summary>
    public bool IsEmpty => Text.Length == 0;

    /// <summary>Set when the model flagged the result as uncertain ([UNSURE]).</summary>
    public bool Unsure { get; set; }

    /// <summary>Set when the line could not be translated and carries an error marker.</summary>
    public bool Failed { get; set; }

    public string Translated { get; set; } = "";

    /// <summary>Result of the "no translation needed" filter: numbers, tags, pure punctuation.</summary>
    public bool Skipped { get; set; }

    public string ToFileLine() => Key + "," + Translated;

    public string DisplaySource => Key + (IsEmpty ? "," : "," + Text);
}

public sealed class GameFile
{
    public string Path { get; init; } = "";
    public string Name => System.IO.Path.GetFileName(Path);
    public string Stem => System.IO.Path.GetFileNameWithoutExtension(Path);
    public List<TextLine> Lines { get; } = new();

    public int Count => Lines.Count;
    public int NonEmpty => Lines.Count(l => !l.IsEmpty);

    public static GameFile Load(string path)
    {
        var f = new GameFile { Path = path };
        var index = 0;

        using var reader = new StreamReader(path, detectEncodingFromByteOrderMarks: true);
        while (reader.ReadLine() is { } raw)
        {
            // Blank lines carry nothing; the original script skipped them too.
            if (raw.Trim().Length == 0) continue;

            var comma = raw.IndexOf(',');
            string key, text;
            if (comma < 0)
            {
                key = raw;
                text = "";
            }
            else
            {
                key = raw[..comma];
                text = raw[(comma + 1)..];
            }

            f.Lines.Add(new TextLine { Index = index++, Key = key, Text = text });
        }

        return f;
    }
}

public sealed class GameScanResult
{
    public List<GameFile> Files { get; } = new();
    public string Folder { get; init; } = "";
    public int TotalLines { get; set; }
    public int TotalTranslatable { get; set; }
}

/// <summary>
/// Finds translatable text files of a mod. Mirrors the patterns of the original
/// script ("*_text.txt", "*text.txt", "*.txt") but skips its own output folder so a
/// second scan cannot pick up already translated files.
/// </summary>
public static class GameScanner
{
    public static GameScanResult Scan(string folder, bool includeSubfolders, string outputFolder)
    {
        var result = new GameScanResult { Folder = folder };
        if (!Directory.Exists(folder)) return result;

        var opt = includeSubfolders ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var files = Directory.EnumerateFiles(folder, "*.txt", opt)
            .Where(p => !IsTranslatedOutput(p, outputFolder))
            .Where(p => !p.Contains(Path.DirectorySeparatorChar + ".git" + Path.DirectorySeparatorChar))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var path in files)
        {
            try
            {
                var file = GameFile.Load(path);
                if (file.Count == 0) continue;
                result.Files.Add(file);
                result.TotalLines += file.Count;
                result.TotalTranslatable += file.NonEmpty;
            }
            catch (Exception ex)
            {
                Logger.Warn(global::Translapp.T.Format("Pominięto {0}: {1}", Path.GetFileName(path), ex.Message));
            }
        }

        return result;
    }

    private static bool IsTranslatedOutput(string path, string outputFolder)
    {
        if (!string.IsNullOrWhiteSpace(outputFolder) && Directory.Exists(outputFolder))
        {
            var full = Path.GetFullPath(path);
            var outFull = Path.GetFullPath(outputFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (full.StartsWith(outFull, StringComparison.OrdinalIgnoreCase)) return true;
        }

        var name = Path.GetFileNameWithoutExtension(path);
        return name.EndsWith("_PL", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("_EN", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("_DE", StringComparison.OrdinalIgnoreCase);
    }
}
