namespace DiskCat.Core.Security;

/// <summary>
/// Hardcoded safety guardrails to prevent catastrophic deletion or relocation of Windows core paths.
/// </summary>
public static class PathGuard
{
    private static readonly string SystemRoot = Normalize(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
    private static readonly string ProgramFiles = Normalize(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
    private static readonly string ProgramFilesX86 = Normalize(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
    private static readonly string UserProfile = Normalize(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    private static readonly string UsersRoot = Normalize(
        Path.GetDirectoryName(UserProfile) ?? Path.Combine(Path.GetPathRoot(SystemRoot) ?? @"C:\", "Users"));
    private static readonly string UserTempRoot = Normalize(Path.GetTempPath());
    private static readonly string ProgramData = Normalize(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));

    // Volume-root OS folders protected across EVERY drive letter (C:\, D:\, E:\, ...)
    private static readonly string[] VolumeRootProtectedFolders =
    [
        "$Recycle.Bin",
        "System Volume Information",
        "Recovery"
    ];

    private static readonly string[] AlwaysBlockedExactOrPrefix = BuildHardBlockedPaths();

    // Explicitly allowed cache subpaths inside C:\Windows
    private static readonly string[] AllowedWindowsSubpaths =
    [
        Normalize(Path.Combine(SystemRoot, "Temp")),
        Normalize(Path.Combine(SystemRoot, "SoftwareDistribution", "Download")),
        Normalize(Path.Combine(SystemRoot, "Minidump")),
        Normalize(Path.Combine(SystemRoot, "Prefetch")),
        Normalize(Path.Combine(SystemRoot, "Logs", "CBS"))
    ];

    // Critical chat database fragments that automated chat cleaners must NEVER touch
    private static readonly string[] ProtectedChatDataTokens =
    [
        "\\msg\\", "msg2.0.db", "msg3.0.db", "nt_db", "nt_msg", "microMsg.db",
        "chat.db", "ftsmsg", "ftsmedia", "config\\accinfo", "config\\key"
    ];

    private static string[] BuildHardBlockedPaths()
    {
        var list = new List<string>();
        void AddIfValid(string p)
        {
            if (!string.IsNullOrWhiteSpace(p)) list.Add(Normalize(p));
        }

        AddIfValid(Path.Combine(SystemRoot, "System32"));
        AddIfValid(Path.Combine(SystemRoot, "SysWOW64"));
        AddIfValid(Path.Combine(SystemRoot, "WinSxS"));
        AddIfValid(Path.Combine(SystemRoot, "Boot"));
        AddIfValid(Path.Combine(SystemRoot, "servicing"));
        AddIfValid(Path.Combine(SystemRoot, "SystemApps"));
        AddIfValid(Path.Combine(SystemRoot, "Fonts"));
        AddIfValid(Path.Combine(SystemRoot, "assembly"));
        AddIfValid(Path.Combine(ProgramData, "Microsoft", "Windows Defender"));

        return list.ToArray();
    }

    private static string StripWin32DevicePrefix(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(@"\\.\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path[8..];
        }

        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            var stripped = path[4..];
            if (stripped.Length == 2 && char.IsLetter(stripped[0]) && stripped[1] == ':')
                stripped += "\\";
            return stripped;
        }

        return path;
    }

    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(path.Trim());
            var full = Path.GetFullPath(expanded);
            var stripped = StripWin32DevicePrefix(full);
            if (!ReferenceEquals(stripped, full))
            {
                full = Path.GetFullPath(stripped);
            }
            if (full.Length > 3)
                full = full.TrimEnd('\\', '/');
            return full;
        }
        catch
        {
            var fallback = StripWin32DevicePrefix(path.Trim());
            if (fallback.Length > 3)
                fallback = fallback.TrimEnd('\\', '/');
            return fallback;
        }
    }

    public static bool IsDriveRoot(string path)
    {
        var norm = Normalize(path);
        return norm.Length <= 3 && norm.EndsWith(":\\", StringComparison.Ordinal);
    }

    public static bool IsSubPathOrEqual(string candidate, string basePath)
    {
        var c = Normalize(candidate);
        var b = Normalize(basePath);
        if (string.IsNullOrEmpty(c) || string.IsNullOrEmpty(b)) return false;
        if (string.Equals(c, b, StringComparison.OrdinalIgnoreCase)) return true;
        if (!b.EndsWith('\\')) b += "\\";
        return c.StartsWith(b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns true if the path is strictly forbidden from ANY automated or manual delete/quarantine/move.
    /// </summary>
    public static bool IsHardProtected(string path, out string reason)
    {
        reason = string.Empty;
        var norm = Normalize(path);
        if (string.IsNullOrWhiteSpace(norm))
        {
            reason = "路径为空";
            return true;
        }

        if (IsDriveRoot(norm))
        {
            reason = "禁止直接操作磁盘根目录";
            return true;
        }

        // Exact critical top-level OS folders
        string[] exactProtected =
        [
            SystemRoot,
            ProgramFiles,
            ProgramFilesX86,
            ProgramData,
            UsersRoot,
            UserProfile,
            Normalize(Path.Combine(UserProfile, "AppData")),
            Normalize(Path.Combine(UserProfile, "AppData", "Local")),
            Normalize(Path.Combine(UserProfile, "AppData", "Roaming")),
            Normalize(Path.Combine(UserProfile, "AppData", "LocalLow")),
            Normalize(Environment.GetFolderPath(Environment.SpecialFolder.Desktop)),
            Normalize(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            Normalize(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            Normalize(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
            Normalize(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic))
        ];

        foreach (var exact in exactProtected)
        {
            if (!string.IsNullOrEmpty(exact) && string.Equals(norm, exact, StringComparison.OrdinalIgnoreCase))
            {
                reason = $"系统或用户核心根目录受保护: {exact}";
                return true;
            }
        }

        // Volume-root protected folders on ANY drive letter ($Recycle.Bin, System Volume Information, Recovery)
        var volRoot = Path.GetPathRoot(norm);
        if (!string.IsNullOrEmpty(volRoot))
        {
            foreach (var volFolder in VolumeRootProtectedFolders)
            {
                var blockedVolPath = Normalize(Path.Combine(volRoot, volFolder));
                if (IsSubPathOrEqual(norm, blockedVolPath))
                {
                    reason = $"路径位于受保护的磁盘系统目录内: {blockedVolPath}";
                    return true;
                }
            }
        }

        foreach (var blocked in AlwaysBlockedExactOrPrefix)
        {
            if (IsSubPathOrEqual(norm, blocked))
            {
                reason = $"路径位于受保护的系统关键区内: {blocked}";
                return true;
            }
        }

        // Inside C:\Windows, only explicitly whitelisted cache subdirectories are permitted
        if (IsSubPathOrEqual(norm, SystemRoot))
        {
            bool allowed = AllowedWindowsSubpaths.Any(a => IsSubPathOrEqual(norm, a));
            if (!allowed)
            {
                reason = "Windows 目录仅允许操作白名单缓存子目录";
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns true if the path IS ITSELF a contents-only OS/user cache root (such as C:\Windows\Temp or %TEMP%)
    /// whose child items may be cleaned by RuleCleaner, but whose directory itself must NEVER be moved or deleted.
    /// </summary>
    public static bool IsProtectedCacheRootSelf(string path, out string reason)
    {
        reason = string.Empty;
        var norm = Normalize(path);
        if (string.IsNullOrWhiteSpace(norm)) return false;

        foreach (var allowed in AllowedWindowsSubpaths)
        {
            if (!string.IsNullOrEmpty(allowed) && string.Equals(norm, allowed, StringComparison.OrdinalIgnoreCase))
            {
                reason = $"系统白名单缓存目录本体受保护（仅允许清理内部子项）: {allowed}";
                return true;
            }
        }

        var currentTemp = Normalize(Path.GetTempPath());
        if ((!string.IsNullOrEmpty(UserTempRoot) && string.Equals(norm, UserTempRoot, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(currentTemp) && string.Equals(norm, currentTemp, StringComparison.OrdinalIgnoreCase)))
        {
            reason = $"用户临时目录 (%TEMP%) 本体受保护（仅允许清理内部子项）: {norm}";
            return true;
        }

        return false;
    }

    /// <summary>
    /// Extra check for Junction Mover: forbids moving Windows, Program Files, or DiskCat's own data folder.
    /// </summary>
    public static bool IsSafeToRelocate(string sourcePath, string targetDriveOrDir, string appDataBaseDir, out string reason)
    {
        if (IsHardProtected(sourcePath, out reason))
            return false;

        if (IsProtectedCacheRootSelf(sourcePath, out reason))
            return false;

        var normSrc = Normalize(sourcePath);
        var normTarget = Normalize(targetDriveOrDir);

        if (IsSubPathOrEqual(normSrc, SystemRoot) || IsSubPathOrEqual(normSrc, ProgramFiles) || IsSubPathOrEqual(normSrc, ProgramFilesX86))
        {
            reason = "不建议搬迁系统核心或 Program Files 目录";
            return false;
        }

        if (IsSubPathOrEqual(normSrc, appDataBaseDir) || IsSubPathOrEqual(appDataBaseDir, normSrc))
        {
            reason = "不能搬迁 DiskCat 自身的数据与隔离区目录";
            return false;
        }

        if (IsSubPathOrEqual(normTarget, normSrc) || IsSubPathOrEqual(normSrc, normTarget))
        {
            reason = "目标目录与源目录存在嵌套包含关系";
            return false;
        }

        if (Win32Native.IsReparsePoint(normSrc))
        {
            reason = "源目录本身已经是软链接/联接点，无需重复搬家";
            return false;
        }

        return true;
    }

    public static bool IsProtectedChatData(string path)
    {
        var norm = Normalize(path);
        var lower = norm.ToLowerInvariant();
        if (lower.EndsWith("\\msg", StringComparison.Ordinal))
            return true;
        foreach (var token in ProtectedChatDataTokens)
        {
            if (lower.Contains(token.ToLowerInvariant(), StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public static bool IsQuarantineOrInternalPath(string path, string appDataDir)
    {
        var norm = Normalize(path);
        if (norm.Contains(".DiskCat_Quarantine", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.IsNullOrWhiteSpace(appDataDir) && IsSubPathOrEqual(norm, Path.Combine(appDataDir, "Quarantine")))
            return true;
        return false;
    }
}
