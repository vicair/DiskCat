using DiskCat.Core.Models;
using DiskCat.Core.Security;
using DiskCat.Core.Storage;

namespace DiskCat.Core.Services;

/// <summary>
/// Captures lightweight compressed directory size snapshots and computes net-growth diffs between any two snapshots.
/// </summary>
public sealed class SnapshotDiffService
{
    private const int DefaultMaxDepth = 4;
    private const long DefaultMinDirBytes = 512L * 1024; // 512 KB (tests can pass 0)

    private readonly AppDataStore _store;
    private readonly SpaceScannerService _scanner;

    public SnapshotDiffService(AppDataStore store, SpaceScannerService scanner)
    {
        _store = store;
        _scanner = scanner;
    }

    public List<SnapshotMetadata> ListSnapshots() => _store.LoadSnapshotIndex();

    public void DeleteSnapshot(string snapshotId) => _store.DeleteSnapshot(snapshotId);

    public async Task<SnapshotMetadata> CaptureSnapshotAsync(
        string rootPath,
        string? label = null,
        int maxDepth = DefaultMaxDepth,
        long minDirBytes = DefaultMinDirBytes,
        IProgress<ScanProgressInfo>? progress = null,
        CancellationToken ct = default)
    {
        var scan = await _scanner.ScanAsync(rootPath, progress, ct);
        return SaveFromScanResult(scan, label, maxDepth, minDirBytes);
    }

    public SnapshotMetadata SaveFromScanResult(
        ScanResult scan,
        string? label = null,
        int maxDepth = DefaultMaxDepth,
        long minDirBytes = DefaultMinDirBytes)
    {
        var dirs = new List<SnapshotDirectoryEntry>();

        void Collect(ScanNode node, int depth)
        {
            if (!node.IsDirectory) return;
            if (depth > 0 && node.SizeBytes >= minDirBytes)
            {
                dirs.Add(new SnapshotDirectoryEntry
                {
                    Path = node.FullPath,
                    SizeBytes = node.SizeBytes,
                    FileCount = node.FileCount,
                    Depth = depth
                });
            }

            if (depth >= maxDepth) return;
            foreach (var child in node.Children)
            {
                if (child.IsDirectory)
                    Collect(child, depth + 1);
            }
        }

        Collect(scan.Root, 0);

        var id = $"{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..4]}";
        var meta = new SnapshotMetadata
        {
            Id = id,
            Label = string.IsNullOrWhiteSpace(label) ? $"{scan.Root.FullPath} ({DateTime.Now:MM-dd HH:mm})" : label.Trim(),
            RootPath = scan.Root.FullPath,
            CreatedAt = DateTime.Now,
            TotalBytes = scan.Root.SizeBytes,
            TotalFiles = scan.TotalFiles,
            TrackedDirectories = dirs.Count
        };

        _store.SaveSnapshotPayload(new SnapshotPayload
        {
            Metadata = meta,
            Directories = dirs
        });

        return meta;
    }

    public SnapshotDiffResult CompareSnapshots(string beforeSnapshotId, string afterSnapshotId, long minDeltaAbsBytes = 0)
    {
        if (string.Equals(beforeSnapshotId, afterSnapshotId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("基准快照（旧）与对比快照（新）不能相同，请选择两份不同的快照。");

        var before = _store.LoadSnapshotPayload(beforeSnapshotId)
            ?? throw new InvalidOperationException("找不到基准快照（旧）");
        var after = _store.LoadSnapshotPayload(afterSnapshotId)
            ?? throw new InvalidOperationException("找不到对比快照（新）");

        var beforeRoot = PathGuard.Normalize(before.Metadata.RootPath);
        var afterRoot = PathGuard.Normalize(after.Metadata.RootPath);
        if (!string.Equals(beforeRoot, afterRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"两份快照的根目录不一致，无法对比：\n基准快照：{before.Metadata.RootPath}\n对比快照：{after.Metadata.RootPath}");
        }

        var beforeMap = before.Directories.ToDictionary(d => d.Path, d => d.SizeBytes, StringComparer.OrdinalIgnoreCase);
        var afterMap = after.Directories.ToDictionary(d => d.Path, d => d.SizeBytes, StringComparer.OrdinalIgnoreCase);

        var allPaths = new HashSet<string>(beforeMap.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var k in afterMap.Keys) allPaths.Add(k);

        var items = new List<SnapshotDiffItem>();
        foreach (var path in allPaths)
        {
            beforeMap.TryGetValue(path, out var bSize);
            afterMap.TryGetValue(path, out var aSize);
            var delta = aSize - bSize;
            if (Math.Abs(delta) < minDeltaAbsBytes || delta == 0) continue;

            items.Add(new SnapshotDiffItem
            {
                Path = path,
                BeforeBytes = bSize,
                AfterBytes = aSize
            });
        }

        return new SnapshotDiffResult
        {
            Before = before.Metadata,
            After = after.Metadata,
            Items = items.OrderByDescending(i => i.DeltaBytes).ToList()
        };
    }
}
