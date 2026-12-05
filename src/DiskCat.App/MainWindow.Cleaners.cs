using System.Diagnostics;
using System.Windows;
using DiskCat.App.Helpers;
using DiskCat.App.ViewModels;
using DiskCat.Core.Models;
using DiskCat.Core.Security;
using DiskCat.Core.Services;

namespace DiskCat.App;

public partial class MainWindow
{
    private static readonly RuleCategory[] GeneralJunkCategories =
    [
        RuleCategory.SystemJunk,
        RuleCategory.BrowserCache,
        RuleCategory.ChatAppCache
    ];

    private static readonly RuleCategory[] DevAiCategories =
    [
        RuleCategory.DevPackages,
        RuleCategory.AiAndIde,
        RuleCategory.DockerWsl
    ];

    private bool _isJunkBusy;
    private bool _isDevAiBusy;
    private CancellationTokenSource? _junkCts;
    private CancellationTokenSource? _devAiCts;

    // ==================== GENERAL JUNK CLEANER ====================

    private async void JunkScan_Click(object sender, RoutedEventArgs e)
    {
        await RunJunkScanAsync();
    }

    private async Task RunJunkScanAsync(bool manageBusyState = true)
    {
        if (manageBusyState)
        {
            if (_isJunkBusy) return;
            _isJunkBusy = true;
            JunkScanBtn.IsEnabled = false;
            JunkCleanBtn.IsEnabled = false;
            JunkProgressBar.Visibility = Visibility.Visible;
        }

        JunkStatusText.Text = "正在扫描系统与软件缓存规则...";
        var progress = new Progress<string>(msg => JunkStatusText.Text = msg);
        try
        {
            var matches = await _ruleCleanerService.ScanRulesAsync(GeneralJunkCategories, progress);
            _junkRows = matches.Select(m => new RuleMatchRow { Match = m }).ToList();
            JunkGrid.ItemsSource = _junkRows;

            long total = matches.Sum(m => m.TotalBytes);
            JunkStatusText.Text = $"扫描完成 · 共发现 {FormatHelper.FormatBytes(total)} 可清理缓存";
            UpdateJunkSummary();
        }
        catch (Exception ex)
        {
            JunkStatusText.Text = $"扫描失败: {ex.Message}";
        }
        finally
        {
            if (manageBusyState)
            {
                _isJunkBusy = false;
                JunkScanBtn.IsEnabled = true;
                JunkCleanBtn.IsEnabled = true;
                JunkProgressBar.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void JunkSelectSafe_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _junkRows)
            r.IsSelected = r.Match.Rule.Risk == RiskLevel.Safe && r.Match.TotalBytes > 0;
        UpdateJunkSummary();
    }

    private void JunkRowCheck_Click(object sender, RoutedEventArgs e) => UpdateJunkSummary();

    private void UpdateJunkSummary()
    {
        var selectedRows = _junkRows.Where(r => r.IsSelected && r.Match.TotalBytes > 0).ToList();
        long selected = selectedRows.Sum(r => r.Match.TotalBytes);
        JunkSummaryText.Text = $"已勾选 {selectedRows.Count} 项 · 共 {FormatHelper.FormatBytes(selected)}（将先移入「专属隔离区」，确认无影响后再手动清空）";
    }

    private void EditRulesJson_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _store.LoadRules(); // ensure file exists
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{_store.RulesFilePath}\"") { UseShellExecute = true });
            JunkStatusText.Text = $"已打开规则文件：{_store.RulesFilePath}（保存后重新点击扫描即可生效）";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"打开规则文件失败：\n{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ResetRulesJson_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("确定恢复为内置默认清理规则吗？（你对 rules.json 的手动修改会被重置）",
            "重置规则确认", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _store.ResetDefaultRules();
        MessageBox.Show("已恢复默认 rules.json 规则库。", "完成", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void JunkCancel_Click(object sender, RoutedEventArgs e)
    {
        _junkCts?.Cancel();
        JunkCancelBtn.IsEnabled = false;
        JunkCancelBtn.Content = "正在停止...";
        JunkStatusText.Text = "正在安全停止（等待当前单步操作落盘后立即中止）...";
    }

    private async void JunkClean_Click(object sender, RoutedEventArgs e)
    {
        if (_isJunkBusy) return;
        if (!EnsureNoActiveTransaction("常见垃圾清理")) return;

        var chosen = _junkRows.Where(r => r.IsSelected && r.Match.TotalBytes > 0).Select(r => r.Match).ToList();
        if (chosen.Count == 0)
        {
            MessageBox.Show("请先扫描并勾选至少一项有占用空间的缓存规则。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        long estBytes = chosen.Sum(c => c.TotalBytes);
        if (MessageBox.Show($"将把选中的 {chosen.Count} 项缓存（约 {FormatHelper.FormatBytes(estBytes)}）移入「专属隔离区」。\n\n占用中的文件会自动跳过，过程支持随时点击「停止」，移入后随时可一键还原。是否继续？",
            "移入隔离区确认", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        if (!TryBeginExclusiveTransaction("常见垃圾清理", out var txScope)) return;

        _isJunkBusy = true;
        try
        {
            _junkCts?.Dispose();
            _junkCts = new CancellationTokenSource();
            JunkScanBtn.IsEnabled = false;
            JunkCleanBtn.IsEnabled = false;
            JunkCancelBtn.Content = "⏹ 停止";
            JunkCancelBtn.IsEnabled = true;
            JunkCancelBtn.Visibility = Visibility.Visible;
            JunkProgressBar.Visibility = Visibility.Visible;
            var progress = new Progress<string>(msg => JunkStatusText.Text = msg);

            OperationSummary summary;
            using (txScope)
            {
                summary = await _ruleCleanerService.CleanSelectedRulesAsync(chosen, progress, _junkCts.Token);
            }

            JunkCancelBtn.Visibility = Visibility.Collapsed;
            RefreshQuarantineView();
            await RefreshDashboardAsync();
            ShowOperationSummary(summary.WasCancelled ? "常见垃圾清理已安全停止" : "常见垃圾已移入隔离区", summary, isPurge: false);
            await RunJunkScanAsync(manageBusyState: false);
        }
        finally
        {
            txScope?.Dispose();
            _isJunkBusy = false;
            _junkCts?.Dispose();
            _junkCts = null;
            JunkScanBtn.IsEnabled = true;
            JunkCleanBtn.IsEnabled = true;
            JunkCancelBtn.Visibility = Visibility.Collapsed;
            JunkProgressBar.Visibility = Visibility.Collapsed;
        }
    }

    // ==================== DEV & AI CLEANER ====================

    private async void DevAiScan_Click(object sender, RoutedEventArgs e)
    {
        await RunDevAiScanAsync();
    }

    private async Task RunDevAiScanAsync(bool manageBusyState = true)
    {
        if (manageBusyState)
        {
            if (_isDevAiBusy) return;
            _isDevAiBusy = true;
            DevAiScanBtn.IsEnabled = false;
            DevAiCleanBtn.IsEnabled = false;
            DevAiProgressBar.Visibility = Visibility.Visible;
        }

        DevAiStatusText.Text = "正在扫描开发环境、AI 模型与 IDE 缓存...";
        var progress = new Progress<string>(msg => DevAiStatusText.Text = msg);
        try
        {
            var matches = await _ruleCleanerService.ScanRulesAsync(DevAiCategories, progress);
            _devAiRows = matches.Select(m => new RuleMatchRow { Match = m }).ToList();
            DevAiGrid.ItemsSource = _devAiRows;
            RefreshWslDisks();

            long total = matches.Sum(m => m.TotalBytes);
            DevAiStatusText.Text = $"扫描完成 · 共检测到 {FormatHelper.FormatBytes(total)} 开发与 AI 缓存";
            UpdateDevAiSummary();
        }
        catch (Exception ex)
        {
            DevAiStatusText.Text = $"扫描失败: {ex.Message}";
        }
        finally
        {
            if (manageBusyState)
            {
                _isDevAiBusy = false;
                DevAiScanBtn.IsEnabled = true;
                DevAiCleanBtn.IsEnabled = true;
                DevAiProgressBar.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void DevAiSelectSafe_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _devAiRows)
            r.IsSelected = r.Match.Rule.Risk == RiskLevel.Safe && r.Match.TotalBytes > 0;
        UpdateDevAiSummary();
    }

    private void DevAiRowCheck_Click(object sender, RoutedEventArgs e) => UpdateDevAiSummary();

    private void UpdateDevAiSummary()
    {
        var selectedRows = _devAiRows.Where(r => r.IsSelected && r.Match.TotalBytes > 0).ToList();
        long selected = selectedRows.Sum(r => r.Match.TotalBytes);
        DevAiSummaryText.Text = $"已勾选 {selectedRows.Count} 项 · 共 {FormatHelper.FormatBytes(selected)}（将先移入「专属隔离区」暂存，悬停行可查看命中路径与权限提示）";
    }

    private void DevAiCancel_Click(object sender, RoutedEventArgs e)
    {
        _devAiCts?.Cancel();
        DevAiCancelBtn.IsEnabled = false;
        DevAiCancelBtn.Content = "正在停止...";
        DevAiStatusText.Text = "正在安全停止（等待当前单步操作落盘后立即中止）...";
    }

    private async void DevAiClean_Click(object sender, RoutedEventArgs e)
    {
        if (_isDevAiBusy) return;
        if (!EnsureNoActiveTransaction("开发与 AI 缓存清理")) return;

        var chosen = _devAiRows.Where(r => r.IsSelected && r.Match.TotalBytes > 0).Select(r => r.Match).ToList();
        if (chosen.Count == 0)
        {
            MessageBox.Show("请先扫描并勾选要清理的开发或 AI 缓存项目。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        long estBytes = chosen.Sum(c => c.TotalBytes);
        if (MessageBox.Show($"确定将选中的 {chosen.Count} 项开发/AI 缓存（约 {FormatHelper.FormatBytes(estBytes)}）移入「专属隔离区」？\n\n注：AI 模型体积较大，移入隔离区确认不需要后再清空可避免重新下载；过程支持随时点击「停止」。",
            "移入隔离区确认", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        if (!TryBeginExclusiveTransaction("开发与 AI 缓存清理", out var txScope)) return;

        _isDevAiBusy = true;
        try
        {
            _devAiCts?.Dispose();
            _devAiCts = new CancellationTokenSource();
            DevAiScanBtn.IsEnabled = false;
            DevAiCleanBtn.IsEnabled = false;
            DevAiCancelBtn.Content = "⏹ 停止";
            DevAiCancelBtn.IsEnabled = true;
            DevAiCancelBtn.Visibility = Visibility.Visible;
            DevAiProgressBar.Visibility = Visibility.Visible;
            var progress = new Progress<string>(msg => DevAiStatusText.Text = msg);

            OperationSummary summary;
            using (txScope)
            {
                summary = await _ruleCleanerService.CleanSelectedRulesAsync(chosen, progress, _devAiCts.Token);
            }

            DevAiCancelBtn.Visibility = Visibility.Collapsed;
            RefreshQuarantineView();
            await RefreshDashboardAsync();
            ShowOperationSummary(summary.WasCancelled ? "开发与 AI 清理已安全停止" : "开发与 AI 缓存已移入隔离区", summary, isPurge: false);
            await RunDevAiScanAsync(manageBusyState: false);
        }
        finally
        {
            txScope?.Dispose();
            _isDevAiBusy = false;
            _devAiCts?.Dispose();
            _devAiCts = null;
            DevAiScanBtn.IsEnabled = true;
            DevAiCleanBtn.IsEnabled = true;
            DevAiCancelBtn.Visibility = Visibility.Collapsed;
            DevAiProgressBar.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshWslDisks()
    {
        var disks = _ruleCleanerService.DetectWslAndDockerDisks();
        WslVhdxGrid.ItemsSource = disks.Select(d => new WslDiskRow { Info = d }).ToList();
    }

    private void WslLocate_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is WslDiskRow row)
            Win32Native.OpenInExplorer(row.VhdxPath);
    }

    private void WslCopyCompact_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is WslDiskRow row)
        {
            var script = RuleCleanerService.BuildWslCompactScript(row.VhdxPath);
            Clipboard.SetText(script);
            MessageBox.Show(
                $"已将安全压缩脚本复制到剪贴板！\n\n请先关闭 Docker Desktop 与所有 WSL 终端，然后右键以「管理员身份」打开 PowerShell 粘贴执行：\n\n{script}",
                "WSL2 / Docker 虚拟磁盘压缩脚本已复制",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
    }
}
