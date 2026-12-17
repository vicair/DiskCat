using System.Buffers;
using DiskCat.Core.Models;
using DiskCat.Core.Security;
using DiskCat.Core.Storage;

namespace DiskCat.Core.Services;

/// <summary>
/// Quarantine-first safety engine: moves files/folders into a managed vault with metadata,
/// supports 1-click restore to original path, and manual permanent purge.
/// </summary>
public sealed class QuarantineService
{
    private readonly AppDataStore _store;

    public QuarantineService(AppDataStore store)
    {
        _store = store;
    }

    public List<QuarantineEntry> GetAllEntries()
    {
        return _store.LoadQuarantineEntries()
            .OrderByDescending(e => e.QuarantinedAt)
            .ToList();
    }

    public long GetTotalQuarantinedBytes()
    {
        return _store.LoadQuarantineEntries().Sum(e => e.SizeBytes);
    }

    public QuarantineEntry? MoveToQuarantine(
        string sourcePath,
        string sourceModule,
        string reason,
        out string? errorMessage,
        bool bypassNonSystemChecks = false,
        CancellationToken ct = default)
        => MoveToQuarantineCore(sourcePath, sourceModule, reason, out errorMessage, bypassNonSystemChecks, forceCrossVolume: false, precomputedSizeBytes: null, sharedBatchFolders: null, deferredEntries: null, deferredAudits: null, ct: ct);

    /// <summary>
    /// Fast O(1) same-volume atomic directory swap for CleanContentsOnly cache directories (e.g. Chrome Cache_Data
    /// with tens of thousands of tiny files): atomically moves the entire directory into Quarantine in 1 NTFS MFT
    /// operation (&lt;1ms, zero file-data copy), then immediately recreates an empty placeholder at the original path.
    /// Returns null (without touching any files) if locked, cross-volume, or OS-managed (e.g. Windows / %TEMP%),
    /// allowing the caller to seamlessly fall back to per-entry batch quarantine.
    /// </summary>
    public QuarantineEntry? TryAtomicQuarantineContentsOfDirectory(
        string directoryPath,
        string sourceModule,
        string reason,
        long? precomputedSizeBytes,
        out string? errorMessage)
        => TryAtomicQuarantineContentsOfDirectory(directoryPath, sourceModule, reason, precomputedSizeBytes,
            null, default, out _, out errorMessage);

