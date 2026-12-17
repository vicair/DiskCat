using DiskCat.Core.Security;
using DiskCat.Core.Storage;

namespace DiskCat.Core.Services;

public sealed record MoverTargetCheck(bool Allowed, string NormalizedPath, Guid VolumeId,
    bool SameVolume, string Reason, long FreeBytes = 0);

public sealed class MoverTargetPolicy
{
    private const string Unconfirmed = "无法确认是本地固定盘，请更换目标盘。";
    private readonly string _appDataDir;
    private readonly IMoverVolumeProbe _probe;
    private readonly string _systemRoot;

    public MoverTargetPolicy(AppDataStore store)
        : this(store, new WindowsMoverVolumeProbe(), Path.GetPathRoot(Environment.SystemDirectory)!) { }

    internal MoverTargetPolicy(AppDataStore store, IMoverVolumeProbe probe, string systemRoot)
    {
        _appDataDir = store.BaseDirectory;
        _probe = probe;
        _systemRoot = systemRoot;
    }

    public Task<string?> SuggestTargetAsync(string? source, CancellationToken ct = default) => Task.Run(() =>
    {
        try
        {
            if (_probe.VolumeId(_systemRoot) is not { } systemId || systemId == Guid.Empty) return null;
            Guid? sourceId = null;
            // Source edits can be incomplete. Only exclude a resolved volume while suggesting.
            if (PathGuard.TryLocalPath(source, out var src))
            {
                try { sourceId = _probe.VolumeId(src[..3]); }
                catch (Exception ex) when (ex is not OperationCanceledException) { sourceId = null; }
            }

            var candidates = new List<(string Path, bool Ntfs, long Free)>();
            foreach (var root in _probe.Roots())
            {
                ct.ThrowIfCancellationRequested();
                if (root.Equals(_systemRoot, StringComparison.OrdinalIgnoreCase)) continue;
                var path = Path.Combine(root, "DiskCat_Moved");
                var check = Check(null, path, out var format);
                if (check.Allowed && check.VolumeId != systemId && check.VolumeId != sourceId)
                    candidates.Add((check.NormalizedPath, format.Equals("NTFS", StringComparison.OrdinalIgnoreCase), check.FreeBytes));
            }
            return candidates.OrderByDescending(c => c.Ntfs).ThenByDescending(c => c.Free)
                .ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase).Select(c => c.Path).FirstOrDefault();
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
    }, ct);

    public Task<MoverTargetCheck> CheckTargetAsync(string? source, string targetParent, CancellationToken ct = default)
        => Task.Run(() => Check(source, targetParent, out _), ct);

    private MoverTargetCheck Check(string? source, string targetParent, out string format)
    {
        format = "";
        if (!PathGuard.TryLocalPath(targetParent, out var target))
            return new(false, "", Guid.Empty, false, "请输入本地盘符开头的完整目标目录，不支持网络路径、变量或路径穿越。");

        MoverTargetCheck Deny(string reason) => new(false, target, Guid.Empty, false, reason);
        if (PathGuard.IsDriveRoot(target))
            return Deny($@"请不要直接使用盘符根目录作为目标父目录，请选择或输入具体子目录（如 {target}DiskCat_Moved）。");
        try
        {
            var disk = _probe.Probe(target[..3]);
            if (disk.Type is DriveType.Network or DriveType.Removable or DriveType.CDRom ||
                disk.Bus == StorageBus.Usb || disk.Removable == true || disk.Hotplug == true)
                return Deny("目标盘为外接、可移除、热插拔或网络设备，请选择本地固定盘。");
            if (disk.Type != DriveType.Fixed || !disk.Ready)
                return Deny("目标盘不存在或未就绪，无法确认是本地固定盘。");
            if (disk.Id is not { } id || id == Guid.Empty || disk.Removable != false || disk.Hotplug != false ||
                disk.Bus is not (StorageBus.Ata or StorageBus.Sata or StorageBus.Nvme or StorageBus.Sas or StorageBus.Raid or StorageBus.Ufs))
                return Deny(Unconfirmed);
            if (disk.FreeBytes is not >= 0) return Deny("无法读取目标盘可用空间，请检查磁盘状态。");
            if (PathGuard.IsForbiddenDestination(target, _appDataDir))
                return Deny("目标目录属于系统保护区、聊天数据、DiskCat 数据或隔离区。");
            if (!_probe.IsSafeDirectory(target, true))
                return Deny("目标路径包含联接点、文件或无法读取的目录。");

            bool sameVolume = false;
            if (!string.IsNullOrWhiteSpace(source))
            {
                if (!PathGuard.TryLocalPath(source, out var src) || _probe.VolumeId(src[..3]) is not { } srcId ||
                    srcId == Guid.Empty || !_probe.IsSafeDirectory(src, false))
                    return Deny("源目录不存在、不可读取，或路径中包含链接。");
                if (!PathGuard.IsSafeToRelocate(src, target, _appDataDir, out var reason)) return Deny(reason);
                sameVolume = srcId == id;
                if (sameVolume)
                {
                    var alias = target[..3] + src[3..];
                    if (PathGuard.IsSubPathOrEqual(alias, target) || PathGuard.IsSubPathOrEqual(target, alias))
                        return Deny("目标目录与源目录存在嵌套包含关系。");
                }
                if (PathGuard.IsForbiddenDestination(src, _appDataDir) ||
                    PathGuard.IsForbiddenDestination(Path.Combine(target, Path.GetFileName(src)), _appDataDir))
                    return Deny("源目录或搬家后的目录属于受保护路径。");
            }
            format = disk.Format;
            return new(true, target, id, sameVolume, "", disk.FreeBytes.Value);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return Deny(Unconfirmed); }
    }

    internal MoverTargetCheck RequireTarget(string source, string targetParent, Guid? expected)
    {
        if (string.IsNullOrWhiteSpace(source)) throw new InvalidOperationException("请先选择源目录。");
        var check = Check(source, targetParent, out _);
        if (!check.Allowed) throw new InvalidOperationException(check.Reason);
        if (expected.HasValue && expected.Value != check.VolumeId)
            throw new InvalidOperationException("目标盘的卷标识已变化，请重新选择并确认目标。");
        return check;
    }

    internal bool IsSameVolume(string path, Guid id)
    {
        try { return _probe.VolumeId(path[..3]) == id; }
        catch { return false; }
    }
}
