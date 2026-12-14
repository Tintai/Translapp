namespace Translapp.Core;

/// <summary>
/// One language the model can be asked to translate into.
/// The prompt name is what goes into the system message, the display name is UI only.
/// </summary>
public sealed class TargetLanguage
{
    public string Code { get; set; } = "pl";
    public string Display { get; set; } = "Polski";
    public string PromptName { get; set; } = "polish";

    public override string ToString() => Display;

    /// <summary>
    /// Languages offered as the target. Display is what the user sees, PromptName is what
    /// goes into the system message — the model understands the English name far more
    /// reliably than a two-letter code.
    ///
    /// The list is deliberately long rather than curated: a translation tool is used by
    /// people who read languages the author of the program does not, and a missing entry is
    /// a wall they cannot climb. Every name below is the standard English language name.
    /// </summary>
    public static List<TargetLanguage> Catalog() => new()
    {
        new() { Code = "pl", Display = "Polski", PromptName = "polish" },
        new() { Code = "en", Display = "Angielski", PromptName = "english" },
        new() { Code = "de", Display = "Niemiecki", PromptName = "german" },
        new() { Code = "fr", Display = "Francuski", PromptName = "french" },
        new() { Code = "es", Display = "Hiszpański", PromptName = "spanish" },
        new() { Code = "it", Display = "Włoski", PromptName = "italian" },
        new() { Code = "pt", Display = "Portugalski", PromptName = "portuguese" },
        new() { Code = "pt-BR", Display = "Portugalski (Brazylia)", PromptName = "brazilian portuguese" },
        new() { Code = "nl", Display = "Niderlandzki", PromptName = "dutch" },
        new() { Code = "sv", Display = "Szwedzki", PromptName = "swedish" },
        new() { Code = "no", Display = "Norweski", PromptName = "norwegian" },
        new() { Code = "da", Display = "Duński", PromptName = "danish" },
        new() { Code = "fi", Display = "Fiński", PromptName = "finnish" },
        new() { Code = "is", Display = "Islandzki", PromptName = "icelandic" },
        new() { Code = "cs", Display = "Czeski", PromptName = "czech" },
        new() { Code = "sk", Display = "Słowacki", PromptName = "slovak" },
        new() { Code = "hu", Display = "Węgierski", PromptName = "hungarian" },
        new() { Code = "ro", Display = "Rumuński", PromptName = "romanian" },
        new() { Code = "bg", Display = "Bułgarski", PromptName = "bulgarian" },
        new() { Code = "hr", Display = "Chorwacki", PromptName = "croatian" },
        new() { Code = "sr", Display = "Serbski", PromptName = "serbian" },
        new() { Code = "sl", Display = "Słoweński", PromptName = "slovenian" },
        new() { Code = "lt", Display = "Litewski", PromptName = "lithuanian" },
        new() { Code = "lv", Display = "Łotewski", PromptName = "latvian" },
        new() { Code = "et", Display = "Estoński", PromptName = "estonian" },
        new() { Code = "ru", Display = "Rosyjski", PromptName = "russian" },
        new() { Code = "uk", Display = "Ukraiński", PromptName = "ukrainian" },
        new() { Code = "be", Display = "Białoruski", PromptName = "belarusian" },
        new() { Code = "el", Display = "Grecki", PromptName = "greek" },
        new() { Code = "tr", Display = "Turecki", PromptName = "turkish" },
        new() { Code = "he", Display = "Hebrajski", PromptName = "hebrew" },
        new() { Code = "ar", Display = "Arabski", PromptName = "arabic" },
        new() { Code = "fa", Display = "Perski", PromptName = "persian" },
        new() { Code = "hi", Display = "Hindi", PromptName = "hindi" },
        new() { Code = "th", Display = "Tajski", PromptName = "thai" },
        new() { Code = "vi", Display = "Wietnamski", PromptName = "vietnamese" },
        new() { Code = "id", Display = "Indonezyjski", PromptName = "indonesian" },
        new() { Code = "ms", Display = "Malajski", PromptName = "malay" },
        new() { Code = "ko", Display = "Koreański", PromptName = "korean" },
        new() { Code = "ja", Display = "Japoński", PromptName = "japanese" },
        new() { Code = "zh", Display = "Chiński (uproszczony)", PromptName = "simplified chinese" },
        new() { Code = "zh-TW", Display = "Chiński (tradycyjny)", PromptName = "traditional chinese" },
        new() { Code = "la", Display = "Łaciński", PromptName = "latin" },
        new() { Code = "eo", Display = "Esperanto", PromptName = "esperanto" },
    };
}

