namespace Translapp.Core;

/// <summary>
/// A known API provider: base address, a sensible default model, and where to get a key.
///
/// Keeping this list in one place means the user picks "DeepSeek" instead of remembering that
/// its base URL is api.deepseek.com and its model is deepseek-chat. Everything here is only a
/// default — the base URL and model stay editable, because providers add endpoints and the
/// user may run a local server.
/// </summary>
public sealed class Provider
{
    public string Id { get; init; } = "";
    public string Display { get; init; } = "";
    public string BaseUrl { get; init; } = "";
    public string DefaultModel { get; init; } = "";

    /// <summary>Other models worth offering in the drop-down, most useful first.</summary>
    public string[] Models { get; init; } = Array.Empty<string>();

    /// <summary>Where the user gets a key. Shown next to the key box.</summary>
    public string KeyUrl { get; init; } = "";

    /// <summary>Short note: pricing quirks, region limits, whether it is local.</summary>
    public string Note { get; init; } = "";

    public override string ToString() => Display;

    /// <summary>Local servers need no key at all.</summary>
    public bool KeyOptional { get; init; }

    public static List<Provider> Catalog() => new()
    {
        new Provider
        {
            Id = "deepseek",
            Display = "DeepSeek",
            BaseUrl = "https://api.deepseek.com",
            DefaultModel = "deepseek-chat",
            Models = new[] { "deepseek-chat", "deepseek-reasoner" },
            KeyUrl = "https://platform.deepseek.com/api_keys",
            Note = "Tani i dobry do tłumaczeń. „deepseek-reasoner” myśli — zostaw wyłączony reasoning."
        },
        new Provider
        {
            Id = "openai",
            Display = "OpenAI",
            BaseUrl = "https://api.openai.com/v1",
            DefaultModel = "gpt-4o-mini",
            Models = new[] { "gpt-4o-mini", "gpt-4o", "gpt-4.1-mini", "o4-mini" },
            KeyUrl = "https://platform.openai.com/api-keys",
            Note = "Modele o* są rozumujące: przy pustych odpowiedziach zwiększ „Max tokenów”."
        },
        new Provider
        {
            Id = "openrouter",
            Display = "OpenRouter",
            BaseUrl = "https://openrouter.ai/api/v1",
            DefaultModel = "deepseek/deepseek-chat",
            Models = new[]
            {
                "deepseek/deepseek-chat", "google/gemini-2.0-flash-001",
                "anthropic/claude-3.5-haiku", "openai/gpt-4o-mini"
            },
            KeyUrl = "https://openrouter.ai/keys",
            Note = "Jeden klucz do wielu modeli. Ceny i limity zależą od modelu."
        },
        new Provider
        {
            Id = "google",
            Display = "Google Gemini",
            BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai",
            DefaultModel = "gemini-2.0-flash",
            Models = new[] { "gemini-2.0-flash", "gemini-1.5-flash", "gemini-1.5-pro" },
            KeyUrl = "https://aistudio.google.com/app/apikey",
            Note = "Ma darmowy limit zapytań — dobry do prób."
        },
        new Provider
        {
            Id = "groq",
            Display = "Groq",
            BaseUrl = "https://api.groq.com/openai/v1",
            DefaultModel = "llama-3.3-70b-versatile",
            Models = new[] { "llama-3.3-70b-versatile", "llama-3.1-8b-instant", "mixtral-8x7b-32768" },
            KeyUrl = "https://console.groq.com/keys",
            Note = "Bardzo szybki. Największy sens przy krótkich tekstach gier."
        },
        new Provider
        {
            Id = "mistral",
            Display = "Mistral",
            BaseUrl = "https://api.mistral.ai/v1",
            DefaultModel = "mistral-small-latest",
            Models = new[] { "mistral-small-latest", "mistral-large-latest", "open-mistral-nemo" },
            KeyUrl = "https://console.mistral.ai/api-keys",
            Note = "Dobre modele europejskie, mocne w językach UE."
        },
        new Provider
        {
            Id = "together",
            Display = "Together AI",
            BaseUrl = "https://api.together.xyz/v1",
            DefaultModel = "meta-llama/Llama-3.3-70B-Instruct-Turbo",
            Models = new[]
            {
                "meta-llama/Llama-3.3-70B-Instruct-Turbo",
                "Qwen/Qwen2.5-72B-Instruct-Turbo",
                "mistralai/Mixtral-8x7B-Instruct-v0.1"
            },
            KeyUrl = "https://api.together.xyz/settings/api-keys",
            Note = "Otwarte modele. Qwen dobrze radzi sobie z językami azjatyckimi."
        },
        new Provider
        {
            Id = "ollama",
            Display = "Ollama (lokalnie)",
            BaseUrl = "http://127.0.0.1:11434/v1",
            DefaultModel = "llama3.1",
            Models = new[] { "llama3.1", "qwen2.5", "mistral", "gemma2" },
            KeyUrl = "",
            Note = "Bez internetu i bez opłat. Klucz nie jest potrzebny.",
            KeyOptional = true
        },
        new Provider
        {
            Id = "lmstudio",
            Display = "LM Studio (lokalnie)",
            BaseUrl = "http://127.0.0.1:1234/v1",
            DefaultModel = "local-model",
            Models = new[] { "local-model" },
            KeyUrl = "",
            Note = "Klucz nie jest potrzebny; w LM Studio włącz serwer lokalny.",
            KeyOptional = true
        },
        new Provider
        {
            Id = "custom",
            Display = "Własny (zgodny z OpenAI)",
            BaseUrl = "",
            DefaultModel = "",
            Models = Array.Empty<string>(),
            KeyUrl = "",
            Note = "Dowolny serwer /chat/completions: llama.cpp, vLLM, proxy firmowe."
        }
    };

    public static Provider ById(string? id)
    {
        var all = Catalog();
        return all.FirstOrDefault(p => p.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase))
               ?? all[0];
    }

    /// <summary>
    /// Finds the provider whose base URL matches, so a settings file written before providers
    /// existed (or edited by hand) still shows the right entry in the drop-down.
    /// </summary>
    public static Provider ByBaseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return ById("custom");
        var all = Catalog();
        var trimmed = url.Trim().TrimEnd('/');

        return all.FirstOrDefault(p =>
                   p.BaseUrl.Length > 0 &&
                   trimmed.StartsWith(p.BaseUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
               ?? ById("custom");
    }
}
