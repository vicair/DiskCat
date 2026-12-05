using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DiskCat.Core.Models;

namespace DiskCat.Core.Storage;

/// <summary>
/// Crash-safe atomic local JSON/GZip store for rules, quarantine metadata, snapshots, moved junctions, and audit logs.
/// </summary>
public sealed class AppDataStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private const long DefaultMaxAuditLogBytes = 5L * 1024 * 1024;
    private const int DefaultAuditLogKeepLines = 2000;

    private readonly object _lock = new();

    public string BaseDirectory { get; }
    public string RulesFilePath => Path.Combine(BaseDirectory, "rules.json");
    public string QuarantineManifestPath => Path.Combine(BaseDirectory, "quarantine.json");
    public string DefaultQuarantineRoot => Path.Combine(BaseDirectory, "Quarantine");
    public string JunctionsManifestPath => Path.Combine(BaseDirectory, "moved_junctions.json");
    public string DashboardStatsPath => Path.Combine(BaseDirectory, "dashboard_stats.json");
    public string SettingsPath => Path.Combine(BaseDirectory, "settings.json");
    public string SnapshotsDirectory => Path.Combine(BaseDirectory, "Snapshots");
    public string SnapshotIndexPath => Path.Combine(SnapshotsDirectory, "index.json");
    public string AuditLogPath => Path.Combine(BaseDirectory, "audit.ndjson");
    public string CrashLogPath => Path.Combine(BaseDirectory, "crash.log");

    public AppDataStore(string? customBaseDirectory = null)
    {
        BaseDirectory = string.IsNullOrWhiteSpace(customBaseDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiskCat")
            : Path.GetFullPath(customBaseDirectory);

        Directory.CreateDirectory(BaseDirectory);
        Directory.CreateDirectory(DefaultQuarantineRoot);
        Directory.CreateDirectory(SnapshotsDirectory);
    }

    public List<CleanupRule> LoadRules()
    {
        lock (_lock)
        {
            if (!File.Exists(RulesFilePath))
            {
                var defaults = DefaultRulesProvider.CreateDefaultRules();
                SaveAtomic(RulesFilePath, defaults);
                return defaults;
            }

            List<CleanupRule>? loaded = null;
            string? parseError = null;
            try
            {
                var json = File.ReadAllText(RulesFilePath, Encoding.UTF8);
                loaded = JsonSerializer.Deserialize<List<CleanupRule>>(json, JsonOptions);
            }
            catch (Exception ex)
            {
                parseError = ex.Message;
            }

            if (loaded is null || loaded.Count == 0)
            {
                string? backupPath = null;
                try
                {
                    var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
                    backupPath = $"{RulesFilePath}.corrupt.{stamp}";
                    File.Copy(RulesFilePath, backupPath, overwrite: true);
                }
                catch
                {
                    backupPath = null;
                }

                var defaults = DefaultRulesProvider.CreateDefaultRules();
                SaveAtomic(RulesFilePath, defaults);

                AppendAuditLogLocked(new AuditLogEntry
                {
                    Action = "RulesCorruptFallback",
                    Module = "Storage",
                    TargetPath = RulesFilePath,
                    Result = "Warning",
                    Detail = parseError is not null
                        ? $"rules.json 解析失败（{parseError}），已备份损坏文件至 {backupPath ?? "备份失败"} 并回退为默认规则"
                        : $"rules.json 内容为空或无效，已备份原文件至 {backupPath ?? "备份失败"} 并回退为默认规则"
                });

                return defaults;
            }

            return loaded;
        }
    }

    public void SaveRules(List<CleanupRule> rules)
    {
        lock (_lock) SaveAtomic(RulesFilePath, rules);
    }

    public List<CleanupRule> ResetDefaultRules()
    {
        lock (_lock)
        {
            var defaults = DefaultRulesProvider.CreateDefaultRules();
            SaveAtomic(RulesFilePath, defaults);
            return defaults;
        }
    }

    public List<QuarantineEntry> LoadQuarantineEntries()
    {
        lock (_lock) return LoadJson<List<QuarantineEntry>>(QuarantineManifestPath) ?? [];
    }

    public void SaveQuarantineEntries(List<QuarantineEntry> entries)
    {
        lock (_lock) SaveAtomic(QuarantineManifestPath, entries);
    }

    /// <summary>
    /// Atomically reads, mutates, and persists the quarantine manifest under the store lock,
    /// preventing concurrent read-modify-write races from dropping entries.
    /// </summary>
    public void UpdateQuarantineEntries(Action<List<QuarantineEntry>> mutate)
    {
        lock (_lock)
        {
            var entries = LoadJson<List<QuarantineEntry>>(QuarantineManifestPath) ?? [];
            mutate(entries);
            SaveAtomic(QuarantineManifestPath, entries);
        }
    }

    public List<MovedJunctionEntry> LoadMovedJunctions()
    {
        lock (_lock) return LoadJson<List<MovedJunctionEntry>>(JunctionsManifestPath) ?? [];
    }

    public void SaveMovedJunctions(List<MovedJunctionEntry> entries)
    {
        lock (_lock) SaveAtomic(JunctionsManifestPath, entries);
    }

    public DashboardStats LoadDashboardStats()
    {
        lock (_lock) return LoadJson<DashboardStats>(DashboardStatsPath) ?? new DashboardStats();
    }

    public void SaveDashboardStats(DashboardStats stats)
    {
        lock (_lock) SaveAtomic(DashboardStatsPath, stats);
    }

    public void RecordFreedSpace(long freedBytes)
    {
        if (freedBytes <= 0) return;
        lock (_lock)
        {
            var stats = LoadJson<DashboardStats>(DashboardStatsPath) ?? new DashboardStats();
            stats.TotalFreedBytes += freedBytes;
            stats.TotalCleanRuns++;
            SaveAtomic(DashboardStatsPath, stats);
        }
    }

    public void RecordSpaceHistoryPoint(DriveOverview drive)
    {
        lock (_lock)
        {
            var stats = LoadJson<DashboardStats>(DashboardStatsPath) ?? new DashboardStats();
            var now = DateTime.Now;
            var last = stats.SpaceHistory
                .Where(p => string.Equals(p.DriveName, drive.Name, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.Timestamp)
                .FirstOrDefault();

            // Record at most once every 30 minutes unless free space shifted by > 50 MB
            if (last is null || (now - last.Timestamp).TotalMinutes >= 30 || Math.Abs(last.FreeBytes - drive.FreeBytes) >= 50L * 1024 * 1024)
            {
                stats.SpaceHistory.Add(new SpaceHistoryPoint
                {
                    Timestamp = now,
                    DriveName = drive.Name,
                    FreeBytes = drive.FreeBytes,
                    UsedBytes = drive.UsedBytes,
                    TotalBytes = drive.TotalBytes
                });

                // Keep up to 180 points per drive
                if (stats.SpaceHistory.Count > 500)
                    stats.SpaceHistory = stats.SpaceHistory.TakeLast(500).ToList();

                SaveAtomic(DashboardStatsPath, stats);
            }
        }
    }

    public List<SnapshotMetadata> LoadSnapshotIndex()
    {
        lock (_lock) return LoadJson<List<SnapshotMetadata>>(SnapshotIndexPath) ?? [];
    }

    public void SaveSnapshotPayload(SnapshotPayload payload)
    {
        lock (_lock)
        {
            var fileName = $"snap_{payload.Metadata.Id}.json.gz";
            payload.Metadata.FileName = fileName;
            var fullPath = Path.Combine(SnapshotsDirectory, fileName);
            var tempPath = fullPath + ".tmp";

            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
            {
                JsonSerializer.Serialize(gz, payload, CompactJsonOptions);
            }

            File.Move(tempPath, fullPath, overwrite: true);

            var index = LoadJson<List<SnapshotMetadata>>(SnapshotIndexPath) ?? [];
            index.RemoveAll(m => m.Id == payload.Metadata.Id);
            index.Add(payload.Metadata);
            index = index.OrderByDescending(m => m.CreatedAt).ToList();
            SaveAtomic(SnapshotIndexPath, index);
        }
    }

    public SnapshotPayload? LoadSnapshotPayload(string snapshotId)
    {
        lock (_lock)
        {
            var index = LoadJson<List<SnapshotMetadata>>(SnapshotIndexPath) ?? [];
            var meta = index.FirstOrDefault(m => m.Id == snapshotId);
            if (meta is null) return null;

            var fullPath = Path.Combine(SnapshotsDirectory, meta.FileName);
            if (!File.Exists(fullPath)) return null;

            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            return JsonSerializer.Deserialize<SnapshotPayload>(gz, CompactJsonOptions);
        }
    }

    public void DeleteSnapshot(string snapshotId)
    {
        lock (_lock)
        {
            var index = LoadJson<List<SnapshotMetadata>>(SnapshotIndexPath) ?? [];
            var meta = index.FirstOrDefault(m => m.Id == snapshotId);
            if (meta is not null)
            {
                var fullPath = Path.Combine(SnapshotsDirectory, meta.FileName);
                try { if (File.Exists(fullPath)) File.Delete(fullPath); } catch { }
                index.RemoveAll(m => m.Id == snapshotId);
                SaveAtomic(SnapshotIndexPath, index);
            }
        }
    }

    public UserSettings LoadSettings()
    {
        lock (_lock) return LoadJson<UserSettings>(SettingsPath) ?? new UserSettings();
    }

    public void SaveSettings(UserSettings settings)
    {
        lock (_lock) SaveAtomic(SettingsPath, settings);
    }

    public void AppendCrashLog(string source, Exception? ex)
    {
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(BaseDirectory);
                var block = $"""
                    [{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{source}]
                    {ex?.ToString() ?? "(null exception)"}
                    ------------------------------------------------------------

                    """;
                File.AppendAllText(CrashLogPath, block, Encoding.UTF8);
            }
            catch
            {
                // never crash while writing crash log
            }
        }
    }

    public void AppendAuditLog(AuditLogEntry entry)
    {
        AppendAuditLogs([entry]);
    }

    public void AppendAuditLogs(IEnumerable<AuditLogEntry> entries)
    {
        var lines = new List<string>();
        foreach (var entry in entries)
            lines.Add(JsonSerializer.Serialize(entry, CompactJsonOptions));

        if (lines.Count == 0) return;

        lock (_lock)
        {
            AppendSerializedAuditLinesLocked(lines);
        }
    }

    private void AppendAuditLogLocked(AuditLogEntry entry)
    {
        try
        {
            var line = JsonSerializer.Serialize(entry, CompactJsonOptions);
            AppendSerializedAuditLinesLocked([line]);
        }
        catch
        {
            // never crash app over logging
        }
    }

    private void AppendSerializedAuditLinesLocked(List<string> lines)
    {
        try
        {
            File.AppendAllLines(AuditLogPath, lines, Encoding.UTF8);
            RotateAuditLogIfExceedsLocked(DefaultMaxAuditLogBytes, DefaultAuditLogKeepLines);
        }
        catch
        {
            // never crash app over logging
        }
    }

    internal void RotateAuditLogIfExceeds(long maxBytes, int keepLines)
    {
        lock (_lock) RotateAuditLogIfExceedsLocked(maxBytes, keepLines);
    }

    private void RotateAuditLogIfExceedsLocked(long maxBytes, int keepLines)
    {
        try
        {
            if (!File.Exists(AuditLogPath)) return;
            if (new FileInfo(AuditLogPath).Length <= maxBytes) return;

            var recent = File.ReadLines(AuditLogPath, Encoding.UTF8)
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .TakeLast(Math.Max(1, keepLines))
                .ToList();

            var temp = AuditLogPath + ".tmp";
            File.WriteAllLines(temp, recent, Encoding.UTF8);
            File.Move(temp, AuditLogPath, overwrite: true);
        }
        catch
        {
            // ignore rotation IO races
        }
    }

    public List<AuditLogEntry> LoadAuditLogs(int maxItems = 200)
    {
        lock (_lock)
        {
            var list = new List<AuditLogEntry>();
            if (!File.Exists(AuditLogPath)) return list;
            try
            {
                foreach (var line in File.ReadLines(AuditLogPath, Encoding.UTF8).Reverse())
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var item = JsonSerializer.Deserialize<AuditLogEntry>(line, CompactJsonOptions);
                        if (item is not null)
                        {
                            list.Add(item);
                            if (list.Count >= maxItems) break;
                        }
                    }
                    catch
                    {
                        // skip malformed/corrupted single line while preserving all other valid logs
                    }
                }
            }
            catch
            {
                // ignore file-level IO read errors
            }
            return list;
        }
    }

    private static T? LoadJson<T>(string path)
    {
        try
        {
            if (!File.Exists(path)) return default;
            var json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch
        {
            return default;
        }
    }

    private static void SaveAtomic<T>(string path, T value)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var temp = path + ".tmp";
        var json = JsonSerializer.Serialize(value, JsonOptions);
        File.WriteAllText(temp, json, Encoding.UTF8);
        File.Move(temp, path, overwrite: true);
    }
}
