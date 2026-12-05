using DiskCat.Core.Models;
using DiskCat.Core.Security;
using DiskCat.Core.Storage;

namespace DiskCat.Core.Services;

/// <summary>
/// 5-step transactional folder relocator using NTFS Directory Junctions, with Quarantine backup & 1-click Move Back.
/// </summary>
public sealed class JunctionMoverService
{
    private readonly AppDataStore _store;
    private readonly QuarantineService _quarantine;

    public JunctionMoverService(AppDataStore store, QuarantineService quarantine)
    {
        _store = store;
        _quarantine = quarantine;
    }

    public List<MovedJunctionEntry> GetManagedJunctions()
    {
        var list = _store.LoadMovedJunctions();
        foreach (var entry in list)
        {
            if (Win32Native.IsReparsePoint(entry.OriginalPath))
            {
                var target = Win32Native.GetJunctionTarget(entry.OriginalPath);
                entry.Status = !string.IsNullOrEmpty(target) && Directory.Exists(entry.TargetPath)
                    ? "正常联接中"
                    : "联接目标异常";
            }
            else if (Directory.Exists(entry.OriginalPath))
            {
                entry.Status = "原路径已非联接";
            }
            else
            {
                entry.Status = "原联接不存在";
            }
        }
        return list.OrderByDescending(x => x.MovedAt).ToList();
    }

