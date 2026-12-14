using System.IO.Enumeration;
using DiskCat.Core.Models;
using DiskCat.Core.Security;
using DiskCat.Core.Storage;

namespace DiskCat.Core.Services;

public sealed class RuleCleanerService
{
    private readonly AppDataStore _store;
    private readonly QuarantineService _quarantine;

    public RuleCleanerService(AppDataStore store, QuarantineService quarantine)
    {
        _store = store;
        _quarantine = quarantine;
    }

    public List<CleanupRule> LoadRules() => _store.LoadRules();

    public Task<List<RuleScanMatch>> ScanRulesAsync(
        IEnumerable<RuleCategory> categories,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var categorySet = new HashSet<RuleCategory>(categories);
        return Task.Run(() =>
        {
            var rules = _store.LoadRules()
                .Where(r => r.Enabled && categorySet.Contains(r.Category))
                .ToList();

            var results = new List<RuleScanMatch>();
            foreach (var rule in rules)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report($"正在扫描规则: {rule.Name}");
                var match = EvaluateRule(rule, ct);
                results.Add(match);
            }

            return results
                .OrderByDescending(m => m.TotalBytes)
                .ThenBy(m => m.Rule.Risk)
                .ToList();
        }, ct);
    }

    private RuleScanMatch EvaluateRule(CleanupRule rule, CancellationToken ct)
    {
        var matchedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawPattern in rule.PathPatterns)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var resolved in ExpandPattern(rawPattern))
            {
                var norm = PathGuard.Normalize(resolved);
                if (string.IsNullOrEmpty(norm)) continue;
                if (IsPathExcludedOrProtected(norm, rule)) continue;

                matchedPaths.Add(norm);
            }
        }

        long totalBytes = 0;
        int itemCount = 0;
        var validPaths = new List<string>();
        var pathSizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var pathItemCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in matchedPaths)
        {
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(path))
            {
                var (bytes, count) = MeasureDirectoryForRule(path, rule, ct);
                if (bytes > 0 || count > 0)
                {
                    totalBytes += bytes;
                    itemCount += count;
                    validPaths.Add(path);
                    pathSizes[path] = bytes;
                    pathItemCounts[path] = count;
                }
            }
            else if (File.Exists(path))
            {
                try
                {
                    var len = new FileInfo(path).Length;
                    totalBytes += len;
                    itemCount++;
                    validPaths.Add(path);
                    pathSizes[path] = len;
                    pathItemCounts[path] = 1;
                }
                catch { }
            }
        }

        return new RuleScanMatch
        {
            Rule = rule,
            MatchedPaths = validPaths,
            PathSizes = pathSizes,
            PathItemCounts = pathItemCounts,
            TotalBytes = totalBytes,
            ItemCount = itemCount,
            IsSelected = rule.DefaultSelected && totalBytes > 0,
            Note = validPaths.Count == 0
                ? "未发现可清理内容"
                : $"{validPaths.Count} 个路径 / {itemCount} 个条目"
        };
    }

    /// <summary>
    /// Cleans all selected rules exclusively by moving matched items into the Quarantine Vault.
    /// Uses O(1) atomic directory swap-and-recreate for unlocked safe cache directories,
    /// batched manifest/audit flushing for loose files, and clean cancellation without throwing away completed work.
    /// </summary>
    public Task<OperationSummary> CleanSelectedRulesAsync(
        IEnumerable<RuleScanMatch> selectedMatches,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var totalSummary = new OperationSummary();
            var activeMatches = selectedMatches
                .Where(m => m.IsSelected && m.MatchedPaths.Count > 0)
                .ToList();

            for (int mi = 0; mi < activeMatches.Count; mi++)
            {
                if (ct.IsCancellationRequested)
                {
                    totalSummary.WasCancelled = true;
                    totalSummary.RemainingCount += activeMatches.Skip(mi).Sum(m => Math.Max(1, m.MatchedPaths.Count));
                    break;
                }

                var match = activeMatches[mi];
                var moduleName = match.Rule.Category is RuleCategory.DevPackages or RuleCategory.AiAndIde or RuleCategory.DockerWsl
                    ? "DevAndAiCleaner"
                    : "JunkCleaner";

                progress?.Report($"正在准备隔离 ({mi + 1}/{activeMatches.Count})：{match.Rule.Name}");

                var targetsToQuarantine = new List<string>();
                bool cancelledDuringRule = false;

                for (int ri = 0; ri < match.MatchedPaths.Count; ri++)
                {
                    if (ct.IsCancellationRequested)
                    {
                        cancelledDuringRule = true;
                        totalSummary.WasCancelled = true;
                        totalSummary.RemainingCount += (match.MatchedPaths.Count - ri);
                        break;
                    }

                    var root = match.MatchedPaths[ri];
                    if (IsPathExcludedOrProtected(root, match.Rule))
                        continue;

                    if (match.Rule.CleanContentsOnly && Directory.Exists(root))
                    {
                        // Fast path: if the whole cache directory has NO protected descendants, attempt O(1) atomic
                        // same-volume move + instant empty folder recreate (handles 50,000 tiny cache files in <1ms!).
                        bool hasProtected;
                        try
                        {
                            hasProtected = ContainsProtectedDescendant(root, match.Rule, ct);
                        }
                        catch (OperationCanceledException)
                        {
                            cancelledDuringRule = true;
                            totalSummary.WasCancelled = true;
                            totalSummary.RemainingCount += (match.MatchedPaths.Count - ri);
                            break;
                        }

                        if (!hasProtected)
                        {
                            long? preSize = match.PathSizes.TryGetValue(root, out var s) ? s : null;
                            var swapped = _quarantine.TryAtomicQuarantineContentsOfDirectory(
                                root, moduleName, match.Rule.Name, preSize, out _);
                            if (swapped is not null)
                            {
                                totalSummary.SucceededCount++;
                                totalSummary.AffectedBytes += swapped.SizeBytes;
                                totalSummary.SucceededPaths.Add(root);
                                continue;
                            }
                        }

                        // Fallback: directory contains protected descendants, is locked by a running app,
                        // or is an OS-managed folder (%TEMP% / C:\Windows\Temp) -> collect safe children cleanly.
                        try
                        {
                            CollectSafeQuarantineTargets(root, match.Rule, targetsToQuarantine, totalSummary, ct);
                        }
                        catch (OperationCanceledException)
                        {
                            cancelledDuringRule = true;
                            totalSummary.WasCancelled = true;
                            totalSummary.RemainingCount += (match.MatchedPaths.Count - ri);
                            break;
                        }
                    }
                    else if (Directory.Exists(root))
                    {
                        try
                        {
                            if (ContainsProtectedDescendant(root, match.Rule, ct))
                                CollectSafeQuarantineTargets(root, match.Rule, targetsToQuarantine, totalSummary, ct);
                            else
                                targetsToQuarantine.Add(root);
                        }
                        catch (OperationCanceledException)
                        {
                            cancelledDuringRule = true;
                            totalSummary.WasCancelled = true;
                            totalSummary.RemainingCount += (match.MatchedPaths.Count - ri);
                            break;
                        }
                    }
                    else
                    {
                        targetsToQuarantine.Add(root);
                    }
                }

                if (targetsToQuarantine.Count > 0 && !ct.IsCancellationRequested)
                {
                    var subSummary = _quarantine.MoveBatchToQuarantine(
                        targetsToQuarantine,
                        moduleName,
                        match.Rule.Name,
                        progress,
                        ct);

                    totalSummary.SucceededCount += subSummary.SucceededCount;
                    totalSummary.SkippedCount += subSummary.SkippedCount;
                    totalSummary.AffectedBytes += subSummary.AffectedBytes;
                    totalSummary.SucceededPaths.AddRange(subSummary.SucceededPaths);
                    totalSummary.Failures.AddRange(subSummary.Failures);

                    if (subSummary.WasCancelled)
                    {
                        totalSummary.WasCancelled = true;
                        totalSummary.RemainingCount += subSummary.RemainingCount;
                        totalSummary.RemainingCount += activeMatches.Skip(mi + 1).Sum(m => Math.Max(1, m.MatchedPaths.Count));
                        break;
                    }
                }

                if (cancelledDuringRule)
                {
                    totalSummary.RemainingCount += activeMatches.Skip(mi + 1).Sum(m => Math.Max(1, m.MatchedPaths.Count));
                    break;
                }
            }

            return totalSummary;
        }, CancellationToken.None); // Never throw unobserved OCE out of Task.Run; cancellation is handled gracefully inside
    }

    public List<WslDiskInfo> DetectWslAndDockerDisks()
    {
        var found = new List<WslDiskInfo>();
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData)) return found;

        var searchRoots = new (string Path, string Source)[]
        {
            (Path.Combine(localAppData, "Docker", "wsl"), "Docker Desktop"),
            (Path.Combine(localAppData, "Packages"), "WSL2 发行版"),
            (Path.Combine(localAppData, "wsl"), "WSL2")
        };

        foreach (var (root, source) in searchRoots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                if (source == "WSL2 发行版")
                {
                    // Search max 3 levels under Packages to stay instant
                    foreach (var pkgDir in Directory.EnumerateDirectories(root))
                    {
                        var localState = Path.Combine(pkgDir, "LocalState");
                        if (!Directory.Exists(localState)) continue;
                        foreach (var vhdx in Directory.EnumerateFiles(localState, "*.vhdx"))
                        {
                            AddVhdx(found, vhdx, Path.GetFileName(pkgDir), source);
                        }
                    }
                }
                else
                {
                    var opts = new EnumerationOptions
                    {
                        IgnoreInaccessible = true,
                        RecurseSubdirectories = true,
                        MaxRecursionDepth = 4,
                        AttributesToSkip = FileAttributes.ReparsePoint
                    };
                    foreach (var vhdx in Directory.EnumerateFiles(root, "*.vhdx", opts))
                    {
                        var parentName = Path.GetFileName(Path.GetDirectoryName(vhdx) ?? source);
                        AddVhdx(found, vhdx, parentName, source);
                    }
                }
            }
            catch
            {
                // skip inaccessible roots
            }
        }

        return found.OrderByDescending(x => x.SizeBytes).ToList();
    }

    public static string BuildWslCompactScript(string vhdxPath)
    {
        return $"""
            # 在管理员 PowerShell 中运行以下命令，安全压缩 WSL2 / Docker 虚拟磁盘：
            wsl --shutdown
            @'
            select vdisk file="{vhdxPath}"
            attach vdisk readonly
            compact vdisk
            detach vdisk
            exit
            '@ | diskpart
            """;
    }

    private static void AddVhdx(List<WslDiskInfo> list, string vhdxPath, string name, string source)
    {
        try
        {
            var fi = new FileInfo(vhdxPath);
            list.Add(new WslDiskInfo
            {
                Name = name,
                VhdxPath = vhdxPath,
                SizeBytes = fi.Length,
                LastModified = fi.LastWriteTime,
                SourceType = source
            });
        }
        catch { }
    }

    private bool IsPathExcludedOrProtected(string path, CleanupRule rule)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        if (Win32Native.IsReparsePoint(path)) return true;
        if (PathGuard.IsHardProtected(path, out _)) return true;
        if (PathGuard.IsQuarantineOrInternalPath(path, _store.BaseDirectory)) return true;
        if (PathGuard.IsProtectedChatData(path)) return true;
        if (rule.ExcludeSubstrings.Any(ex => !string.IsNullOrEmpty(ex) && path.Contains(ex, StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }

    /// <summary>
    /// Recursively checks whether a directory (or any of its descendants) contains a protected path,
    /// excluded substring, chat database, or NTFS reparse point. Inaccessible subtrees are conservatively
    /// treated as protected so they are never moved blindly as a whole directory.
    /// </summary>
    private bool ContainsProtectedDescendant(string dirPath, CleanupRule rule, CancellationToken ct)
    {
        if (IsPathExcludedOrProtected(dirPath, rule))
            return true;

        var stack = new Stack<string>();
        stack.Push(dirPath);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = stack.Pop();
            try
            {
                foreach (var file in Directory.EnumerateFiles(current))
                {
                    ct.ThrowIfCancellationRequested();
                    if (IsPathExcludedOrProtected(file, rule))
                        return true;
                }

                foreach (var sub in Directory.EnumerateDirectories(current))
                {
                    ct.ThrowIfCancellationRequested();
                    if (IsPathExcludedOrProtected(sub, rule))
                        return true;
                    stack.Push(sub);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return true;
            }
        }

        return false;
    }

    private void CollectSafeQuarantineTargets(
        string parentDir,
        CleanupRule rule,
        List<string> targetsToQuarantine,
        OperationSummary summary,
        CancellationToken ct)
    {
        IEnumerable<string> entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(parentDir).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            summary.SkippedCount++;
            summary.Failures.Add(new OperationItemFailure { Path = parentDir, Reason = ex.Message });
            return;
        }

        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (IsPathExcludedOrProtected(entry, rule))
                continue;

            if (Directory.Exists(entry))
            {
                if (!ContainsProtectedDescendant(entry, rule, ct))
                {
                    targetsToQuarantine.Add(entry);
                }
                else
                {
                    // Subdirectory contains protected/excluded items: keep its structure intact
                    // and recurse to quarantine only safe leaf files or safe sibling subdirectories.
                    CollectSafeQuarantineTargets(entry, rule, targetsToQuarantine, summary, ct);
                }
            }
            else if (File.Exists(entry))
            {
                targetsToQuarantine.Add(entry);
            }
        }
    }

    private (long bytes, int count) MeasureDirectoryForRule(string dirPath, CleanupRule rule, CancellationToken ct)
    {
        long bytes = 0;
        int count = 0;
        var stack = new Stack<string>();
        stack.Push(dirPath);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = stack.Pop();
            if (Win32Native.IsReparsePoint(current)) continue;

            try
            {
                foreach (var file in Directory.EnumerateFiles(current))
                {
                    if (IsPathExcludedOrProtected(file, rule))
                        continue;

                    try
                    {
                        bytes += new FileInfo(file).Length;
                        count++;
                    }
                    catch { }
                }

                foreach (var sub in Directory.EnumerateDirectories(current))
                {
                    if (IsPathExcludedOrProtected(sub, rule))
                        continue;
                    stack.Push(sub);
                }
            }
            catch
            {
                // skip locked or denied dirs
            }
        }

        return (bytes, count);
    }

    /// <summary>
    /// Expands Windows environment variables and wildcard path segments (e.g. C:\Users\x\AppData\*\Cache).
    /// </summary>
    public static List<string> ExpandPattern(string rawPattern)
    {
        var expanded = Environment.ExpandEnvironmentVariables(rawPattern.Trim());
        if (string.IsNullOrWhiteSpace(expanded)) return [];

        if (!expanded.Contains('*') && !expanded.Contains('?'))
        {
            return (Directory.Exists(expanded) || File.Exists(expanded)) ? [expanded] : [];
        }

        var root = Path.GetPathRoot(expanded);
        if (string.IsNullOrEmpty(root)) return [];

        var relative = expanded[root.Length..];
        var segments = relative.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);

        var currentMatches = new List<string> { root };
        for (int i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            bool isLast = i == segments.Length - 1;
            var nextMatches = new List<string>();

            foreach (var baseDir in currentMatches)
            {
                if (!Directory.Exists(baseDir)) continue;
                try
                {
                    if (!seg.Contains('*') && !seg.Contains('?'))
                    {
                        var candidate = Path.Combine(baseDir, seg);
                        if (Directory.Exists(candidate) || (isLast && File.Exists(candidate)))
                            nextMatches.Add(candidate);
                    }
                    else
                    {
                        var opts = new EnumerationOptions
                        {
                            IgnoreInaccessible = true,
                            AttributesToSkip = FileAttributes.ReparsePoint,
                            MatchCasing = MatchCasing.CaseInsensitive
                        };
                        foreach (var dir in Directory.EnumerateDirectories(baseDir, seg, opts))
                            nextMatches.Add(dir);
                        if (isLast)
                        {
                            foreach (var file in Directory.EnumerateFiles(baseDir, seg, opts))
                                nextMatches.Add(file);
                        }
                    }
                }
                catch { }
            }

            currentMatches = nextMatches;
            if (currentMatches.Count == 0) break;
        }

        return currentMatches;
    }
}
