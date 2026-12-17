using DiskCat.Core.Models;
using DiskCat.Core.Security;
using DiskCat.Core.Storage;

namespace DiskCat.Core.Services;

public sealed class RuleCleanerService
{
    private readonly AppDataStore _store;
    private readonly QuarantineService _quarantine;
    private readonly ChatConfigSources? _config;

    public RuleCleanerService(AppDataStore store, QuarantineService quarantine)
    {
        _store = store;
        _quarantine = quarantine;
    }

    internal RuleCleanerService(AppDataStore store, QuarantineService quarantine, ChatConfigSources config)
        : this(store, quarantine) => _config = config;

    public List<CleanupRule> LoadRules() => _store.LoadRules();

    public Task<List<RuleScanMatch>> ScanRulesAsync(
        IEnumerable<RuleCategory> categories,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var categorySet = new HashSet<RuleCategory>(categories);
        return Task.Run(() =>
        {
            var allRules = _store.LoadRules();
            ChatCachePathResolver? resolver = null;
            var rules = allRules
                .Where(r => r.Enabled && categorySet.Contains(r.Category))
                .ToList();

            var results = new List<RuleScanMatch>();
            foreach (var rule in rules)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report($"正在扫描规则: {rule.Name}");
                var derive = ChatCachePathResolver.CanResolve(rule, allRules);
                if (derive) resolver ??= new(_config ?? ChatConfigSources.Current(), _store.BaseDirectory);
                var match = EvaluateRule(rule, derive ? resolver : null, ct);
                results.Add(match);
            }

            return results
                .OrderByDescending(m => m.TotalBytes)
                .ThenBy(m => m.Rule.Risk)
                .ToList();
        }, ct);
    }

    private RuleScanMatch EvaluateRule(CleanupRule rule, ChatCachePathResolver? resolver, CancellationToken ct)
    {
        var result = new RuleScanMatch { Rule = rule };
        var matchedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var derived = new Dictionary<string, ChatCacheKind>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawPattern in rule.PathPatterns)
        {
            ct.ThrowIfCancellationRequested();
            // The resolver includes the original Documents root, with the same account checks.
            if (resolver is not null && ChatCachePathResolver.IsAccountTemplate(rawPattern, rule.Id)) continue;
            var pattern = _config is null ? rawPattern : rawPattern
                .Replace("%USERPROFILE%", _config.Profile, StringComparison.OrdinalIgnoreCase)
                .Replace("%APPDATA%", _config.Roaming, StringComparison.OrdinalIgnoreCase);
            foreach (var resolved in ExpandPattern(pattern))
            {
                if (resolved != Environment.ExpandEnvironmentVariables(resolved)) continue;
                var norm = PathGuard.Normalize(resolved);
                if (PathGuard.HasSafeChain(norm, directory: false) && !IsPathExcludedOrProtected(norm, rule))
                    matchedPaths.Add(norm);
            }
        }
        if (resolver is not null)
        {
            foreach (var candidate in resolver.Resolve(rule, ct))
            {
                if (IsPathExcludedOrProtected(candidate.Path, rule, candidate.Kind == ChatCacheKind.WeChat4Temp)) continue;
                matchedPaths.Add(candidate.Path);
                derived[candidate.Path] = candidate.Kind;
            }
        }

        long totalBytes = 0;
        int itemCount = 0;
        var validPaths = new List<string>();
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool CoversParent(string path)
        {
            for (var parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
                if (covered.Contains(parent)) return true;
            return false;
        }
        var pathSizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var pathItemCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in matchedPaths.OrderBy(p => p.Length))
        {
            ct.ThrowIfCancellationRequested();
            if (derived.GetValueOrDefault(path) == ChatCacheKind.WeChat4Temp)
            {
                var files = new Dictionary<string, TempFileStamp>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (var file in Directory.EnumerateFiles(path))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!IsPathExcludedOrProtected(file, rule, allowTemp: true) &&
                            Win32Native.CheckChatTemp(file) is { } stamp)
                            files[file] = stamp;
                        else
                            result.IgnoredTempPaths.Add(file);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                if (files.Count == 0) continue;
                result.VerifiedTempFiles[path] = files;
                validPaths.Add(path);
                totalBytes += pathSizes[path] = files.Values.Sum(s => s.Size);
                itemCount += pathItemCounts[path] = files.Count;
                continue;
            }

            // Ancestors are measured first. The protected WeChat temp subtree is always counted separately.
            if (CoversParent(path)) continue;
            if (Directory.Exists(path))
            {
                var (bytes, count) = MeasureDirectoryForRule(path, rule, ct);
                if (bytes > 0 || count > 0)
                {
                    totalBytes += bytes;
                    itemCount += count;
                    validPaths.Add(path);
                    covered.Add(path);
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

        result.DerivedChatPaths.UnionWith(validPaths.Where(derived.ContainsKey));
        if (result.DerivedChatPaths.Count > 0 || derived.Keys.Any(CoversParent))
        {
            if (rule.Risk < RiskLevel.Moderate) rule.Risk = RiskLevel.Moderate;
            rule.DefaultSelected = false;
        }
        result.MatchedPaths = validPaths;
        result.PathSizes = pathSizes;
        result.PathItemCounts = pathItemCounts;
        result.TotalBytes = totalBytes;
        result.ItemCount = itemCount;
        result.IsSelected = rule.DefaultSelected && totalBytes > 0;
        result.Note = validPaths.Count == 0 ? "未发现可清理内容" : $"{validPaths.Count} 个路径 / {itemCount} 个条目";
        return result;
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
            void Skip(string path, string reason, int count = 1)
            {
                totalSummary.SkippedCount += count;
                totalSummary.Failures.Add(new OperationItemFailure { Path = path, Reason = reason });
            }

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
                void SkipRoot(string root, string reason)
                {
                    if (match.VerifiedTempFiles.TryGetValue(root, out var files))
                    {
                        foreach (var file in files.Keys) Skip(file, reason);
                    }
                    else
                    {
                        Skip(root, reason, match.PathItemCounts.GetValueOrDefault(root, 1));
                    }
                }

                var moduleName = match.Rule.Category is RuleCategory.DevPackages or RuleCategory.AiAndIde or RuleCategory.DockerWsl
                    ? "DevAndAiCleaner"
                    : "JunkCleaner";

                progress?.Report($"正在准备隔离 ({mi + 1}/{activeMatches.Count})：{match.Rule.Name}");

                var targetsToQuarantine = new List<string>();
                var verified = new Dictionary<string, TempFileStamp>(StringComparer.OrdinalIgnoreCase);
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
                    if (match.DerivedChatPaths.Contains(root) && !ChatCachePathResolver.CanClean(root, _store.BaseDirectory))
                    {
                        SkipRoot(root, "缓存目录或账号标记已变化，无法确认归属。");
                        continue;
                    }
                    if (match.VerifiedTempFiles.TryGetValue(root, out var scanned))
                    {
                        if (!PathGuard.HasSafeChain(root) || IsPathExcludedOrProtected(root, match.Rule, allowTemp: true))
                        {
                            SkipRoot(root, "微信临时目录路径失效或已被安全规则排除。");
                            continue;
                        }
                        try
                        {
                            // Never add a new path found during cleanup. Only count unexpected files as skipped.
                            foreach (var file in Directory.EnumerateFiles(root))
                            {
                                if (ct.IsCancellationRequested)
                                {
                                    cancelledDuringRule = totalSummary.WasCancelled = true;
                                    totalSummary.RemainingCount += match.MatchedPaths.Count - ri;
                                    break;
                                }
                                if (!scanned.ContainsKey(file) && !match.IgnoredTempPaths.Contains(file))
                                    Skip(file, "扫描后新增的文件，未纳入本次清理。");
                            }
                            if (cancelledDuringRule) break;
                            foreach (var (file, stamp) in scanned)
                            {
                                targetsToQuarantine.Add(file);
                                verified[file] = stamp;
                            }
                        }
                        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                        {
                            SkipRoot(root, $"无法枚举微信临时目录，已保留原文件。{ex.Message}");
                        }
                        continue;
                    }
                    if (!PathGuard.HasSafeChain(root, directory: false) || IsPathExcludedOrProtected(root, match.Rule))
                        continue;

                    if (match.Rule.CleanContentsOnly && Directory.Exists(root))
                    {
                        // Check the rule exclusions and hard guards in one walk before the atomic rename.
                        try
                        {
                            long? preSize = match.PathSizes.TryGetValue(root, out var s) ? s : null;
                            var swapped = _quarantine.TryAtomicQuarantineContentsOfDirectory(
                                root, moduleName, match.Rule.Name, preSize, p => IsExcluded(p, match.Rule),
                                ct, out var allowFallback, out var error);
                            if (swapped is not null)
                            {
                                totalSummary.SucceededCount++;
                                totalSummary.AffectedBytes += swapped.SizeBytes;
                                totalSummary.SucceededPaths.Add(root);
                                continue;
                            }
                            if (!allowFallback)
                            {
                                totalSummary.SkippedCount++;
                                totalSummary.Failures.Add(new OperationItemFailure { Path = root, Reason = error ?? "目录隔离未完成" });
                                continue;
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            cancelledDuringRule = true;
                            totalSummary.WasCancelled = true;
                            totalSummary.RemainingCount += (match.MatchedPaths.Count - ri);
                            break;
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
                    var subSummary = _quarantine.MoveBatchCore(
                        targetsToQuarantine,
                        moduleName,
                        match.Rule.Name,
                        progress,
                        ct, verified);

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

    private bool IsPathExcludedOrProtected(string path, CleanupRule rule, bool allowTemp = false)
    {
        if (string.IsNullOrWhiteSpace(path) || path != Environment.ExpandEnvironmentVariables(path)) return true;
        if (!allowTemp && PathGuard.IsWeChatTemp(path)) return true;
        if (Win32Native.IsReparsePoint(path)) return true;
        if (PathGuard.IsHardProtected(path, out _)) return true;
        if (PathGuard.IsPrivatePath(path, _store.BaseDirectory)) return true;
        if (PathGuard.IsProtectedChatData(path)) return true;
        return IsExcluded(path, rule);
    }

    private static bool IsExcluded(string path, CleanupRule rule)
    {
        if (rule.ExcludeSubstrings.Any(ex => !string.IsNullOrEmpty(ex) && path.Contains(ex, StringComparison.OrdinalIgnoreCase)))
            return true;
        if (rule.Category != RuleCategory.ChatAppCache) return false;
        var name = Path.GetFileName(path);
        return name.ToLowerInvariant() is "backup" or "backups" or "attach" or "attachment" or "attachments"
            or "message" or "messages" or "config" or "login" or "shared" ||
            name.Contains(".db", StringComparison.OrdinalIgnoreCase) || name.Contains(".sqlite", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Recursively checks whether a directory (or any of its descendants) contains a protected path,
    /// excluded substring, chat database, or NTFS reparse point. Inaccessible subtrees are conservatively
    /// treated as protected so they are never moved blindly as a whole directory.
    /// </summary>
    private bool ContainsProtectedDescendant(string dirPath, CleanupRule rule, CancellationToken ct)
    {
        return PathGuard.FindUnsafeEntry(dirPath, _store.BaseDirectory, ct, p => IsExcluded(p, rule)) is not null;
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

        int wildcard = expanded.IndexOfAny(['*', '?']);
        if (wildcard < 0)
        {
            try { return PathGuard.HasSafeChain(Path.GetFullPath(expanded), directory: false) ? [expanded] : []; }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { return []; }
        }

        // Windows may supply an 8.3 TEMP. Expand only the literal prefix before checking its chain.
        if (!Path.IsPathFullyQualified(expanded)) return [];
        int prefixLength = expanded.LastIndexOfAny(['\\', '/'], wildcard) + 1;
        if (prefixLength < (Path.GetPathRoot(expanded)?.Length ?? 0)) return [];
        string root;
        try { root = Path.GetFullPath(expanded[..prefixLength]); }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { return []; }
        var relative = expanded[prefixLength..];
        var segments = relative.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);

        var currentMatches = new List<string> { root };
        for (int i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            bool isLast = i == segments.Length - 1;
            var nextMatches = new List<string>();

            foreach (var baseDir in currentMatches)
            {
                if (!PathGuard.HasSafeChain(baseDir) || PathGuard.IsProtectedChatData(baseDir) ||
                    PathGuard.IsWeChatTemp(baseDir)) continue;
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
