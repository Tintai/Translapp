using System.Text;
using System.Text.Json.Serialization;

namespace Translapp.Core;

/// <summary>
/// One glossary entry: a source term that must be rendered with a fixed target term
/// (character names, factions, technical terms of a game or a book).
/// </summary>
public sealed class GlossaryEntry
{
    public string Source { get; set; } = "";
    public string Target { get; set; } = "";
    public bool CaseSensitive { get; set; } = false;
    public string Note { get; set; } = "";

    [JsonIgnore] public string FlagText => CaseSensitive ? "Aa" : "aa";
}

/// <summary>
/// Post-translation correction applied to every produced segment.
/// Plain text rules replace literally, regex rules use .NET syntax.
/// </summary>
public sealed class RepairRule
{
    public string Pattern { get; set; } = "";
    public string Replacement { get; set; } = "";
    public bool IsRegex { get; set; } = false;
    public bool Enabled { get; set; } = true;
    public string Note { get; set; } = "";

    public RepairRule Clone() => new()
    {
        Pattern = Pattern,
        Replacement = Replacement,
        IsRegex = IsRegex,
        Enabled = Enabled,
        Note = Note
    };
}

public sealed class GlossaryFile
{
    public string Name { get; set; } = "";
    public List<GlossaryEntry> Entries { get; set; } = new();
    public List<RepairRule> Rules { get; set; } = new();
}

/// <summary>
/// Glossary + repair rules, loaded from two CSV files in %APPDATA%\Translapp:
///
///     glossary.csv   source,target,uwaga,wielkosc_liter
///     rules.csv      wzorzec,zamien,uwaga,regex,aktywna
///
/// Both are plain UTF-8 CSV with a header, editable in Excel/LibreOffice or a text editor.
/// The application ships no built-in entries: the content is whatever the user loaded,
/// which keeps game-specific terminology out of the program and lets one glossary set
/// be swapped for another without touching settings.
/// </summary>
public sealed class Glossary
{
    public const int MaxPromptTerms = 220;

    public static string GlossaryPath => Path.Combine(AppInfo.DataDir, "glossary.csv");
    public static string RulesPath => Path.Combine(AppInfo.DataDir, "rules.csv");

    private static readonly string[] GlossaryHeader = { "zrodlo", "tlumaczenie", "uwaga", "wielkosc_liter" };
    private static readonly string[] RulesHeader = { "wzorzec", "zamien", "uwaga", "regex", "aktywna" };

    public List<GlossaryEntry> Entries { get; } = new();
    public List<RepairRule> Rules { get; } = new();

    /// <summary>True when nothing at all is loaded — the UI shows a hint instead of an empty table.</summary>
    public bool IsEmpty => Entries.Count == 0 && Rules.Count == 0;

    public static Glossary Load()
    {
        var g = new Glossary();
        g.LoadGlossaryFile();
        g.LoadRulesFile();
        return g;
    }

    /// <summary>
    /// Loads the glossary and rules that ship with a game profile.
    ///
    /// A profile folder holds glossary.csv and rules.csv next to its profile.json. Those are
    /// the game's own terminology — without them the profile's promise of "słownik, reguły"
    /// is decoration: the job would use whatever happens to be in %APPDATA%, which for a
    /// fresh install is nothing.
    ///
    /// Only when the folder has the file: a profile may ship without one, and then the
    /// global glossary stays in force.
    /// </summary>
    public static Glossary LoadFromFolder(string? folder)
    {
        var g = new Glossary();
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return Load();

        var glossary = Path.Combine(folder, "glossary.csv");
        var rules = Path.Combine(folder, "rules.csv");

        if (!File.Exists(glossary) && !File.Exists(rules)) return Load();

        if (File.Exists(glossary)) g.LoadGlossaryFile(glossary);
        if (File.Exists(rules)) g.LoadRulesFile(rules);

        // A folder that has only one of the two still needs the other half: fall back to the
        // global file rather than silently dropping the user's own terminology.
        if (!File.Exists(glossary)) g.LoadGlossaryFile();
        if (!File.Exists(rules)) g.LoadRulesFile();

        return g;
    }

    // ---------------------------------------------------------------- glossary.csv

    public void LoadGlossaryFile() => LoadGlossaryFile(GlossaryPath);

