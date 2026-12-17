using System.Collections.Concurrent;
using System.IO.Enumeration;
using System.Security.Cryptography;
using DiskCat.Core.Models;
using DiskCat.Core.Security;
using DiskCat.Core.Storage;

namespace DiskCat.Core.Services;

public enum DuplicateKeepStrategy
{
    KeepNewest,
    KeepOldest,
    KeepShortestPath
}

/// <summary>
/// 3-stage funnel duplicate file detector:
/// 1) Group by exact byte size
/// 2) Partial head+middle+tail 4KB hash
/// 3) Streaming full-file SHA-256 verification
/// </summary>
public sealed class DuplicateFinderService
{
    private readonly AppDataStore _store;

    public DuplicateFinderService(AppDataStore store)
    {
        _store = store;
    }

    public Task<List<DuplicateGroup>> FindDuplicatesAsync(
        string rootPath,
        long minSizeBytes = 1024 * 1024,
        IProgress<DuplicateProgressInfo>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() => FindInternal(rootPath, minSizeBytes, progress, ct), ct);
    }

    private List<DuplicateGroup> FindInternal(
        string rootPath,
        long minSizeBytes,
        IProgress<DuplicateProgressInfo>? progress,
        CancellationToken ct)
    {
        var normRoot = PathGuard.Normalize(rootPath);
        if (!PathGuard.HasSafeChain(normRoot))
            throw new DirectoryNotFoundException($"目录不存在: {normRoot}");

        // === Stage 1: Enumerate & Group by Exact Size ===
        progress?.Report(new DuplicateProgressInfo { Stage = 1, StageName = "阶段 1/3：按文件大小快速分组" });
        var bySize = new Dictionary<long, List<FileMeta>>();
        int enumerated = 0;
        long lastTick = Environment.TickCount64;

        var dirStack = new Stack<string>();
        dirStack.Push(normRoot);

        while (dirStack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var currentDir = dirStack.Pop();
            if (Win32Native.IsReparsePoint(currentDir)) continue;
            if (PathGuard.IsPrivatePath(currentDir, _store.BaseDirectory) ||
                PathGuard.IsProtectedChatData(currentDir) || PathGuard.IsWeChatTemp(currentDir)) continue;

            try
            {
                var opts = new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    AttributesToSkip = 0,
                    RecurseSubdirectories = false,
                    ReturnSpecialDirectories = false
                };

                using var en = new SimpleFileEnumerator(currentDir, opts);
                while (en.MoveNext())
                {
                    ct.ThrowIfCancellationRequested();
                    var e = en.Current;
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (PathGuard.IsPrivatePath(e.FullPath, _store.BaseDirectory) ||
                        PathGuard.IsProtectedChatData(e.FullPath) || PathGuard.IsWeChatTemp(e.FullPath)) continue;

                    if (e.IsDirectory)
                    {
                        dirStack.Push(e.FullPath);
                    }
                    else if (e.Length >= minSizeBytes)
                    {
                        enumerated++;
                        if (!bySize.TryGetValue(e.Length, out var list))
                        {
                            list = [];
                            bySize[e.Length] = list;
                        }
                        list.Add(new FileMeta(e.FullPath, e.Name, currentDir, e.Length, e.LastWriteTime));

                        var now = Environment.TickCount64;
                        if (progress is not null && now - lastTick >= 120)
                        {
                            lastTick = now;
                            progress.Report(new DuplicateProgressInfo
                            {
                                Stage = 1,
                                StageName = "阶段 1/3：按文件大小快速分组",
                                ProcessedCount = enumerated,
                                CurrentFile = e.FullPath
                            });
                        }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }

        var sizeCandidates = bySize.Values.Where(v => v.Count > 1).SelectMany(v => v).ToList();
        if (sizeCandidates.Count == 0) return [];

        // === Stage 2: Fast Partial Hash (Head + Mid + Tail 4KB) ===
        var byPartial = new ConcurrentDictionary<string, ConcurrentBag<FileMeta>>(StringComparer.Ordinal);
        int stage2Done = 0;

        Parallel.ForEach(sizeCandidates, new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 6),
            CancellationToken = ct
        }, file =>
        {
            var partialKey = ComputePartialSignature(file.FullPath, file.Length);
            if (partialKey is not null)
            {
                var bag = byPartial.GetOrAdd(partialKey, _ => []);
                bag.Add(file);
            }

            var done = Interlocked.Increment(ref stage2Done);
            if (progress is not null && (done % 25 == 0 || done == sizeCandidates.Count))
            {
                progress.Report(new DuplicateProgressInfo
                {
                    Stage = 2,
                    StageName = "阶段 2/3：首尾局部特征哈希筛选",
                    ProcessedCount = done,
                    TotalCount = sizeCandidates.Count,
                    CurrentFile = file.FullPath
                });
            }
        });

        var partialCandidates = byPartial.Values.Where(b => b.Count > 1).SelectMany(b => b).ToList();
        if (partialCandidates.Count == 0) return [];

        // === Stage 3: Full Streaming SHA-256 Verification ===
        var byFullHash = new ConcurrentDictionary<string, ConcurrentBag<FileMeta>>(StringComparer.Ordinal);
        int stage3Done = 0;

        Parallel.ForEach(partialCandidates, new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 2, 4),
            CancellationToken = ct
        }, file =>
        {
            var fullHash = ComputeFullSha256(file.FullPath, ct);
            if (fullHash is not null)
            {
                var bag = byFullHash.GetOrAdd(fullHash, _ => []);
                bag.Add(file);
            }

            var done = Interlocked.Increment(ref stage3Done);
            if (progress is not null && (done % 5 == 0 || done == partialCandidates.Count))
            {
                progress.Report(new DuplicateProgressInfo
                {
                    Stage = 3,
                    StageName = "阶段 3/3：全文件 SHA-256 精确校验",
                    ProcessedCount = done,
                    TotalCount = partialCandidates.Count,
                    CurrentFile = file.FullPath
                });
            }
        });

        var groups = new List<DuplicateGroup>();
        foreach (var kv in byFullHash)
        {
            var items = kv.Value.OrderByDescending(f => f.LastModified).ToList();
            if (items.Count < 2) continue;

            var group = new DuplicateGroup
            {
                HashHex = kv.Key,
                FileSizeBytes = items[0].Length,
                Files = items.Select(f => new DuplicateFileItem
                {
                    FullPath = f.FullPath,
                    DirectoryName = f.DirectoryName,
                    FileName = f.Name,
                    SizeBytes = f.Length,
                    LastModified = f.LastModified
                }).ToList()
            };
            groups.Add(group);
        }

        groups.Sort((a, b) => b.WastedBytes.CompareTo(a.WastedBytes));
        ApplyAutoSelection(groups, DuplicateKeepStrategy.KeepNewest);
        return groups;
    }

    public static void ApplyAutoSelection(List<DuplicateGroup> groups, DuplicateKeepStrategy strategy)
    {
        foreach (var group in groups)
        {
            if (group.Files.Count == 0) continue;

            DuplicateFileItem keeper = strategy switch
            {
                DuplicateKeepStrategy.KeepNewest => group.Files.OrderByDescending(f => f.LastModified).ThenBy(f => f.FullPath.Length).First(),
                DuplicateKeepStrategy.KeepOldest => group.Files.OrderBy(f => f.LastModified).ThenBy(f => f.FullPath.Length).First(),
                DuplicateKeepStrategy.KeepShortestPath => group.Files.OrderBy(f => f.FullPath.Length).ThenByDescending(f => f.LastModified).First(),
                _ => group.Files[0]
            };

            foreach (var f in group.Files)
                f.IsSelectedForQuarantine = !ReferenceEquals(f, keeper);
        }
    }

    private static string? ComputePartialSignature(string filePath, long length)
    {
        const int chunk = 4096;
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Span<byte> lenBytes = stackalloc byte[8];
            BitConverter.TryWriteBytes(lenBytes, length);
            sha.AppendData(lenBytes);

            var buf = new byte[chunk];

            // Head
            int r1 = fs.Read(buf, 0, (int)Math.Min(chunk, length));
            if (r1 > 0) sha.AppendData(buf, 0, r1);

            // Middle
            if (length > chunk * 3L)
            {
                fs.Seek(length / 2 - chunk / 2, SeekOrigin.Begin);
                int r2 = fs.Read(buf, 0, chunk);
                if (r2 > 0) sha.AppendData(buf, 0, r2);
            }

            // Tail
            if (length > chunk)
            {
                fs.Seek(Math.Max(0, length - chunk), SeekOrigin.Begin);
                int r3 = fs.Read(buf, 0, chunk);
                if (r3 > 0) sha.AppendData(buf, 0, r3);
            }

            return $"{length}:{Convert.ToHexString(sha.GetHashAndReset())}";
        }
        catch
        {
            return null;
        }
    }

    private static string? ComputeFullSha256(string filePath, CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 131072);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[131072];
            int bytesRead;
            while ((bytesRead = fs.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.AppendData(buffer, 0, bytesRead);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private readonly record struct FileMeta(string FullPath, string Name, string DirectoryName, long Length, DateTime LastModified);

    private readonly record struct RawEntry(string Name, string FullPath, bool IsDirectory, long Length, FileAttributes Attributes, DateTime LastWriteTime);

    private sealed class SimpleFileEnumerator : FileSystemEnumerator<RawEntry>
    {
        public SimpleFileEnumerator(string dir, EnumerationOptions opts) : base(dir, opts) { }

        protected override RawEntry TransformEntry(ref FileSystemEntry entry)
        {
            return new RawEntry(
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