/// <summary>
/// Everything the translator needs to talk to the API and how to behave.
/// Serialized to %APPDATA%\Translapp\settings.json.
/// </summary>
public sealed class Settings
{
    // ---- API ----
    public string ApiBaseUrl { get; set; } = "https://api.deepseek.com";
    public string Model { get; set; } = "deepseek-chat";
    /// <summary>Keys of the ACTIVE provider, kept in sync with <see cref="ProviderKeys"/>.</summary>
    public List<string> ApiKeys { get; set; } = new();

    /// <summary>Id of the selected provider from the built-in catalogue.</summary>
    public string ProviderId { get; set; } = "deepseek";

    /// <summary>
    /// Keys per provider, so switching provider does not wipe the other one's keys.
    /// Key = provider id, value = list of keys.
    /// </summary>
    public Dictionary<string, List<string>> ProviderKeys { get; set; } = new();
    public double Temperature { get; set; } = 0.3;
    public int MaxTokens { get; set; } = 4096;
    public int RequestTimeoutSeconds { get; set; } = 120;
    public int MaxRetries { get; set; } = 3;

    // ---- reasoning ----
    /// <summary>
    /// Ask the provider not to spend output tokens on hidden reasoning. On by default:
    /// translation is not a reasoning task, and a thinking model returns empty content when
    /// the reasoning eats the whole max_tokens budget.
    /// </summary>
    public bool DisableReasoning { get; set; } = true;

    // ---- error handling ----
    // One rule for every flag below: CHECKED means "stop the job on this error".
    // Unchecked means "keep going". Failures that cannot heal by themselves default to
    // stopping; transient ones (server hiccup, rate limit) default to continuing, because a
    // 20 000-line file should not die because one request hit a 429.

    /// <summary>Stop on 402 (no funds) instead of burning requests.</summary>
    public bool StopOnPaymentRequired { get; set; } = true;

    /// <summary>Stop on a rejected key (401/403).</summary>
    public bool StopOnAuthError { get; set; } = true;

    /// <summary>Stop on a bad request (400/404: wrong model or endpoint).</summary>
    public bool StopOnBadRequest { get; set; } = true;

    /// <summary>Stop on 5xx. Default off: a server hiccup heals by itself.</summary>
    public bool StopOnServerError { get; set; } = false;

    /// <summary>Stop on 429. Default off: backing off is the correct reaction.</summary>
    public bool StopOnRateLimit { get; set; } = false;

    /// <summary>Stop when the model returns empty content (reasoning ate the budget).</summary>
    public bool StopOnEmptyResponse { get; set; } = true;

    /// <summary>Pause after a failed batch before the next one, in seconds.</summary>
    public double PauseAfterErrorSeconds { get; set; } = 5;

    // ---- behaviour ----
    /// <summary>Lines (game mode) or paragraphs (book mode) per request.</summary>
    public int BatchSize { get; set; } = 10;

    /// <summary>Pause between requests for one job, in seconds.</summary>
    public double DelaySeconds { get; set; } = 1.0;

    /// <summary>
    /// Default worker count, used as the starting value for a mode that has no value yet.
    /// The working value lives per mode (<see cref="GameWorkers"/>, <see cref="BookWorkers"/>):
    /// a book needs a different number than a folder of small mod files.
    /// </summary>
    public int Workers { get; set; } = 1;

