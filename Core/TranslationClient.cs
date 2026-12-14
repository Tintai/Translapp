using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Translapp.Core;

/// <summary>
/// Why a request failed. The translation loop reacts differently depending on this: a bad
/// key should stop the whole job, a rate limit should back off and continue, a truncated
/// answer should shrink the batch.
/// </summary>
public enum ApiErrorKind
{
    None = 0,

    /// <summary>Empty content although HTTP was 200 — usually a reasoning model burning the budget.</summary>
    EmptyResponse,

    /// <summary>401/403 — the key is wrong. Retrying with the same key is pointless.</summary>
    Auth,

    /// <summary>402 — no funds. Every further request costs the user money for nothing.</summary>
    Payment,

    /// <summary>429 — too many requests. Slow down and retry.</summary>
    RateLimit,

    /// <summary>5xx — the provider is unwell. Retry.</summary>
    Server,

    /// <summary>400/404 — bad request or wrong model/endpoint name.</summary>
    BadRequest,

    /// <summary>Timeout or connection failure.</summary>
    Network,

    /// <summary>Anything else.</summary>
    Unknown
}

public sealed class ApiResult
{
    public bool Ok { get; init; }
    public string Text { get; init; } = "";
    public string Error { get; init; } = "";
    public ApiErrorKind Kind { get; init; } = ApiErrorKind.None;

    /// <summary>Set when the answer arrived but was unusable; explains what the model did return.</summary>
    public string Diagnostic { get; init; } = "";

    /// <summary>True when retrying the same request cannot succeed — e.g. a rejected key.</summary>
    public bool Fatal { get; init; }

    public static ApiResult Good(string text) => new() { Ok = true, Text = text };

    public static ApiResult Bad(string error, ApiErrorKind kind = ApiErrorKind.Unknown, bool fatal = false,
        string diagnostic = "") =>
        new() { Ok = false, Error = error, Kind = kind, Fatal = fatal, Diagnostic = diagnostic };
}

