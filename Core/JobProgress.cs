namespace Translapp.Core;

public enum SegmentState { Pending, Done, Failed, Skipped }

/// <summary>
/// Resume ledger for one job. Granularity is a completed batch: every batch writes
/// its translated segments into the sidecar file and advances <see cref="NextUnit"/>,
/// so a crash costs at most the batch in flight.
/// </summary>
public sealed class JobProgress
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";            // "game" | "epub"
    public string SourcePath { get; set; } = "";
    public string OutputPath { get; set; } = "";
    public string TargetLanguage { get; set; } = "pl";
    public string Model { get; set; } = "";

    public int TotalUnits { get; set; }
    public int NextUnit { get; set; }

    public int Translated { get; set; }
    public int Unsure { get; set; }
    public int Failed { get; set; }
    public int Skipped { get; set; }

    /// <summary>SHA-256 of the source file; a changed source invalidates the resume point.</summary>
    public string SourceHash { get; set; } = "";

    public DateTime StartedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public DateTime? CompletedAt { get; set; }

    public bool Completed => CompletedAt.HasValue;

    [System.Text.Json.Serialization.JsonIgnore]
    public double Percent => TotalUnits <= 0 ? 0 : Math.Round(100.0 * NextUnit / TotalUnits, 1);

    public string ProgressText => $"{NextUnit}/{TotalUnits} ({Percent:0.#}%)";

    public string Path => System.IO.Path.Combine(AppInfo.JobsDir, Id + ".json");

    public void Save()
    {
        UpdatedAt = DateTime.Now;
        AppInfo.EnsureDirs();
        AppInfo.SaveJson(Path, this);
    }

    public static JobProgress? Find(string kind, string sourcePath)
    {
        try
        {
            if (!Directory.Exists(AppInfo.JobsDir)) return null;

            // Newest wins. A changed source (a mod update) creates a NEW record next to the
            // old one, so several files describe the same path. Taking whichever the
            // directory happens to enumerate first could return the stale record — whose
            // hash no longer matches — and the job would then start from zero instead of
            // resuming from the record that is actually current.
            return Directory.EnumerateFiles(AppInfo.JobsDir, "*.json")
                .Select(p => AppInfo.LoadJson<JobProgress>(p))
                .Where(j => j is not null && j.Kind == kind)
                .Select(j => j!)
                .Where(j => string.Equals(j.SourcePath, sourcePath, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(j => j.UpdatedAt)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Removes every record for a source path except <paramref name="keep"/>. A changed source
    /// used to leave the old record behind, and the directory slowly filled with records that
    /// described the same file under different hashes.
    /// </summary>
    public static void PruneOthers(string kind, string sourcePath, JobProgress keep)
    {
        try
        {
            if (!Directory.Exists(AppInfo.JobsDir)) return;

            foreach (var p in Directory.EnumerateFiles(AppInfo.JobsDir, "*.json"))
            {
                if (p == keep.Path) continue;

                var j = AppInfo.LoadJson<JobProgress>(p);
                if (j is null || j.Kind != kind) continue;
                if (!string.Equals(j.SourcePath, sourcePath, StringComparison.OrdinalIgnoreCase)) continue;

                File.Delete(p);
            }
        }
        catch
        {
            // Best effort only — a leftover record changes nothing once Find takes the newest.
        }
    }

    public static List<JobProgress> All()
    {
        try
        {
            if (!Directory.Exists(AppInfo.JobsDir)) return new List<JobProgress>();
            return Directory.EnumerateFiles(AppInfo.JobsDir, "*.json")
                .Select(p => AppInfo.LoadJson<JobProgress>(p))
                .Where(j => j is not null)
                .Select(j => j!)
                .OrderByDescending(j => j.UpdatedAt)
                .ToList();
        }
        catch
        {
            return new List<JobProgress>();
        }
    }

    public static void Delete(JobProgress job)
    {
        try
        {
            if (File.Exists(job.Path)) File.Delete(job.Path);
        }
        catch (Exception ex)
        {
            Logger.Warn(global::Translapp.T.Format("Nie można usunąć stanu zadania: {0}", ex.Message));
        }
    }

    public static string HashFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var sha = System.Security.Cryptography.SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(stream));
        }
        catch
        {
            return "";
        }
    }
}
