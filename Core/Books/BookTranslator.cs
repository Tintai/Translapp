using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace Translapp.Core.Books;

public sealed class BookJobOptions
{
    public string EpubPath { get; init; } = "";
    public string OutputPath { get; init; } = "";
    public string TargetLanguage { get; init; } = "pl";
    public bool Resume { get; init; } = true;
    public bool MarkTitle { get; init; } = true;
    public bool Proofread { get; init; } = false;

    /// <summary>Copy blocks that hold no letters at all instead of sending them to the model.</summary>
    public bool SkipNonTranslatable { get; init; } = true;

    /// <summary>Prompt profile id from prompts.csv; empty = first profile for this mode.</summary>
    public string PromptId { get; init; } = "";

    /// <summary>Language of the source book. Empty = "auto" (let the model detect it).</summary>
    public string SourceLanguage { get; init; } = "";

    /// <summary>Parallel workers for this job. 0 = take the value from settings.</summary>
    public int Workers { get; init; }

    /// <summary>Prompt id for the grammar-correction pass.</summary>
    public string ProofreadPromptId { get; init; } = "";

    /// <summary>Optional cap for a quick quality check on the first N paragraphs.</summary>
    public int LimitBlocks { get; init; } = 0;
}

/// <summary>
/// One reading of a running (or finished) job, taken by the preview window on every tick.
/// Kept as plain numbers so the estimate lives in one testable place instead of the UI.
/// </summary>
public sealed class LiveJobStats
{
    public int Done { get; init; }
    public int Total { get; init; }

    /// <summary>Paragraphs already done when this session started (resumed job).</summary>
    public int Baseline { get; init; }

    public TimeSpan Elapsed { get; init; }

    /// <summary>False once the job stopped, so the window can drop the estimate.</summary>
    public bool Running { get; init; }

    /// <summary>Paragraphs translated in THIS session — the only honest basis for a rate.</summary>
    public int ThisSession => Math.Max(0, Done - Baseline);

    public int Remaining => Math.Max(0, Total - Done);

    /// <summary>
    /// Estimated time to the end, or <c>null</c> when there is nothing to base it on.
    ///
    /// Deliberately conservative: the first paragraphs of a session are much faster than the
    /// steady state (no rate limiting yet, warm connection), and a wildly optimistic "2 min"
    /// that keeps growing is worse than an honest "—" for the first moments. Hence the
    /// minimum sample of <see cref="MinimumSampleForEstimate"/> paragraphs before any number
    /// appears, and no estimate at all when the job is finished or nothing is left.
    ///
    /// The rate is intentionally NOT smoothed: a rolling average would hide a slowdown, and a
    /// user watching a job wants to see that it slowed down.
    /// </summary>
    public TimeSpan? Eta
    {
        get
        {
            if (!Running) return null;
            if (Remaining == 0) return null;
            if (ThisSession < MinimumSampleForEstimate) return null;

            var perUnit = Elapsed.TotalSeconds / ThisSession;
            if (perUnit <= 0 || double.IsNaN(perUnit) || double.IsInfinity(perUnit)) return null;

            var seconds = perUnit * Remaining;

            // A year is not an estimate, it is a broken calculation.
            if (seconds > TimeSpan.FromDays(365).TotalSeconds) return null;

            return TimeSpan.FromSeconds(seconds);
        }
    }

    /// <summary>Paragraphs per minute for this session, or 0 when there is nothing to show.</summary>
    public double RatePerMinute =>
        ThisSession < MinimumSampleForEstimate || Elapsed.TotalMinutes <= 0
            ? 0
            : ThisSession / Elapsed.TotalMinutes;

    /// <summary>
    /// Below this many paragraphs this session, any estimate is noise: one slow request would
    /// set the rate for the whole book. Kept small so the number appears quickly on a real job.
    /// </summary>
    public const int MinimumSampleForEstimate = 5;
}

public sealed class BookProgressReport
{
    public string Stage { get; init; } = "";
    public int Current { get; init; }
    public int Total { get; init; }
    public int Failed { get; init; }
    public int Unsure { get; init; }
    public string Chapter { get; init; } = "";
    public double Percent => Total <= 0 ? 0 : 100.0 * Current / Total;
}

