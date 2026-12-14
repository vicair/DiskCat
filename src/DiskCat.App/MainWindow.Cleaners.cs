using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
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
    private int _rulePathsSourcePageIndex = 2;
    private bool _hasRulePathsSource;
    private bool _hasActiveRulePathsRule;
    private string? _activeRulePathsRuleId;
    private string? _activeRulePathsRuleName;
    private List<RuleMatchedPathRow> _rulePathRows = [];

    private void SetJunkControlsEnabled(bool enabled)
    {
        JunkScanBtn.IsEnabled = enabled;
        JunkSelectSafeBtn.IsEnabled = enabled;
        JunkDeselectAllBtn.IsEnabled = enabled;
        JunkViewPathsBtn.IsEnabled = enabled;
        JunkEditRulesBtn.IsEnabled = enabled;
        JunkResetRulesBtn.IsEnabled = enabled;
        JunkCleanBtn.IsEnabled = enabled;
        JunkGrid.IsEnabled = enabled;
    }

    private void SetDevAiControlsEnabled(bool enabled)
    {
        DevAiScanBtn.IsEnabled = enabled;
        DevAiSelectSafeBtn.IsEnabled = enabled;
        DevAiDeselectAllBtn.IsEnabled = enabled;
        DevAiViewPathsBtn.IsEnabled = enabled;
        DevAiCleanBtn.IsEnabled = enabled;
        DevAiGrid.IsEnabled = enabled;
    }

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
            SetJunkControlsEnabled(false);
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
            SyncRulePathsAfterCleanerScan(sourcePageIndex: 2, _junkRows);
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
                SetJunkControlsEnabled(true);
                JunkProgressBar.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void JunkSelectSafe_Click(object sender, RoutedEventArgs e)
    {
        if (_isJunkBusy) return;
        foreach (var r in _junkRows)
            r.IsSelected = r.Match.Rule.Risk == RiskLevel.Safe && r.Match.TotalBytes > 0;
        UpdateJunkSummary();
    }

    private void JunkDeselectAll_Click(object sender, RoutedEventArgs e)
    {
        if (_isJunkBusy || _junkRows.Count == 0) return;
        foreach (var r in _junkRows)
            r.IsSelected = false;
        UpdateJunkSummary();
    }

    private void JunkViewPaths_Click(object sender, RoutedEventArgs e)
    {
        if (_isJunkBusy) return;
        if (JunkGrid.SelectedItem is not RuleMatchRow row)
        {
            MessageBox.Show("请先在规则列表中左键或右键选中一条规则，再点击「查看命中路径」。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        OpenRuleMatchedPathsView(row, sourcePageIndex: 2);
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
            SetJunkControlsEnabled(false);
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
            SetJunkControlsEnabled(true);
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
            SetDevAiControlsEnabled(false);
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
            SyncRulePathsAfterCleanerScan(sourcePageIndex: 3, _devAiRows);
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
                SetDevAiControlsEnabled(true);
                DevAiProgressBar.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void DevAiSelectSafe_Click(object sender, RoutedEventArgs e)
    {
        if (_isDevAiBusy) return;
        foreach (var r in _devAiRows)
            r.IsSelected = r.Match.Rule.Risk == RiskLevel.Safe && r.Match.TotalBytes > 0;
        UpdateDevAiSummary();
    }

    private void DevAiDeselectAll_Click(object sender, RoutedEventArgs e)
    {
        if (_isDevAiBusy || _devAiRows.Count == 0) return;
        foreach (var r in _devAiRows)
            r.IsSelected = false;
        UpdateDevAiSummary();
    }

    private void DevAiViewPaths_Click(object sender, RoutedEventArgs e)
    {
        if (_isDevAiBusy) return;
        if (DevAiGrid.SelectedItem is not RuleMatchRow row)
        {
            MessageBox.Show("请先在规则列表中左键或右键选中一条规则，再点击「查看命中路径」。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        OpenRuleMatchedPathsView(row, sourcePageIndex: 3);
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
            SetDevAiControlsEnabled(false);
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
            SetDevAiControlsEnabled(true);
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

    // ==================== RULE MATCHED PATHS VIEW ====================

    private void OpenRuleMatchedPathsView(RuleMatchRow row, int sourcePageIndex)
    {
        _rulePathsSourcePageIndex = sourcePageIndex;
        _hasRulePathsSource = true;
        _hasActiveRulePathsRule = true;
        _activeRulePathsRuleId = string.IsNullOrWhiteSpace(row.Match.Rule.Id) ? null : row.Match.Rule.Id;
        _activeRulePathsRuleName = string.IsNullOrWhiteSpace(row.Match.Rule.Name) ? null : row.Match.Rule.Name;

        BindRuleMatchedPaths(row);
        SwitchPage(8);
    }

    private void BindRuleMatchedPaths(RuleMatchRow row)
    {
        string sourceLabel = _rulePathsSourcePageIndex == 3 ? "开发与 AI 专清" : "常见垃圾清理";
        RulePathsBackBtn.ToolTip = $"返回「{sourceLabel}」";

        var rows = new List<RuleMatchedPathRow>(row.Match.MatchedPaths.Count);
        foreach (var path in row.Match.MatchedPaths)
        {
            long sizeBytes = row.Match.PathSizes.TryGetValue(path, out var s) ? s : 0;
            bool isDir = Directory.Exists(path);
            if (!isDir && !File.Exists(path))
            {
                isDir = (row.Match.PathItemCounts.TryGetValue(path, out var cnt) && cnt > 1)
                        || string.IsNullOrEmpty(Path.GetExtension(path));
            }

            int itemCount = row.Match.PathItemCounts.TryGetValue(path, out var c)
                ? c
                : (isDir ? 0 : 1);

            rows.Add(new RuleMatchedPathRow
            {
                FullPath = path,
                IsDirectory = isDir,
                SizeBytes = sizeBytes,
                ItemCount = itemCount
            });
        }

        _rulePathRows = rows
            .OrderByDescending(r => r.SizeBytes)
            .ThenBy(r => r.FullPath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        RulePathsHeaderText.Text = $"{row.Name}（{sourceLabel} · {row.Group} · {row.RiskText}）";
        RulePathsDetailText.Text = _rulePathRows.Count == 0
            ? $"当前未命中任何可清理路径 · {row.AdminHint}"
            : $"共命中 {_rulePathRows.Count} 条路径 · 合计 {row.SizeText} · {row.ItemCount:N0} 个条目 · {row.AdminHint}"
              + (string.IsNullOrWhiteSpace(row.Description) ? "" : $"  |  {row.Description}");

        RulePathsGrid.ItemsSource = _rulePathRows;
        RulePathsGrid.SelectedItem = null;
        RulePathsOpenBtn.IsEnabled = false;

        if (_rulePathRows.Count == 0)
        {
            RulePathsGrid.Visibility = Visibility.Collapsed;
            RulePathsEmptyState.Visibility = Visibility.Visible;
            RulePathsEmptyTitle.Text = "该规则当前未命中任何路径";
            RulePathsEmptySubtitle.Text = $"规则「{row.Name}」在本次扫描中未发现可清理内容，或相关缓存已清理完成。";
        }
        else
        {
            RulePathsEmptyState.Visibility = Visibility.Collapsed;
            RulePathsGrid.Visibility = Visibility.Visible;
        }
    }

    private void SyncRulePathsAfterCleanerScan(int sourcePageIndex, List<RuleMatchRow> latestRows)
    {
        if (!_hasRulePathsSource || !_hasActiveRulePathsRule || _rulePathsSourcePageIndex != sourcePageIndex)
            return;

        RuleMatchRow? updated = null;
        if (!string.IsNullOrEmpty(_activeRulePathsRuleId))
        {
            updated = latestRows.FirstOrDefault(r =>
                string.Equals(r.Match.Rule.Id, _activeRulePathsRuleId, StringComparison.OrdinalIgnoreCase));
        }
        else if (!string.IsNullOrEmpty(_activeRulePathsRuleName))
        {
            updated = latestRows.FirstOrDefault(r =>
                string.IsNullOrWhiteSpace(r.Match.Rule.Id) &&
                string.Equals(r.Match.Rule.Name, _activeRulePathsRuleName, StringComparison.OrdinalIgnoreCase));
        }

        if (updated is not null)
        {
            BindRuleMatchedPaths(updated);
        }
        else
        {
            ClearRuleMatchedPathsState("原规则在最新扫描结果中已不存在或缺少规则标识（可能已在 rules.json 中禁用、移除或未配置 Id/Name），请返回清理页重新选择规则。");
        }
    }

    private void ClearRuleMatchedPathsState(string emptySubtitle)
    {
        _hasActiveRulePathsRule = false;
        _activeRulePathsRuleId = null;
        _activeRulePathsRuleName = null;
        _rulePathRows = [];
        RulePathsGrid.ItemsSource = _rulePathRows;
        RulePathsGrid.SelectedItem = null;
        RulePathsGrid.Visibility = Visibility.Collapsed;
        RulePathsOpenBtn.IsEnabled = false;

        RulePathsHeaderText.Text = "尚未选择清理规则";
        RulePathsDetailText.Text = emptySubtitle;
        RulePathsEmptyTitle.Text = "暂未加载命中路径明细";
        RulePathsEmptySubtitle.Text = emptySubtitle;
        RulePathsEmptyState.Visibility = Visibility.Visible;
    }

    private void RulePathsBack_Click(object sender, RoutedEventArgs e)
    {
        SwitchPage(_hasRulePathsSource ? _rulePathsSourcePageIndex : 2);
    }

    private void RulePathsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RulePathsOpenBtn.IsEnabled = RulePathsGrid.SelectedItem is RuleMatchedPathRow;
    }

    private void RulePathsOpen_Click(object sender, RoutedEventArgs e)
    {
        if ((_hasRulePathsSource && _rulePathsSourcePageIndex == 2 && _isJunkBusy) ||
            (_hasRulePathsSource && _rulePathsSourcePageIndex == 3 && _isDevAiBusy))
        {
            MessageBox.Show("来源清理页当前正在执行扫描或清理，请等待完成后再打开目录，避免资源管理器占用文件句柄。", "操作进行中", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (RulePathsGrid.SelectedItem is not RuleMatchedPathRow row)
        {
            MessageBox.Show("请先在明细列表中左键或右键选中一条路径，再点击「查看完整路径」。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var status = Win32Native.TryOpenInExplorer(row.FullPath, fallbackToExistingAncestor: false, out _);
        if (status == ExplorerLocateStatus.NotFound)
        {
            MessageBox.Show(
                $"目标路径当前已不存在（可能已被清理、移动或磁盘未就绪），建议返回清理页重新扫描：\n\n{row.FullPath}",
                "路径已失效",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        else if (status == ExplorerLocateStatus.Failed)
        {
            MessageBox.Show(
                $"无法启动资源管理器打开以下路径：\n\n{row.FullPath}",
                "打开资源管理器失败",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }
}
