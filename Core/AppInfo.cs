using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Translapp.Core;

/// <summary>
/// Application-wide constants, folders and small IO helpers.
/// All user data lives under %APPDATA%\Translapp so the exe stays portable.
/// </summary>
public static class AppInfo
{
    public const string Name = "Translapp";
    public const string Version = "1.22.1";

    /// <summary>
    /// %APPDATA%\Translapp on Windows. On a platform where ApplicationData resolves to an
    /// empty string (possible for minimal Linux containers) it falls back to the user
    /// profile, so the settings never end up in the current working directory.
    /// </summary>
    public static string DataDir
    {
        get
        {
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(roaming))
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (string.IsNullOrWhiteSpace(home)) home = Path.GetTempPath();
                roaming = Path.Combine(home, ".config");
            }
            return Path.Combine(roaming, Name);
        }
    }

    public static string SettingsPath => Path.Combine(DataDir, "settings.json");
    public static string GlossaryPath => Path.Combine(DataDir, "glossary.json");
    public static string JobsDir => Path.Combine(DataDir, "jobs");
    public static string LogDir => Path.Combine(DataDir, "logs");

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static void EnsureDirs()
    {
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(JobsDir);
        Directory.CreateDirectory(LogDir);
    }

    /// <summary>
    /// Atomic write: temporary file first, then a single move over the target.
    /// An interrupted save can never leave a truncated settings file behind.
    /// </summary>
    public static void WriteAtomic(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    public static void SaveJson<T>(string path, T value)
        => WriteAtomic(path, JsonSerializer.Serialize(value, Json));

    /// <summary>
    /// Loads JSON. A missing file returns <c>null</c>; a damaged file returns
    /// <c>null</c> as well but the broken copy is preserved next to it.
    /// </summary>
    public static T? LoadJson<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text)) return null;
            return JsonSerializer.Deserialize<T>(text, Json);
        }
        catch (Exception ex)
        {
            try
            {
                var broken = path + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Copy(path, broken, overwrite: true);
                Logger.Warn(global::Translapp.T.Format("Nie można odczytać {0}: {1}. Kopia: {2}", Path.GetFileName(path), ex.Message, broken));
            }
            catch
            {
                // Best effort only; the caller falls back to defaults anyway.
            }
            return null;
        }
    }
}