public sealed class BookJobResult
{
    public bool Ok { get; set; }
    public string OutputPath { get; set; } = "";
    public int Blocks { get; set; }
    public int Translated { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public int Unsure { get; set; }
    public int FormattingLost { get; set; }
    public TimeSpan Duration { get; set; }

    /// <summary>Why the job stopped early, when it did. Empty means it ran to the end.</summary>
    public string StopReason { get; set; } = "";
}

/// <summary>
/// Translates an EPUB paragraph by paragraph. Each paragraph is sent with a §n§ marker and
/// inline markup replaced by ⟦n⟧ markers, so the answer can be put back into the original
/// XHTML structure. Resume state lives in a sidecar JSONL file next to the output, with one
/// record per finished batch.
/// </summary>
public sealed class BookTranslator
{
    private static readonly Regex Marker = new(@"^§(\d+)§\s?", RegexOptions.Compiled);

    private readonly Settings _cfg;
    private readonly Glossary _glossary;

    /// <summary>
    /// Set when the job stopped because of a fatal API error (bad key, no funds). The UI shows
    /// this instead of a generic "finished", so the user knows what to fix before resuming.
    /// </summary>
    public string? StopReason { get; private set; }

    /// <summary>
    /// Blocks of the job currently running, so a preview window can show progress live.
    /// Null until RunAsync starts. Reading it from another thread is safe enough for display:
    /// each block's Translated string is replaced atomically, and the list itself is fixed.
    /// </summary>
    public IReadOnlyList<BookBlock>? LiveBlocks { get; private set; }

    /// <summary>
    /// Wall clock of the running job, so a preview window can estimate the remaining time.
    /// A stopwatch, not DateTime arithmetic: a system clock change mid-job would otherwise
    /// produce a negative elapsed time and a nonsense estimate.
    /// </summary>
    private readonly System.Diagnostics.Stopwatch _liveClock = new();

    /// <summary>
    /// Paragraphs that were already translated when this session started (a resumed job).
    /// The estimate must be based on work done NOW: counting the resumed paragraphs against
    /// this session's elapsed time would claim a rate the job never had.
    /// </summary>
    private int _liveBaseline;

    /// <summary>Set once the job stops, so a finished book shows no estimate.</summary>
    private bool _liveFinished = true;

    /// <summary>
    /// Snapshot for the preview window: how much is done, how long it took, whether it still
    /// runs. Null before the job starts.
    /// </summary>
    public LiveJobStats? LiveSnapshot()
    {
        var blocks = LiveBlocks;
        if (blocks is null) return null;

        var done = 0;
        foreach (var b in blocks)
            if (b.Translated.Length > 0 || b.Skipped) done++;

        return new LiveJobStats
        {
            Done = done,
            Total = blocks.Count,
            Baseline = _liveBaseline,
            Elapsed = _liveClock.Elapsed,
            Running = !_liveFinished
        };
    }

    public BookTranslator(Settings cfg, Glossary glossary)
    {
        _cfg = cfg;
        _glossary = glossary;
    }

    public async Task<BookJobResult> RunAsync(
        BookJobOptions opt,
        IProgress<BookProgressReport>? progress,
        CancellationToken ct)
    {
        // One place that stops the live clock, so the preview can never show a ticking
        // estimate for a job that already ended — including the early returns below for
        // "no paragraphs", "no API key" and a fatal error. try/finally, not a call before
        // each return: the paths keep growing and one of them would be forgotten.
        try
        {
            return await RunCoreAsync(opt, progress, ct).ConfigureAwait(false);
        }
        finally
        {
            _liveClock.Stop();
            _liveFinished = true;
        }
    }

