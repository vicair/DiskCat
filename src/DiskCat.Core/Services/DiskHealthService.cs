using System.Diagnostics;
using System.Text.Json;
using DiskCat.Core.Models;
using DiskCat.Core.Storage;

namespace DiskCat.Core.Services;

public sealed class DiskHealthService
{
    private readonly AppDataStore _store;

    public DiskHealthService(AppDataStore store)
    {
        _store = store;
    }

    public List<DriveOverview> GetLogicalDrives(bool recordHistory = true)
    {
        var sysRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\";
        var result = new List<DriveOverview>();

        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady) continue;
                if (d.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;

                var item = new DriveOverview
                {
                    Name = d.Name,
                    VolumeLabel = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "本地磁盘" : d.VolumeLabel,
                    DriveFormat = d.DriveFormat,
                    DriveType = d.DriveType == DriveType.Fixed ? "固定磁盘" : "可移动磁盘",
                    TotalBytes = d.TotalSize,
                    FreeBytes = d.AvailableFreeSpace,
                    IsSystemDrive = string.Equals(d.Name, sysRoot, StringComparison.OrdinalIgnoreCase)
                };

                result.Add(item);

                if (recordHistory && item.IsSystemDrive)
                    _store.RecordSpaceHistoryPoint(item);
            }
            catch
            {
                // skip inaccessible drives
            }
        }

        return result.OrderByDescending(x => x.IsSystemDrive).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<List<PhysicalDiskHealth>> GetPhysicalDiskHealthAsync(CancellationToken ct = default)
    {
        const string script = """
            $disks = @(Get-PhysicalDisk -ErrorAction SilentlyContinue)
            $out = @()
            foreach ($d in $disks) {
                $rel = $null
                try { $rel = $d | Get-StorageReliabilityCounter -ErrorAction SilentlyContinue } catch {}
                $out += [PSCustomObject]@{
                    FriendlyName = [string]$d.FriendlyName
                    MediaType = [string]$d.MediaType
                    BusType = [string]$d.BusType
                    HealthStatus = [string]$d.HealthStatus
                    OperationalStatus = [string]$d.OperationalStatus
                    SizeBytes = [int64]$d.Size
                    TemperatureC = if ($rel -and $null -ne $rel.Temperature -and $rel.Temperature -gt 0) { [int]$rel.Temperature } else { $null }
                    WearPercent = if ($rel -and $null -ne $rel.Wear) { [int]$rel.Wear } else { $null }
                    PowerOnHours = if ($rel -and $null -ne $rel.PowerOnHours) { [int64]$rel.PowerOnHours } else { $null }
                    ReadErrorsUncorrected = if ($rel -and $null -ne $rel.ReadErrorsUncorrected) { [int64]$rel.ReadErrorsUncorrected } else { $null }
                }
            }
            $out | ConvertTo-Json -Compress
            """;

        Process? proc = null;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{script.Replace("\"", "\\\"")}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            proc = Process.Start(psi);
            if (proc is null) return [];

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);

            var stdout = await stdoutTask;
            _ = stderrTask;

            var trimmed = stdout.Trim();
            if (string.IsNullOrWhiteSpace(trimmed)) return [];

            if (trimmed.StartsWith('{'))
            {
                var single = JsonSerializer.Deserialize<PhysicalDiskHealth>(trimmed, AppDataStore.JsonOptions);
                return single is null ? [] : [single];
            }

            return JsonSerializer.Deserialize<List<PhysicalDiskHealth>>(trimmed, AppDataStore.JsonOptions) ?? [];
        }
        catch
        {
            TryKillProcessTree(proc);
            return [];
        }
        finally
        {
            TryKillProcessTree(proc);
            proc?.Dispose();
        }
    }

    private static void TryKillProcessTree(Process? proc)
    {
        if (proc is null) return;
        try
        {
            if (!proc.HasExited)
                proc.Kill(entireProcessTree: true);
        }
        catch
        {
            // Ignore if already exited or inaccessible
        }
    }
}