    /// <summary>
    /// Finds large user/AppData folders on C: that are good candidates for lossless relocation.
    /// </summary>
    public Task<List<ScanNode>> ScanRelocationCandidatesAsync(long minSizeBytes = 100L * 1024 * 1024, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var candidates = new List<ScanNode>();
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            }
            .Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase);

            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var root in roots)
            {
                ct.ThrowIfCancellationRequested();
                IEnumerable<string> subDirs;
                try { subDirs = Directory.EnumerateDirectories(root); }
                catch { continue; }

                foreach (var dir in subDirs)
                {
                    ct.ThrowIfCancellationRequested();
                    var norm = PathGuard.Normalize(dir);
                    if (!visited.Add(norm)) continue;
                    if (!PathGuard.IsSafeToRelocate(norm, "Z:\\__probe__", _store.BaseDirectory, out _)) continue;
                    if (PathGuard.IsQuarantineOrInternalPath(norm, _store.BaseDirectory)) continue;

                    var (size, count) = MeasureDir(norm, ct);
                    if (size >= minSizeBytes)
                    {
                        candidates.Add(new ScanNode
                        {
                            Name = Path.GetFileName(norm),
                            FullPath = norm,
                            IsDirectory = true,
                            SizeBytes = size,
                            FileCount = count,
                            LastModified = Directory.GetLastWriteTime(norm)
                        });
                    }
                }
            }

            return candidates.OrderByDescending(c => c.SizeBytes).Take(60).ToList();
        }, ct);
    }

    public Task<MovedJunctionEntry> MoveWithJunctionAsync(
        string sourceDirectory,
        string targetParentDirectory,
        IProgress<MoverProgressInfo>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() => MoveInternal(sourceDirectory, targetParentDirectory, progress, ct), ct);
    }

    private MovedJunctionEntry MoveInternal(
        string sourceDirectory,
        string targetParentDirectory,
        IProgress<MoverProgressInfo>? progress,
        CancellationToken ct)
    {
        var normSource = PathGuard.Normalize(sourceDirectory);
        var normTargetParent = PathGuard.Normalize(targetParentDirectory);

        // === Step 1: Preflight ===
        progress?.Report(new MoverProgressInfo { StepIndex = 1, StepTitle = "步骤 1/5：安全与空间预检", Detail = normSource, Percent = 5 });

        if (!Directory.Exists(normSource))
            throw new DirectoryNotFoundException($"源目录不存在: {normSource}");

        if (!PathGuard.IsSafeToRelocate(normSource, normTargetParent, _store.BaseDirectory, out var guardReason))
            throw new InvalidOperationException($"安全护栏拦截: {guardReason}");

        var nestedSourceLink = FindFirstNestedReparsePoint(normSource, ct);
        if (nestedSourceLink is not null)
        {
            throw new InvalidOperationException(
                $"安全护栏拦截：源目录内部包含嵌套软链接或 NTFS Junction（{nestedSourceLink}）。为防止搬迁过程中静默丢失链接结构，已中止无损搬家，请先手动处理该嵌套链接。");
        }

        var leafName = Path.GetFileName(normSource);
        var finalTarget = Path.Combine(normTargetParent, leafName);
        if (Directory.Exists(finalTarget))
        {
            finalTarget = Path.Combine(normTargetParent, $"{leafName}_{DateTime.Now:yyyyMMdd_HHmmss}");
        }

        var (expectedBytes, expectedFiles) = MeasureDir(normSource, ct);
        Directory.CreateDirectory(normTargetParent);

        if (Win32Native.TryGetFreeDiskSpace(normTargetParent, out var targetFree, out _))
        {
            var required = expectedBytes + Math.Max(expectedBytes / 20, 64L * 1024 * 1024);
            if (targetFree < required)
                throw new IOException($"目标磁盘空间不足（需要约 {required / (1024.0 * 1024.0):F1} MB，可用 {targetFree / (1024.0 * 1024.0):F1} MB）");
        }

        // === Step 2: Copy & Verify ===
        progress?.Report(new MoverProgressInfo { StepIndex = 2, StepTitle = "步骤 2/5：完整复制并校验数据", Detail = $"目标: {finalTarget}", Percent = 15 });

        long copiedBytes = 0;
        int copiedFiles = 0;
        try
        {
            CopyDirectoryWithProgress(normSource, finalTarget, expectedBytes, ref copiedBytes, ref copiedFiles, progress, ct);
        }
        catch
        {
            TryCleanupPartialTarget(finalTarget);
            throw;
        }

        if (copiedFiles != expectedFiles || copiedBytes != expectedBytes)
        {
            TryCleanupPartialTarget(finalTarget);
            throw new IOException($"复制校验不一致（预期 {expectedFiles} 文件 / {expectedBytes} 字节，实际 {copiedFiles} / {copiedBytes}），已自动回滚清理目标目录。");
        }

        // === Step 3: Atomic Rename Source to .moving_bak ===
        var backupPath = $"{normSource}.diskcat_moving_bak_{DateTime.Now:HHmmss}";
        progress?.Report(new MoverProgressInfo { StepIndex = 3, StepTitle = "步骤 3/5：安全重命名原目录（检测占用）", Detail = backupPath, Percent = 80 });

        try
        {
            Directory.Move(normSource, backupPath);
        }
        catch (Exception ex)
        {
            TryCleanupPartialTarget(finalTarget);
            throw new IOException($"原目录正被其他程序占用，无法重命名（请先关闭对应软件再重试）。已自动撤回复制的目标目录。详情: {ex.Message}", ex);
        }

        // === Step 4: Create NTFS Junction & Verify ===
        progress?.Report(new MoverProgressInfo { StepIndex = 4, StepTitle = "步骤 4/5：原位创建 NTFS Junction 联接", Detail = $"{normSource} -> {finalTarget}", Percent = 90 });

        try
        {
            Win32Native.CreateJunction(normSource, finalTarget);
            var resolved = Win32Native.GetJunctionTarget(normSource);
            if (string.IsNullOrEmpty(resolved) || !Directory.Exists(normSource))
                throw new IOException("联接点校验失败");
        }
        catch (Exception ex)
        {
            // Immediate atomic rollback!
            try
            {
                if (Win32Native.IsReparsePoint(normSource))
                    Win32Native.DeleteJunctionStubOnly(normSource);
                Directory.Move(backupPath, normSource);
            }
            catch { }
            TryCleanupPartialTarget(finalTarget);
            throw new IOException($"创建 NTFS 联接失败，已将原目录完整还原: {ex.Message}", ex);
        }

        // === Step 5: Archive Old Directory into Quarantine (Zero Hard Delete!) ===
        progress?.Report(new MoverProgressInfo { StepIndex = 5, StepTitle = "步骤 5/5：旧目录归档至隔离区并写入清单", Detail = backupPath, Percent = 96 });

        var qEntry = _quarantine.MoveToQuarantine(
            backupPath,
            "JunctionMover",
            $"无损搬家旧目录备份（原路径 {normSource} 已联接至 {finalTarget}）",
            out var qErr,
            bypassNonSystemChecks: true);

        bool archived = qEntry is not null;
        var junctionRecord = new MovedJunctionEntry
        {
            OriginalPath = normSource,
            TargetPath = finalTarget,
            SizeBytes = expectedBytes,
            FileCount = expectedFiles,
            MovedAt = DateTime.Now,
            BackupQuarantineId = qEntry?.Id,
            Status = "正常联接中",
            BackupArchiveWarning = archived ? null : (qErr ?? "旧备份目录未能自动移入隔离区"),
            ResidualBackupPath = archived ? null : backupPath
        };

        var records = _store.LoadMovedJunctions();
        records.Add(junctionRecord);
        _store.SaveMovedJunctions(records);

        _store.AppendAuditLog(new AuditLogEntry
        {
            Action = "JunctionMove",
            Module = "JunctionMover",
            TargetPath = $"{normSource} -> {finalTarget}",
            SizeBytes = expectedBytes,
            Result = archived ? "Success" : "Warning",
            Detail = archived
                ? $"搬家完成，旧备份已进入隔离区 ({qEntry!.Id})"
                : $"搬家已完成并建立联接，但旧备份归档至隔离区失败（原因: {qErr ?? "未知"}），残留路径: {backupPath}"
        });

        progress?.Report(new MoverProgressInfo
        {
            StepIndex = 5,
            StepTitle = archived ? "无损搬家完成" : "无损搬家完成（旧备份需手动处理）",
            Detail = archived ? "已在原位建立联接，旧备份位于隔离区" : $"联接已生效，但旧备份仍残留于: {backupPath}",
            Percent = 100
        });
        return junctionRecord;
    }

    public Task<MoveBackResult> MoveBackAsync(
        string junctionEntryId,
        IProgress<MoverProgressInfo>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var records = _store.LoadMovedJunctions();
            var entry = records.FirstOrDefault(r => string.Equals(r.Id, junctionEntryId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("找不到该搬家记录");

            progress?.Report(new MoverProgressInfo { StepIndex = 1, StepTitle = "步骤 1/4：检查联接状态与原盘空间", Detail = entry.OriginalPath, Percent = 10 });

            if (!Win32Native.IsReparsePoint(entry.OriginalPath))
                throw new InvalidOperationException($"原路径已不是 NTFS 联接点，无法自动搬回: {entry.OriginalPath}");

            if (!Directory.Exists(entry.TargetPath))
                throw new DirectoryNotFoundException($"目标盘目录不存在: {entry.TargetPath}");

            if (Win32Native.IsReparsePoint(entry.TargetPath))
            {
                throw new InvalidOperationException(
                    $"安全护栏拦截：目标盘目录本身已成为软链接或 NTFS Junction（{entry.TargetPath}），无法执行无损搬回。");
            }

            var nestedTargetLink = FindFirstNestedReparsePoint(entry.TargetPath, ct);
            if (nestedTargetLink is not null)
            {
                throw new InvalidOperationException(
                    $"安全护栏拦截：目标盘目录内部包含嵌套软链接或 NTFS Junction（{nestedTargetLink}）。为防止搬回过程中静默丢失链接结构，已中止搬回操作，请先手动处理该嵌套链接。");
            }

            var (expectedBytes, expectedFiles) = MeasureDir(entry.TargetPath, ct);
            var origParent = Path.GetDirectoryName(entry.OriginalPath) ?? throw new InvalidOperationException("无效原路径");
            if (Win32Native.TryGetFreeDiskSpace(origParent, out var freeSpace, out _))
            {
                if (freeSpace < expectedBytes + 64L * 1024 * 1024)
                    throw new IOException("原磁盘剩余空间不足，无法搬回");
            }

            var restoreTmp = $"{entry.OriginalPath}.diskcat_restore_{DateTime.Now:HHmmss}";
            progress?.Report(new MoverProgressInfo { StepIndex = 2, StepTitle = "步骤 2/4：复制数据回原盘并校验", Detail = restoreTmp, Percent = 25 });

            long copiedBytes = 0;
            int copiedFiles = 0;
            try
            {
                CopyDirectoryWithProgress(entry.TargetPath, restoreTmp, expectedBytes, ref copiedBytes, ref copiedFiles, progress, ct);
            }
            catch
            {
                TryCleanupPartialTarget(restoreTmp);
                throw;
            }

            if (copiedFiles != expectedFiles || copiedBytes != expectedBytes)
            {
                TryCleanupPartialTarget(restoreTmp);
                throw new IOException("搬回校验不一致，已自动取消并保留原联接");
            }

            progress?.Report(new MoverProgressInfo { StepIndex = 3, StepTitle = "步骤 3/4：拆除联接并恢复原目录", Detail = entry.OriginalPath, Percent = 85 });

            Win32Native.DeleteJunctionStubOnly(entry.OriginalPath);
            try
            {
                Directory.Move(restoreTmp, entry.OriginalPath);
            }
            catch (Exception ex)
            {
                // Re-create junction to keep system working if rename fails
                try { Win32Native.CreateJunction(entry.OriginalPath, entry.TargetPath); } catch { }
                TryCleanupPartialTarget(restoreTmp);
                throw new IOException($"恢复原目录名失败，已恢复联接保证软件可用: {ex.Message}", ex);
            }

            progress?.Report(new MoverProgressInfo { StepIndex = 4, StepTitle = "步骤 4/4：旧目标目录移入隔离区", Detail = entry.TargetPath, Percent = 95 });
            var qEntry = _quarantine.MoveToQuarantine(
                entry.TargetPath,
                "JunctionMover",
                $"搬回原位后的旧目标盘目录 ({entry.OriginalPath})",
                out var qErr,
                bypassNonSystemChecks: true);

            bool archived = qEntry is not null;

            records.RemoveAll(r => r.Id == entry.Id);
            _store.SaveMovedJunctions(records);

            _store.AppendAuditLog(new AuditLogEntry
            {
                Action = "JunctionMoveBack",
                Module = "JunctionMover",
                TargetPath = entry.OriginalPath,
                SizeBytes = expectedBytes,
                Result = archived ? "Success" : "Warning",
                Detail = archived
                    ? $"已从 {entry.TargetPath} 搬回原位，旧目标目录已归档至隔离区 ({qEntry!.Id})"
                    : $"已从 {entry.TargetPath} 搬回原位，但旧目标目录归档至隔离区失败（原因: {qErr ?? "未知"}），残留路径: {entry.TargetPath}"
            });

            progress?.Report(new MoverProgressInfo
            {
                StepIndex = 4,
                StepTitle = archived ? "已完整搬回原位" : "已搬回原位（旧目标目录需手动处理）",
                Detail = archived ? entry.OriginalPath : $"残留目录: {entry.TargetPath}",
                Percent = 100
            });

            return new MoveBackResult
            {
                OriginalPath = entry.OriginalPath,
                OldTargetPath = entry.TargetPath,
                BackupArchived = archived,
                BackupQuarantineId = qEntry?.Id,
                ArchiveWarning = archived ? null : (qErr ?? "旧目标目录未能自动移入隔离区")
            };
        }, ct);
    }

    /// <summary>
    /// Recursively checks whether any descendant file or subdirectory under rootDir is an NTFS ReparsePoint
    /// (directory junction, symlink, etc.). Returns the first offending path, or null if none exist.
    /// </summary>
    private static string? FindFirstNestedReparsePoint(string rootDir, CancellationToken ct)
    {
        var stack = new Stack<string>();
        stack.Push(rootDir);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = stack.Pop();

            foreach (var file in Directory.EnumerateFiles(current))
            {
                ct.ThrowIfCancellationRequested();
                if (Win32Native.IsReparsePoint(file))
                    return file;
            }

            foreach (var sub in Directory.EnumerateDirectories(current))
            {
                ct.ThrowIfCancellationRequested();
                if (Win32Native.IsReparsePoint(sub))
                    return sub;
                stack.Push(sub);
            }
        }

        return null;
    }

    private static (long bytes, int files) MeasureDir(string dirPath, CancellationToken ct)
    {
        long total = 0;
        int files = 0;
        var stack = new Stack<string>();
        stack.Push(dirPath);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = stack.Pop();
            if (Win32Native.IsReparsePoint(current)) continue;
            try
            {
                foreach (var f in Directory.EnumerateFiles(current))
                {
                    if (Win32Native.IsReparsePoint(f)) continue;
                    try
                    {
                        total += new FileInfo(f).Length;
                        files++;
                    }
                    catch { }
                }
                foreach (var sub in Directory.EnumerateDirectories(current))
                {
                    if (!Win32Native.IsReparsePoint(sub))
                        stack.Push(sub);
                }
            }
            catch { }
        }
        return (total, files);
    }

    private static void CopyDirectoryWithProgress(
        string sourceDir,
        string destDir,
        long expectedTotalBytes,
        ref long copiedBytes,
        ref int copiedFiles,
        IProgress<MoverProgressInfo>? progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(destDir);
        long lastTick = Environment.TickCount64;

        var stack = new Stack<(string Src, string Dst)>();
        stack.Push((sourceDir, destDir));

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (src, dst) = stack.Pop();
            Directory.CreateDirectory(dst);

            foreach (var file in Directory.EnumerateFiles(src))
            {
                ct.ThrowIfCancellationRequested();
                if (Win32Native.IsReparsePoint(file)) continue;
                var targetFile = Path.Combine(dst, Path.GetFileName(file));
                File.Copy(file, targetFile, overwrite: true);
                var len = new FileInfo(targetFile).Length;
                copiedBytes += len;
                copiedFiles++;

                var now = Environment.TickCount64;
                if (progress is not null && now - lastTick >= 120)
                {
                    lastTick = now;
                    double pct = expectedTotalBytes > 0
                        ? 15 + 60.0 * Math.Min(1.0, (double)copiedBytes / expectedTotalBytes)
                        : 50;
                    progress.Report(new MoverProgressInfo
                    {
                        StepIndex = 2,
                        StepTitle = "正在复制文件...",
                        Detail = Path.GetFileName(file),
                        Percent = pct
                    });
                }
            }

            foreach (var sub in Directory.EnumerateDirectories(src))
            {
                if (Win32Native.IsReparsePoint(sub)) continue;
                var targetSub = Path.Combine(dst, Path.GetFileName(sub));
                stack.Push((sub, targetSub));
            }
        }
    }

    private static void TryCleanupPartialTarget(string path)
    {
        try
        {
            if (Directory.Exists(path))
                QuarantineService.SafeDeleteDirectoryNoFollow(path);
        }
        catch { }
    }
}