    private async Task<BookJobResult> RunCoreAsync(
        BookJobOptions opt,
        IProgress<BookProgressReport>? progress,
        CancellationToken ct)
    {
        var started = DateTime.Now;
        var result = new BookJobResult { OutputPath = opt.OutputPath };

        using var book = EpubBook.Open(opt.EpubPath);
        var lang = _cfg.Language(opt.TargetLanguage);

        var blocks = book.Blocks.ToList();
        LiveBlocks = blocks;
        if (opt.LimitBlocks > 0 && blocks.Count > opt.LimitBlocks)
        {
            Logger.Info(global::Translapp.T.Format("Tryb testowy: tłumaczę pierwsze {0} z {1} akapitów.", opt.LimitBlocks, blocks.Count));
            blocks = blocks.Take(opt.LimitBlocks).ToList();
        }

        result.Blocks = blocks.Count;
        if (blocks.Count == 0)
        {
            Logger.Warn("Brak akapitów do tłumaczenia w tym EPUB.");
            return result;
        }

        // Report the merge once: the user must know why the paragraph numbering differs from
        // the previous run of the same book, otherwise the change looks like lost text.
        var joined = book.Documents.Sum(d => d.JoinedBlocks);
        if (joined > 0)
        {
            Logger.Info(global::Translapp.T.Format(
                "Scalono {0} akapitów, które kończyły się słowem łamanym myślnikiem — model dostanie całe słowa.",
                joined));
        }

        // Blocks with no letters cannot be translated and must not reach the model.
        var skipSet = new HashSet<int>();
        if (opt.SkipNonTranslatable)
        {
            foreach (var b in blocks)
            {
                if (!b.ReadableTemplate.Any(char.IsLetter))
                {
                    b.Translated = b.Template;
                    b.Skipped = true;
                    skipSet.Add(b.Index);
                }
            }
        }

        var sidecar = opt.OutputPath + ".progress.jsonl";
        var done = new Dictionary<int, string>();

        // Segmentation can change without the file changing: 1.21 glues words that a PDF->EPUB
        // converter cut across two paragraphs, so the same book yields fewer blocks than it did
        // before. A sidecar from the old segmentation is keyed by block index, so reusing it
        // would drop translated text into the WRONG paragraphs — silently, and only in the
        // output. A different number of units therefore always means a fresh start.
        var sourceHash = JobProgress.HashFile(opt.EpubPath);
        var meta = JobProgress.Find("epub", opt.EpubPath);
        var retotal = meta is not null && meta.TotalUnits != blocks.Count && meta.TotalUnits > 0;
        if (retotal)
        {
            Logger.Warn(global::Translapp.T.Format(
                "Ta książka ma teraz {0} akapitów zamiast {1} — scalono słowa łamane myślnikiem. " +
                "Poprzedni postęp nie pasuje do nowego podziału, więc tłumaczenie startuje od nowa.",
                blocks.Count, meta!.TotalUnits));
            JobProgress.Delete(meta);
            meta = null;
            if (File.Exists(sidecar)) File.Delete(sidecar);
        }

        if (meta is null || meta.SourceHash != sourceHash || meta.OutputPath != opt.OutputPath)
        {
            meta = new JobProgress
            {
                Id = "epub-" + Guid.NewGuid().ToString("N")[..12],
                Kind = "epub",
                SourcePath = opt.EpubPath,
                OutputPath = opt.OutputPath,
                TargetLanguage = lang.Code,
                Model = _cfg.Model,
                TotalUnits = blocks.Count,
                SourceHash = sourceHash
            };
            meta.Save();
            if (File.Exists(sidecar)) File.Delete(sidecar);
        }
        else if (opt.Resume)
        {
            done = LoadSidecar(sidecar, out var resumeFailed);
            if (done.Count > 0)
                Logger.Info($"Wznawiam: {done.Count} z {blocks.Count} akapitów już przetłumaczonych" +
                            (resumeFailed > 0 ? $" ({resumeFailed} nieudanych zostanie powtórzonych)" : ""));
        }
        else
        {
            if (File.Exists(sidecar)) File.Delete(sidecar);
            meta.NextUnit = 0;
            meta.CompletedAt = null;
            meta.Save();
        }

        using var client = new TranslationClient(_cfg, _cfg.ValidKeys());
        if (_cfg.ValidKeys().Count == 0)
        {
            Logger.Error("Brak klucza API — dodaj go w Ustawieniach.");
            return result;
        }

        var profile = PromptBuilder.Resolve(opt.PromptId, "book");
        var source = _cfg.SourceLanguageResolved(opt.SourceLanguage);
        var systemPrompt = BuildSystemPrompt(source, lang, profile);
        var batchSize = Math.Max(1, _cfg.BatchSize);

        // First report, before any network call. Without it the UI shows "Start…" for the
        // whole first request — with a slow model that is minutes of an apparently frozen
        // window, and the sidecar stays empty because nothing has been written yet.
        progress?.Report(new BookProgressReport
        {
            Stage = "wysyłam pierwsze akapity",
            Current = done.Count,
            Total = blocks.Count,
            Chapter = blocks.Count > 0 ? Path.GetFileName(blocks[0].DocPath) : "",
            Failed = result.Failed,
            Unsure = result.Unsure
        });

        // ---- parallel workers ----
        //
        // The job is split into batches, and N workers pull batches from a shared queue. Each
        // batch is claimed atomically, so two workers can never translate the same paragraph.
        // The sidecar gets one line per finished paragraph; every write and every counter
        // update happens under the same lock, because a lost write means a re-translation
        // (money) and a torn line means a broken resume.
        var workers = Math.Max(1, Math.Min(opt.Workers > 0 ? opt.Workers : _cfg.BookWorkers, Settings.MaxWorkers));
        var totalBatches = (blocks.Count + batchSize - 1) / batchSize;

        var queue = new ConcurrentQueue<int>();
        for (var b = 0; b < totalBatches; b++) queue.Enqueue(b);

        var writeLock = new object();
        var completed = done.Count;
        var abort = new CancellationTokenSource();
        var abortReason = "";
        var stopRequested = false;

        // Linked so that either the user's cancel or a fatal API error stops everything.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, abort.Token);
        var token = linked.Token;

        // Paragraphs already on disk from an earlier session do not count towards THIS run's
        // rate. The clock is restarted here, after the resume state is known, so the estimate
        // reflects actual throughput instead of the whole book's history.
        _liveBaseline = done.Count;
        _liveClock.Restart();

        await using (var writer = new StreamWriter(sidecar, append: done.Count > 0, new UTF8Encoding(false)))
        {
            // Flush immediately: a 0-byte sidecar is indistinguishable from a stuck job.
            await writer.FlushAsync(ct).ConfigureAwait(false);

            progress?.Report(new BookProgressReport
            {
                Stage = workers > 1 ? $"start: {workers} pracowników" : "start",
                Current = completed,
                Total = blocks.Count,
                Chapter = blocks.Count > 0 ? Path.GetFileName(blocks[0].DocPath) : "",
                Failed = result.Failed,
                Unsure = result.Unsure
            });

            var workerTasks = new List<Task>();

            // One client per worker, created OUTSIDE the task and disposed only after the
            // task finishes. "using var" inside this loop would dispose the HttpClient as soon
            // as the loop iteration ends — the workers would then all get a disposed handler
            // and every request would fail with no HTTP traffic at all.
            var clients = new List<TranslationClient>();

            for (var w = 0; w < workers; w++)
            {
                var workerId = w;
                var workerClient = new TranslationClient(_cfg, _cfg.ValidKeys());
                clients.Add(workerClient);

                workerTasks.Add(Task.Run(async () =>
                {
                    while (true)
                    {
                        if (token.IsCancellationRequested) return;
                        if (!queue.TryDequeue(out var batchNo)) return;

                        var from = batchNo * batchSize;
                        var upto = Math.Min(from + batchSize, blocks.Count);
                        if (from >= upto) continue;

                        var slice = blocks.GetRange(from, upto - from);
                        var pending = slice.Where(b => !done.ContainsKey(b.Index) && !skipSet.Contains(b.Index)).ToList();

                        // Already translated earlier (resume): just mark it and move on.
                        foreach (var b in slice.Where(b => done.ContainsKey(b.Index)))
                        {
                            b.Translated = done[b.Index];
                            b.Skipped = true;
                        }

                        if (pending.Count == 0)
                        {
                            lock (writeLock)
                            {
                                meta.NextUnit = Math.Min(meta.NextUnit + slice.Count, blocks.Count);
                                meta.Save();
                            }
                            continue;
                        }

                        Logger.Info(global::Translapp.T.Format("Pracownik {0}: akapity {1}-{2} ({3})", workerId + 1, from + 1, upto, Path.GetFileName(pending[0].DocPath)));

                        ApiResult? failure = await TranslateBatchAsync(
                            workerClient, systemPrompt, pending, lang, opt, profile, token).ConfigureAwait(false);

                        if (failure is { Ok: false } && failure.Fatal)
                        {
                            // A rejected key or an empty account will fail identically for every
                            // other worker: stop the job instead of burning requests.
                            lock (writeLock)
                            {
                                if (!stopRequested)
                                {
                                    stopRequested = true;
                                    abortReason = failure.Error;
                                }
                            }
                            abort.Cancel();
                            return;
                        }

                        lock (writeLock)
                        {
                            foreach (var b in pending)
                            {
                                if (b.Failed)
                                {
                                    // Not written to the sidecar, so a resume retries it.
                                    result.Failed++;
                                    continue;
                                }
                                if (b.Unsure) result.Unsure++;

                                writer.WriteLine($"{{\"i\":{b.Index},\"t\":{JsonEscape(b.Translated)}}}");
                                done[b.Index] = b.Translated;
                                completed++;
                            }

                            writer.Flush();

                            meta.Translated = done.Count;
                            meta.NextUnit = Math.Min(done.Count, blocks.Count);
                            meta.Failed = result.Failed;
                            meta.Unsure = result.Unsure;
                            meta.Save();
                        }

                        progress?.Report(new BookProgressReport
                        {
                            Stage = workers > 1 ? $"{workers} pracowników" : "tłumaczenie",
                            Current = Volatile.Read(ref completed),
                            Total = blocks.Count,
                            Chapter = Path.GetFileName(pending[0].DocPath),
                            Failed = result.Failed,
                            Unsure = result.Unsure
                        });

                        if (_cfg.DelaySeconds > 0)
                            await Task.Delay(TimeSpan.FromSeconds(_cfg.DelaySeconds), token).ConfigureAwait(false);
                    }
                }, token));
            }

            try
            {
                await Task.WhenAll(workerTasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Either the user cancelled (ct) or a fatal error stopped the job (abort).
            }

            foreach (var c in clients) c.Dispose();

            if (stopRequested)
            {
                Logger.Error(global::Translapp.T.Format("Zadanie zatrzymane: {0}", abortReason));
                Logger.Warn("Postęp jest zapisany — po usunięciu przyczyny wznów tłumaczenie.");
                StopReason = abortReason;
            }
        }

        // ---- write the translations back into the documents ----
        progress?.Report(new BookProgressReport { Stage = "składanie EPUB", Current = blocks.Count, Total = blocks.Count });

        var written = 0;
        foreach (var doc in book.Documents)
        {
            for (var i = 0; i < doc.Blocks.Count; i++)
            {
                var block = doc.Blocks[i];
                if (block.Translated.Length == 0) continue;

                var restored = doc.ApplyBlock(i, block.Translated);
                if (!restored)
                {
                    // Second attempt without markers: keeps the words, loses the inline tags.
                    var plain = BookBlock.MarkerPattern.Replace(block.Translated, "").Trim();
                    if (doc.ApplyBlock(i, plain))
                    {
                        block.LostFormatting = true;
                        result.FormattingLost++;
                    }
                    else
                    {
                        block.Failed = true;
                        result.Failed++;
                    }
                }
                else
                {
                    written++;
                }
            }
        }

        if (result.FormattingLost > 0)
            Logger.Warn(global::Translapp.T.Format("{0} akapitów zapisano bez formatowania wewnętrznego (model zgubił znaczniki).", result.FormattingLost));

        book.SaveAs(opt.OutputPath, lang.Code, opt.MarkTitle, ScriptRepair.TranslationSuffix(lang.Code));

        meta.NextUnit = blocks.Count;
        meta.CompletedAt = DateTime.Now;
        meta.Translated = done.Count;
        meta.Save();

        result.Ok = true;
        result.Duration = DateTime.Now - started;
        result.Translated = done.Count;
        result.Skipped = blocks.Count - done.Count;

        Logger.Success($"EPUB gotowy: {done.Count}/{blocks.Count} akapitów w {result.Duration.TotalMinutes:0.#} min → " +
                       $"{Path.GetFileName(opt.OutputPath)}");

        return result;
    }

    private async Task<ApiResult?> TranslateBatchAsync(
        TranslationClient client, string systemPrompt, List<BookBlock> batch,
        TargetLanguage lang, BookJobOptions opt, PromptProfile profile, CancellationToken ct)
    {
        var user = new StringBuilder();
        foreach (var b in batch)
            user.Append('§').Append(b.Index).Append("§ ").Append(b.Template).Append('\n');

        var answer = await client.CompleteAsync(systemPrompt, user.ToString(), ct).ConfigureAwait(false);

        if (!answer.Ok)
        {
            Logger.Error($"API: {answer.Error}" + (answer.Diagnostic.Length > 0 ? $" ({answer.Diagnostic})" : ""));
            foreach (var b in batch) b.Failed = true;
            return answer;
        }

        var received = ParseAnswer(answer.Text);

        foreach (var b in batch)
        {
            if (!received.TryGetValue(b.Index, out var text) || text.Length == 0)
            {
                // Retry once, one paragraph at a time — a single dropped marker is common,
                // losing a whole chapter of work is not acceptable.
                Logger.Warn(global::Translapp.T.Format("Akapit {0}: brak w odpowiedzi — ponawiam pojedynczo.", b.Index + 1));
                var single = await client.CompleteAsync(systemPrompt,
                    $"§{b.Index}§ {b.Template}", ct).ConfigureAwait(false);

                if (single.Ok && ParseAnswer(single.Text).TryGetValue(b.Index, out var one) && one.Length > 0)
                {
                    b.Translated = ApplyGlossary(one);
                }
                else
                {
                    b.Failed = true;
                }
                continue;
            }

            var unsure = text.Contains("[UNSURE]", StringComparison.OrdinalIgnoreCase);
            text = text.Replace("[UNSURE]", "", StringComparison.OrdinalIgnoreCase).Trim();

            b.Unsure = unsure;
            b.Translated = ApplyGlossary(text);
        }

        if (opt.Proofread)
        {
            // Correction is a different task with its own prompt.
            var proofProfile = PromptBuilder.Resolve(
                opt.ProofreadPromptId.Length > 0 ? opt.ProofreadPromptId : _cfg.ProofreadPromptId, "proof");
            await ProofreadAsync(client, batch, lang, proofProfile, ct).ConfigureAwait(false);
        }

        return null;
    }

    private string ApplyGlossary(string text) =>
        _cfg.ApplyRepairRules ? _glossary.PostProcess(text) : text;

    /// <summary>
    /// Second pass: grammar and consistency only. The prompt forbids rewriting the content,
    /// so a bad proofread can only cost style, not meaning.
    /// </summary>
    private async Task ProofreadAsync(TranslationClient client, List<BookBlock> batch,
        TargetLanguage lang, PromptProfile profile, CancellationToken ct)
    {
        var candidates = batch.Where(b => !b.Failed && b.Translated.Length > 0).ToList();
        if (candidates.Count == 0) return;

        var user = new StringBuilder();
        foreach (var b in candidates)
            user.Append('§').Append(b.Index).Append("§ ").Append(b.Translated).Append('\n');

        var prompt = PromptBuilder.ForProofread(profile, lang, _glossary, _cfg);

        var answer = await client.CompleteAsync(prompt, user.ToString(), ct).ConfigureAwait(false);
        if (!answer.Ok) return;

        var fixedUp = ParseAnswer(answer.Text);
        var applied = 0;
        foreach (var b in candidates)
        {
            if (!fixedUp.TryGetValue(b.Index, out var text) || text.Length == 0) continue;

            // A proofread that shrinks the paragraph by half lost content — keep the original.
            if (text.Length < b.Translated.Length * 0.55) continue;

            b.Translated = text;
            applied++;
        }

        if (applied > 0) Logger.Info(global::Translapp.T.Format("Korekta: poprawiono {0} akapitów.", applied));
    }

    private static Dictionary<int, string> ParseAnswer(string answer)
    {
        var map = new Dictionary<int, string>();
        var current = -1;
        var sb = new StringBuilder();

        void Commit()
        {
            if (current < 0) return;
            map[current] = sb.ToString().Trim();
            sb.Clear();
        }

        foreach (var raw in answer.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.TrimStart();
            if (line.StartsWith("```", StringComparison.Ordinal)) continue;

            var m = Marker.Match(line);
            if (m.Success)
            {
                Commit();
                current = int.Parse(m.Groups[1].Value);
                sb.Append(line[m.Length..]);
            }
            else if (current >= 0)
            {
                // Continuation line of the same paragraph — the model wrapped the text.
                if (line.Length == 0) continue;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(line.Trim());
            }
        }

        Commit();
        return map;
    }

    private static string JsonEscape(string s) =>
        System.Text.Json.JsonSerializer.Serialize(s);

    private static Dictionary<int, string> LoadSidecar(string path, out int failed)
    {
        failed = 0;
        var map = new Dictionary<int, string>();
        if (!File.Exists(path)) return map;

        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(line);
                var i = doc.RootElement.GetProperty("i").GetInt32();
                var t = doc.RootElement.GetProperty("t").GetString() ?? "";
                if (t.Length > 0) map[i] = t;
                else failed++;
            }
            catch
            {
                failed++;
            }
        }
        return map;
    }

    private string BuildSystemPrompt(TargetLanguage? source, TargetLanguage lang, PromptProfile profile)
    {
        return PromptBuilder.ForBook(profile, source, lang, _glossary, _cfg);
    }
}
