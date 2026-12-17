using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DiskCat.Core.Security;

// STORAGE_BUS_TYPE values from winioctl.h. Unrecognized and virtual transports fail closed.
internal enum StorageBus { Unknown = 0, Ata = 3, Usb = 7, Raid = 8, Sas = 10, Sata = 11, Nvme = 17, Ufs = 19 }

internal sealed record MoverVolume(DriveType Type, bool Ready, Guid? Id = null, string Format = "",
    long? FreeBytes = null, StorageBus Bus = StorageBus.Unknown, bool? Removable = null, bool? Hotplug = null);

internal interface IMoverVolumeProbe
{
    IEnumerable<string> Roots();
    Guid? VolumeId(string root);
    MoverVolume Probe(string root);
    bool IsSafeDirectory(string path, bool allowMissing) => PathGuard.HasSafeChain(path, allowMissing);
}

internal sealed class WindowsMoverVolumeProbe : IMoverVolumeProbe
{
    public IEnumerable<string> Roots() => Environment.GetLogicalDrives();

    public Guid? VolumeId(string root) => new DriveInfo(root).DriveType is DriveType.Fixed or DriveType.Removable
        ? Win32Native.ReadVolumeId(root) : null;

    public MoverVolume Probe(string root)
    {
        var drive = new DriveInfo(root);
        if (drive.DriveType != DriveType.Fixed) return new(drive.DriveType, false);
        if (!drive.IsReady) return new(DriveType.Fixed, false);
        var id = VolumeId(root);
        var result = new MoverVolume(DriveType.Fixed, true, id, drive.DriveFormat,
            Win32Native.TryGetFreeDiskSpace(root, out var free, out _) ? free : null);
        if (id is null || !Win32Native.TryReadDiskProperties(id.Value, out var bus, out var removable, out var hotplug) ||
            VolumeId(root) != id)
            return result;
        return result with { Bus = bus, Removable = removable, Hotplug = hotplug };
    }
}

public static partial class Win32Native
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string root, StringBuilder name, int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateDirectoryW(string path, IntPtr securityAttributes);

    internal static Guid? ReadVolumeId(string root)
    {
        var name = new StringBuilder(64);
        if (!GetVolumeNameForVolumeMountPointW(root, name, name.Capacity)) return null;
        var value = name.ToString();
        const string prefix = @"\\?\Volume";
        return value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && value.EndsWith('\\') &&
            Guid.TryParseExact(value.AsSpan(prefix.Length, value.Length - prefix.Length - 1), "B", out var id)
            && id != Guid.Empty ? id : null;
    }

    // Called only after verifying a single physical extent. Never retry a failed or truncated property query.
    internal static SafeFileHandle? SelectStorageHandle(SafeFileHandle volume, SafeFileHandle disk, int diskOpenError)
    {
        const int accessDenied = 5;
        if (!disk.IsInvalid) return disk;
        return diskOpenError == accessDenied && !volume.IsInvalid ? volume : null;
    }

    internal static bool TryReadDiskProperties(Guid volumeId, out StorageBus bus, out bool removable, out bool hotplug)
    {
        bus = StorageBus.Unknown;
        removable = hotplug = false;
        const uint volumeGetDiskExtents = 0x00560000;
        const uint storageQueryProperty = 0x002D1400;
        const uint storageGetHotplugInfo = 0x002D0C14;

        // Zero desired access permits metadata queries without elevation. Bind to the GUID, not a reused letter.
        using var volume = CreateFileW($@"\\?\Volume{volumeId:B}", 0, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        byte[] extents = new byte[32]; // VOLUME_DISK_EXTENTS with a single DISK_EXTENT at offset 8
        if (volume.IsInvalid || !DeviceIoControl(volume, volumeGetDiskExtents, null, 0, extents, extents.Length,
            out var count, IntPtr.Zero) || count < extents.Length || BitConverter.ToUInt32(extents) != 1)
            return false;

        var diskNumber = BitConverter.ToUInt32(extents, 8);
        using var disk = CreateFileW($@"\\.\PhysicalDrive{diskNumber}", 0, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        var device = SelectStorageHandle(volume, disk, Marshal.GetLastWin32Error());
        if (device is null) return false;
        byte[] query = new byte[12]; // StorageDeviceProperty, PropertyStandardQuery
        byte[] descriptor = new byte[4096];
        byte[] plug = [8, 0, 0, 0, 0, 0, 0, 0];
        if (!DeviceIoControl(device, storageQueryProperty, query, query.Length,
                descriptor, descriptor.Length, out count, IntPtr.Zero) ||
            count < 36 || BitConverter.ToUInt32(descriptor) < 36 || BitConverter.ToUInt32(descriptor, 4) < 36 ||
            BitConverter.ToUInt32(descriptor, 4) > count ||
            !DeviceIoControl(device, storageGetHotplugInfo, null, 0, plug, plug.Length, out count, IntPtr.Zero) ||
            count != plug.Length || BitConverter.ToUInt32(plug) != plug.Length)
            return false;

        bus = (StorageBus)BitConverter.ToInt32(descriptor, 28);
        removable = descriptor[10] != 0 || plug[4] != 0;
        hotplug = plug[5] != 0 || plug[6] != 0;
        return true;
    }

    // Directory.CreateDirectory also succeeds for an existing folder, which cannot establish ownership.
    internal static void CreateNewDirectory(string path)
    {
        if (!CreateDirectoryW(path, IntPtr.Zero))
            throw new IOException($"目标目录已存在或无法创建：{path}", new Win32Exception(Marshal.GetLastWin32Error()));
    }

    internal static (uint Volume, ulong Index)? DirectoryIdentity(string path)
    {
        using var handle = CreateFileW(path, 0, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info) ||
            (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            return null;
        return (info.Volume, ((ulong)info.IndexHigh << 32) | info.IndexLow);
    }
}
