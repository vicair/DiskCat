using System.Windows;
using System.Windows.Media;
using DiskCat.Core.Models;

namespace DiskCat.App.Helpers;

public static class FormatHelper
{
    public static string FormatBytes(long bytes)
    {
        bool negative = bytes < 0;
        double val = Math.Abs((double)bytes);
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        int idx = 0;
        while (val >= 1024.0 && idx < units.Length - 1)
        {
            val /= 1024.0;
            idx++;
        }
        string formatted = idx == 0 ? $"{val:F0} {units[idx]}" : $"{val:F2} {units[idx]}";
        return negative ? "-" + formatted : formatted;
    }

    public static string FormatSignedBytes(long delta)
    {
        if (delta == 0) return "0 B";
        return (delta > 0 ? "+" : "") + FormatBytes(delta);
    }

    public static string RiskLabel(RiskLevel risk) => risk switch
    {
        RiskLevel.Safe => "安全可重建",
        RiskLevel.Moderate => "建议确认",
        RiskLevel.Caution => "高占用谨慎",
        _ => "未知"
    };

    public static SolidColorBrush RiskBrush(RiskLevel risk) => risk switch
    {
        RiskLevel.Safe => new SolidColorBrush(Color.FromRgb(5, 150, 105)),
        RiskLevel.Moderate => new SolidColorBrush(Color.FromRgb(217, 119, 6)),
        RiskLevel.Caution => new SolidColorBrush(Color.FromRgb(220, 38, 38)),
        _ => new SolidColorBrush(Color.FromRgb(107, 114, 128))
    };

    public static string StatusBrushKey(double usedPercent)
    {
        if (usedPercent >= 90) return "StatusDangerBrush";
        if (usedPercent >= 75) return "StatusWarningBrush";
        return "StatusHealthyBrush";
    }

    public static string StatusColorKey(double usedPercent)
    {
        if (usedPercent >= 90) return "StatusDangerColor";
        if (usedPercent >= 75) return "StatusWarningColor";
        return "StatusHealthyColor";
    }

    public static Color StatusColor(double usedPercent)
    {
        var key = StatusColorKey(usedPercent);
        if (Application.Current?.TryFindResource(key) is Color themed)
            return themed;

        bool dark = Application.Current is App app && app.IsDarkTheme;
        if (usedPercent >= 90) return dark ? Color.FromRgb(248, 113, 113) : Color.FromRgb(220, 38, 38);
        if (usedPercent >= 75) return dark ? Color.FromRgb(251, 191, 36) : Color.FromRgb(217, 119, 6);
        return dark ? Color.FromRgb(56, 189, 248) : Color.FromRgb(37, 99, 235);
    }

    public static Brush StatusBrush(double usedPercent)
    {
        return FindResourceOrDefault<Brush>(StatusBrushKey(usedPercent))
            ?? new SolidColorBrush(StatusColor(usedPercent));
    }

    public static T? FindResourceOrDefault<T>(string key) where T : class
    {
        return Application.Current?.TryFindResource(key) as T;
    }
}
