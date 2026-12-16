using System.Text;

namespace Translapp.Core.Game;

public sealed class GameJobOptions
{
    public string Folder { get; init; } = "";
    public bool IncludeSubfolders { get; init; } = true;
    public string OutputFolder { get; init; } = "";
    public string TargetLanguage { get; init; } = "pl";
    public bool Resume { get; init; } = true;
    public bool OnlySelectedFiles { get; init; } = false;
    public List<string> SelectedPaths { get; init; } = new();
    public bool SkipNonTranslatable { get; init; } = true;

    /// <summary>Prompt profile id from prompts.csv; empty = first profile for this mode.</summary>
    public string PromptId { get; init; } = "";

    /// <summary>Language of the source text. Empty = "auto" (let the model detect it).</summary>
    public string SourceLanguage { get; init; } = "";

    /// <summary>Parallel workers for this job. 0 = take the value from settings.</summary>
    public int Workers { get; init; }

    /// <summary>
    /// Game profile in force, or null for the plain line-per-line mode. A profile adds the
    /// game's own role and rules to the prompt and its splitting settings — which is what
    /// keeps a 1811-character localisation line from being truncated by the model.
    /// </summary>
    public GameProfile? Profile { get; init; }

    /// <summary>
    /// Translation memory. When set, every finished line is remembered and any line whose
    /// (file, key, source) is already known is taken from the memory without a request — the
    /// reason a mod update with ten new lines costs ten translations, not twenty thousand.
    /// Null = no memory (plain translation of everything).
    /// </summary>
    public TranslationMemory? Memory { get; init; }

    /// <summary>
    /// Put every scanned file into one shared queue instead of the default one-worker-per-file
    /// loop. Files are handled one after another by the pool, so a job of five files behaves
    /// like one job with five times the lines — and one file cannot finish out of order.
    /// </summary>
    public bool SingleQueue { get; init; }
}

public sealed class GameJobResult
{
    public int Files { get; set; }
    public int FilesFailed { get; set; }
    public int Lines { get; set; }
    public int Translated { get; set; }
    public int Unsure { get; set; }
    public int Failed { get; set; }
    public int Skipped { get; set; }
    public TimeSpan Duration { get; set; }
    public string OutputFolder { get; set; } = "";

    /// <summary>Lines served from the memory instead of being sent to the model.</summary>
    public int FromMemory { get; set; }

    /// <summary>Lines replaced by memory entries — reported so the saving is verifiable.</summary>
    public int MemoryHits { get; set; }

    /// <summary>Long lines that were split into sentence groups.</summary>
    public int SplitLines { get; set; }
}

public sealed class GameProgressReport
{
    public string FileName { get; init; } = "";
    public int FileIndex { get; init; }
    public int FileCount { get; init; }
    public int Current { get; init; }
    public int Total { get; init; }
    public int Overall { get; init; }
    public int OverallTotal { get; init; }
    public string Stage { get; init; } = "";
    public double Percent => OverallTotal <= 0 ? 0 : 100.0 * Overall / OverallTotal;
}

/// <summary>
/// Translates mod text files line by line, in batches of KLUCZ,TEKST lines.
/// Behaviour is a direct successor of translate_eaw_mod.py:
/// same key-first-comma rule, same empty-line convention ("KLUCZ,"), same
/// [UNSURE] marker, same batch/resume model, same parallel-per-file workers.
/// </summary>
public sealed class GameTranslator
{
    private readonly Settings _cfg;
    private readonly Glossary _glossary;

    public GameTranslator(Settings cfg, Glossary glossary)
    {
        _cfg = cfg;
        _glossary = glossary;
    }

    /// <summary>
    /// Files of the job currently running, so a preview window can show progress live.
    /// Set before any worker starts and never cleared: after a job ends (or is cancelled) the
    /// window keeps showing what was translated instead of going blank.
    ///
    /// Reading from another thread is safe enough for display: each line's Translated string
    /// is replaced atomically and the list itself is fixed once the job starts.
    /// </summary>
    public IReadOnlyList<GameFile>? LiveFiles { get; private set; }