    internal QuarantineEntry? TryAtomicQuarantineContentsOfDirectory(
        string directoryPath, string sourceModule, string reason, long? precomputedSizeBytes,
        Func<string, bool>? excluded, CancellationToken ct, out bool allowFallback, out string? errorMessage)
    {
        allowFallback = true;
        errorMessage = null;
        if (directoryPath != Environment.ExpandEnvironmentVariables(directoryPath)) return null;
        var normDir = PathGuard.Normalize(directoryPath);

        if (PathGuard.IsHardProtected(normDir, out var protectReason))
        {
            errorMessage = $"安全护栏拦截: {protectReason}";
            return null;
        }

        // Never swap-and-recreate Windows system folders or %TEMP% root (preserves OS-managed ACLs)
        var winDir = PathGuard.Normalize(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        var userTemp = PathGuard.Normalize(Path.GetTempPath());
        if ((!string.IsNullOrEmpty(winDir) && PathGuard.IsSubPathOrEqual(normDir, winDir)) ||
            (!string.IsNullOrEmpty(userTemp) && string.Equals(normDir, userTemp, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        if (PathGuard.FindUnsafeEntry(normDir, _store.BaseDirectory, ct, excluded) is not null || !Directory.Exists(normDir))
            return null;

        var volumeRoot = Path.GetPathRoot(normDir) ?? "C:\\";
        var vaultRoot = ResolveVaultRootForVolume(volumeRoot);
        if (!string.Equals(Path.GetPathRoot(normDir), Path.GetPathRoot(vaultRoot), StringComparison.OrdinalIgnoreCase))
            return null;

        string? itemFolder = null;
        string? unregisteredCopy = null;
        (uint Volume, ulong Index)? placeholder = null;
        try
        {
            long sizeBytes = precomputedSizeBytes ?? CalculateDirectorySizeSafe(normDir);
            var entryId = $"{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}";
            itemFolder = Path.Combine(vaultRoot, entryId);
            Directory.CreateDirectory(itemFolder);

            var leafName = Path.GetFileName(normDir.TrimEnd('\\'));
            if (string.IsNullOrWhiteSpace(leafName)) leafName = "cache";
            var destPath = Path.Combine(itemFolder, leafName);

            Directory.Move(normDir, destPath);
            // After the rename a failure is transactional. Do not retry the same data as a loose batch.
            allowFallback = false;
            unregisteredCopy = destPath;
            Win32Native.CreateNewDirectory(normDir);
            placeholder = Win32Native.DirectoryIdentity(normDir);

            var entry = new QuarantineEntry
            {
                Id = entryId,
                OriginalPath = normDir,
                QuarantinePath = destPath,
                DisplayName = leafName,
                IsDirectory = true,
                SizeBytes = sizeBytes,
                SourceModule = sourceModule,
                Reason = $"{reason}（整目录极速隔离）",
                QuarantinedAt = DateTime.Now,
                RetentionDays = 7,
                VolumeRoot = volumeRoot
            };

            _store.UpdateQuarantineEntries(entries => entries.Add(entry));
            unregisteredCopy = null;

            _store.AppendAuditLog(new AuditLogEntry
            {
                Action = "Quarantine",
                Module = sourceModule,
                TargetPath = normDir,
                SizeBytes = sizeBytes,
                Result = "Success",
                Detail = $"整目录原子移入隔离区并原位重建空目录 ({entryId}): {reason}"
            });

            return entry;
        }
        catch (Exception ex)
        {
            // A failed manifest write must never cause recursive cleanup of the only copy.
            errorMessage = ex.Message;
            if (unregisteredCopy is not null)
            {
                try
                {
                    if (placeholder.HasValue && PathGuard.HasSafeChain(normDir) && Win32Native.DirectoryIdentity(normDir) == placeholder)
                        Directory.Delete(normDir, recursive: false);
                    Directory.Move(unregisteredCopy, normDir);
                }
                catch
                {
                    errorMessage += $"，原内容已保留在 {unregisteredCopy}";
                }
            }
            if (itemFolder is not null)
            {
                try { Directory.Delete(itemFolder, recursive: false); } catch { }
            }
            return null;
        }
    }

    internal QuarantineEntry? MoveToQuarantineCore(
        string sourcePath,
        string sourceModule,
        string reason,
        out string? errorMessage,
        bool bypassNonSystemChecks,
        bool forceCrossVolume,
        long? precomputedSizeBytes = null,
        Dictionary<string, string>? sharedBatchFolders = null,
        List<QuarantineEntry>? deferredEntries = null,
        List<AuditLogEntry>? deferredAudits = null,
        CancellationToken ct = default,
        TempFileStamp? verifiedTemp = null)
    {
        errorMessage = null;
        if (sourcePath != Environment.ExpandEnvironmentVariables(sourcePath))
        {
            errorMessage = "安全护栏拦截：隔离路径不能二次展开环境变量";
            return null;
        }
        var normSource = PathGuard.Normalize(sourcePath);

        if (PathGuard.IsHardProtected(normSource, out var protectReason))
        {
            errorMessage = $"安全护栏拦截: {protectReason}";
            return null;
        }

        if (PathGuard.IsProtectedCacheRootSelf(normSource, out var cacheRootReason))
        {
            errorMessage = $"安全护栏拦截: {cacheRootReason}";
            return null;
        }

        // The legacy bypass flag cannot override data protection, including in a mover backup.
        if (verifiedTemp is null
            ? PathGuard.FindUnsafeEntry(normSource, _store.BaseDirectory, ct) is not null
            : !PathGuard.IsWeChatTemp(normSource) || PathGuard.IsProtectedChatData(normSource) ||
              PathGuard.IsPrivatePath(normSource, _store.BaseDirectory) || !PathGuard.HasSafeChain(normSource, directory: false))
        {
            errorMessage = "安全护栏拦截：包含受保护数据、链接或无法读取的路径";
            return null;
        }

        bool isDir = Directory.Exists(normSource);
        bool isFile = !isDir && File.Exists(normSource);
        if (!isDir && !isFile)
        {
            errorMessage = "文件或目录不存在";
            return null;
        }

        string? itemFolder = null;
        string? destPath = null;
        string? stagedSource = null;
        bool ownsItemFolder = true;
        bool preserveVaultBackup = false;
        try
        {
            ct.ThrowIfCancellationRequested();

            var volumeRoot = Path.GetPathRoot(normSource) ?? "C:\\";
            var entryId = $"{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}";
            var vaultRoot = ResolveVaultRootForVolume(volumeRoot);
            var leafName = Path.GetFileName(normSource.TrimEnd('\\'));
            if (string.IsNullOrWhiteSpace(leafName)) leafName = "item";

            if (sharedBatchFolders is not null)
            {
                ownsItemFolder = false;
                if (!sharedBatchFolders.TryGetValue(vaultRoot, out itemFolder))
                {
                    itemFolder = Path.Combine(vaultRoot, $"batch_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}");
                    Directory.CreateDirectory(itemFolder);
                    sharedBatchFolders[vaultRoot] = itemFolder;
                }
                destPath = ResolveUniqueBatchDestPath(itemFolder, leafName);
            }
            else
            {
                itemFolder = Path.Combine(vaultRoot, entryId);
                destPath = Path.Combine(itemFolder, leafName);
            }

            var sameVolume = !forceCrossVolume && string.Equals(
                Path.GetPathRoot(normSource),
                Path.GetPathRoot(destPath),
                StringComparison.OrdinalIgnoreCase);

            long sizeBytes;
            string? partialDeleteWarning = null;

            if (verifiedTemp is { } stamp)
            {
                if (!sameVolume || isDir) throw new IOException("无法在同卷安全隔离临时文件");
                if (ownsItemFolder) Directory.CreateDirectory(itemFolder);
                if (Win32Native.CheckChatTemp(normSource, stamp, destPath) is null)
                    throw new IOException("临时文件已变化、被占用或无法确认归属");
                preserveVaultBackup = true;
                sizeBytes = stamp.Size;
            }
            else if (sameVolume)
            {
                sizeBytes = precomputedSizeBytes ?? (isDir
                    ? CalculateDirectorySizeSafe(normSource)
                    : new FileInfo(normSource).Length);

                if (ownsItemFolder)
                    Directory.CreateDirectory(itemFolder);
                if (isDir) Directory.Move(normSource, destPath);
                else File.Move(normSource, destPath);
                preserveVaultBackup = true;
            }
            else
            {
                // Cross-volume safe transaction:
                // 1) Atomic same-volume staging rename probe FIRST: if ANY file is locked by another process,
                //    Windows rejects the rename atomically with 0 files touched and 0 data loss.
                var probePath = $"{normSource}.diskcat_qstage_{Guid.NewGuid().ToString("N")[..8]}";
                if (isDir) Directory.Move(normSource, probePath);
                else File.Move(normSource, probePath);
                stagedSource = probePath;

                // 2) Measure, copy (cancellable 1MB chunked copy), and verify count & bytes from staged snapshot
                var (stagedBytes, expectedFileCount) = isDir
                    ? CalculateDirectoryStatsSafe(stagedSource)
                    : (new FileInfo(stagedSource).Length, 1);
                sizeBytes = stagedBytes;

                if (ownsItemFolder)
                    Directory.CreateDirectory(itemFolder);
                if (isDir)
                {
                    CopyDirectorySafe(stagedSource, destPath, ct);
                    var (copiedBytes, copiedFiles) = CalculateDirectoryStatsSafe(destPath);
                    if (copiedFiles != expectedFileCount || copiedBytes != stagedBytes)
                    {
                        throw new IOException(
                            $"跨盘复制校验不一致（源 {expectedFileCount} 文件 / {stagedBytes} 字节，副本 {copiedFiles} 文件 / {copiedBytes} 字节），已还原源目录并清理副本。");
                    }
                }
                else
                {
                    CopyFileCancellable(stagedSource, destPath, ct);
                    var copiedLen = new FileInfo(destPath).Length;
                    if (copiedLen != stagedBytes)
                    {
                        throw new IOException(
                            $"跨盘复制校验不一致（源 {stagedBytes} 字节，副本 {copiedLen} 字节），已还原源文件并清理副本。");
                    }
                }

                // 3) Verified complete backup now exists in vault!
                //    NEVER delete it from this point forward, even if deleting stagedSource fails midway.
                preserveVaultBackup = true;

                try
                {
                    if (isDir) SafeDeleteDirectoryNoFollow(stagedSource);
                    else ClearReadOnlyAndDeleteFile(stagedSource);
                    stagedSource = null;
                }
                catch (Exception delEx)
                {
                    // Keep verified backup safely registered in Quarantine AND warn clearly about residual stagedSource.
                    partialDeleteWarning =
                        $"完整副本已校验并安全存入隔离区（{entryId}），但清理源盘暂存路径失败（残留：{stagedSource}，原因：{delEx.Message}），请稍后手动删除该残留暂存项。";
                }
            }

            var entry = new QuarantineEntry
            {
                Id = entryId,
                OriginalPath = normSource,
                QuarantinePath = destPath,
                DisplayName = leafName,
                IsDirectory = isDir,
                SizeBytes = sizeBytes,
                SourceModule = sourceModule,
                Reason = reason,
                QuarantinedAt = DateTime.Now,
                RetentionDays = 7,
                VolumeRoot = volumeRoot
            };

            if (deferredEntries is not null)
            {
                deferredEntries.Add(entry);
            }
            else
            {
                _store.UpdateQuarantineEntries(entries => entries.Add(entry));
            }

            var audit = new AuditLogEntry
            {
                Action = "Quarantine",
                Module = sourceModule,
                TargetPath = normSource,
                SizeBytes = sizeBytes,
                Result = partialDeleteWarning is null ? "Success" : "Warning",
                Detail = partialDeleteWarning ?? $"移入隔离区 ({entryId}): {reason}"
            };

            if (deferredAudits is not null)
                deferredAudits.Add(audit);
            else
                _store.AppendAuditLog(audit);

            if (partialDeleteWarning is not null)
            {
                errorMessage = partialDeleteWarning;
                return null;
            }

            return entry;
        }
        catch (OperationCanceledException)
        {
            CleanupUnverifiedAttempt(preserveVaultBackup, stagedSource, normSource, isDir, ownsItemFolder, itemFolder, destPath);
            throw;
        }
        catch (Exception ex)
        {
            CleanupUnverifiedAttempt(preserveVaultBackup, stagedSource, normSource, isDir, ownsItemFolder, itemFolder, destPath);

            errorMessage = $"移入隔离区失败（可能被进程占用或无权限）: {ex.Message}";
            var skipAudit = new AuditLogEntry
            {
                Action = "Quarantine",
                Module = sourceModule,
                TargetPath = normSource,
                Result = "Skipped",
                Detail = ex.Message
            };

            if (deferredAudits is not null)
                deferredAudits.Add(skipAudit);
            else
                _store.AppendAuditLog(skipAudit);
            return null;
        }
    }

    private static void CleanupUnverifiedAttempt(
        bool preserveVaultBackup,
        string? stagedSource,
        string normSource,
        bool isDir,
        bool ownsItemFolder,
        string? itemFolder,
        string? destPath)
    {
        if (preserveVaultBackup) return;

        if (!string.IsNullOrEmpty(stagedSource))
        {
            try
            {
                if (isDir && Directory.Exists(stagedSource) && !Directory.Exists(normSource))
                    Directory.Move(stagedSource, normSource);
                else if (!isDir && File.Exists(stagedSource) && !File.Exists(normSource))
                    File.Move(stagedSource, normSource);
            }
            catch
            {
                // best-effort restore of staging rename
            }
        }

        if (ownsItemFolder)
        {
            if (!string.IsNullOrEmpty(itemFolder))
                TryCleanupFolderNoThrow(itemFolder);
        }
        else if (!string.IsNullOrEmpty(destPath))
        {
            try
            {
                if (isDir && Directory.Exists(destPath))
                    SafeDeleteDirectoryNoFollow(destPath);
                else if (!isDir && File.Exists(destPath))
                    ClearReadOnlyAndDeleteFile(destPath);
            }
            catch
            {
                // best-effort cleanup of single failed item inside shared batch folder
            }
        }
    }

    private static string ResolveUniqueBatchDestPath(string batchFolder, string leafName)
    {
        var candidate = Path.Combine(batchFolder, leafName);
        if (!Path.Exists(candidate))
            return candidate;

        var ext = Path.GetExtension(leafName);
        var stem = Path.GetFileNameWithoutExtension(leafName);
        for (int i = 2; i < 100_000; i++)
        {
            var next = Path.Combine(batchFolder, $"{stem}_{i}{ext}");
            if (!Path.Exists(next))
                return next;
        }
        return Path.Combine(batchFolder, $"{stem}_{Guid.NewGuid().ToString("N")[..6]}{ext}");
    }

    public OperationSummary MoveBatchToQuarantine(
        IEnumerable<string> paths,
        string sourceModule,
        string reason,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        return MoveBatchCore(paths, sourceModule, reason, progress, ct, null);
    }

    internal OperationSummary MoveBatchCore(IEnumerable<string> paths, string sourceModule, string reason,
        IProgress<string>? progress, CancellationToken ct, Dictionary<string, TempFileStamp>? verifiedFiles)
    {
        var pathList = paths as IList<string> ?? paths.ToList();
        var summary = new OperationSummary();
        if (pathList.Count == 0) return summary;

        const int flushBatchThreshold = 200;
        const long flushIntervalMs = 1000;

        var sharedBatchFolders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pendingEntries = new List<QuarantineEntry>(Math.Min(pathList.Count, flushBatchThreshold));
        var pendingAudits = new List<AuditLogEntry>(Math.Min(pathList.Count, flushBatchThreshold));
        long lastFlushTick = Environment.TickCount64;
        long lastProgressTick = 0;

        void FlushPending()
        {
            if (pendingEntries.Count > 0)
            {
                var batchToAdd = pendingEntries.ToList();
                _store.UpdateQuarantineEntries(all => all.AddRange(batchToAdd));
                pendingEntries.Clear();
            }

            if (pendingAudits.Count > 0)
            {
                _store.AppendAuditLogs(pendingAudits);
                pendingAudits.Clear();
            }

            lastFlushTick = Environment.TickCount64;
        }

        int processed = 0;
        try
        {
            foreach (var path in pathList)
            {
                if (ct.IsCancellationRequested)
                {
                    summary.WasCancelled = true;
                    summary.RemainingCount = Math.Max(0, pathList.Count - processed);
                    break;
                }

                long now = Environment.TickCount64;
                if (progress is not null && (processed == 0 || processed == pathList.Count - 1 || now - lastProgressTick >= 80))
                {
                    lastProgressTick = now;
                    progress.Report($"正在移入隔离区 ({processed + 1}/{pathList.Count})：{Path.GetFileName(path)}");
                }

                QuarantineEntry? entry;
                string? err;
                try
                {
                    entry = MoveToQuarantineCore(
                        path,
                        sourceModule,
                        reason,
                        out err,
                        bypassNonSystemChecks: false,
                        forceCrossVolume: false,
                        precomputedSizeBytes: null,
                        sharedBatchFolders: sharedBatchFolders,
                        deferredEntries: pendingEntries,
                        deferredAudits: pendingAudits,
                        ct: ct,
                        verifiedTemp: verifiedFiles is not null && verifiedFiles.TryGetValue(path, out var stamp) ? stamp : null);
                }
                catch (OperationCanceledException)
                {
                    summary.WasCancelled = true;
                    summary.RemainingCount = Math.Max(0, pathList.Count - processed);
                    break;
                }

                processed++;
                if (entry is not null)
                {
                    summary.SucceededCount++;
                    summary.AffectedBytes += entry.SizeBytes;
                    summary.SucceededPaths.Add(path);
                }
                else
                {
                    summary.SkippedCount++;
                    summary.Failures.Add(new OperationItemFailure { Path = path, Reason = err ?? "未知原因" });
                }

                if (pendingEntries.Count >= flushBatchThreshold ||
                    pendingAudits.Count >= flushBatchThreshold ||
                    (Environment.TickCount64 - lastFlushTick) >= flushIntervalMs)
                {
                    FlushPending();
                }
            }
        }
        finally
        {
            // Always persist everything already moved so cancel/error never leaves untracked files in vault!
            FlushPending();

            // Remove any shared batch folder that ended up empty (e.g. every item was skipped/locked)
            foreach (var folder in sharedBatchFolders.Values)
            {
                try
                {
                    if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                        Directory.Delete(folder, false);
                }
                catch { }
            }
        }

        return summary;
    }

    public OperationSummary RestoreEntries(
        IEnumerable<string> entryIds,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
        => RestoreEntriesCore(entryIds, forceCrossVolume: false, progress, ct);

    internal OperationSummary RestoreEntriesCore(
        IEnumerable<string> entryIds,
        bool forceCrossVolume,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var summary = new OperationSummary();
        var idSet = new HashSet<string>(entryIds, StringComparer.OrdinalIgnoreCase);
        var targets = _store.LoadQuarantineEntries()
            .Where(e => idSet.Contains(e.Id))
            .ToList();
        var removedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pendingAudits = new List<AuditLogEntry>();
        int totalTargets = targets.Count;
        long lastProgressTick = 0;

        try
        {
            for (int i = 0; i < targets.Count; i++)
            {
                var entry = targets[i];

                if (ct.IsCancellationRequested)
                {
                    summary.WasCancelled = true;
                    summary.RemainingCount = targets.Count - i;
                    break;
                }

                int handledTargets = i + 1;
                long now = Environment.TickCount64;
                if (progress is not null && (handledTargets == 1 || handledTargets == totalTargets || now - lastProgressTick >= 80))
                {
                    lastProgressTick = now;
                    progress.Report($"正在还原 ({handledTargets}/{totalTargets})：{entry.DisplayName}");
                }

                string? partialRestoreTarget = null;
                try
                {
                    bool existsInVault = entry.IsDirectory
                        ? Directory.Exists(entry.QuarantinePath)
                        : File.Exists(entry.QuarantinePath);

                    if (!existsInVault)
                    {
                        removedIds.Add(entry.Id);
                        summary.SkippedCount++;
                        summary.Failures.Add(new OperationItemFailure
                        {
                            Path = entry.OriginalPath,
                            Reason = "隔离区中找不到实体文件（可能已被外部删除），已清理无效记录"
                        });
                        continue;
                    }

                    var parentDir = Path.GetDirectoryName(entry.OriginalPath);
                    if (!string.IsNullOrEmpty(parentDir))
                        Directory.CreateDirectory(parentDir);

                    // If an empty recreated placeholder directory exists from atomic dir-swap, remove it so we restore in-place
                    if (entry.IsDirectory &&
                        Directory.Exists(entry.OriginalPath) &&
                        !Win32Native.IsReparsePoint(entry.OriginalPath) &&
                        !Directory.EnumerateFileSystemEntries(entry.OriginalPath).Any())
                    {
                        try { Directory.Delete(entry.OriginalPath, false); } catch { }
                    }

                    // Avoid overwriting if a file/folder already exists at original path (millisecond + sequence collision guard)
                    var targetPath = ResolveNonConflictingRestorePath(entry.OriginalPath, entry.IsDirectory);

                    bool sameVol = !forceCrossVolume && string.Equals(
                        Path.GetPathRoot(entry.QuarantinePath),
                        Path.GetPathRoot(targetPath),
                        StringComparison.OrdinalIgnoreCase);

                    if (sameVol)
                    {
                        if (entry.IsDirectory) Directory.Move(entry.QuarantinePath, targetPath);
                        else File.Move(entry.QuarantinePath, targetPath);
                    }
                    else
                    {
                        partialRestoreTarget = targetPath;
                        if (entry.IsDirectory)
                        {
                            CopyDirectorySafe(entry.QuarantinePath, targetPath, ct);
                            partialRestoreTarget = null;
                            SafeDeleteDirectoryNoFollow(entry.QuarantinePath);
                        }
                        else
                        {
                            CopyFileCancellable(entry.QuarantinePath, targetPath, ct);
                            partialRestoreTarget = null;
                            ClearReadOnlyAndDeleteFile(entry.QuarantinePath);
                        }
                    }

                    CleanupEmptyEntryContainer(entry.QuarantinePath);

                    removedIds.Add(entry.Id);
                    summary.SucceededCount++;
                    summary.AffectedBytes += entry.SizeBytes;
                    summary.SucceededPaths.Add(targetPath);
                    pendingAudits.Add(new AuditLogEntry
                    {
                        Action = "Restore",
                        Module = "Quarantine",
                        TargetPath = targetPath,
                        SizeBytes = entry.SizeBytes,
                        Result = "Success",
                        Detail = $"从隔离区还原 ({entry.Id})"
                    });
                }
                catch (OperationCanceledException)
                {
                    TryCleanupPartialRestoreTarget(partialRestoreTarget, entry.IsDirectory);
                    summary.WasCancelled = true;
                    summary.RemainingCount = targets.Count - i;
                    break;
                }
                catch (Exception ex)
                {
                    TryCleanupPartialRestoreTarget(partialRestoreTarget, entry.IsDirectory);
                    summary.SkippedCount++;
                    summary.Failures.Add(new OperationItemFailure
                    {
                        Path = entry.OriginalPath,
                        Reason = $"还原失败: {ex.Message}"
                    });
                }
            }
        }
        finally
        {
            if (removedIds.Count > 0)
            {
                _store.UpdateQuarantineEntries(entries =>
                    entries.RemoveAll(e => removedIds.Contains(e.Id)));
            }
            if (pendingAudits.Count > 0)
                _store.AppendAuditLogs(pendingAudits);
        }

        return summary;
    }

    private static void TryCleanupPartialRestoreTarget(string? partialRestoreTarget, bool isDirectory)
    {
        if (string.IsNullOrEmpty(partialRestoreTarget)) return;
        try
        {
            if (isDirectory && Directory.Exists(partialRestoreTarget))
                SafeDeleteDirectoryNoFollow(partialRestoreTarget);
            else if (!isDirectory && File.Exists(partialRestoreTarget))
                ClearReadOnlyAndDeleteFile(partialRestoreTarget);
        }
        catch
        {
            // best-effort cleanup of incomplete cross-volume restore target
        }
    }

    public OperationSummary PurgeEntries(
        IEnumerable<string> entryIds,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var summary = new OperationSummary();
        var idSet = new HashSet<string>(entryIds, StringComparer.OrdinalIgnoreCase);
        var targets = _store.LoadQuarantineEntries()
            .Where(e => idSet.Contains(e.Id))
            .ToList();
        var removedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pendingAudits = new List<AuditLogEntry>();
        long batchFreedBytes = 0;
        int totalTargets = targets.Count;
        long lastProgressTick = 0;

        try
        {
            for (int i = 0; i < targets.Count; i++)
            {
                var entry = targets[i];

                if (ct.IsCancellationRequested)
                {
                    summary.WasCancelled = true;
                    summary.RemainingCount = targets.Count - i;
                    break;
                }

                int handledTargets = i + 1;
                long now = Environment.TickCount64;
                if (progress is not null && (handledTargets == 1 || handledTargets == totalTargets || now - lastProgressTick >= 80))
                {
                    lastProgressTick = now;
                    progress.Report($"正在彻底释放 ({handledTargets}/{totalTargets})：{entry.DisplayName}");
                }

                try
                {
                    if (entry.IsDirectory && Directory.Exists(entry.QuarantinePath))
                    {
                        SafeDeleteDirectoryNoFollow(entry.QuarantinePath);
                    }
                    else if (!entry.IsDirectory && File.Exists(entry.QuarantinePath))
                    {
                        ClearReadOnlyAndDeleteFile(entry.QuarantinePath);
                    }

                    CleanupEmptyEntryContainer(entry.QuarantinePath);

                    removedIds.Add(entry.Id);
                    summary.SucceededCount++;
                    summary.AffectedBytes += entry.SizeBytes;
                    summary.SucceededPaths.Add(entry.OriginalPath);
                    batchFreedBytes += entry.SizeBytes;
                    pendingAudits.Add(new AuditLogEntry
                    {
                        Action = "Purge",
                        Module = "Quarantine",
                        TargetPath = entry.OriginalPath,
                        SizeBytes = entry.SizeBytes,
                        Result = "Success",
                        Detail = $"彻底清空隔离条目 ({entry.Id})，释放空间"
                    });
                }
                catch (Exception ex)
                {
                    summary.SkippedCount++;
                    summary.Failures.Add(new OperationItemFailure
                    {
                        Path = entry.OriginalPath,
                        Reason = $"彻底删除失败: {ex.Message}"
                    });
                }
            }
        }
        finally
        {
            if (removedIds.Count > 0)
            {
                _store.UpdateQuarantineEntries(entries =>
                    entries.RemoveAll(e => removedIds.Contains(e.Id)));
            }
            if (batchFreedBytes > 0)
                _store.RecordFreedSpace(batchFreedBytes);
            if (pendingAudits.Count > 0)
                _store.AppendAuditLogs(pendingAudits);
        }

        return summary;
    }

    public OperationSummary PurgeExpiredEntries(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var now = DateTime.Now;
        var expiredIds = GetAllEntries()
            .Where(e => (now - e.QuarantinedAt).TotalDays >= e.RetentionDays)
            .Select(e => e.Id)
            .ToList();
        return PurgeEntries(expiredIds, progress, ct);
    }

    private string ResolveVaultRootForVolume(string volumeRoot)
    {
        var defaultRootVol = Path.GetPathRoot(_store.DefaultQuarantineRoot);
        if (string.Equals(volumeRoot, defaultRootVol, StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(_store.DefaultQuarantineRoot);
            return _store.DefaultQuarantineRoot;
        }

        // For non-system volumes (D:\, E:\, F:\), keep a hidden same-volume vault so moves are instant!
        var sameVolVault = Path.Combine(volumeRoot, ".DiskCat_Quarantine");
        try
        {
            if (!Directory.Exists(sameVolVault))
            {
                var di = Directory.CreateDirectory(sameVolVault);
                di.Attributes |= FileAttributes.Hidden;
            }
            return sameVolVault;
        }
        catch
        {
            Directory.CreateDirectory(_store.DefaultQuarantineRoot);
            return _store.DefaultQuarantineRoot;
        }
    }

    private static string ResolveNonConflictingRestorePath(string originalPath, bool isDirectory)
    {
        if (!Path.Exists(originalPath))
            return originalPath;

        var parentDir = Path.GetDirectoryName(originalPath) ?? "";
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");

        for (int seq = 0; seq < 10_000; seq++)
        {
            var suffix = seq == 0 ? $"_restored_{stamp}" : $"_restored_{stamp}_{seq}";
            string candidate;
            if (isDirectory)
            {
                candidate = $"{originalPath}{suffix}";
            }
            else
            {
                var ext = Path.GetExtension(originalPath);
                var stem = Path.GetFileNameWithoutExtension(originalPath);
                candidate = Path.Combine(parentDir, $"{stem}{suffix}{ext}");
            }

            if (!Path.Exists(candidate))
                return candidate;
        }

        var guid = Guid.NewGuid().ToString("N")[..6];
        if (isDirectory)
            return $"{originalPath}_restored_{stamp}_{guid}";

        return Path.Combine(
            parentDir,
            $"{Path.GetFileNameWithoutExtension(originalPath)}_restored_{stamp}_{guid}{Path.GetExtension(originalPath)}");
    }

    private static void TryCleanupFolderNoThrow(string folderPath)
    {
        try
        {
            if (Directory.Exists(folderPath))
                SafeDeleteDirectoryNoFollow(folderPath);
        }
        catch
        {
            // best-effort cleanup
        }
    }

    private static void CleanupEmptyEntryContainer(string quarantineItemPath)
    {
        try
        {
            var container = Path.GetDirectoryName(quarantineItemPath);
            if (!string.IsNullOrEmpty(container) && Directory.Exists(container) && !Directory.EnumerateFileSystemEntries(container).Any())
                Directory.Delete(container, false);
        }
        catch
        {
            // ignore
        }
    }

    public static long CalculateDirectorySizeSafe(string dirPath)
        => CalculateDirectoryStatsSafe(dirPath).Bytes;

    public static (long Bytes, int FileCount) CalculateDirectoryStatsSafe(string dirPath)
    {
        long total = 0;
        int fileCount = 0;
        var stack = new Stack<string>();
        stack.Push(dirPath);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (Win32Native.IsReparsePoint(current)) continue;

            try
            {
                foreach (var file in Directory.EnumerateFiles(current))
                {
                    if (Win32Native.IsReparsePoint(file)) continue;
                    try
                    {
                        total += new FileInfo(file).Length;
                        fileCount++;
                    }
                    catch { }
                }
                foreach (var sub in Directory.EnumerateDirectories(current))
                {
                    if (!Win32Native.IsReparsePoint(sub))
                        stack.Push(sub);
                }
            }
            catch
            {
                // skip inaccessible subdirs
            }
        }
        return (total, fileCount);
    }

    public static void CopyDirectorySafe(string sourceDir, string destDir, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            ct.ThrowIfCancellationRequested();
            if (Win32Native.IsReparsePoint(file)) continue;
            var target = Path.Combine(destDir, Path.GetFileName(file));
            CopyFileCancellable(file, target, ct);
        }
        foreach (var sub in Directory.EnumerateDirectories(sourceDir))
        {
            ct.ThrowIfCancellationRequested();
            if (Win32Native.IsReparsePoint(sub)) continue;
            var target = Path.Combine(destDir, Path.GetFileName(sub));
            CopyDirectorySafe(sub, target, ct);
        }
    }

    private static void CopyFileCancellable(string sourceFile, string destFile, CancellationToken ct)
    {
        const int bufferSize = 1024 * 1024; // 1 MB chunks for fast IO & instant cancel responsiveness
        var buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
        try
        {
            using (var src = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.SequentialScan))
            using (var dst = new FileStream(destFile, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize))
            {
                int read;
                while ((read = src.Read(buffer, 0, bufferSize)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    dst.Write(buffer, 0, read);
                }
            }

            try
            {
                File.SetLastWriteTimeUtc(destFile, File.GetLastWriteTimeUtc(sourceFile));
            }
            catch { }
        }
        catch
        {
            try { if (File.Exists(destFile)) ClearReadOnlyAndDeleteFile(destFile); } catch { }
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Recursively deletes a directory while strictly refusing to follow any NTFS Junction or Symlink.
    /// </summary>
    public static void SafeDeleteDirectoryNoFollow(string dirPath)
    {
        if (!Directory.Exists(dirPath)) return;

        if (Win32Native.IsReparsePoint(dirPath))
        {
            Win32Native.DeleteJunctionStubOnly(dirPath);
            return;
        }

        foreach (var file in Directory.EnumerateFiles(dirPath))
        {
            ClearReadOnlyAndDeleteFile(file);
        }

        foreach (var sub in Directory.EnumerateDirectories(dirPath))
        {
            SafeDeleteDirectoryNoFollow(sub);
        }

        try
        {
            var attrs = File.GetAttributes(dirPath);
            if ((attrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(dirPath, attrs & ~FileAttributes.ReadOnly);
        }
        catch { }

        Directory.Delete(dirPath, recursive: false);
    }

    private static void ClearReadOnlyAndDeleteFile(string filePath)
    {
        try
        {
            var attrs = File.GetAttributes(filePath);
            if ((attrs & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0)
                File.SetAttributes(filePath, FileAttributes.Normal);
        }
        catch { }

        File.Delete(filePath);
    }
}
