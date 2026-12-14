using System.Text;
using System.Text.Json;

namespace Translapp.Core.Game;

/// <summary>
/// One remembered translation.
/// </summary>
public sealed class TranslationMemoryEntry
{
    /// <summary>Source file name (not the full path) — a key means different things in different files.</summary>
    public string File { get; set; } = "";

    public string Key { get; set; } = "";

    /// <summary>
    /// Hash of the SOURCE text this translation was made from. This is what makes the memory
    /// survive a mod update: a key whose English text changed gets a new hash and is
    /// translated again, while untouched lines are served straight from the memory.
    /// </summary>
    public string SourceHash { get; set; } = "";

    public string Source { get; set; } = "";
    public string Target { get; set; } = "";

    public DateTime SavedAt { get; set; } = DateTime.Now;
}

/// <summary>
/// Translation memory for game/mod files: a growing store of every line the program has
/// already translated, so a mod update does not mean translating the whole file again.
///
/// The key is (file, key, sourceHash), NOT the key alone. Measured on one mod: 564 keys appear
/// in more than one file with different texts — TEXT_COMPANY_BAKTOID is "Baktoid Industries"
/// in one file and "Przemysłowe Systemy Baktoid" in another. A memory keyed by the key alone
/// would silently return the wrong translation for all of them.
///
/// The hash is what lets a key's text change: if the source line is different, the entry does
/// not match and the line is translated again, replacing the old entry.
///
/// Stored as JSONL next to the output, one line per entry, appended as lines are translated.
/// Appending (rather than rewriting the file) means an interrupted job never loses what it
/// already learned; the file is compacted only when it is loaded.
/// </summary>
public sealed class TranslationMemory
{
    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // (file, key, hash) -> entry
    private readonly Dictionary<string, TranslationMemoryEntry> _map = new(StringComparer.OrdinalIgnoreCase);

    public string FilePath { get; }
    public int Count => _map.Count;

    /// <summary>Hits and misses of this session — reported at the end so the saving is visible.</summary>
    public int Hits { get; private set; }
    public int Misses { get; private set; }

    private FileStream? _append;
    private StreamWriter? _writer;
    private readonly object _gate = new();

    private TranslationMemory(string path) => FilePath = path;

    public const string DefaultFileName = "translapp-memory.jsonl";

    /// <summary>
    /// Opens the memory that lives next to the output. A missing file yields an empty memory;
    /// a damaged line is skipped (never fatal) because one bad line must not cost the user
    /// 20 000 remembered translations.
    /// </summary>
    public static TranslationMemory Open(string folder)
    {
        Directory.CreateDirectory(folder);
        var memory = new TranslationMemory(System.IO.Path.Combine(folder, DefaultFileName));
        memory.Load();
        return memory;
    }

    private void Load()
    {
        if (!File.Exists(FilePath)) return;

        var bad = 0;
        try
        {
            foreach (var line in File.ReadLines(FilePath))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var e = JsonSerializer.Deserialize<TranslationMemoryEntry>(line, Json);
                    if (e is null || e.Key.Length == 0) { bad++; continue; }
                    _map[BuildId(e.File, e.Key, e.SourceHash)] = e;
                }
                catch
                {
                    bad++;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn(global::Translapp.T.Format("Pamięć tłumaczeń: nie można odczytać pliku ({0}).", ex.Message));
            return;
        }

        if (bad > 0)
            Logger.Warn(global::Translapp.T.Format("Pamięć tłumaczeń: pominięto {0} uszkodzonych wierszy.", bad));

        Logger.Info(global::Translapp.T.Format("Pamięć tłumaczeń: {0} wpisów z {1}",
            _map.Count, System.IO.Path.GetFileName(FilePath)));
    }

    private static string BuildId(string file, string key, string hash) => file + "\u0001" + key + "\u0001" + hash;

    /// <summary>
    /// Short stable hash of the source text. Not cryptographic — it only has to notice that
    /// the text changed. FNV-1a keeps it cheap for 20 000 lines.
    /// </summary>
    public static string HashSource(string text)
    {
        unchecked
        {
            const ulong offset = 14695981039346656037;
            const ulong prime = 1099511628211;
            var hash = offset;
            var bytes = Encoding.UTF8.GetBytes(text);
            foreach (var b in bytes)
            {
                hash ^= b;
                hash *= prime;
            }
            return hash.ToString("x16");
        }
    }

    /// <summary>
    /// Returns a remembered translation, or null when this exact (file, key, source) has not
    /// been translated before.
    /// </summary>
    public string? TryGet(string file, string key, string source)
    {
        var id = BuildId(file, key, HashSource(source));
        if (_map.TryGetValue(id, out var e))
        {
            Hits++;
            return e.Target;
        }

        Misses++;
        return null;
    }

    /// <summary>
    /// Records a finished line. Lines with no text are not stored: they carry nothing to
    /// remember, and the memory would grow with every "KEY," in the file.
    /// </summary>
    public void Remember(string file, string key, string source, string target)
    {
        if (source.Length == 0 || target.Length == 0) return;
        if (string.Equals(source, target, StringComparison.Ordinal)) return;

        var hash = HashSource(source);
        var entry = new TranslationMemoryEntry
        {
            File = file,
            Key = key,
            SourceHash = hash,
            Source = source,
            Target = target,
            SavedAt = DateTime.Now
        };

        lock (_gate)
        {
            _map[BuildId(file, key, hash)] = entry;
            try
            {
                _append ??= new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.Read);
                _writer ??= new StreamWriter(_append, new UTF8Encoding(false));
                _writer.WriteLine(JsonSerializer.Serialize(entry, Json));
                _writer.Flush();
            }
            catch (Exception ex)
            {
                Logger.Warn(global::Translapp.T.Format("Pamięć tłumaczeń: zapis nieudany ({0}).", ex.Message));
            }
        }
    }

    /// <summary>Rewrites the file with one line per entry — removes the duplicates appending creates.</summary>
    public void Compact()
    {
        try
        {
            Close();
            var tmp = FilePath + ".tmp";
            using (var w = new StreamWriter(tmp, false, new UTF8Encoding(false)))
            {
                foreach (var e in _map.Values.OrderBy(e => e.File).ThenBy(e => e.Key))
                    w.WriteLine(JsonSerializer.Serialize(e, Json));
            }
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Logger.Warn(global::Translapp.T.Format("Pamięć tłumaczeń: porządkowanie nieudane ({0}).", ex.Message));
        }
    }

    public void Close()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
            _append = null;
        }
    }
}