    public async Task<GameJobResult> RunAsync(
        GameJobOptions opt,
        IProgress<GameProgressReport>? progress,
        Action<GameJobResult>? partial,
        CancellationToken ct)
    {
        var started = DateTime.Now;
        var result = new GameJobResult();

        Directory.CreateDirectory(opt.OutputFolder);
        result.OutputFolder = opt.OutputFolder;

        var scan = GameScanner.Scan(opt.Folder, opt.IncludeSubfolders, opt.OutputFolder);

        // SingleQueue means "everything in one go": the file list selection is ignored on
        // purpose. The user asked for a queue — a queue that quietly skipped the files they
        // did not click would be the opposite of what was asked.
        var files = !opt.SingleQueue && opt.OnlySelectedFiles && opt.SelectedPaths.Count > 0
            ? scan.Files.Where(f => opt.SelectedPaths.Contains(f.Path, StringComparer.OrdinalIgnoreCase)).ToList()
            : scan.Files;

        if (files.Count == 0)
        {
            Logger.Warn("Nie znaleziono plików do tłumaczenia w wybranym katalogu.");
            return result;
        }

        result.Files = files.Count;

        // Published before the first request so the preview window has something to read from
        // the first second of the job — the same reason the book job exposes LiveBlocks at
        // the very start.
        LiveFiles = files;

        var keys = _cfg.ValidKeys();
        // Workers are limited by keys only when there are several: one key can serve several
        // workers, it just shares the rate limit.
        var workers = Math.Max(1, Math.Min(opt.Workers > 0 ? opt.Workers : _cfg.GameWorkers, Settings.MaxWorkers));
        if (keys.Count > 1) workers = Math.Min(workers, Math.Max(1, keys.Count * 3));
        if (keys.Count == 0) workers = 1;

        Logger.Info(global::Translapp.T.Format("Plików: {0}, linii: {1}, workerów: {2}", files.Count, scan.TotalLines, workers));

        var totalUnits = files.Sum(f => f.Count);
        var doneUnits = 0;
        var gate = new object();

        var lang = _cfg.Language(opt.TargetLanguage);
        var tasks = new List<Task>();

        // One gate for the whole job, shared by every file. The number the user sets is the
        // number of requests in flight, full stop: 30 workers means 30 concurrent requests,
        // not 30 per file (5 files x 30 would be 150 and would just hit the provider's 429).
        // Inside a file a wave waits for these slots, one per batch.
        var batchGate = new SemaphoreSlim(workers);

        for (var i = 0; i < files.Count; i++)
        {
            var fileIndex = i;
            var file = files[i];

            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    var keyForWorker = keys.Count == 0 ? "" : keys[fileIndex % keys.Count];
                    var outcome = await TranslateFileAsync(
                        file, opt, lang, keyForWorker,
                        p => progress?.Report(new GameProgressReport
                        {
                            FileName = file.Name,
                            FileIndex = fileIndex + 1,
                            FileCount = files.Count,
                            Current = p.Current,
                            Total = p.Total,
                            Overall = Volatile.Read(ref doneUnits) + p.Current,
                            OverallTotal = totalUnits,
                            Stage = p.Stage
                        }),
                        ct, workers, keys, batchGate).ConfigureAwait(false);

                    lock (gate)
                    {
                        result.Translated += outcome.Translated;
                        result.Unsure += outcome.Unsure;
                        result.Failed += outcome.Failed;
                        result.Skipped += outcome.Skipped;
                        result.Lines += outcome.Lines;
                        result.FromMemory += outcome.FromMemory;
                        result.SplitLines += outcome.SplitLines;
                        if (!outcome.Ok) result.FilesFailed++;
                    }

                    partial?.Invoke(result);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Logger.Error(global::Translapp.T.Format("Plik {0}: {1}", file.Name, ex.Message));
                    lock (gate) result.FilesFailed++;
                }
                finally
                {
                    lock (gate) doneUnits += file.Count;
                    // No semaphore to release: files are not limited any more, only requests are.
                    // Cancelling the token ends the requests still waiting on the gate.
                }
            }, ct));
        }

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Logger.Warn("Tłumaczenie przerwane przez użytkownika — postęp zapisany, można wznowić.");
            result.Duration = DateTime.Now - started;
            partial?.Invoke(result);
            return result;
        }

        result.Duration = DateTime.Now - started;
        Logger.Success($"Gotowe: {result.Translated} linii w {result.Duration.TotalMinutes:0.#} min " +
                       $"({result.Unsure} niepewnych, {result.Failed} błędów, {result.Skipped} pominiętych).");
        return result;
    }

    private sealed class FileOutcome
    {
        public bool Ok = true;
        public int Lines, Translated, Unsure, Failed, Skipped;
        public int FromMemory;
        public int SplitLines;
    }

    private sealed class StepReport
    {
        public int Current { get; init; }
        public int Total { get; init; }
        public string Stage { get; init; } = "";
    }

    /// <summary>
    /// Per-batch counters. Kept separate from <see cref="FileOutcome"/> because one batch is
    /// translated by one worker while several batches run at the same time — a shared counter
    /// without a lock would lose increments.
    /// </summary>
    private sealed class Counters
    {
        public int Unsure, Failed, Skipped, FromMemory, SplitLines;
    }

    private sealed class BatchResult
    {
        public int From, Upto;
        public Counters Counters = new();
        public bool Cancelled;
    }

    private async Task<FileOutcome> TranslateFileAsync(
        GameFile file, GameJobOptions opt, TargetLanguage lang, string apiKey,
        Action<StepReport> report, CancellationToken ct, int workers = 1,
        IReadOnlyList<string>? keys = null, SemaphoreSlim? batchGate = null)
    {
        var outcome = new FileOutcome { Lines = file.Count };
        var outputPath = Path.Combine(opt.OutputFolder, file.Stem + "_" + lang.Code.ToUpperInvariant() + ".txt");

        var progress = JobProgress.Find("game", file.Path);
        var hash = JobProgress.HashFile(file.Path);

        if (progress is null || progress.SourceHash != hash || progress.OutputPath != outputPath)
        {
            progress = new JobProgress
            {
                Id = "game-" + Guid.NewGuid().ToString("N")[..12],
                Kind = "game",
                SourcePath = file.Path,
                OutputPath = outputPath,
                TargetLanguage = lang.Code,
                Model = _cfg.Model,
                TotalUnits = file.Count,
                SourceHash = hash
            };
            progress.Save();

            // A changed source (mod update) used to leave the old record behind, so several
            // records described the same file. Find now takes the newest, and the stale ones
            // are removed here so the folder does not grow without end.
            JobProgress.PruneOthers("game", file.Path, progress);
        }

        if (!opt.Resume || progress.Completed)
        {
            progress.NextUnit = 0;
            progress.Translated = progress.Unsure = progress.Failed = progress.Skipped = 0;
            progress.CompletedAt = null;
        }

        var startFrom = Math.Clamp(progress.NextUnit, 0, file.Count);

        // The resume point is trusted only if the output file really holds that many lines;
        // otherwise (deleted or hand-edited output) the file is translated again from scratch.
        if (startFrom > 0)
        {
            var written = File.Exists(outputPath)
                ? File.ReadLines(outputPath).Count(l => l.Trim().Length > 0)
                : 0;
            if (written < startFrom)
            {
                Logger.Warn(global::Translapp.T.Format("{0}: plik wynikowy ma {1} z {2} linii — tłumaczę od początku.", file.Name, written, startFrom));
                startFrom = 0;
            }
        }

        if (startFrom > 0)
            Logger.Info(global::Translapp.T.Format("{0}: wznawiam od linii {1} z {2}.", file.Name, startFrom + 1, file.Count));

        report(new StepReport { Current = startFrom, Total = file.Count, Stage = file.Name });

        using var client = new TranslationClient(_cfg, new[] { apiKey });
        var profile = PromptBuilder.Resolve(opt.PromptId, "game");
        var source = _cfg.SourceLanguageResolved(opt.SourceLanguage);
        var systemPrompt = BuildSystemPrompt(source, lang, profile, opt.Profile);

        await using var writer = new StreamWriter(outputPath, append: startFrom > 0, new UTF8Encoding(false));
        if (startFrom == 0)
        {
            await writer.FlushAsync(ct).ConfigureAwait(false);
        }

        var batchSize = Math.Max(1, _cfg.BatchSize);
        var index = startFrom;

        // A profile may override the batch size: its own pipeline was tuned on that game's
        // files, and a profile that sets 10 should not be silently overruled by a global 25.
        if (opt.Profile is { BatchSize: > 0 }) batchSize = opt.Profile.BatchSize;

        var split = opt.Profile?.Split;
        var splitOn = split is { Enabled: true };

        // No key list passed = one key for every batch; keeps the rotation expression total.
        keys ??= new[] { apiKey };

        // Batches are translated in WAVES of `workers`, not one after another. The semaphore in
        // RunAsync only parallelises FILES: with five files and 30 workers, 25 workers sat
        // idle while a single 11 488-line file was translated batch by batch. Since one file
        // is the common case (and the biggest one), parallelism has to live inside the file.
        //
        // A wave is fully translated before anything is written, and the wave is written in
        // order — so the output file stays line-for-line identical to the source and the
        // resume point can never land in the middle of a half-written wave.
        while (index < file.Count)
        {
            ct.ThrowIfCancellationRequested();

            var waveStart = index;
            var batches = new List<(int From, int Upto)>();

            for (var b = 0; b < workers && index < file.Count; b++)
            {
                var upto = Math.Min(index + batchSize, file.Count);
                batches.Add((index, upto));
                index = upto;
            }

            // One client per worker: the shared HttpClient is fine for a single task, but here
            // several requests are in flight at once and each carries its own key.
            var results = new BatchResult[batches.Count];

            var tasks = new List<Task>(batches.Count);
            for (var i = 0; i < batches.Count; i++)
            {
                var slot = i;
                var (from, upto) = batches[i];
                var keyForBatch = keys!.Count == 0 ? apiKey : keys[slot % Math.Max(1, keys.Count)];

                tasks.Add(Task.Run(async () =>
                {
                    // The gate is taken AROUND the request, not around the thread: the slot is
                    // what costs money and what the provider counts, so it is held only while
                    // a request is actually in flight.
                    var taken = false;
                    try
                    {
                        if (batchGate is not null)
                        {
                            await batchGate.WaitAsync(ct).ConfigureAwait(false);
                            taken = true;
                        }

                        using var workerClient = new TranslationClient(_cfg, new[] { keyForBatch });
                        var r = new BatchResult { From = from, Upto = upto };

                        await TranslateBatchAsync(workerClient, systemPrompt, file, from, upto,
                            opt, split, splitOn, r.Counters, ct).ConfigureAwait(false);

                        results[slot] = r;
                    }
                    catch (OperationCanceledException)
                    {
                        results[slot] = new BatchResult { From = from, Upto = upto, Cancelled = true };
                    }
                    finally
                    {
                        if (taken) batchGate!.Release();
                    }
                }, ct));
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);

            // Cancellation: the batches that finished keep their translations, and the wave is
            // written up to the last contiguous finished batch — no partial line is lost and
            // no batch is written twice on resume.
            var writeTo = waveStart;
            foreach (var r in results)
            {
                if (r is null || r.Cancelled) break;
                if (r.From != writeTo) break;

                outcome.Unsure += r.Counters.Unsure;
                outcome.Failed += r.Counters.Failed;
                outcome.Skipped += r.Counters.Skipped;
                outcome.FromMemory += r.Counters.FromMemory;
                outcome.SplitLines += r.Counters.SplitLines;
                writeTo = r.Upto;
            }

            ct.ThrowIfCancellationRequested();

            WriteSlice(writer, file, waveStart, writeTo);
            await writer.FlushAsync(ct).ConfigureAwait(false);

            index = writeTo;
            outcome.Translated = index - startFrom - outcome.Skipped;

            progress.NextUnit = index;
            progress.Translated = index;
            progress.Unsure = outcome.Unsure;
            progress.Failed = outcome.Failed;
            progress.Skipped = outcome.Skipped;
            progress.Save();

            report(new StepReport { Current = index, Total = file.Count, Stage = file.Name });

            if (index < file.Count && _cfg.DelaySeconds > 0)
                await Task.Delay(TimeSpan.FromSeconds(_cfg.DelaySeconds), ct).ConfigureAwait(false);
        }

        await writer.FlushAsync(ct).ConfigureAwait(false);

        progress.NextUnit = file.Count;
        progress.CompletedAt = DateTime.Now;
        progress.Save();

        // Guard against a wrong resume prefix: the file must end up with one line per source line.
        VerifyLineCount(outputPath, file.Count, file.Name);

        Logger.Success(global::Translapp.T.Format("{0}: {1} linii → {2}", file.Name, file.Count, Path.GetFileName(outputPath)));
        return outcome;
    }

    /// <summary>
    /// Translates a batch whose long lines have been split into sentence groups.
    ///
    /// A short line (at most SplitOver characters) is sent exactly as in the plain mode — no
    /// extra cost, no change of format. Only a line that would be truncated by the model is
    /// split, and its groups are numbered so they can be joined back in order:
    ///
    ///     §12.1§ first sentence group
    ///     §12.2§ second sentence group
    ///
    /// A group that comes back missing is retried on its own once; if it still fails, the
    /// whole line is marked failed and keeps its original text rather than being written
    /// half-translated — a half sentence in a game is worse than an untranslated one.
    /// </summary>
    /// <summary>
    /// Translates one batch of lines: skip / memory first, then either the split path or the
    /// plain KEY,TEXT one. Keep the batch's own counters — batches run in parallel now.
    /// </summary>
    private async Task TranslateBatchAsync(
        TranslationClient client, string systemPrompt, GameFile file, int from, int upto,
        GameJobOptions opt, SplitSettings? split, bool splitOn, Counters counters, CancellationToken ct)
    {
        var slice = file.Lines.GetRange(from, upto - from);

        // Lines with nothing to translate are copied verbatim, without a request.
        // A line already in the translation memory is copied from there — no request,
        // no cost. This is what makes a mod update cheap.
        var toSend = new List<TextLine>();
        foreach (var l in slice)
        {
            if (opt.SkipNonTranslatable && !NeedsTranslation(l.Text, _cfg.NoTranslateMarkers))
            {
                l.Translated = l.Text;
                l.Skipped = true;
                counters.Skipped++;
                continue;
            }

            var remembered = opt.Memory?.TryGet(file.Name, l.Key, l.Text);
            if (remembered is not null)
            {
                l.Translated = remembered;
                l.Skipped = true;          // nothing left to do for this line
                counters.FromMemory++;
                continue;
            }

            toSend.Add(l);
        }

        if (toSend.Count > 0 && splitOn && split is not null)
        {
            await TranslateSplitAsync(client, systemPrompt, toSend, file, split, counters, ct)
                .ConfigureAwait(false);
        }
        else if (toSend.Count > 0)
        {
            var userPrompt = BuildUserPrompt(toSend);
            var answer = await client.CompleteAsync(systemPrompt, userPrompt, ct).ConfigureAwait(false);

            if (!answer.Ok)
            {
                Logger.Error(global::Translapp.T.Format("{0} [linia {1}]: {2}", file.Name, from + 1, answer.Error));
                foreach (var l in toSend)
                {
                    l.Translated = l.Text;
                    l.Failed = true;
                    counters.Failed++;
                }
            }
            else
            {
                var parsed = ParseAnswer(answer.Text, toSend);
                foreach (var l in toSend)
                {
                    if (l.Unsure) counters.Unsure++;
                    if (l.Failed) counters.Failed++;
                }
                if (parsed < toSend.Count)
                    Logger.Warn(global::Translapp.T.Format("{0} [linia {1}]: model zwrócił {2} z {3} linii — brakujące oznaczone.", file.Name, from + 1, parsed, toSend.Count));
            }
        }

        // Remember what was translated, so a mod update does not pay for it again.
        if (opt.Memory is not null)
        {
            foreach (var l in toSend)
                if (!l.Failed && l.Translated.Length > 0)
                    opt.Memory.Remember(file.Name, l.Key, l.Text, l.Translated);
        }
    }

    private async Task TranslateSplitAsync(
        TranslationClient client, string systemPrompt, List<TextLine> batch,
        GameFile file, SplitSettings split, Counters outcome, CancellationToken ct)
    {
        var splitOver = split.EffectiveSplitOver;

        // Which lines need splitting at all.
        var longLines = batch.Where(l => SentenceSplitter.NeedsSplit(l.Text, splitOver)).ToList();
        var shortLines = batch.Where(l => !SentenceSplitter.NeedsSplit(l.Text, splitOver)).ToList();

        // 1. Short lines: the plain trusted path.
        if (shortLines.Count > 0)
        {
            var answer = await client.CompleteAsync(systemPrompt, BuildUserPrompt(shortLines), ct)
                .ConfigureAwait(false);

            if (!answer.Ok)
            {
                Logger.Error(global::Translapp.T.Format("{0}: {1}", file.Name, answer.Error));
                foreach (var l in shortLines) { l.Translated = l.Text; l.Failed = true; outcome.Failed++; }
            }
            else
            {
                ParseAnswer(answer.Text, shortLines);
                foreach (var l in shortLines)
                {
                    if (l.Unsure) outcome.Unsure++;
                    if (l.Failed) outcome.Failed++;
                }
            }
        }

        if (longLines.Count == 0) return;

        // 2. Long lines: groups, in a separate request so the numbered format cannot be
        // confused with the plain KEY,TEXT one.
        var groups = new List<(TextLine Line, int Group, string Text)>();
        foreach (var l in longLines)
        {
            var parts = SentenceSplitter.GroupSentences(l.Text, split.MaxUnit);
            for (var g = 0; g < parts.Count; g++) groups.Add((l, g, parts[g]));
        }

        var chunks = SentenceSplitter.BuildChunks(groups, g => g.Text, split.MaxChars, split.MaxUnits);
        var translated = new Dictionary<string, string>();

        foreach (var chunk in chunks)
        {
            ct.ThrowIfCancellationRequested();

            var system = systemPrompt + "\n\n" + SplitFormatContract();
            var user = BuildSplitUserPrompt(chunk);
            var answer = await client.CompleteAsync(system, user, ct).ConfigureAwait(false);

            if (!answer.Ok)
            {
                // One retry per group below covers a transient failure; a systemic one must
                // not be papered over with original text silently.
                Logger.Error(global::Translapp.T.Format("{0}: {1}", file.Name, answer.Error));
                continue;
            }

            foreach (var kv in ParseSplitAnswer(answer.Text))
                translated[kv.Key] = kv.Value;
        }

        // 3. Join the groups of each long line back together.
        foreach (var line in longLines)
        {
            var parts = SentenceSplitter.GroupSentences(line.Text, split.MaxUnit);
            var built = new List<string>();
            var complete = true;

            for (var g = 0; g < parts.Count; g++)
            {
                var id = $"{line.Index}.{g}";
                if (translated.TryGetValue(id, out var t) && t.Length > 0)
                {
                    built.Add(t.Trim());
                    continue;
                }

                // Retry this one group alone — a dropped marker is common, a lost line is not
                // acceptable.
                var single = await client.CompleteAsync(systemPrompt + "\n\n" + SplitFormatContract(),
                    BuildSplitUserPrompt(new List<(TextLine, int, string)> { (line, g, parts[g]) }), ct)
                    .ConfigureAwait(false);

                var retried = single.Ok ? ParseSplitAnswer(single.Text) : new Dictionary<string, string>();
                if (retried.TryGetValue(id, out var t2) && t2.Length > 0)
                    built.Add(t2.Trim());
                else
                    complete = false;
            }

            if (!complete || built.Count == 0)
            {
                line.Translated = line.Text;
                line.Failed = true;
                outcome.Failed++;
            }
            else
            {
                line.Translated = string.Join(" ", built);
                outcome.SplitLines++;
            }

            if (line.Unsure) outcome.Unsure++;
        }
    }

    /// <summary>
    /// The contract for the numbered split format. Worded differently from the KEY,TEXT one on
    /// purpose: a model given both contracts tends to answer in the first one it saw.
    /// </summary>
    private static string SplitFormatContract() => string.Join("\n", new[]
    {
        "FORMAT ODPOWIEDZI — NUMEROWANE FRAGMENTY:",
        "1. Każdy fragment ma numer w postaci §N.M§ (numer linii kropka numer fragmentu).",
        "2. Zwróć DOKŁADNIE te same numery, w tej samej kolejności, każdy w osobnej linii.",
        "3. Nie łącz fragmentów, nie zmieniaj numerów, nie dodawaj komentarzy.",
        "4. Fragment bez tłumaczenia zwróć z tym samym numerem i pustym tekstem.",
        "5. Nie dodawaj znaczników markdown ani cudzysłowów."
    });

    private static string BuildSplitUserPrompt(List<(TextLine Line, int Group, string Text)> chunk)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Przetłumacz {chunk.Count} fragmentów (numer §N.M§, gdzie N to linia, M to fragment):");
        foreach (var g in chunk)
            sb.Append('§').Append(g.Line.Index).Append('.').Append(g.Group).Append("§ ").Append(g.Text).Append('\n');
        return sb.ToString();
    }

    /// <summary>
    /// Reads "§12.1§ tekst" lines into a map keyed by "12.1". A line whose number is not of
    /// that shape is ignored rather than guessed at — a wrong join would put one paragraph's
    /// sentence inside another's.
    /// </summary>
    private static Dictionary<string, string> ParseSplitAnswer(string answer)
    {
        var map = new Dictionary<string, string>();
        var marker = new System.Text.RegularExpressions.Regex(@"^§(\d+)\.(\d+)§\s?");

        foreach (var raw in answer.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("```", StringComparison.Ordinal)) continue;

            var m = marker.Match(line);
            if (!m.Success) continue;

            map[$"{m.Groups[1].Value}.{m.Groups[2].Value}"] = line[m.Length..].Trim();
        }

        return map;
    }

    private static void WriteSlice(StreamWriter writer, GameFile file, int from, int to)
    {
        for (var i = from; i < to && i < file.Lines.Count; i++)
        {
            var line = file.Lines[i];
            var text = line.Translated ?? "";

            // Empty source lines stay "KEY," exactly like the original tool produced.
            writer.WriteLine(text.Length == 0 ? line.Key + "," : line.Key + "," + text);
        }
    }

    private static void VerifyLineCount(string path, int expected, string name)
    {
        try
        {
            var actual = File.ReadLines(path).Count(l => l.Trim().Length > 0);
            if (actual != expected)
                Logger.Warn($"{name}: plik wynikowy ma {actual} linii, źródło {expected}. " +
                            "Użyj „Wyczyść postęp” i przetłumacz plik od nowa.");
        }
        catch (Exception ex)
        {
            Logger.Warn(global::Translapp.T.Format("{0}: nie można sprawdzić liczby linii ({1}).", name, ex.Message));
        }
    }

    /// <summary>
    /// A segment needs no request when it has no letters at all (pure numbers, tags,
    /// punctuation) or when it is only a placeholder such as %s.
    /// </summary>
    public static bool NeedsTranslation(string text, List<string> markers)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!text.Any(char.IsLetter)) return false;

        var trimmed = text.Trim();
        foreach (var m in markers)
        {
            if (string.IsNullOrWhiteSpace(m)) continue;
            if (trimmed == m) return false;
        }

        return true;
    }

    private string BuildSystemPrompt(TargetLanguage? source, TargetLanguage lang, PromptProfile profile,
        GameProfile? gameProfile = null)
    {
        return PromptBuilder.ForGame(profile, source, lang, _glossary, _cfg, gameProfile);
    }

    private static string BuildUserPrompt(List<TextLine> batch)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Przetłumacz {batch.Count} linii:");
        foreach (var l in batch)
            sb.AppendLine(l.IsEmpty ? l.Key + "," : l.Key + "," + l.Text);
        return sb.ToString();
    }

    /// <summary>
    /// Parses the model answer back into the batch. Missing lines are marked as failed
    /// with the original text preserved; extra lines are ignored. A line the model
    /// returned with a different key is re-keyed to the original — keys never change.
    /// </summary>
    private int ParseAnswer(string answer, List<TextLine> batch)
    {
        var lines = answer.Replace("\r\n", "\n").Replace('\r', '\n')
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

        // Drop a leading "```" fence the model sometimes adds despite instructions.
        lines = lines.Where(l => !l.StartsWith("```")).ToList();

        var resolved = 0;
        for (var i = 0; i < batch.Count; i++)
        {
            var target = batch[i];
            string? text = null;

            if (i < lines.Count)
            {
                var raw = lines[i];

                // Prefer a match by key: robust against a model that reorders lines.
                var match = lines.FirstOrDefault(l =>
                    l.StartsWith(target.Key + ",", StringComparison.Ordinal) ||
                    l.Equals(target.Key, StringComparison.Ordinal));
                if (match is not null) raw = match;

                var comma = raw.IndexOf(',');
                text = comma < 0 ? "" : raw[(comma + 1)..];
            }

            if (text is null)
            {
                target.Translated = target.Text;
                target.Failed = true;
                continue;
            }

            var unsure = text.Contains("[UNSURE]", StringComparison.OrdinalIgnoreCase);
            text = text.Replace("[UNSURE]", "", StringComparison.OrdinalIgnoreCase).Trim();

            if (target.IsEmpty)
            {
                target.Translated = "";
            }
            else if (text.Length == 0)
            {
                target.Translated = target.Text;
                target.Failed = true;
            }
            else
            {
                target.Translated = _cfg.ApplyRepairRules ? _glossary.PostProcess(text) : text;
            }

            target.Unsure = unsure;
            resolved++;
        }

        return resolved;
    }
}
