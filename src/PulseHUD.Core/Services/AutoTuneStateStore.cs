using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PulseHUD.Core.Models;

namespace PulseHUD.Core.Services;

/// <summary>
/// Crash-safe atomic state & tuning report store using FileOptions.WriteThrough + Flush(true) + .bak rotation.
/// </summary>
public sealed class AutoTuneStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string StatePath { get; }
    public string BackupPath => StatePath + ".bak";
    public string ReportsDirectory { get; }

    public AutoTuneStateStore(string? customDirectory = null)
    {
        string baseDir = !string.IsNullOrWhiteSpace(customDirectory)
            ? customDirectory
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PulseHUD");

        StatePath = Path.Combine(baseDir, "autotune_state.json");
        ReportsDirectory = Path.Combine(baseDir, "tuning_runs");
    }

    public static string GetCurrentBootSessionId()
    {
        var bootUtc = DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);
        // Round to 10-second bucket to avoid tick jitter across reads
        long bucket = bootUtc.ToUnixTimeSeconds() / 10;
        return $"boot_{bucket}";
    }

    public void SaveStateAtomic(AutoTuneStateSnapshot state)
    {
        state.UpdatedAt = DateTimeOffset.UtcNow;
        var dir = Path.GetDirectoryName(StatePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string json = JsonSerializer.Serialize(state, JsonOptions);
        string tmp = StatePath + ".tmp";

        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        using (var sw = new StreamWriter(fs, new UTF8Encoding(false)))
        {
            sw.Write(json);
            sw.Flush();
            fs.Flush(flushToDisk: true);
        }

        if (File.Exists(StatePath))
        {
            try { File.Copy(StatePath, BackupPath, overwrite: true); } catch { }
        }
        File.Move(tmp, StatePath, overwrite: true);
    }

    public AutoTuneStateSnapshot? LoadState()
    {
        var primary = TryReadFile(StatePath);
        if (primary != null) return primary;
        return TryReadFile(BackupPath);
    }

    public void SaveCompletedReport(AutoTuneStateSnapshot report)
    {
        try
        {
            Directory.CreateDirectory(ReportsDirectory);
            string file = Path.Combine(ReportsDirectory, $"tune_{report.RunId}.json");
            File.WriteAllText(file, JsonSerializer.Serialize(report, JsonOptions));
        }
        catch { }
    }

    public List<AutoTuneStateSnapshot> LoadRecentReports(int max = 15)
    {
        var list = new List<AutoTuneStateSnapshot>();
        try
        {
            if (!Directory.Exists(ReportsDirectory)) return list;
            foreach (var f in Directory.GetFiles(ReportsDirectory, "*.json")
                                       .OrderByDescending(File.GetLastWriteTimeUtc)
                                       .Take(max))
            {
                var item = TryReadFile(f);
                if (item != null) list.Add(item);
            }
        }
        catch { }
        return list;
    }

    private static AutoTuneStateSnapshot? TryReadFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            string json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json)) return null;
            return JsonSerializer.Deserialize<AutoTuneStateSnapshot>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }
}