    /// <summary>
    /// Upper bound for parallel requests, shared by every worker field, the validators and the
    /// translators. It lives here because it used to be the literal 10 copied into eleven
    /// places: raising it in the UI alone would have been silently undone by the clamp in
    /// <see cref="Load"/> or by the one in the translator.
    /// </summary>
    public const int MaxWorkers = 50;

    /// <summary>Parallel workers for game/mod translation (one worker per file).</summary>
    public int GameWorkers { get; set; } = 1;

    /// <summary>Parallel workers for book translation (they share the paragraph queue).</summary>
    public int BookWorkers { get; set; } = 1;

    /// <summary>
    /// Language the source text is in. "auto" means: display what the EPUB metadata or a
    /// character-frequency guess says, and let the model detect it. The value is what goes
    /// into the prompt — a wrong source language makes the model "translate" Polish into
    /// Polish, so it must be explicit and user-editable.
    /// </summary>
    public string SourceLanguage { get; set; } = "auto";

    /// <summary>Interface language of the application itself (not the translation target).</summary>
    public string UiLanguage { get; set; } = "pl";

    public string DefaultTargetLanguage { get; set; } = "pl";
    public bool ApplyGlossary { get; set; } = true;
    public bool ApplyRepairRules { get; set; } = true;

    /// <summary>Id of the prompt profile used in game mode (see prompts.csv).</summary>
    public string GamePromptId { get; set; } = "game-default";

    /// <summary>Id of the prompt profile used in book mode.</summary>
    public string BookPromptId { get; set; } = "book-default";

    /// <summary>
    /// Id of the prompt used for the grammar-correction pass ("Korekta gramatyki").
    /// Separate from the translation prompt: proofreading is a different task and deserves
    /// different rules, and the user may want a stricter or cheaper model behaviour there.
    /// </summary>
    public string ProofreadPromptId { get; set; } = "proof-default";

    /// <summary>Copy blocks that hold no letters at all instead of sending them to the model.</summary>
    public bool SkipTrivial { get; set; } = true;

    /// <summary>Keep the source language untouched for keys containing these markers.</summary>
    public List<string> NoTranslateMarkers { get; set; } = new() { "[", "{", "%s", "%d", "&lt;" };

    // ---- UI state (restored on the next start) ----
    public string LastGameFolder { get; set; } = "";
    public string LastOutputFolder { get; set; } = "";
    public string LastEpubFile { get; set; } = "";
    public string BookOutputFolder { get; set; } = "";
    public bool LogVisible { get; set; } = true;
    public int SelectedTab { get; set; } = 0;

    /// <summary>Minimising sends the window to the tray instead of the taskbar.</summary>
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>Closing the window while idle also hides to the tray instead of exiting.</summary>
    public bool CloseToTray { get; set; } = false;

    // game tab switches
    public bool GameSubfolders { get; set; } = true;
    public bool GameSkipTrivial { get; set; } = true;
    public bool GameResume { get; set; } = true;
    public string GameLanguage { get; set; } = "";
    public string GameSourceLanguage { get; set; } = "";

    /// <summary>
    /// Selected game profile id (a folder under Profiles/), empty = none. A profile brings its
    /// own role, rules and line-splitting settings; see <see cref="Game.GameProfile"/>.
    /// </summary>
    public string GameProfileId { get; set; } = "";

    /// <summary>
    /// Put every scanned file into one queue instead of translating only the files selected in
    /// the list. Off = the selection decides (the old behaviour).
    /// </summary>
    public bool GameQueueAll { get; set; } = false;

    /// <summary>
    /// Use the translation memory: a line already translated in an earlier run is not sent to
    /// the model again. This is what makes a mod update cheap — ten new lines cost ten
    /// translations, not twenty thousand.
    /// </summary>
    public bool GameUseMemory { get; set; } = true;

    // book tab switches
    public bool BookResume { get; set; } = true;
    public bool BookProofread { get; set; }
    public bool BookMarkTitle { get; set; } = true;
    public bool BookSkipTrivial { get; set; } = true;
    public string BookLanguage { get; set; } = "";
    public string BookSourceLanguage { get; set; } = "";

