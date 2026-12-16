using System.Text.Json;
using System.Text.Json.Serialization;

namespace Translapp.Core.Game;

/// <summary>
/// How a long line is cut before it goes to the model. Mirrors the book pipeline that was
/// proven on a 20 000-line file: sentences are never cut, groups stay under MaxUnit, and a
/// request holds at most MaxUnits groups and MaxChars source characters.
/// </summary>
public sealed class SplitSettings
{
    /// <summary>False = send the line whole, exactly as the plain line-per-line mode does.</summary>
    public bool Enabled { get; set; } = false;

    public int MaxUnit { get; set; } = SentenceSplitter.DefaultMaxUnit;
    public int MaxChars { get; set; } = SentenceSplitter.DefaultMaxChars;
    public int MaxUnits { get; set; } = SentenceSplitter.DefaultMaxUnits;

    /// <summary>
    /// A line is sent as one unit while it is at most this long. Zero means "use MaxUnit",
    /// which is what the book pipeline did (MAX_UNIT doubles as the split threshold).
    /// </summary>
    public int SplitOver { get; set; } = 0;

    public int EffectiveSplitOver => SplitOver > 0 ? SplitOver : MaxUnit;

    public void Clamp()
    {
        if (MaxUnit < 200) MaxUnit = 200;
        if (MaxUnit > 8000) MaxUnit = 8000;
        if (MaxChars < 500) MaxChars = 500;
        if (MaxChars > 60000) MaxChars = 60000;
        if (MaxUnits < 1) MaxUnits = 1;
        if (MaxUnits > 200) MaxUnits = 200;
        if (SplitOver < 0) SplitOver = 0;
    }
}

/// <summary>
/// A named game profile: everything the game mode needs to be pointed at one specific game
/// instead of being configured from scratch.
///
/// It bundles the three things that used to be spread across four tabs:
///   • the prompt (role + rules) taken from the game's own translation pipeline,
///   • the glossary and repair rules (CSV files in the same folder),
///   • the line-splitting settings, because a localisation line in that game can be 1811
///     characters long and would be truncated by the model if sent whole.
///
/// A profile is a folder under Profiles/: profile.json plus optional glossary.csv and
/// rules.csv. That is all — adding a game means adding a folder, never touching the program.
/// </summary>
public sealed class GameProfile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";

    /// <summary>Expected file name patterns, shown in the UI as a hint (not enforced).</summary>
    public List<string> FilePatterns { get; set; } = new();

    /// <summary>Encoding note shown to the user, e.g. "UTF-8 with BOM".</summary>
    public string EncodingNote { get; set; } = "";

    // ---- prompt ----
    public string Role { get; set; } = "";
    public string Rules { get; set; } = "";

    // ---- behaviour ----
    public SplitSettings Split { get; set; } = new();
    public int BatchSize { get; set; } = 0;

    /// <summary>
    /// Keep `KEY,` (with the comma) for a line whose text is empty. This game's files depend on
    /// it: an empty line without the comma stops being a key at all.
    /// </summary>
    public bool KeepEmptyComma { get; set; } = true;

    /// <summary>Settings the profile knows about but the program does not enforce.</summary>
    public string Notes { get; set; } = "";

    [JsonIgnore] public string Folder { get; set; } = "";

    [JsonIgnore]
    public bool HasGlossary => File.Exists(Path.Combine(Folder, "glossary.csv"));

    [JsonIgnore]
    public bool HasRules => File.Exists(Path.Combine(Folder, "rules.csv"));

    public override string ToString() => Name.Length > 0 ? Name : Id;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true
    };

    /// <summary>
    /// Loads a profile from a folder. Returns null when the folder holds neither a
    /// profile.json nor a glossary/rules CSV.
    ///
    /// A folder with only glossary.csv and/or rules.csv counts as a profile too — a presets
    /// set the user dropped in place. profile.json adds the game-specific role, rules and
    /// splitting on top; without it the profile simply keeps the selected prompt and no
    /// splitting. Requiring profile.json for every folder made a folder of the user's own
    /// terminology invisible in the profile list, which is the list people look at first.
    /// </summary>
    public static GameProfile? Load(string folder)
    {
        var path = Path.Combine(folder, "profile.json");
        var hasGlossary = File.Exists(Path.Combine(folder, "glossary.csv"));
        var hasRules = File.Exists(Path.Combine(folder, "rules.csv"));

        if (!File.Exists(path) && !hasGlossary && !hasRules) return null;

        try
        {
            GameProfile? p = null;

            if (File.Exists(path))
                p = JsonSerializer.Deserialize<GameProfile>(File.ReadAllText(path), Json);

            p ??= new GameProfile();

            p.Folder = folder;
            if (p.Id.Length == 0) p.Id = Path.GetFileName(folder);
            if (p.Name.Length == 0) p.Name = p.Id;
            p.Split ??= new SplitSettings();
            p.Split.Clamp();
            return p;
        }
        catch (Exception ex)
        {
            Logger.Warn(global::Translapp.T.Format("Profil gry {0}: nie można odczytać profile.json ({1}).",
                Path.GetFileName(folder), ex.Message));
            return null;
        }
    }

    /// <summary>
    /// All profiles found under a Profiles/ folder, sorted by name. A missing folder is an
    /// empty list, not an error — no profile simply means the game mode works as before.
    /// </summary>
    public static List<GameProfile> LoadAll(string? root)
    {
        var list = new List<GameProfile>();
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return list;

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var p = Load(dir);
                if (p is not null) list.Add(p);
            }
        }
        catch (Exception ex)
        {
            Logger.Warn(global::Translapp.T.Format("Profile gier: {0}", ex.Message));
        }

        return list;
    }
}
