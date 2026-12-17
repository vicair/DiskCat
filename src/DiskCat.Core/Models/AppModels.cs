namespace DiskCat.Core.Models;

public enum RiskLevel
{
    Safe,      // 🟢 可重建缓存
    Moderate,  // 🟡 应用缓存（建议确认）
    Caution    // 🔴 谨慎操作
}

public enum RuleCategory
{
    SystemJunk,
    BrowserCache,
    ChatAppCache,
    DevPackages,
    AiAndIde,
    DockerWsl
}

public sealed class DriveOverview
{
    public string Name { get; set; } = "";
    public string VolumeLabel { get; set; } = "";
    public string DriveFormat { get; set; } = "";
    public string DriveType { get; set; } = "";
    public long TotalBytes { get; set; }
    public long FreeBytes { get; set; }
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public double UsedPercent => TotalBytes > 0 ? Math.Round((double)UsedBytes * 100.0 / TotalBytes, 1) : 0;
    public bool IsSystemDrive { get; set; }
    public string StatusLevel => UsedPercent >= 90 ? "Danger" : UsedPercent >= 75 ? "Warning" : "Healthy";
}

public sealed class PhysicalDiskHealth
{
    public string FriendlyName { get; set; } = "";
    public string MediaType { get; set; } = "Unknown";
    public string BusType { get; set; } = "";
    public string HealthStatus { get; set; } = "Unknown";
    public string OperationalStatus { get; set; } = "";
    public long SizeBytes { get; set; }
    public int? TemperatureC { get; set; }
    public int? WearPercent { get; set; }
    public long? PowerOnHours { get; set; }
    public long? ReadErrorsUncorrected { get; set; }
}

public sealed class SpaceHistoryPoint
{
    public DateTime Timestamp { get; set; }
    public string DriveName { get; set; } = "C:\\";
    public long FreeBytes { get; set; }
    public long UsedBytes { get; set; }
    public long TotalBytes { get; set; }
}

public sealed class DashboardStats
{
    public long TotalFreedBytes { get; set; }
    public int TotalCleanRuns { get; set; }
    public List<SpaceHistoryPoint> SpaceHistory { get; set; } = [];
}

public sealed class ScanNode
{
    public string Name { get; set; } = "";
    public string FullPath { get; set; } = "";
    public bool IsDirectory { get; set; }
    public long SizeBytes { get; set; }
    public int FileCount { get; set; }
    public int FolderCount { get; set; }
    public DateTime LastModified { get; set; }
    public List<ScanNode> Children { get; set; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public ScanNode? Parent { get; set; }
}

public sealed class ScanProgressInfo
{
    public string CurrentPath { get; set; } = "";
    public int FilesScanned { get; set; }
    public int FoldersScanned { get; set; }
    public long TotalBytesScanned { get; set; }
    public int SkippedCount { get; set; }
}

public sealed class ScanResult
{
    public ScanNode Root { get; set; } = new();
    public List<ScanNode> TopFiles { get; set; } = [];
    public List<ScanNode> TopDirectories { get; set; } = [];
    public int TotalFiles { get; set; }
    public int TotalFolders { get; set; }
    public int SkippedEntries { get; set; }
    public TimeSpan Elapsed { get; set; }
    public DateTime CompletedAt { get; set; } = DateTime.Now;
}

public sealed class CleanupRule
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Group { get; set; } = "";
    public RuleCategory Category { get; set; }
    public RiskLevel Risk { get; set; } = RiskLevel.Safe;
    public string Description { get; set; } = "";
    public List<string> PathPatterns { get; set; } = [];
    public List<string> ExcludeSubstrings { get; set; } = [];
    public bool CleanContentsOnly { get; set; } = true;
    public bool RequiresAdmin { get; set; }
    public bool DefaultSelected { get; set; } = true;
    public bool Enabled { get; set; } = true;
}

internal readonly record struct TempFileStamp(uint Volume, ulong FileId, long Size, long LastWrite, long Created);

public sealed class RuleScanMatch
{
    internal HashSet<string> DerivedChatPaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal HashSet<string> IgnoredTempPaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, Dictionary<string, TempFileStamp>> VerifiedTempFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    public CleanupRule Rule { get; set; } = new();
    public List<string> MatchedPaths { get; set; } = [];
    public Dictionary<string, long> PathSizes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> PathItemCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public long TotalBytes { get; set; }
    public int ItemCount { get; set; }
    public bool IsSelected { get; set; }
    public string Note { get; set; } = "";
}

public sealed class WslDiskInfo
{
    public string Name { get; set; } = "";
    public string VhdxPath { get; set; } = "";
    public long SizeBytes { get; set; }
    public DateTime LastModified { get; set; }
    public string SourceType { get; set; } = "WSL2";
}