    private static Settings? _current;
    public static Settings Current => _current ??= Load();

    public static Settings Load()
    {
        var s = AppInfo.LoadJson<Settings>(AppInfo.SettingsPath) ?? new Settings();

        // A settings file without keys is expected on the very first run.
        s.ApiKeys ??= new List<string>();
        s.ProviderKeys ??= new Dictionary<string, List<string>>();

        if (string.IsNullOrWhiteSpace(s.ProviderId))
            s.ProviderId = Provider.ByBaseUrl(s.ApiBaseUrl).Id;

        // Legacy files had one flat key list and no provider. Attach those keys to whichever
        // provider the saved base URL points at, so nothing is lost on upgrade.
        if (s.ProviderKeys.Count == 0 && s.ApiKeys.Count > 0)
            s.ProviderKeys[s.ProviderId] = new List<string>(s.ApiKeys);

        // Keep the active list pointing at the active provider.
        if (s.ProviderKeys.TryGetValue(s.ProviderId, out var active))
            s.ApiKeys = active;
        else
            s.ProviderKeys[s.ProviderId] = s.ApiKeys = new List<string>();
        s.NoTranslateMarkers ??= new List<string>();
        if (s.BatchSize < 1) s.BatchSize = 1;
        if (s.BatchSize > 100) s.BatchSize = 100;
        s.Workers = ClampWorkers(s.Workers, 1);
        s.GameWorkers = ClampWorkers(s.GameWorkers, s.Workers);
        s.BookWorkers = ClampWorkers(s.BookWorkers, s.Workers);
        if (s.MaxTokens < 256) s.MaxTokens = 256;
        if (s.PauseAfterErrorSeconds < 0) s.PauseAfterErrorSeconds = 0;
        if (s.RequestTimeoutSeconds < 15) s.RequestTimeoutSeconds = 15;
        if (string.IsNullOrWhiteSpace(s.SourceLanguage)) s.SourceLanguage = "auto";
        if (string.IsNullOrWhiteSpace(s.UiLanguage)) s.UiLanguage = "pl";
        if (string.IsNullOrWhiteSpace(s.GamePromptId)) s.GamePromptId = "game-default";
        if (string.IsNullOrWhiteSpace(s.BookPromptId)) s.BookPromptId = "book-default";
        if (string.IsNullOrWhiteSpace(s.ProofreadPromptId)) s.ProofreadPromptId = "proof-default";
        _current = s;
        return s;
    }

    /// <summary>
    /// Brings a worker count into the allowed range. <paramref name="fallback"/> is used when
    /// the stored value is not a positive number at all (0 or negative) — a mode without its
    /// own setting inherits the shared one that way.
    ///
    /// Public and side-effect free on purpose: this is the rule that decides whether a value
    /// the user typed survives a restart, and it used to be the literal 10 spelled out three
    /// times in <see cref="Load"/>. A test can only verify it if it can call it.
    /// </summary>
    public static int ClampWorkers(int value, int fallback)
    {
        if (value < 1) value = fallback;
        if (value < 1) value = 1;
        if (value > MaxWorkers) value = MaxWorkers;
        return value;
    }

    public void Save()
    {
        AppInfo.EnsureDirs();
        AppInfo.SaveJson(AppInfo.SettingsPath, this);
    }

    /// <summary>Writes the file only when nothing was saved yet — used on first run.</summary>
    public static void SaveIfMissing()
    {
        if (File.Exists(AppInfo.SettingsPath)) return;
        Current.Save();
    }