/// <summary>
/// Client for any OpenAI-compatible /chat/completions endpoint
/// (DeepSeek, OpenAI, OpenRouter, local llama.cpp/Ollama proxy).
///
/// Two things here exist because of real failures:
///
/// 1. REASONING. Reasoning models (deepseek-reasoner, o1/o3, qwen with thinking, …) spend the
///    output budget on hidden reasoning first. With max_tokens sized for the translation they
///    return HTTP 200 with an EMPTY content and finish_reason="length" — which looks exactly
///    like "no answer, key never used". The request therefore says, in every dialect the
///    providers use, "do not think", and the answer is inspected so the real cause is
///    reported instead of a bare "empty response".
///
/// 2. ERROR CLASSIFICATION. Swallowing all failures into one bucket means a wrong key retries
///    forever and an empty account keeps spending requests. Every failure carries an
///    <see cref="ApiErrorKind"/> the caller decides about.
/// </summary>
public sealed class TranslationClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly Settings _cfg;
    private readonly List<string> _keys;
    private int _keyIndex;

    public long Requests { get; private set; }
    public long PromptTokens { get; private set; }
    public long CompletionTokens { get; private set; }
    public long ReasoningTokens { get; private set; }
    public int Errors { get; private set; }

    /// <summary>Last raw response body, kept for the "show response" diagnostic button.</summary>
    public string LastRawResponse { get; private set; } = "";

    /// <summary>Raised when the configured model turns out to be a reasoning model.</summary>
    public static event Action<string>? ReasoningDetected;

    public TranslationClient(Settings cfg, IEnumerable<string> keys)
    {
        _cfg = cfg;
        _keys = keys.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim()).ToList();
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(Math.Max(15, cfg.RequestTimeoutSeconds))
        };
    }

    /// <summary>Rotates keys between calls so parallel workers do not fight over one quota.</summary>
    private string NextKey()
    {
        if (_keys.Count == 0) return "";
        var i = Math.Abs(Interlocked.Increment(ref _keyIndex)) % _keys.Count;
        return _keys[i];
    }

    /// <summary>
    /// Builds the request body. Exposed for the diagnostic view so the user can see exactly
    /// what is sent, including the reasoning switches.
    /// </summary>
    public JsonObject BuildPayload(string systemPrompt, string userPrompt)
    {
        var payload = new JsonObject
        {
            ["model"] = _cfg.Model,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = systemPrompt },
                new JsonObject { ["role"] = "user", ["content"] = userPrompt }
            },
            ["temperature"] = _cfg.Temperature,
            ["max_tokens"] = _cfg.MaxTokens,
            ["stream"] = false
        };

        if (!_cfg.DisableReasoning)
        {
            // Reasoning explicitly allowed — some providers need it spelled out.
            payload["reasoning"] = new JsonObject { ["effort"] = "medium" };
            return payload;
        }

        // One switch per dialect. Providers ignore keys they do not know, so sending all of
        // them is safe and avoids a model-by-model matrix.
        //   DeepSeek / Qwen / vLLM / OpenRouter style
        payload["reasoning"] = new JsonObject { ["effort"] = "none", ["exclude"] = true };
        //   OpenAI reasoning models, Azure
        payload["reasoning_effort"] = "minimal";
        //   Anthropic-compatible gateways and some Chinese providers
        payload["thinking"] = new JsonObject { ["type"] = "disabled" };
        payload["enable_thinking"] = false;
        //   llama.cpp / Ollama
        payload["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false };

        return payload;
    }

    public async Task<ApiResult> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct)
    {
        // A local provider (Ollama, LM Studio) answers without any key; only remote ones need one.
        if (_keys.Count == 0 && !_cfg.Provider.KeyOptional)
            return ApiResult.Bad("Brak klucza API. Dodaj klucz w Ustawieniach.",
                ApiErrorKind.Auth, fatal: true);

        var lastError = "";
        var lastKind = ApiErrorKind.Unknown;
        var lastDiagnostic = "";

        for (var attempt = 1; attempt <= Math.Max(1, _cfg.MaxRetries); attempt++)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var payload = BuildPayload(systemPrompt, userPrompt);

                using var req = new HttpRequestMessage(HttpMethod.Post, _cfg.BuildEndpoint());
                var key = NextKey();
                if (key.Length > 0)
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                req.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");

                using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
                var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Requests++;
                LastRawResponse = body;

                if (!resp.IsSuccessStatusCode)
                {
                    lastKind = Classify(resp.StatusCode, body);
                    lastError = DescribeHttpError(resp.StatusCode, body);

                    if (IsFatal(lastKind))
                    {
                        Errors++;
                        return ApiResult.Bad(lastError, lastKind, fatal: true);
                    }

                    if (attempt < _cfg.MaxRetries)
                    {
                        var wait = TimeSpan.FromSeconds(Math.Pow(2, attempt));
                        Logger.Warn($"API {resp.StatusCode} — ponawiam za {wait.TotalSeconds:0}s ({attempt}/{_cfg.MaxRetries})");
                        await Task.Delay(wait, ct).ConfigureAwait(false);
                        continue;
                    }

                    Errors++;
                    return ApiResult.Bad(lastError, lastKind);
                }

                CountTokens(body);

                var parsed = ReadAnswer(body);
                if (parsed.Content.Length > 0)
                    return ApiResult.Good(parsed.Content);

                // HTTP 200 but nothing usable. Work out WHY before retrying blind.
                lastKind = ApiErrorKind.EmptyResponse;
                lastDiagnostic = parsed.Diagnostic;
                lastError = parsed.Reason;

                if (parsed.ReasoningOnly && IsFatal(ApiErrorKind.EmptyResponse))
                {
                    ReasoningDetected?.Invoke(_cfg.Model);
                    // A reasoning model ignoring the switch will not behave differently on the
                    // next attempt, so report it with the fix instead of retrying forever.
                    Errors++;
                    return ApiResult.Bad(lastError, lastKind, fatal: true, diagnostic: lastDiagnostic);
                }

                if (attempt < _cfg.MaxRetries)
                {
                    Logger.Warn(global::Translapp.T.Format("{0} — ponawiam ({1}/{2}).", lastError, attempt, _cfg.MaxRetries));
                    await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct).ConfigureAwait(false);
                    continue;
                }

                Errors++;
                return ApiResult.Bad(lastError, lastKind, diagnostic: lastDiagnostic);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (TaskCanceledException)
            {
                lastKind = ApiErrorKind.Network;
                lastError = $"Przekroczono limit czasu ({_cfg.RequestTimeoutSeconds}s).";
                if (attempt < _cfg.MaxRetries)
                {
                    Logger.Warn(global::Translapp.T.Format("{0} Ponawiam ({1}/{2}).", lastError, attempt, _cfg.MaxRetries));
                    continue;
                }
                Errors++;
                return ApiResult.Bad(lastError, lastKind);
            }
            catch (Exception ex)
            {
                lastKind = ApiErrorKind.Network;
                lastError = ex.Message;
                if (attempt < _cfg.MaxRetries)
                {
                    Logger.Warn(global::Translapp.T.Format("Błąd połączenia: {0} — ponawiam ({1}/{2}).", ex.Message, attempt, _cfg.MaxRetries));
                    await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct).ConfigureAwait(false);
                    continue;
                }
                Errors++;
                return ApiResult.Bad(lastError, lastKind);
            }
        }

        Errors++;
        return ApiResult.Bad(lastError.Length > 0 ? lastError : "Nieznany błąd API.", lastKind,
            diagnostic: lastDiagnostic);
    }

    /// <summary>
    /// Whether the caller should abandon the whole job. Every flag means the same thing:
    /// checked = stop. The retry count is still honoured for the kinds the user chose to
    /// continue through.
    /// </summary>
    private bool IsFatal(ApiErrorKind kind) =>
        kind switch
        {
            ApiErrorKind.Auth => _cfg.StopOnAuthError,
            ApiErrorKind.Payment => _cfg.StopOnPaymentRequired,
            ApiErrorKind.BadRequest => _cfg.StopOnBadRequest,
            ApiErrorKind.Server => _cfg.StopOnServerError,
            ApiErrorKind.RateLimit => _cfg.StopOnRateLimit,
            ApiErrorKind.EmptyResponse => _cfg.StopOnEmptyResponse,
            _ => false
        };

    private static ApiErrorKind Classify(HttpStatusCode code, string body) => code switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => ApiErrorKind.Auth,
        HttpStatusCode.PaymentRequired => ApiErrorKind.Payment,
        HttpStatusCode.TooManyRequests => ApiErrorKind.RateLimit,
        HttpStatusCode.NotFound or HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity
            => ApiErrorKind.BadRequest,
        _ => (int)code >= 500 ? ApiErrorKind.Server : ApiErrorKind.Unknown
    };

    private static string DescribeHttpError(HttpStatusCode code, string body)
    {
        var snippet = body.Length > 300 ? body[..300] + "…" : body;
        return code switch
        {
            HttpStatusCode.Unauthorized => "401 — klucz API odrzucony.",
            HttpStatusCode.Forbidden => "403 — brak dostępu (klucz lub model).",
            HttpStatusCode.TooManyRequests => "429 — limit zapytań; poczekaj lub dodaj drugi klucz.",
            HttpStatusCode.NotFound => "404 — zły adres endpointu lub nazwa modelu.",
            HttpStatusCode.BadRequest => $"400 — złe żądanie: {snippet}",
            HttpStatusCode.PaymentRequired => "402 — brak środków na koncie API.",
            HttpStatusCode.UnprocessableEntity => $"422 — model odrzucił parametry żądania: {snippet}",
            _ => $"HTTP {(int)code}: {snippet}"
        };
    }

    /// <summary>What the model actually returned, and why it may be unusable.</summary>
    private sealed class ParsedAnswer
    {
        public string Content { get; init; } = "";
        public bool ReasoningOnly { get; init; }
        public string Reason { get; init; } = "";
        public string Diagnostic { get; init; } = "";
    }

    private ParsedAnswer ReadAnswer(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            {
                // Some providers put the error inside a 200.
                if (root.TryGetProperty("error", out var err))
                {
                    var msg = err.TryGetProperty("message", out var m) ? m.GetString() : err.ToString();
                    return new ParsedAnswer { Reason = $"API zwróciło błąd w odpowiedzi: {msg}", Diagnostic = body };
                }
                return new ParsedAnswer { Reason = "Odpowiedź nie zawiera pola 'choices'.", Diagnostic = body };
            }

            var choice = choices[0];
            var msg2 = choice.GetProperty("message");

            var content = msg2.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";
            if (!string.IsNullOrWhiteSpace(content))
                return new ParsedAnswer { Content = content };

            // Empty content: figure out whether the model was "thinking".
            var hasReasoning = false;
            foreach (var name in new[] { "reasoning_content", "reasoning", "thinking" })
            {
                if (msg2.TryGetProperty(name, out var rc))
                {
                    var val = rc.ValueKind == JsonValueKind.String ? rc.GetString() : rc.ToString();
                    if (!string.IsNullOrWhiteSpace(val)) hasReasoning = true;
                }
            }

            var finish = choice.TryGetProperty("finish_reason", out var f) ? f.GetString() ?? "" : "";
            var reasoningTokens = ReasoningTokensFromUsage(root);
            if (reasoningTokens > 0) hasReasoning = true;

            if (hasReasoning)
            {
                return new ParsedAnswer
                {
                    ReasoningOnly = true,
                    Reason = "Model zużył cały limit tokenów na rozumowanie (reasoning) i nie zwrócił treści. " +
                             "Włącz „Wyłącz rozumowanie (reasoning)” w Ustawieniach albo zwiększ „Max tokenów”.",
                    Diagnostic = $"finish_reason={finish}; reasoning_tokens={reasoningTokens}; " +
                                 $"max_tokens={_cfg.MaxTokens}; model={_cfg.Model}"
                };
            }

            if (finish == "length")
            {
                return new ParsedAnswer
                {
                    Reason = "Odpowiedź ucięta na limicie tokenów (finish_reason=length). " +
                             "Zmniejsz „Fragmentów na żądanie” albo zwiększ „Max tokenów”.",
                    Diagnostic = $"finish_reason=length; max_tokens={_cfg.MaxTokens}"
                };
            }

            return new ParsedAnswer
            {
                Reason = "Model zwrócił pustą treść (brak content i brak rozumowania).",
                Diagnostic = $"finish_reason={finish}; body={Trim(body, 400)}"
            };
        }
        catch (Exception ex)
        {
            return new ParsedAnswer
            {
                Reason = "Nie można odczytać odpowiedzi API: " + ex.Message,
                Diagnostic = Trim(body, 400)
            };
        }
    }

    private static long ReasoningTokensFromUsage(JsonElement root)
    {
        try
        {
            if (!root.TryGetProperty("usage", out var usage)) return 0;

            if (usage.TryGetProperty("completion_tokens_details", out var det) &&
                det.TryGetProperty("reasoning_tokens", out var rt) && rt.TryGetInt64(out var v))
                return v;

            if (usage.TryGetProperty("reasoning_tokens", out var rt2) && rt2.TryGetInt64(out var v2))
                return v2;

            return 0;
        }
        catch
        {
            return 0;
        }
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private void CountTokens(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("usage", out var usage)) return;
            if (usage.TryGetProperty("prompt_tokens", out var p) && p.TryGetInt64(out var pv)) PromptTokens += pv;
            if (usage.TryGetProperty("completion_tokens", out var c) && c.TryGetInt64(out var cv)) CompletionTokens += cv;

            var reasoning = ReasoningTokensFromUsage(doc.RootElement);
            if (reasoning > 0) ReasoningTokens += reasoning;
        }
        catch
        {
            // Usage is informational only.
        }
    }

    /// <summary>
    /// Connectivity check for the Settings tab. It sends a real translation-sized request,
    /// not a one-word ping: a ping passes with a reasoning model while real work returns
    /// empty content, and that gap is exactly what confused the user.
    /// </summary>
    public async Task<string> TestAsync(CancellationToken ct)
    {
        var sample = "KEY_ONE,Hello world\nKEY_TWO,This is a test line.";
        var r = await CompleteAsync(
            "You translate. Reply only with lines in the form KEY,text.",
            sample, ct).ConfigureAwait(false);

        if (r.Ok)
            return $"Połączenie OK — model odpowiedział {r.Text.Trim().Length} znaków. " +
                   $"Tokeny: prompt {PromptTokens}, odpowiedź {CompletionTokens}" +
                   (ReasoningTokens > 0 ? $", rozumowanie {ReasoningTokens}" : "");

        var hint = r.Kind switch
        {
            ApiErrorKind.Auth => " Klucz został odrzucony — sprawdź, czy jest poprawny i aktywny.",
            ApiErrorKind.Payment => " Brak środków na koncie API.",
            ApiErrorKind.RateLimit => " Limit zapytań — poczekaj lub dodaj drugi klucz.",
            ApiErrorKind.EmptyResponse => " " + r.Diagnostic,
            ApiErrorKind.BadRequest => " Sprawdź nazwę modelu i adres endpointu.",
            ApiErrorKind.Network => " Problem z połączeniem — sprawdź internet i adres.",
            _ => ""
        };

        return $"Błąd: {r.Error}{hint}";
    }

    public void Dispose() => _http.Dispose();
}
