using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using DiskCat.App.Helpers;
using DiskCat.Core.Models;

namespace DiskCat.App.ViewModels;

public interface IHoverTipProvider
{
    string GetHoverTipText();
}

public abstract class NotifyBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class SpaceItemRow : IHoverTipProvider
{
    public ScanNode Node { get; init; } = new();
    public string Icon => Node.IsDirectory ? "📁" : "📄";
    public int IsDirectorySort => Node.IsDirectory ? 0 : 1;
    public string Name => Node.Name;
    public string FullPath => Node.FullPath;
    public long SizeBytes => Node.SizeBytes;
    public string SizeText => FormatHelper.FormatBytes(Node.SizeBytes);
    public string PercentText { get; init; } = "";
    public double PercentValue { get; init; }
    public int FileCount => Node.FileCount;
    public string CountText => Node.IsDirectory ? $"{Node.FileCount:N0} 文件" : "文件";
    public DateTime LastModified => Node.LastModified;
    public string ModifiedText => Node.LastModified > DateTime.MinValue ? Node.LastModified.ToString("yyyy-MM-dd HH:mm") : "-";
    public bool CanOperate => !Node.Name.StartsWith("[其余 ", StringComparison.Ordinal);

    public string GetHoverTipText()
    {
        if (!CanOperate)
            return $"{Name}\n所在目录：{FullPath}\n合计体积：{SizeText}（占比 {PercentText}）\n说明：为保持流畅展示，将同目录下排名 40 之后的较小直接文件聚合显示。";

        return $"{Icon} {Name}\n大小：{SizeText}（占比 {PercentText}） · {CountText}\n修改时间：{ModifiedText}\n完整路径：{FullPath}";
    }
}

public sealed class RuleMatchRow : NotifyBase, IHoverTipProvider
{
    public RuleScanMatch Match { get; init; } = new();

    public bool IsSelected
    {
        get => Match.IsSelected;
        set
        {
            if (Match.IsSelected != value)
            {
                Match.IsSelected = value;
                OnPropertyChanged();
            }
        }
    }

    public string Name => Match.Rule.Name;
    public string Group => Match.Rule.Group;
    public int RiskOrder => (int)Match.Rule.Risk;
    public string RiskText => FormatHelper.RiskLabel(Match.Rule.Risk);
    public Brush RiskBrush => FormatHelper.RiskBrush(Match.Rule.Risk);
    public long SizeBytes => Match.TotalBytes;
    public int ItemCount => Match.ItemCount;
    public string SizeText => FormatHelper.FormatBytes(Match.TotalBytes);
    public string Note => Match.Note;
    public string Description => Match.Rule.Description;
    public string AdminHint => Match.Rule.RequiresAdmin ? "需管理员" : "普通权限";
    public string PathsSummary => Match.MatchedPaths.Count == 0
        ? "未命中路径"
        : string.Join("; ", Match.MatchedPaths.Take(3)) + (Match.MatchedPaths.Count > 3 ? $" (+{Match.MatchedPaths.Count - 3})" : "");

    public string ToolTipText => GetHoverTipText();

    public string GetHoverTipText()
    {
        var lines = new List<string>
        {
            $"{Name}（{Group} · {RiskText}）",
            $"权限要求：{AdminHint}    命中统计：{Note}"
        };

        if (Match.MatchedPaths.Count > 0)
        {
            lines.Add("实际命中路径：");
            foreach (var p in Match.MatchedPaths.Take(6))
                lines.Add($"  • {p}");
            if (Match.MatchedPaths.Count > 6)
                lines.Add($"  … 共 {Match.MatchedPaths.Count} 个路径");
        }
        else
        {
            lines.Add("实际命中路径：无");
        }

        if (!string.IsNullOrWhiteSpace(Description))
            lines.Add($"说明：{Description}");

        return string.Join("\n", lines);
    }
}

public sealed class RuleMatchedPathRow : IHoverTipProvider
{
    public string FullPath { get; init; } = "";
    public bool IsDirectory { get; init; }
    public string Icon => IsDirectory ? "📁" : "📄";
    public int IsDirectorySort => IsDirectory ? 0 : 1;
    public string TypeText => IsDirectory ? "目录" : "文件";
    public long SizeBytes { get; init; }
    public string SizeText => FormatHelper.FormatBytes(SizeBytes);
    public int ItemCount { get; init; }
    public string ItemCountText => IsDirectory ? $"{ItemCount:N0} 项" : "1 项";

