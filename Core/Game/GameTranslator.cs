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
        var files = opt.OnlySelectedFiles && opt.SelectedPaths.Count > 0
            ? scan.Files.Where(f => opt.SelectedPaths.Contains(f.Path, StringComparer.OrdinalIgnoreCase)).ToList()
            : scan.Files;

        if (files.Count == 0)
        {
            Logger.Warn("Nie znaleziono plików do tłumaczenia w wybranym katalogu.");
            return result;
        }

        result.Files = files.Count;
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
        var semaphore = new SemaphoreSlim(workers);
        var tasks = new List<Task>();

        for (var i = 0; i < files.Count; i++)
        {
            var fileIndex = i;
            var file = files[i];
            await semaphore.WaitAsync(ct).ConfigureAwait(false);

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
                        ct).ConfigureAwait(false);

                    lock (gate)
                    {
                        result.Translated += outcome.Translated;
                        result.Unsure += outcome.Unsure;
                        result.Failed += outcome.Failed;
                        result.Skipped += outcome.Skipped;
                        result.Lines += outcome.Lines;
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
                    semaphore.Release();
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
    }

    private sealed class StepReport
    {
        public int Current { get; init; }
        public int Total { get; init; }
        public string Stage { get; init; } = "";
    }

    private async Task<FileOutcome> TranslateFileAsync(
        GameFile file, GameJobOptions opt, TargetLanguage lang, string apiKey,
        Action<StepReport> report, CancellationToken ct)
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
        var systemPrompt = BuildSystemPrompt(source, lang, profile);

        await using var writer = new StreamWriter(outputPath, append: startFrom > 0, new UTF8Encoding(false));
        if (startFrom == 0)
        {
            await writer.FlushAsync(ct).ConfigureAwait(false);
        }

        var batchSize = Math.Max(1, _cfg.BatchSize);
        var index = startFrom;

        while (index < file.Count)
        {
            ct.ThrowIfCancellationRequested();

            var from = index;
            var upto = Math.Min(from + batchSize, file.Count);
            var slice = file.Lines.GetRange(from, upto - from);

            // Lines with nothing to translate are copied verbatim, without a request.
            var toSend = new List<TextLine>();
            foreach (var l in slice)
            {
                if (opt.SkipNonTranslatable && !NeedsTranslation(l.Text, _cfg.NoTranslateMarkers))
                {
                    l.Translated = l.Text;
                    l.Skipped = true;
                    outcome.Skipped++;
                }
                else
                {
                    toSend.Add(l);
                }
            }

            if (toSend.Count > 0)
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
                        outcome.Failed++;
                    }
                }
                else
                {
                    var parsed = ParseAnswer(answer.Text, toSend);
                    foreach (var l in toSend)
                    {
                        if (l.Unsure) outcome.Unsure++;
                        if (l.Failed) outcome.Failed++;
                    }
                    if (parsed < toSend.Count)
                        Logger.Warn(global::Translapp.T.Format("{0} [linia {1}]: model zwrócił {2} z {3} linii — brakujące oznaczone.", file.Name, from + 1, parsed, toSend.Count));
                }
            }

            // The whole slice (translated + skipped) is written in the original order.
            WriteSlice(writer, file, from, upto);
            await writer.FlushAsync(ct).ConfigureAwait(false);

            index = upto;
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

    private string BuildSystemPrompt(TargetLanguage? source, TargetLanguage lang, PromptProfile profile)
    {
        return PromptBuilder.ForGame(profile, source, lang, _glossary, _cfg);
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