    /// <summary>Loads a glossary from an explicit path (a profile folder, not %APPDATA%).</summary>
    public void LoadGlossaryFile(string path)
    {
        Entries.Clear();
        try
        {
            if (!File.Exists(path)) return;

            var rows = Csv.ParseFile(path);
            var skipped = 0;

            foreach (var row in rows)
            {
                if (row.Count == 0) continue;
                var first = row[0].TrimStart('\uFEFF').Trim();
                if (first.Length == 0 || first.StartsWith("#")) continue;
                if (Csv.IsHeader(row, GlossaryHeader)) continue;
                if (Csv.IsHeader(row, "source", "target")) continue;

                var source = first;
                var target = row.Count > 1 ? row[1].Trim() : "";
                if (source.Length == 0 && target.Length == 0) continue;

                Entries.Add(new GlossaryEntry
                {
                    Source = source,
                    Target = target,
                    Note = row.Count > 2 ? row[2].Trim() : "",
                    CaseSensitive = row.Count > 3 && IsTrue(row[3])
                });

                if (target.Length == 0) skipped++;
            }

            if (skipped > 0)
                Logger.Warn(global::Translapp.T.Format("glossary.csv: {0} terminów bez tłumaczenia — pomijam je w promptach.", skipped));

            Logger.Info(global::Translapp.T.Format("Słownik: {0} terminów z {1}", Entries.Count, path));
        }
        catch (Exception ex)
        {
            Logger.Error(global::Translapp.T.Format("Nie można odczytać glossary.csv: {0}", ex.Message));
        }
    }

    public void SaveGlossaryFile()
    {
        try
        {
            var rows = new List<IEnumerable<string>> { GlossaryHeader };
            foreach (var e in Entries.Where(e => e.Source.Trim().Length > 0 || e.Target.Trim().Length > 0))
                rows.Add(new[] { e.Source, e.Target, e.Note, e.CaseSensitive ? "tak" : "nie" });

            Csv.WriteFile(GlossaryPath, rows);
        }
        catch (Exception ex)
        {
            Logger.Error(global::Translapp.T.Format("Nie można zapisać glossary.csv: {0}", ex.Message));
            throw;
        }
    }

    // ---------------------------------------------------------------- rules.csv

    public void LoadRulesFile() => LoadRulesFile(RulesPath);

    /// <summary>Loads repair rules from an explicit path (a profile folder).</summary>
    public void LoadRulesFile(string path)
    {
        Rules.Clear();
        try
        {
            if (!File.Exists(path)) return;

            var rows = Csv.ParseFile(path);

            foreach (var row in rows)
            {
                if (row.Count == 0) continue;
                var first = row[0].TrimStart('\uFEFF').Trim();
                if (first.Length == 0 || first.StartsWith("#")) continue;
                if (Csv.IsHeader(row, RulesHeader)) continue;
                if (Csv.IsHeader(row, "pattern", "replacement")) continue;

                if (first.Length == 0) continue;

                Rules.Add(new RepairRule
                {
                    Pattern = first,
                    Replacement = row.Count > 1 ? row[1] : "",
                    Note = row.Count > 2 ? row[2].Trim() : "",
                    IsRegex = row.Count > 3 && IsTrue(row[3]),
                    Enabled = row.Count <= 4 || IsTrue(row[4])
                });
            }

            Logger.Info(global::Translapp.T.Format("Reguły: {0} z {1}", Rules.Count, path));
        }
        catch (Exception ex)
        {
            Logger.Error(global::Translapp.T.Format("Nie można odczytać rules.csv: {0}", ex.Message));
        }
    }

    public void SaveRulesFile()
    {
        try
        {
            var rows = new List<IEnumerable<string>> { RulesHeader };
            foreach (var r in Rules.Where(r => r.Pattern.Trim().Length > 0))
                rows.Add(new[] { r.Pattern, r.Replacement, r.Note, r.IsRegex ? "tak" : "nie", r.Enabled ? "tak" : "nie" });

            Csv.WriteFile(RulesPath, rows);
        }
        catch (Exception ex)
        {
            Logger.Error(global::Translapp.T.Format("Nie można zapisać rules.csv: {0}", ex.Message));
            throw;
        }
    }

    public void SaveAll()
    {
        SaveGlossaryFile();
        SaveRulesFile();
    }