    public string GetHoverTipText() =>
        $"{Icon} {TypeText}\n占用体积：{SizeText} · 条目数：{ItemCountText}\n完整路径：{FullPath}\n提示：选中该行后点击顶部「📂 查看完整路径」可在资源管理器中定位。";
}

public sealed class WslDiskRow : IHoverTipProvider
{
    public WslDiskInfo Info { get; init; } = new();
    public string Name => Info.Name;
    public string SourceType => Info.SourceType;
    public long SizeBytes => Info.SizeBytes;
    public string SizeText => FormatHelper.FormatBytes(Info.SizeBytes);
    public string VhdxPath => Info.VhdxPath;
    public DateTime LastModified => Info.LastModified;
    public string ModifiedText => Info.LastModified.ToString("yyyy-MM-dd HH:mm");

    public string GetHoverTipText() =>
        $"🐳 {Name}（{SourceType}）\n虚拟磁盘大小：{SizeText} · 修改时间：{ModifiedText}\nVHDX 路径：{VhdxPath}\n提示：可点击右侧「复制安全压缩脚本」在管理员 PowerShell 中回收空闲块。";
}

public sealed class MoverCandidateRow : IHoverTipProvider
{
    public ScanNode Node { get; init; } = new();
    public string Name => Node.Name;
    public string FullPath => Node.FullPath;
    public long SizeBytes => Node.SizeBytes;
    public string SizeText => FormatHelper.FormatBytes(Node.SizeBytes);
    public int FileCount => Node.FileCount;
    public string FileCountText => $"{Node.FileCount:N0} 个文件";

    public string GetHoverTipText() =>
        $"📁 {Name}\n占用大小：{SizeText} · {FileCountText}\n完整路径：{FullPath}\n提示：双击或点击「填入源目录」可快速设为无损搬家源目录。";
}

public sealed class ManagedJunctionRow : IHoverTipProvider
{
    public MovedJunctionEntry Entry { get; init; } = new();
    public string OriginalPath => Entry.OriginalPath;
    public string TargetPath => Entry.TargetPath;
    public long SizeBytes => Entry.SizeBytes;
    public string SizeText => FormatHelper.FormatBytes(Entry.SizeBytes);
    public string Status => Entry.Status;
    public Brush StatusBrush => Entry.Status == "正常联接中"
        ? new SolidColorBrush(Color.FromRgb(5, 150, 105))
        : new SolidColorBrush(Color.FromRgb(220, 38, 38));
    public DateTime MovedAt => Entry.MovedAt;
    public string MovedAtText => Entry.MovedAt.ToString("yyyy-MM-dd HH:mm");

    public string GetHoverTipText() =>
        $"联接状态：{Status} · 搬家大小：{SizeText} · 搬迁时间：{MovedAtText}\n原路径 (Junction)：{OriginalPath}\n实际目标目录：{TargetPath}";
}

public sealed class SnapshotDiffRow : IHoverTipProvider
{
    public SnapshotDiffItem Item { get; init; } = new();
    public string Path => Item.Path;
    public long BeforeBytes => Item.BeforeBytes;
    public long AfterBytes => Item.AfterBytes;
    public long DeltaBytes => Item.DeltaBytes;
    public string BeforeText => FormatHelper.FormatBytes(Item.BeforeBytes);
    public string AfterText => FormatHelper.FormatBytes(Item.AfterBytes);
    public string DeltaText => FormatHelper.FormatSignedBytes(Item.DeltaBytes);
    public string Status => Item.Status;
    public Brush DeltaBrush => Item.DeltaBytes > 0
        ? (FormatHelper.FindResourceOrDefault<Brush>("DangerBrush") ?? new SolidColorBrush(Color.FromRgb(239, 68, 68)))
        : (FormatHelper.FindResourceOrDefault<Brush>("SuccessBrush") ?? new SolidColorBrush(Color.FromRgb(16, 185, 129)));

