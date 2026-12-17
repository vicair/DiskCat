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
        if (norm.EndsWith(@"\msg", StringComparison.OrdinalIgnoreCase) ||
            norm.EndsWith(@"\db_storage", StringComparison.OrdinalIgnoreCase) ||
            norm.Contains(@"\db_storage\", StringComparison.OrdinalIgnoreCase))
            return true;
        foreach (var token in ProtectedChatDataTokens)
        {
            if (norm.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    // Configuration values and mover input are literal paths. Never expand variables or resolve "..".
    internal static bool TryLocalPath(string? value, out string path)
    {
        path = "";
        if (value is not { Length: >= 3 } || !char.IsAsciiLetter(value[0]) ||
            value[1] != ':' || value[2] is not ('\\' or '/') || value.Contains('%'))
            return false;

        var parts = value[3..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (AmbiguousSegment(part) || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return false;
            var stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                (stem.Length == 4 && stem[..3] is "COM" or "LPT" && char.IsDigit(stem[3])))
                return false;
        }
        path = char.ToUpperInvariant(value[0]) + @":\" + string.Join('\\', parts);
        return true;
    }

    // Trailing dots/spaces and DOS short aliases can refer to a different protected long name.
    private static bool AmbiguousSegment(string part)
    {
        var stem = Path.GetFileNameWithoutExtension(part);
        int tilde = stem.LastIndexOf('~');
        return part.EndsWith('.') || part.EndsWith(' ') ||
            (stem.Length <= 8 && tilde > 0 && tilde + 1 < stem.Length && char.IsAsciiDigit(stem[tilde + 1]));
    }

    // Check from the root down. Only a missing suffix is allowed for a proposed destination.
    internal static bool HasSafeChain(string path, bool allowMissing = false, bool directory = true)
    {
        try
        {
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(path)) return false;
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return false;
            var parts = path[root.Length..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            var current = root;
            for (int i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                if (part.EndsWith('.') || part.EndsWith(' ')) return false;
                current = Path.Combine(current, part);
                FileAttributes attrs;
                try { attrs = File.GetAttributes(current); }
                catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    return allowMissing && !parts.Skip(i).Any(AmbiguousSegment);
                }
                if ((attrs & FileAttributes.ReparsePoint) != 0) return false;
                // A real name such as notes~1 is safe only if it is the long name on disk.
                if (AmbiguousSegment(part) && !Win32Native.MatchesLongName(current, part)) return false;
                if ((attrs & FileAttributes.Directory) == 0 && (directory || i != parts.Length - 1)) return false;
            }
            return true;
        }
        catch { return false; }
    }

    internal static bool IsWeChatTemp(string path)
    {
        path = Normalize(path);
        if (!path.Contains(@"\xwechat_files\", StringComparison.OrdinalIgnoreCase)) return false;
        var parts = path.Split('\\');
        for (int i = 0; i + 2 < parts.Length; i++)
            if (parts[i].Equals("xwechat_files", StringComparison.OrdinalIgnoreCase) &&
                parts[i + 2].Equals("temp", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    internal static bool IsPrivatePath(string path, string appDataDir) =>
        IsQuarantineOrInternalPath(path, appDataDir) || IsSubPathOrEqual(path, appDataDir);

    internal static bool IsForbiddenDestination(string path, string appDataDir) =>
        IsHardProtected(path, out _) || IsProtectedCacheRootSelf(path, out _) ||
        IsSubPathOrEqual(path, SystemRoot) || IsSubPathOrEqual(path, ProgramFiles) ||
        IsSubPathOrEqual(path, ProgramFilesX86) || IsPrivatePath(path, appDataDir) ||
        IsProtectedChatData(path) || IsWeChatTemp(path);

    // Every whole-directory operation must inspect descendants, even if the caller supplies a size
    // or is archiving a mover backup. Stop before entering any protected or unreadable subtree.
    internal static string? FindUnsafeEntry(string root, string appDataDir, CancellationToken ct,
        Func<string, bool>? excluded = null)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        var current = root;
        try
        {
            if (!HasSafeChain(root, directory: false)) return root;
            while (pending.TryPop(out var path))
            {
                ct.ThrowIfCancellationRequested();
                current = path;
                var attrs = File.GetAttributes(path);
                if ((attrs & FileAttributes.ReparsePoint) != 0 || IsProtectedChatData(path) ||
                    IsWeChatTemp(path) || IsPrivatePath(path, appDataDir) ||
                    IsHardProtected(path, out _) || excluded?.Invoke(path) == true)
                    return path;
                if ((attrs & FileAttributes.Directory) != 0)
                    foreach (var child in Directory.EnumerateFileSystemEntries(path))
                    {
                        ct.ThrowIfCancellationRequested();
                        pending.Push(child);
                    }
            }
            return null;
        }
        catch (OperationCanceledException) { throw; }
        catch { return current; }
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