    // ---------------------------------------------------------------- prompt block

    /// <summary>
    /// The glossary block appended to the system prompt. Terms are listed as
    /// "source = target" pairs, which the model follows far more reliably than prose.
    /// </summary>
    public string PromptBlock(bool enabled, int maxTerms = MaxPromptTerms)
    {
        if (!enabled) return "";

        var entries = Entries
            .Where(e => !string.IsNullOrWhiteSpace(e.Source) && !string.IsNullOrWhiteSpace(e.Target))
            .Take(maxTerms)
            .ToList();

        var rules = Rules.Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.Pattern)).Take(60).ToList();

        if (entries.Count == 0 && rules.Count == 0) return "";

        var sb = new StringBuilder();

        if (entries.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("GLOSARIUSZ — tych terminów MUSISZ używać dokładnie w podanej formie:");
            foreach (var e in entries)
                sb.AppendLine($"• {e.Source} = {e.Target}");
        }

        if (rules.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("POPRAWKI, KTÓRYCH NIE WOLNO WPROWADZAĆ Z POWROTEM:");
            foreach (var r in rules)
                sb.AppendLine($"• „{r.Pattern}” jest błędne — poprawnie: „{r.Replacement}”");
        }

        return sb.ToString();
    }

    // ---------------------------------------------------------------- post-processing

    /// <summary>
    /// Applies glossary entries (literal, word-boundary aware, longest source first) and
    /// then the enabled repair rules. Never touches empty segments.
    /// </summary>
    public string PostProcess(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;

        var ordered = Entries
            .Where(e => !string.IsNullOrWhiteSpace(e.Source) && !string.IsNullOrWhiteSpace(e.Target))
            .OrderByDescending(e => e.Source.Length);

        foreach (var e in ordered)
            text = Replace(text, e.Source, e.Target, e.CaseSensitive);

        foreach (var r in Rules.Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.Pattern)))
        {
            try
            {
                text = r.IsRegex
                    ? System.Text.RegularExpressions.Regex.Replace(
                        text, r.Pattern, r.Replacement,
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase,
                        TimeSpan.FromSeconds(1))
                    : Replace(text, r.Pattern, r.Replacement, false);
            }
            catch (Exception ex)
            {
                Logger.Warn(global::Translapp.T.Format("Reguła „{0}” pominięta: {1}", r.Pattern, ex.Message));
            }
        }

        return text;
    }

    private static string Replace(string text, string from, string to, bool caseSensitive)
    {
        if (from.Length == 0) return text;
        var cmp = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        // Word-boundary aware replacement: keeps "Force" from rewriting "Forced".
        var sb = new StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            var idx = text.IndexOf(from, i, cmp);
            if (idx < 0)
            {
                sb.Append(text, i, text.Length - i);
                break;
            }

            var before = idx == 0 ? '\0' : text[idx - 1];
            var afterIdx = idx + from.Length;
            var after = afterIdx >= text.Length ? '\0' : text[afterIdx];

            var leftOk = !char.IsLetterOrDigit(before);
            var rightOk = !char.IsLetterOrDigit(after);

            sb.Append(text, i, idx - i);
            if (leftOk && rightOk)
                sb.Append(to);
            else
                sb.Append(text, idx, from.Length);

            i = afterIdx;
        }

        return sb.ToString();
    }

    // ---------------------------------------------------------------- helpers

    private static bool IsTrue(string? value)
    {
        var v = (value ?? "").Trim();
        return v.Equals("tak", StringComparison.OrdinalIgnoreCase)
            || v.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || v.Equals("true", StringComparison.OrdinalIgnoreCase)
            || v == "1"
            || v.Equals("x", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Parses a plain "source,target" list (no header, no extra columns). Kept for users who
    /// have a legacy glossary from the old Python tool.
    /// </summary>
    public static List<GlossaryEntry> ParseSimpleCsv(IEnumerable<string> lines)
    {
        var result = new List<GlossaryEntry>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;

            var comma = line.IndexOf(',');
            if (comma <= 0) continue;

            var src = line[..comma].Trim().Trim('"');
            var dst = line[(comma + 1)..].Trim().Trim('"');
            if (src.Length == 0 || dst.Length == 0) continue;

            result.Add(new GlossaryEntry { Source = src, Target = dst });
        }
        return result;
    }
}