    public string GetHoverTipText() =>
        $"状态：{Status} · 净变化：{DeltaText}\n体积变化：{BeforeText} → {AfterText}\n目录路径：{Path}";
}

public sealed class DuplicateFileRow : NotifyBase, IHoverTipProvider
{
    public DuplicateFileItem Item { get; init; } = new();
    public string GroupTag { get; init; } = "";
    public string WastedText { get; init; } = "";

    public bool IsSelected
    {
        get => Item.IsSelectedForQuarantine;
        set
        {
            if (Item.IsSelectedForQuarantine != value)
            {
                Item.IsSelectedForQuarantine = value;
                OnPropertyChanged();
            }
        }
    }

    public string FileName => Item.FileName;
    public string DirectoryName => Item.DirectoryName;
    public string FullPath => Item.FullPath;
    public long SizeBytes => Item.SizeBytes;
    public string SizeText => FormatHelper.FormatBytes(Item.SizeBytes);
    public DateTime LastModified => Item.LastModified;
    public string ModifiedText => Item.LastModified.ToString("yyyy-MM-dd HH:mm");

    public string GetHoverTipText() =>
        $"{GroupTag} · {FileName}\n单文件大小：{SizeText} · 同组冗余空间：{WastedText}\n修改时间：{ModifiedText}\n完整路径：{FullPath}";
}

public sealed class QuarantineRow : NotifyBase, IHoverTipProvider
{
    private bool _isSelected;
    public QuarantineEntry Entry { get; init; } = new();

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public string Icon => Entry.IsDirectory ? "📁" : "📄";
    public int IsDirectorySort => Entry.IsDirectory ? 0 : 1;
    public string DisplayName => Entry.DisplayName;
    public string OriginalPath => Entry.OriginalPath;
    public string QuarantinePath => Entry.QuarantinePath;
    public long SizeBytes => Entry.SizeBytes;
    public string SizeText => FormatHelper.FormatBytes(Entry.SizeBytes);
    public string SourceModule => Entry.SourceModule switch
    {
        "SpaceAnalyzer" => "空间分析",
        "JunkCleaner" => "垃圾清理",
        "DevAndAiCleaner" => "开发/AI专清",
        "JunctionMover" => "无损搬家备份",
        "DuplicateFinder" => "重复文件",
        _ => Entry.SourceModule
    };
    public string Reason => Entry.Reason;
    public DateTime QuarantinedAt => Entry.QuarantinedAt;
    public string QuarantinedAtText => Entry.QuarantinedAt.ToString("yyyy-MM-dd HH:mm");
    public string AgeText
    {
        get
        {
            var days = (DateTime.Now - Entry.QuarantinedAt).TotalDays;
            if (days >= Entry.RetentionDays) return $"已超 {Entry.RetentionDays} 天";
            if (days < 1) return $"{Math.Max(1, (int)(DateTime.Now - Entry.QuarantinedAt).TotalHours)} 小时前";
            return $"{(int)days} 天前";
        }
    }
    public bool IsExpired => (DateTime.Now - Entry.QuarantinedAt).TotalDays >= Entry.RetentionDays;

    public string GetHoverTipText() =>
        $"{Icon} {DisplayName}（来源：{SourceModule}）\n大小：{SizeText} · 移入时间：{QuarantinedAtText}（{AgeText}）\n原路径（还原目标）：{OriginalPath}\n隔离区实体路径：{QuarantinePath}\n原因：{Reason}";
}

public sealed class AuditLogRow : IHoverTipProvider
{
    public AuditLogEntry Entry { get; init; } = new();
    public DateTime Timestamp => Entry.Timestamp;
    public string TimeText => Entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss");
    public string Action => Entry.Action;
    public string Module => Entry.Module;
    public string TargetPath => Entry.TargetPath;
    public long SizeBytes => Entry.SizeBytes;
    public string SizeText => Entry.SizeBytes > 0 ? FormatHelper.FormatBytes(Entry.SizeBytes) : "-";
    public string Result => Entry.Result;
    public string Detail => Entry.Detail;

    public string GetHoverTipText() =>
        $"[{TimeText}] {Action} · {Module} · 结果：{Result}\n大小：{SizeText}\n目标路径：{TargetPath}\n详情：{Detail}";
}
