using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using DiskCat.Core.Models;

namespace DiskCat.Core.Security;

public enum ExplorerLocateStatus
{
    OpenedTarget,
    OpenedAncestor,
    NotFound,
    Failed
}

public static partial class Win32Native
{
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_ALL = 0x00000007;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct HandleInfo
    {
        public FileAttributes Attributes;
        public long Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out HandleInfo info);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, byte[] data, int size);

    // No sharing, no link traversal. Keep the verified file open until the same-volume rename completes.
    internal static TempFileStamp? CheckChatTemp(string path, TempFileStamp? expected = null, string? destination = null)
    {
        var dir = Path.GetDirectoryName(path);
        var account = Path.GetDirectoryName(dir);
        var stem = Path.GetFileNameWithoutExtension(path);
        if (account is null || !Path.GetFileName(dir)!.Equals("temp", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(Path.GetDirectoryName(account)), "xwechat_files", StringComparison.OrdinalIgnoreCase) ||
            !Path.GetExtension(path).Equals(".tmp", StringComparison.OrdinalIgnoreCase) ||
            stem.Length == 0 || !stem.All(c => char.IsLetterOrDigit(c) || c is '_' or '-') ||
            stem.Contains("attach", StringComparison.OrdinalIgnoreCase) ||
            stem.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) || stem.EndsWith("-shm", StringComparison.OrdinalIgnoreCase) ||
            !PathGuard.HasSafeChain(Path.Combine(account, "db_storage")) ||
            !PathGuard.HasSafeChain(path, directory: false))
            return null;

        const uint deleteAccess = 0x10000;
        using var handle = CreateFileW(path, GENERIC_READ | deleteAccess, 0, IntPtr.Zero,
            OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info) ||
            (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 || info.Links != 1)
            return null;

        var stamp = new TempFileStamp(info.Volume, ((ulong)info.IndexHigh << 32) | info.IndexLow,
            ((long)info.SizeHigh << 32) | info.SizeLow, info.Written, info.Created);
        if (destination is null) return stamp;
        if (expected != stamp || !PathGuard.HasSafeChain(Path.GetDirectoryName(destination)!)) return null;

        // FILE_RENAME_INFO: zero flags (never replace), null root handle, byte length, UTF-16 path.
        int lengthOffset = 2 * IntPtr.Size;
        int byteCount = Encoding.Unicode.GetByteCount(destination);
        byte[] data = new byte[lengthOffset + 4 + byteCount + 2];
        BitConverter.TryWriteBytes(data.AsSpan(lengthOffset), byteCount);
        Encoding.Unicode.GetBytes(destination, data.AsSpan(lengthOffset + 4));
        const int fileRenameInfo = 3;
        return SetFileInformationByHandle(handle, fileRenameInfo, data, data.Length) ? stamp : null;
    }

    private const uint FSCTL_SET_REPARSE_POINT = 0x000900A4;
    private const uint FSCTL_GET_REPARSE_POINT = 0x000900A8;
    private const uint IO_REPARSE_TAG_MOUNT_POINT = 0xA0000003;
    private const uint IO_REPARSE_TAG_SYMLINK = 0xA000000C;

    private const int SW_RESTORE = 9;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        byte[]? lpInBuffer,
        int nInBufferSize,
        byte[]? lpOutBuffer,
        int nOutBufferSize,
        out int lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool RemoveDirectoryW(string lpPathName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDiskFreeSpaceExW(
        string lpDirectoryName,
        out ulong lpFreeBytesAvailableToCaller,
        out ulong lpTotalNumberOfBytes,
        out ulong lpTotalNumberOfFreeBytes);

    public static bool IsRunningAsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsReparsePoint(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var attrs = File.GetAttributes(path);
            return (attrs & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathNameW(string path, StringBuilder longPath, uint capacity);

    internal static bool MatchesLongName(string path, string segment)
    {
        // Ancestors have already been checked. A longer result cannot match this segment.
        var buffer = new StringBuilder(path.Length + 1);
        uint length = GetLongPathNameW(path, buffer, (uint)buffer.Capacity);
        return length > 0 && length < buffer.Capacity &&
            string.Equals(Path.GetFileName(buffer.ToString()), segment, StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryGetFreeDiskSpace(string directoryPath, out long freeBytesAvailable, out long totalBytes)
    {
        freeBytesAvailable = 0;
        totalBytes = 0;
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(directoryPath));
            if (string.IsNullOrWhiteSpace(root)) return false;
            if (GetDiskFreeSpaceExW(root, out var avail, out var total, out _))
            {
                freeBytesAvailable = (long)Math.Min(avail, long.MaxValue);
                totalBytes = (long)Math.Min(total, long.MaxValue);
                return true;
            }
        }
        catch
        {
            // ignore
        }
        return false;
    }

    /// <summary>
    /// Creates an NTFS directory junction without requiring administrator privileges.
    /// </summary>
    public static void CreateJunction(string junctionPath, string targetDirectory)
    {
        var fullJunction = Path.GetFullPath(junctionPath).TrimEnd('\\');
        var fullTarget = Path.GetFullPath(targetDirectory).TrimEnd('\\');
        if (fullTarget.Length == 2 && fullTarget[1] == ':') fullTarget += "\\";

        if (!Directory.Exists(fullTarget))
            throw new DirectoryNotFoundException($"目标目录不存在: {fullTarget}");

        if (Directory.Exists(fullJunction) || File.Exists(fullJunction))
            throw new IOException($"原路径已存在，无法创建联接点: {fullJunction}");

        Directory.CreateDirectory(fullJunction);
        bool succeeded = false;
        try
        {
            using var handle = CreateFileW(
                fullJunction,
                GENERIC_WRITE,
                FILE_SHARE_ALL,
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
                IntPtr.Zero);

            if (handle.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"无法打开联接目录句柄: {fullJunction}");

            var substituteName = @"\??\" + fullTarget;
            var printName = fullTarget;

            var subBytes = Encoding.Unicode.GetBytes(substituteName);
            var printBytes = Encoding.Unicode.GetBytes(printName);

            ushort reparseDataLength = (ushort)(8 + subBytes.Length + 2 + printBytes.Length + 2);
            var buffer = new byte[8 + reparseDataLength];

            // Header
            BitConverter.TryWriteBytes(buffer.AsSpan(0, 4), IO_REPARSE_TAG_MOUNT_POINT);
            BitConverter.TryWriteBytes(buffer.AsSpan(4, 2), reparseDataLength);
            BitConverter.TryWriteBytes(buffer.AsSpan(6, 2), (ushort)0);

            // MountPointReparseBuffer header
            BitConverter.TryWriteBytes(buffer.AsSpan(8, 2), (ushort)0);
            BitConverter.TryWriteBytes(buffer.AsSpan(10, 2), (ushort)subBytes.Length);
            BitConverter.TryWriteBytes(buffer.AsSpan(12, 2), (ushort)(subBytes.Length + 2));
            BitConverter.TryWriteBytes(buffer.AsSpan(14, 2), (ushort)printBytes.Length);

            // PathBuffer
            Array.Copy(subBytes, 0, buffer, 16, subBytes.Length);
            Array.Copy(printBytes, 0, buffer, 16 + subBytes.Length + 2, printBytes.Length);

            if (!DeviceIoControl(handle, FSCTL_SET_REPARSE_POINT, buffer, buffer.Length, null, 0, out _, IntPtr.Zero))
            {
                int err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err, $"创建 NTFS Junction 失败 (Win32={err}): {fullJunction} -> {fullTarget}");
            }

            succeeded = true;
        }
        finally
        {
            if (!succeeded)
            {
                try { RemoveDirectoryW(fullJunction); } catch { }
            }
        }
    }

    public static string? GetJunctionTarget(string junctionPath)
    {
        try
        {
            if (!IsReparsePoint(junctionPath)) return null;

            using var handle = CreateFileW(
                junctionPath,
                0,
                FILE_SHARE_ALL,
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
                IntPtr.Zero);

            if (handle.IsInvalid) return null;

            var buffer = new byte[16384];
            if (!DeviceIoControl(handle, FSCTL_GET_REPARSE_POINT, null, 0, buffer, buffer.Length, out int bytesReturned, IntPtr.Zero))
                return null;

            if (bytesReturned < 16) return null;

            uint tag = BitConverter.ToUInt32(buffer, 0);
            int pathBufferStart = tag switch
            {
                IO_REPARSE_TAG_MOUNT_POINT => 16,
                IO_REPARSE_TAG_SYMLINK => 20,
                _ => -1
            };
            if (pathBufferStart < 0) return null;

            ushort subOffset = BitConverter.ToUInt16(buffer, 8);
            ushort subLen = BitConverter.ToUInt16(buffer, 10);
            ushort printOffset = BitConverter.ToUInt16(buffer, 12);
            ushort printLen = BitConverter.ToUInt16(buffer, 14);

            string target;
            if (printLen > 0 && pathBufferStart + printOffset + printLen <= bytesReturned)
            {
                target = Encoding.Unicode.GetString(buffer, pathBufferStart + printOffset, printLen);
            }
            else if (subLen > 0 && pathBufferStart + subOffset + subLen <= bytesReturned)
            {
                target = Encoding.Unicode.GetString(buffer, pathBufferStart + subOffset, subLen);
            }
            else
            {
                return null;
            }

            if (target.StartsWith(@"\??\", StringComparison.Ordinal))
                target = target[4..];

            return target;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Removes ONLY the NTFS Junction stub without deleting anything in the target directory.
    /// </summary>
    public static void DeleteJunctionStubOnly(string junctionPath)
    {
        var fullPath = Path.GetFullPath(junctionPath).TrimEnd('\\');
        if (!IsReparsePoint(fullPath))
            throw new InvalidOperationException($"目标路径不是联接点/符号链接，拒绝执行安全拆联: {fullPath}");

        if (!RemoveDirectoryW(fullPath))
        {
            int err = Marshal.GetLastWin32Error();
            throw new Win32Exception(err, $"移除 NTFS Junction 失败 (Win32={err}): {fullPath}");
        }
    }

    public static bool TryActivateExistingInstanceWindow()
    {
        Process[]? candidates = null;
        try
        {
            using var current = Process.GetCurrentProcess();
            candidates = Process.GetProcessesByName(current.ProcessName);

            var targetPids = new HashSet<uint>();
            IntPtr fallbackMainHwnd = IntPtr.Zero;

            foreach (var p in candidates)
            {
                try
                {
                    if (p.Id == current.Id) continue;
                    targetPids.Add((uint)p.Id);

                    if (fallbackMainHwnd == IntPtr.Zero)
                    {
                        var mainHwnd = p.MainWindowHandle;
                        if (mainHwnd != IntPtr.Zero && !IsIgnoredOverlayWindow(mainHwnd))
                            fallbackMainHwnd = mainHwnd;
                    }
                }
                catch
                {
                    // Skip inaccessible / elevated process handles
                }
            }

            if (targetPids.Count == 0)
                return false;

            IntPtr matchedTitleHwnd = IntPtr.Zero;
            IntPtr otherVisibleTitledHwnd = IntPtr.Zero;

            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (!targetPids.Contains(pid))
                    return true;

                if (!IsWindowVisible(hwnd))
                    return true;

                if (IsIgnoredOverlayWindow(hwnd))
                    return true;

                var title = GetWindowTitle(hwnd);
                if (string.IsNullOrWhiteSpace(title))
                    return true;

                if (title.Contains("DiskCat", StringComparison.OrdinalIgnoreCase))
                {
                    matchedTitleHwnd = hwnd;
                    return false; // Stop immediately once the real DiskCat main window is found
                }

                if (otherVisibleTitledHwnd == IntPtr.Zero)
                    otherVisibleTitledHwnd = hwnd;

                return true;
            }, IntPtr.Zero);

            IntPtr bestHwnd = matchedTitleHwnd != IntPtr.Zero
                ? matchedTitleHwnd
                : otherVisibleTitledHwnd != IntPtr.Zero
                    ? otherVisibleTitledHwnd
                    : fallbackMainHwnd;

            if (bestHwnd != IntPtr.Zero)
            {
                if (IsIconic(bestHwnd))
                    ShowWindow(bestHwnd, SW_RESTORE);
                SetForegroundWindow(bestHwnd);
                return true;
            }
        }
        catch
        {
            // ignore
        }
        finally
        {
            if (candidates is not null)
            {
                foreach (var p in candidates)
                {
                    try { p.Dispose(); } catch { }
                }
            }
        }
        return false;
    }

    private static bool IsIgnoredOverlayWindow(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        int len = GetClassNameW(hwnd, sb, sb.Capacity);
        if (len <= 0) return false;
        var cls = sb.ToString();
        return string.Equals(cls, "UAC_InputIndicatorOverlayWnd", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetWindowTitle(IntPtr hwnd)
    {
        int len = GetWindowTextLengthW(hwnd);
        if (len <= 0) return string.Empty;
        var sb = new StringBuilder(len + 1);
        GetWindowTextW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string? NormalizeExplorerEntityPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0)
            return null;

        var candidate = path.Trim();
        if (candidate.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
            candidate.StartsWith(@"\\.\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            candidate = @"\\" + candidate[8..];
        }
        else if (candidate.StartsWith(@"\\?\", StringComparison.Ordinal) ||
                 candidate.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            candidate = candidate[4..];
            if (candidate.Length == 2 && char.IsLetter(candidate[0]) && candidate[1] == ':')
                candidate += "\\";
        }

        if (!Path.IsPathFullyQualified(candidate))
            return null;

        try
        {
            var full = Path.GetFullPath(candidate);
            if (full.Length > 3)
                full = full.TrimEnd('\\', '/');
            return full;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsAccessibleDirectory(string dirPath)
    {
        if (!Directory.Exists(dirPath))
            return false;

        if (!IsReparsePoint(dirPath))
            return true;

        try
        {
            using var handle = CreateFileW(
                dirPath,
                0,
                FILE_SHARE_ALL,
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS,
                IntPtr.Zero);
            return !handle.IsInvalid;
        }
        catch
        {
            return false;
        }
    }

    public static (ExplorerLocateStatus Status, string? ResolvedPath, bool SelectTarget)
        ResolveExplorerTarget(string path, bool fallbackToExistingAncestor = false)
    {
        var norm = NormalizeExplorerEntityPath(path);
        if (string.IsNullOrWhiteSpace(norm))
            return (ExplorerLocateStatus.NotFound, null, false);

        if (File.Exists(norm))
            return (ExplorerLocateStatus.OpenedTarget, norm, true);

        if (IsAccessibleDirectory(norm))
            return (ExplorerLocateStatus.OpenedTarget, norm, false);

        if (fallbackToExistingAncestor)
        {
            try
            {
                var cur = Path.GetDirectoryName(norm);
                while (!string.IsNullOrWhiteSpace(cur))
                {
                    if (IsAccessibleDirectory(cur))
                        return (ExplorerLocateStatus.OpenedAncestor, cur, false);

                    var parent = Path.GetDirectoryName(cur);
                    if (string.IsNullOrWhiteSpace(parent) ||
                        string.Equals(parent, cur, StringComparison.OrdinalIgnoreCase))
                        break;
                    cur = parent;
                }
            }
            catch
            {
                // invalid path format falls through to NotFound
            }
        }

        return (ExplorerLocateStatus.NotFound, null, false);
    }

    public static ExplorerLocateStatus TryOpenInExplorer(
        string path,
        bool fallbackToExistingAncestor,
        out string? resolvedPath)
    {
        var (status, target, selectTarget) = ResolveExplorerTarget(path, fallbackToExistingAncestor);
        resolvedPath = target;
        if (status is ExplorerLocateStatus.NotFound || string.IsNullOrWhiteSpace(target))
            return ExplorerLocateStatus.NotFound;

        try
        {
            var args = selectTarget ? $"/select,\"{target}\"" : $"\"{target}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
            return status;
        }
        catch
        {
            return ExplorerLocateStatus.Failed;
        }
    }

    public static void OpenInExplorer(string path)
    {
        _ = TryOpenInExplorer(path, fallbackToExistingAncestor: false, out _);
    }
}