public sealed class QuarantineEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string OriginalPath { get; set; } = "";
    public string QuarantinePath { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public bool IsDirectory { get; set; }
    public long SizeBytes { get; set; }
    public string SourceModule { get; set; } = "";
    public string Reason { get; set; } = "";
    public DateTime QuarantinedAt { get; set; } = DateTime.Now;
    public int RetentionDays { get; set; } = 7;
    public string VolumeRoot { get; set; } = "";
}

public sealed class OperationItemFailure
{
    public string Path { get; set; } = "";
    public string Reason { get; set; } = "";
}

public sealed class OperationSummary
{
    public int SucceededCount { get; set; }
    public int SkippedCount { get; set; }
    public int RemainingCount { get; set; }
    public bool WasCancelled { get; set; }
    public long AffectedBytes { get; set; }
    public List<string> SucceededPaths { get; set; } = [];
    public List<OperationItemFailure> Failures { get; set; } = [];
}

public sealed class MovedJunctionEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string OriginalPath { get; set; } = "";
    public string TargetPath { get; set; } = "";
    public long SizeBytes { get; set; }
    public int FileCount { get; set; }
    public DateTime MovedAt { get; set; } = DateTime.Now;
    public string? BackupQuarantineId { get; set; }
    public string Status { get; set; } = "Active";

    [System.Text.Json.Serialization.JsonIgnore]
    public string? BackupArchiveWarning { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? ResidualBackupPath { get; set; }
}

public sealed class MoveBackResult
{
    public string OriginalPath { get; set; } = "";
    public string OldTargetPath { get; set; } = "";
    public bool BackupArchived { get; set; }
    public string? BackupQuarantineId { get; set; }
    public string? ArchiveWarning { get; set; }
}

public sealed class MoverProgressInfo
{
    public int StepIndex { get; set; }
    public int TotalSteps { get; set; } = 5;
    public string StepTitle { get; set; } = "";
    public string Detail { get; set; } = "";
    public double Percent { get; set; }
}

public sealed class SnapshotDirectoryEntry
{
    public string Path { get; set; } = "";
    public long SizeBytes { get; set; }
    public int FileCount { get; set; }
    public int Depth { get; set; }
}

public sealed class SnapshotMetadata
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string RootPath { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public long TotalBytes { get; set; }
    public int TotalFiles { get; set; }
    public int TrackedDirectories { get; set; }
    public string FileName { get; set; } = "";
}

public sealed class SnapshotPayload
{
    public SnapshotMetadata Metadata { get; set; } = new();
    public List<SnapshotDirectoryEntry> Directories { get; set; } = [];
}

public sealed class SnapshotDiffItem
{
    public string Path { get; set; } = "";
    public long BeforeBytes { get; set; }
    public long AfterBytes { get; set; }
    public long DeltaBytes => AfterBytes - BeforeBytes;
    public string Status => BeforeBytes == 0 ? "新增" : AfterBytes == 0 ? "已移除" : DeltaBytes > 0 ? "增长" : "减少";
}

public sealed class SnapshotDiffResult
{
    public SnapshotMetadata Before { get; set; } = new();
    public SnapshotMetadata After { get; set; } = new();
    public long NetDeltaBytes => After.TotalBytes - Before.TotalBytes;
    public List<SnapshotDiffItem> Items { get; set; } = [];
}

public sealed class DuplicateFileItem
{
    public string FullPath { get; set; } = "";
    public string DirectoryName { get; set; } = "";
    public string FileName { get; set; } = "";
    public long SizeBytes { get; set; }
    public DateTime LastModified { get; set; }
    public bool IsSelectedForQuarantine { get; set; }
}

public sealed class DuplicateGroup
{
    public string HashHex { get; set; } = "";
    public long FileSizeBytes { get; set; }
    public List<DuplicateFileItem> Files { get; set; } = [];
    public long WastedBytes => Math.Max(0, (long)(Files.Count - 1) * FileSizeBytes);
}

public sealed class DuplicateProgressInfo
{
    public int Stage { get; set; }
    public string StageName { get; set; } = "";
    public int ProcessedCount { get; set; }
    public int TotalCount { get; set; }
    public string CurrentFile { get; set; } = "";
}

public sealed class AuditLogEntry
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string Action { get; set; } = "";
    public string Module { get; set; } = "";
    public string TargetPath { get; set; } = "";
    public long SizeBytes { get; set; }
    public string Result { get; set; } = "Success";
    public string Detail { get; set; } = "";
}

public sealed class UserSettings
{
    public bool IsDarkTheme { get; set; }
}