    public string BuildEndpoint()
    {
        var b = (ApiBaseUrl ?? "").Trim().TrimEnd('/');
        if (b.Length == 0) b = "https://api.deepseek.com";
        if (b.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return b;
        return b + "/chat/completions";
    }

    public Provider Provider => Provider.ById(ProviderId);

    /// <summary>
    /// Switches provider: the current key list is stored under the old provider and the new
    /// provider's keys are loaded. Base URL and model follow the provider's defaults, but only
    /// when they are empty or still the previous provider's value — a hand-edited URL stays.
    /// </summary>
    public void SwitchProvider(string providerId, bool overwriteEndpoint)
    {
        // Save what is in the active list first.
        ProviderKeys[ProviderId] = new List<string>(ApiKeys);

        ProviderId = providerId;
        var p = Provider.ById(providerId);

        if (!ProviderKeys.TryGetValue(providerId, out var keys))
        {
            keys = new List<string>();
            ProviderKeys[providerId] = keys;
        }
        ApiKeys = keys;

        if (overwriteEndpoint)
        {
            if (p.BaseUrl.Length > 0) ApiBaseUrl = p.BaseUrl;
            if (p.DefaultModel.Length > 0) Model = p.DefaultModel;
        }
    }

    /// <summary>Keys actually usable for a parallel job: blank entries removed.</summary>
    public List<string> ValidKeys() =>
        ApiKeys.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim()).ToList();

    /// <summary>
    /// True when the active provider can run without a key (local servers). Everything else
    /// needs at least one, and the UI warns before starting a job.
    /// </summary>
    public bool HasUsableCredentials =>
        Provider.KeyOptional || ValidKeys().Count > 0;

    /// <summary>
    /// Display name of a source/target language in the current interface language.
    /// Falls back to the Polish display name when the UI has no entry for that code.
    /// </summary>
    public static string LanguageDisplay(string code) => code.ToLowerInvariant() switch
    {
        "pl" => "Polski", "en" => "Angielski", "de" => "Niemiecki", "fr" => "Francuski",
        "es" => "Hiszpański", "it" => "Włoski", "pt" => "Portugalski", "pt-br" => "Portugalski (Brazylia)",
        "nl" => "Niderlandzki", "sv" => "Szwedzki", "no" => "Norweski", "da" => "Duński",
        "fi" => "Fiński", "is" => "Islandzki", "cs" => "Czeski", "sk" => "Słowacki",
        "hu" => "Węgierski", "ro" => "Rumuński", "bg" => "Bułgarski", "hr" => "Chorwacki",
        "sr" => "Serbski", "sl" => "Słoweński", "lt" => "Litewski", "lv" => "Łotewski",
        "et" => "Estoński", "ru" => "Rosyjski", "uk" => "Ukraiński", "be" => "Białoruski",
        "el" => "Grecki", "tr" => "Turecki", "he" => "Hebrajski", "ar" => "Arabski",
        "fa" => "Perski", "hi" => "Hindi", "th" => "Tajski", "vi" => "Wietnamski",
        "id" => "Indonezyjski", "ms" => "Malajski", "ko" => "Koreański", "ja" => "Japoński",
        "zh" => "Chiński (uproszczony)", "zh-tw" => "Chiński (tradycyjny)",
        "la" => "Łaciński", "eo" => "Esperanto",
        _ => code
    };

    public TargetLanguage Language(string? code)
    {
        var all = TargetLanguage.Catalog();
        var wanted = string.IsNullOrWhiteSpace(code) ? DefaultTargetLanguage : code!;
        return all.FirstOrDefault(l => l.Code.Equals(wanted, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(l => l.Code == "pl")!;
    }

    /// <summary>Game-mode language: the tab's own selection wins over the global default.</summary>
    public TargetLanguage GameLanguageResolved() =>
        Language(string.IsNullOrWhiteSpace(GameLanguage) ? DefaultTargetLanguage : GameLanguage);

    public TargetLanguage BookLanguageResolved() =>
        Language(string.IsNullOrWhiteSpace(BookLanguage) ? DefaultTargetLanguage : BookLanguage);

    /// <summary>
    /// Source language for a job. Empty or "auto" returns null, which means "let the model
    /// detect it" — the prompt then says so instead of naming a language.
    /// </summary>
    public TargetLanguage? SourceLanguageResolved(string? perTab)
    {
        var code = perTab;
        if (string.IsNullOrWhiteSpace(code)) code = SourceLanguage;
        if (string.IsNullOrWhiteSpace(code) || code.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return null;
        return Language(code);
    }
}
