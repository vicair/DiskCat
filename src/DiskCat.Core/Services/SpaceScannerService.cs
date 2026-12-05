using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Enumeration;
using DiskCat.Core.Models;
using DiskCat.Core.Security;
using DiskCat.Core.Storage;

namespace DiskCat.Core.Services;

/// <summary>
/// High-performance multi-threaded directory scanner using .NET FileSystemEnumerator (Win32 native enumeration).
/// Strictly skips NTFS Reparse Points (Junctions/Symlinks) and DiskCat quarantine folders.
/// </summary>
public sealed class SpaceScannerService
{
    private const int MaxDirectFilesPerDirectory = 40;
    private const int MaxTopFiles = 200;
    private const int MaxTopDirectories = 200;

    private readonly AppDataStore _store;

    public SpaceScannerService(AppDataStore store)
    {
        _store = store;
    }

    public Task<ScanResult> ScanAsync(
        string rootPath,
        IProgress<ScanProgressInfo>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() => ScanInternal(rootPath, progress, ct), ct);
    }

    private ScanResult ScanInternal(string rootPath, IProgress<ScanProgressInfo>? progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var normRoot = PathGuard.Normalize(rootPath);
        if (!Directory.Exists(normRoot))
            throw new DirectoryNotFoundException($"扫描路径不存在: {normRoot}");

        int filesScanned = 0;
        int foldersScanned = 0;
        int skippedEntries = 0;
        long totalBytes = 0;
        long lastReportTick = Environment.TickCount64;

        var topFilesHeap = new PriorityQueue<ScanNode, long>();
        var topFilesLock = new object();
        var allDirsBag = new ConcurrentBag<ScanNode>();

        void ReportIfDue(string currentPath)
        {
            if (progress is null) return;
            var now = Environment.TickCount64;
            var prev = Interlocked.Read(ref lastReportTick);
            if (now - prev >= 100 && Interlocked.CompareExchange(ref lastReportTick, now, prev) == prev)
            {
                progress.Report(new ScanProgressInfo
                {
                    CurrentPath = currentPath,
                    FilesScanned = Volatile.Read(ref filesScanned),
                    FoldersScanned = Volatile.Read(ref foldersScanned),
                    TotalBytesScanned = Interlocked.Read(ref totalBytes),
                    SkippedCount = Volatile.Read(ref skippedEntries)
                });
            }
        }

        void ConsiderTopFile(ScanNode fileNode)
        {
            long length = fileNode.SizeBytes;
            if (length < 1024 * 64) return; // ignore tiny files for Top Files list
            lock (topFilesLock)
            {
                if (topFilesHeap.Count < MaxTopFiles)
                {
                    topFilesHeap.Enqueue(fileNode, length);
                }
                else if (topFilesHeap.TryPeek(out _, out var minLen) && length > minLen)
                {
                    topFilesHeap.DequeueEnqueue(fileNode, length);
                }
            }
        }

        ScanNode ScanDirectory(string dirPath, int depth)
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref foldersScanned);
            ReportIfDue(dirPath);

            var dirName = Path.GetFileName(dirPath.TrimEnd('\\'));
            if (string.IsNullOrEmpty(dirName)) dirName = dirPath;

            var node = new ScanNode
            {
                Name = dirName,
                FullPath = dirPath,
                IsDirectory = true,
                LastModified = DateTime.MinValue
            };

            var subDirs = new List<string>();
            var directFiles = new List<ScanNode>();
            long directFilesTotalBytes = 0;
            int directFileCount = 0;

            try
            {
                var options = new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    AttributesToSkip = 0, // inspect manually so we explicitly skip ReparsePoints cleanly
                    RecurseSubdirectories = false,
                    ReturnSpecialDirectories = false
                };

                using var enumerator = new FastEntryEnumerator(dirPath, options);
                while (enumerator.MoveNext())
                {
                    ct.ThrowIfCancellationRequested();
                    var entry = enumerator.Current;

                    // Strictly skip Reparse Points (Junctions/Symlinks) to prevent infinite loops & double-counting
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        Interlocked.Increment(ref skippedEntries);
                        continue;
                    }

                    if (PathGuard.IsQuarantineOrInternalPath(entry.FullPath, _store.BaseDirectory))
                    {
                        Interlocked.Increment(ref skippedEntries);
                        continue;
                    }

                    if (entry.IsDirectory)
                    {
                        subDirs.Add(entry.FullPath);
                    }
                    else
                    {
                        long len = Math.Max(0, entry.Length);
                        directFilesTotalBytes += len;
                        directFileCount++;
                        Interlocked.Increment(ref filesScanned);
                        Interlocked.Add(ref totalBytes, len);

                        if (entry.LastWriteTime > node.LastModified)
                            node.LastModified = entry.LastWriteTime;

                        var fileNode = new ScanNode
                        {
                            Name = entry.Name,
                            FullPath = entry.FullPath,
                            IsDirectory = false,
                            SizeBytes = len,
                            FileCount = 1,
                            LastModified = entry.LastWriteTime,
                            Parent = node
                        };
                        ConsiderTopFile(fileNode);
                        directFiles.Add(fileNode);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                Interlocked.Increment(ref skippedEntries);
            }

            // Recurse subdirectories (parallelize at depth <= 1 for high throughput on SSDs without thread explosion)
            var childDirNodes = new ScanNode[subDirs.Count];
            if (depth <= 1 && subDirs.Count > 1)
            {
                var parallelOpts = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8),
                    CancellationToken = ct
                };

                Parallel.For(0, subDirs.Count, parallelOpts, i =>
                {
                    childDirNodes[i] = ScanDirectory(subDirs[i], depth + 1);
                });
            }
            else
            {
                for (int i = 0; i < subDirs.Count; i++)
                {
                    childDirNodes[i] = ScanDirectory(subDirs[i], depth + 1);
                }
            }

            long aggSize = directFilesTotalBytes;
            int aggFiles = directFileCount;
            int aggFolders = subDirs.Count;

            foreach (var subNode in childDirNodes)
            {
                subNode.Parent = node;
                aggSize += subNode.SizeBytes;
                aggFiles += subNode.FileCount;
                aggFolders += subNode.FolderCount;
                if (subNode.LastModified > node.LastModified)
                    node.LastModified = subNode.LastModified;
            }

            node.SizeBytes = aggSize;
            node.FileCount = aggFiles;
            node.FolderCount = aggFolders;

            // Keep all subdirectories + top direct files (aggregate remaining tiny files to save memory)
            var children = new List<ScanNode>(childDirNodes.Length + Math.Min(directFiles.Count, MaxDirectFilesPerDirectory) + 1);
            children.AddRange(childDirNodes);

            if (directFiles.Count <= MaxDirectFilesPerDirectory)
            {
                children.AddRange(directFiles);
            }
            else
            {
                directFiles.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
                for (int i = 0; i < MaxDirectFilesPerDirectory; i++)
                    children.Add(directFiles[i]);

                long restBytes = 0;
                int restCount = directFiles.Count - MaxDirectFilesPerDirectory;
                for (int i = MaxDirectFilesPerDirectory; i < directFiles.Count; i++)
                    restBytes += directFiles[i].SizeBytes;

                children.Add(new ScanNode
                {
                    Name = $"[其余 {restCount} 个较小文件]",
                    FullPath = dirPath,
                    IsDirectory = false,
                    SizeBytes = restBytes,
                    FileCount = restCount,
                    LastModified = node.LastModified,
                    Parent = node
                });
            }

            children.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
            node.Children = children;

            if (depth > 0 && node.SizeBytes > 0)
                allDirsBag.Add(node);

            return node;
        }

        var root = ScanDirectory(normRoot, 0);
        sw.Stop();

        var topFiles = new List<ScanNode>();
        while (topFilesHeap.Count > 0)
            topFiles.Add(topFilesHeap.Dequeue());
        topFiles.Reverse();

        var topDirs = allDirsBag
            .OrderByDescending(d => d.SizeBytes)
            .Take(MaxTopDirectories)
            .ToList();

        progress?.Report(new ScanProgressInfo
        {
            CurrentPath = normRoot,
            FilesScanned = filesScanned,
            FoldersScanned = foldersScanned,
            TotalBytesScanned = root.SizeBytes,
            SkippedCount = skippedEntries
        });

        return new ScanResult
        {
            Root = root,
            TopFiles = topFiles,
            TopDirectories = topDirs,
            TotalFiles = filesScanned,
            TotalFolders = foldersScanned,
            SkippedEntries = skippedEntries,
            Elapsed = sw.Elapsed,
            CompletedAt = DateTime.Now
        };
    }

    private readonly record struct RawFsEntry(
        string Name,
        string FullPath,
        bool IsDirectory,
        long Length,
        FileAttributes Attributes,
        DateTime LastWriteTime);

    private sealed class FastEntryEnumerator : FileSystemEnumerator<RawFsEntry>
    {
        public FastEntryEnumerator(string directory, EnumerationOptions options) : base(directory, options) { }

        protected override RawFsEntry TransformEntry(ref FileSystemEntry entry)
        {
            return new RawFsEntry(
                entry.FileName.ToString(),
                entry.ToFullPath(),
                entry.IsDirectory,
                entry.IsDirectory ? 0 : entry.Length,
                entry.Attributes,
                entry.LastWriteTimeUtc.LocalDateTime);
        }

        protected override bool ShouldRecurseIntoEntry(ref FileSystemEntry entry) => false;
    }
}
