using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DiskCat.App.Helpers;
using DiskCat.App.ViewModels;
using DiskCat.Core.Models;
using DiskCat.Core.Security;
using DiskCat.Core.Services;
using Microsoft.Win32;

namespace DiskCat.App;

public partial class MainWindow
{
    private bool _isMoverBusy;
    private bool _isDupQuarantining;
    private CancellationTokenSource? _dupQuarantineCts;

    // ==================== JUNCTION MOVER ====================

    private CancellationTokenSource? _moverPathCts;
    private bool _settingSuggestion;
    private bool _manualTarget;
    private bool _scanningMover;
    private bool _noSuggestedTarget;
    private int _moverOperationVersion;
    private const string NoMoverTarget = "未找到可用的本地固定盘，请选择目标目录";

    private void MoverPath_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_settingSuggestion || !IsLoaded || _isMoverBusy) return;
        if (sender == MoverTargetBox) _manualTarget = true;
        _ = RefreshMoverPathAsync();
    }

    private async Task RefreshMoverPathAsync()
    {
        _moverPathCts?.Cancel();
        using var request = new CancellationTokenSource();
        _moverPathCts = request;
        var ct = request.Token;
        var source = MoverSourceBox.Text.Trim();
        try
        {
            await Task.Delay(180, ct);
            string status;
            if (_manualTarget)
            {
                var check = await _moverService.TargetPolicy.CheckTargetAsync(source, MoverTargetBox.Text.Trim(), ct);
                if (ct.IsCancellationRequested) return;
                status = !check.Allowed ? check.Reason : check.SameVolume
                    ? "源和目标在同一卷，搬家无法释放该卷空间。" : "目标盘可用，搬家前请先关闭相关软件。";
            }
            else
            {
                var suggestion = await _moverService.TargetPolicy.SuggestTargetAsync(source, ct);
                if (ct.IsCancellationRequested || _manualTarget || _isMoverBusy) return;
                _settingSuggestion = true;
                try { MoverTargetBox.Text = suggestion ?? ""; }
                finally { _settingSuggestion = false; }
                _noSuggestedTarget = suggestion is null;
                status = _noSuggestedTarget ? NoMoverTarget : "已推荐本地固定盘，搬家前请先关闭相关软件。";
            }
            if (!_isMoverBusy && (!_scanningMover || (!_manualTarget && _noSuggestedTarget)))
                MoverStatusText.Text = status;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            if (_moverPathCts == request) _moverPathCts = null;
        }
    }

    private void MoverBrowseSource_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择要从 C 盘无损搬家的源目录" };
        if (dlg.ShowDialog() == true)
            MoverSourceBox.Text = dlg.FolderName;
    }

    private void MoverBrowseTarget_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择目标盘存放目录（将在此目录内创建同名子目录）" };
        if (dlg.ShowDialog() == true)
        {
            _manualTarget = true;
            if (MoverTargetBox.Text == dlg.FolderName) _ = RefreshMoverPathAsync();
            else MoverTargetBox.Text = dlg.FolderName;
        }
    }

    private async void MoverScanCandidates_Click(object sender, RoutedEventArgs e)
    {
        if (_isMoverBusy || _scanningMover) return;
        _scanningMover = true;
        MoverScanCandidatesBtn.IsEnabled = false;
        MoverExecuteBtn.IsEnabled = false;
        int version = _moverOperationVersion;
        void ShowScanStatus(string message)
        {
            if (_isMoverBusy || version != _moverOperationVersion) return;
            MoverStatusText.Text = _noSuggestedTarget && string.IsNullOrWhiteSpace(MoverTargetBox.Text)
                ? $"{NoMoverTarget}。{message}" : message;
        }

        ShowScanStatus("正在扫描 AppData 与用户目录下的大文件夹 (>100MB)...");
        try
        {
            var candidates = await _moverService.ScanRelocationCandidatesAsync(100L * 1024 * 1024);
            MoverCandidatesGrid.ItemsSource = candidates.Select(c => new MoverCandidateRow { Node = c }).ToList();
            ShowScanStatus($"发现 {candidates.Count} 个可搬家候选大目录");
        }
        catch (Exception ex)
        {
            ShowScanStatus($"扫描失败：{ex.Message}");
        }
        finally
        {
            _scanningMover = false;
            MoverScanCandidatesBtn.IsEnabled = !_isMoverBusy;
            MoverExecuteBtn.IsEnabled = !_isMoverBusy;
        }
    }

    private void MoverCandidatesGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (MoverCandidatesGrid.SelectedItem is MoverCandidateRow row)
            MoverSourceBox.Text = row.FullPath;
    }

    private void MoverPickCandidate_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is MoverCandidateRow row)
            MoverSourceBox.Text = row.FullPath;
    }

    private async void MoverExecute_Click(object sender, RoutedEventArgs e)
    {
        if (_isMoverBusy) return;
        if (!EnsureNoActiveTransaction("C 盘大目录无损搬家")) return;

        var src = MoverSourceBox.Text.Trim();
        var dstParent = MoverTargetBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(src) || string.IsNullOrWhiteSpace(dstParent))
        {
            MessageBox.Show("请先填写「C 盘源目录」与「迁往目标父目录」。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _isMoverBusy = true;
        _moverOperationVersion++;
        IDisposable? txScope = null;
        try
        {
            SetMoverActionControlsEnabled(false);
            MoverStatusText.Text = "正在校验源目录和目标盘…";
            var check = await _moverService.TargetPolicy.CheckTargetAsync(src, dstParent);
            if (!IsLoaded) return;
            if (!check.Allowed)
            {
                MoverStatusText.Text = check.Reason;
                MessageBox.Show(check.Reason, "搬家预检未通过", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            dstParent = check.NormalizedPath;
            var warning = check.SameVolume ? "\n\n注意：源和目标在同一卷，搬家无法释放该卷空间。" : "";
            MoverStatusText.Text = "目标盘校验通过，请确认搬家。";
            if (MessageBox.Show(
                $"即将执行 5 步安全无损搬家：\n\n源目录：{src}\n迁往目录：{dstParent}{warning}\n\n流程：完整复制校验 → 重命名原目录（若有软件占用将安全中止）→ 原位建 NTFS Junction 联接 → 旧原目录移入隔离区。\n\n请确认使用该目录的软件已关闭，是否开始？",
                "无损搬家确认", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                MoverStatusText.Text = "已取消搬家。";
                return;
            }
            if (!TryBeginExclusiveTransaction("C 盘大目录无损搬家", out txScope))
            {
                MoverStatusText.Text = "其他文件操作正在进行，请稍后再试。";
                return;
            }
            MoverProgressBar.Visibility = Visibility.Visible;
            MoverProgressBar.Value = 5;

            bool acceptProgress = true;
            var progress = new Progress<MoverProgressInfo>(p =>
            {
                if (!acceptProgress || !_isMoverBusy) return;
                MoverProgressBar.Value = p.Percent;
                MoverStatusText.Text = $"{p.StepTitle} · {p.Detail}";
            });

            MovedJunctionEntry entry;
            using (txScope)
            {
                try { entry = await _moverService.MoveWithJunctionAsync(src, dstParent, check.VolumeId, progress); }
                finally { acceptProgress = false; }
            }

            MoverProgressBar.Value = 100;
            MoverStatusText.Text = string.IsNullOrEmpty(entry.BackupArchiveWarning) ? "无损搬家完成" : "搬家完成，旧备份需手动处理";
            RefreshManagedJunctions();
            RefreshQuarantineView();
            await RefreshDashboardAsync();

            if (string.IsNullOrEmpty(entry.BackupArchiveWarning))
            {
                MessageBox.Show(
                    $"无损搬家成功！\n\n原路径（已建 NTFS Junction）：{entry.OriginalPath}\n实际数据位置：{entry.TargetPath}\n搬迁体积：{FormatHelper.FormatBytes(entry.SizeBytes)}\n\n原目录的旧备份已安全存放在「专属隔离区」，确认软件运行正常后可清空隔离区。{(check.SameVolume ? "本次同卷搬家无法释放该卷空间。" : "")}",
                    "搬家完成", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show(
                    $"无损搬家已完成并成功建立 NTFS Junction 联接！\n\n原路径（已联接）：{entry.OriginalPath}\n实际数据位置：{entry.TargetPath}\n搬迁体积：{FormatHelper.FormatBytes(entry.SizeBytes)}\n\n⚠️ 注意：旧原目录备份未能自动归档至隔离区（原因：{entry.BackupArchiveWarning}）。\n残留备份路径：\n{entry.ResidualBackupPath}\n\n请在确认对应软件运行正常后，手动删除上述残留备份目录以释放 C 盘空间。",
                    "搬家完成（旧备份需手动处理）", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            MoverStatusText.Text = $"搬家未完成：{ex.Message}";
            MessageBox.Show($"搬家未完成：\n\n{ex.Message}", "无损搬家提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            txScope?.Dispose();
            _isMoverBusy = false;
            SetMoverActionControlsEnabled(true);
            MoverProgressBar.Visibility = Visibility.Collapsed;
        }
    }

    private void SetMoverActionControlsEnabled(bool enabled)
    {
        if (!enabled) _moverPathCts?.Cancel();
        MoverSourceBox.IsEnabled = MoverTargetBox.IsEnabled = enabled;
        MoverBrowseSourceBtn.IsEnabled = MoverBrowseTargetBtn.IsEnabled = enabled;
        MoverCandidatesGrid.IsEnabled = enabled;
        MoverExecuteBtn.IsEnabled = enabled && !_scanningMover;
        MoverScanCandidatesBtn.IsEnabled = enabled && !_scanningMover;
        ManagedJunctionsGrid.IsEnabled = enabled;
    }

    private void RefreshManagedJunctions()
    {
        var list = _moverService.GetManagedJunctions();
        ManagedJunctionsGrid.ItemsSource = list.Select(j => new ManagedJunctionRow { Entry = j }).ToList();
    }

    private void JunctionOpenTarget_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ManagedJunctionRow row)
            Win32Native.OpenInExplorer(row.TargetPath);
    }

    private async void JunctionMoveBack_Click(object sender, RoutedEventArgs e)
    {
        if (_isMoverBusy) return;
        if (!EnsureNoActiveTransaction("无损搬家搬回原位")) return;
        if ((sender as FrameworkElement)?.DataContext is not ManagedJunctionRow row) return;

        if (MessageBox.Show(
            $"确定将以下目录无损搬回原位？\n\n从：{row.TargetPath}\n搬回：{row.OriginalPath}\n\n数据会先完整复制校验回原盘，再拆除联接；旧目标盘目录会安全移入隔离区。",
            "搬回原位确认", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        if (!TryBeginExclusiveTransaction("无损搬家搬回原位", out var txScope)) return;

        _isMoverBusy = true;
        _moverOperationVersion++;
        try
        {
            SetMoverActionControlsEnabled(false);
            MoverProgressBar.Visibility = Visibility.Visible;
            MoverProgressBar.Value = 5;

            bool acceptProgress = true;
            var progress = new Progress<MoverProgressInfo>(p =>
            {
                if (!acceptProgress || !_isMoverBusy) return;
                MoverProgressBar.Value = p.Percent;
                MoverStatusText.Text = $"{p.StepTitle} · {p.Detail}";
            });

            MoveBackResult result;
            using (txScope)
            {
                try { result = await _moverService.MoveBackAsync(row.Entry.Id, progress); }
                finally { acceptProgress = false; }
            }

            MoverProgressBar.Value = 100;
            MoverStatusText.Text = result.BackupArchived ? "已完整搬回原位" : "搬回完成，旧目录需手动处理";
            RefreshManagedJunctions();
            RefreshQuarantineView();
            await RefreshDashboardAsync();

            if (result.BackupArchived)
            {
                MessageBox.Show("已完整搬回原位！原目标盘旧目录已安全归档至隔离区。", "搬回完成", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show(
                    $"已完整搬回原位：{result.OriginalPath}\n\n⚠️ 注意：旧目标盘目录未能自动归档至隔离区（原因：{result.ArchiveWarning}）。\n残留目录路径：\n{result.OldTargetPath}\n\n确认原路径软件运行正常后，请手动清理该残留目录。",
                    "搬回完成（旧目录需手动处理）", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            MoverStatusText.Text = $"搬回未完成：{ex.Message}";
            MessageBox.Show(MoverStatusText.Text, "无损搬回提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            txScope?.Dispose();
            _isMoverBusy = false;
            SetMoverActionControlsEnabled(true);
            MoverProgressBar.Visibility = Visibility.Collapsed;
        }
    }

    // ==================== SNAPSHOT DIFF ====================

    private void SnapshotBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择要拍摄体积快照的目录或盘符" };
        if (dlg.ShowDialog() == true)
            SnapshotRootBox.Text = dlg.FolderName;
    }

    private void SnapshotCancel_Click(object sender, RoutedEventArgs e) => _snapshotCts?.Cancel();

    private async void SnapshotCapture_Click(object sender, RoutedEventArgs e)
    {
        var root = SnapshotRootBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(root)) return;

        _snapshotCts?.Cancel();
        _snapshotCts = new CancellationTokenSource();
        var ct = _snapshotCts.Token;

        SnapshotCaptureBtn.IsEnabled = false;
        SnapshotCancelBtn.Visibility = Visibility.Visible;
        SnapshotProgressBar.Visibility = Visibility.Visible;
        SnapshotStatusText.Text = $"正在扫描并生成快照: {root} ...";

        var progress = new Progress<ScanProgressInfo>(p =>
        {
            SnapshotStatusText.Text = $"快照扫描中 · {p.FoldersScanned:N0} 目录 · {FormatHelper.FormatBytes(p.TotalBytesScanned)}";
        });

        try
        {
            var meta = await _snapshotService.CaptureSnapshotAsync(root, SnapshotLabelBox.Text.Trim(), progress: progress, ct: ct);
            SnapshotLabelBox.Text = "";
            RefreshSnapshotLists();
            SnapshotStatusText.Text = $"已拍摄快照「{meta.Label}」，共追踪 {meta.TrackedDirectories} 个目录";
        }
        catch (OperationCanceledException)
        {
            SnapshotStatusText.Text = "快照扫描已取消";
        }
        catch (Exception ex)
        {
            SnapshotStatusText.Text = $"拍摄快照失败: {ex.Message}";
            MessageBox.Show($"拍摄快照失败：\n{ex.Message}", "快照对比", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            SnapshotCaptureBtn.IsEnabled = true;
            SnapshotCancelBtn.Visibility = Visibility.Collapsed;
            SnapshotProgressBar.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshSnapshotLists()
    {
        var list = _snapshotService.ListSnapshots();
        SnapshotBeforeCombo.ItemsSource = list;
        SnapshotAfterCombo.ItemsSource = list;

        if (list.Count >= 2)
        {
            SnapshotAfterCombo.SelectedIndex = 0;  // newest
            SnapshotBeforeCombo.SelectedIndex = 1; // previous
        }
        else if (list.Count == 1)
        {
            SnapshotBeforeCombo.SelectedIndex = 0;
            SnapshotAfterCombo.SelectedIndex = 0;
        }
        else
        {
            SnapshotBeforeCombo.SelectedIndex = -1;
            SnapshotAfterCombo.SelectedIndex = -1;
        }
    }

    private void SnapshotCompare_Click(object sender, RoutedEventArgs e)
    {
        if (SnapshotBeforeCombo.SelectedItem is not SnapshotMetadata before ||
            SnapshotAfterCombo.SelectedItem is not SnapshotMetadata after)
        {
            MessageBox.Show("请先至少拍摄两份快照，再选择基准(旧)与最新(新)快照进行对比。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (string.Equals(before.Id, after.Id, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show("基准快照（旧）与对比快照（新）不能为同一份快照，请选择两份不同的快照进行对比。", "快照对比提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!string.Equals(PathGuard.Normalize(before.RootPath), PathGuard.Normalize(after.RootPath), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(
                $"两份快照的根目录不一致，无法进行有效对比：\n\n旧快照（基准）：{before.RootPath}\n新快照（对比）：{after.RootPath}\n\n请选择同一盘符或目录的两次快照。",
                "快照根目录不一致", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var diff = _snapshotService.CompareSnapshots(before.Id, after.Id);
            var items = SnapshotGrowthOnlyCheck.IsChecked == true
                ? diff.Items.Where(i => i.DeltaBytes > 0).ToList()
                : diff.Items;

            SnapshotDiffGrid.ItemsSource = items.Select(i => new SnapshotDiffRow { Item = i }).ToList();
            SnapshotDiffSummaryText.Text = $"总净变化：{FormatHelper.FormatSignedBytes(diff.NetDeltaBytes)} · 命中 {items.Count} 个变化目录";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"对比失败：\n{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SnapshotDeleteBefore_Click(object sender, RoutedEventArgs e)
        => DeleteSelectedSnapshot(SnapshotBeforeCombo.SelectedItem as SnapshotMetadata);

    private void SnapshotDeleteAfter_Click(object sender, RoutedEventArgs e)
        => DeleteSelectedSnapshot(SnapshotAfterCombo.SelectedItem as SnapshotMetadata);

    private void DeleteSelectedSnapshot(SnapshotMetadata? selected)
    {
        if (selected is null)
        {
            MessageBox.Show("请先在下拉框中选择要删除的快照。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MessageBox.Show($"确定删除快照「{selected.Label}」（根目录：{selected.RootPath}）？", "删除快照", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _snapshotService.DeleteSnapshot(selected.Id);
        RefreshSnapshotLists();
        SnapshotDiffGrid.ItemsSource = null;
        SnapshotDiffSummaryText.Text = "";
    }

    private void SnapshotRowLocate_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SnapshotDiffRow row)
            Win32Native.OpenInExplorer(row.Path);
    }

    // ==================== DUPLICATE FINDER ====================

    private void DupBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择要查找重复文件的目录" };
        if (dlg.ShowDialog() == true)
            DupRootBox.Text = dlg.FolderName;
    }

    private async void DupScan_Click(object sender, RoutedEventArgs e)
    {
        var root = DupRootBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(root)) return;

        long minBytes = 1048576;
        if (DupMinSizeCombo.SelectedItem is ComboBoxItem cbi && long.TryParse(cbi.Tag?.ToString(), out var parsed))
            minBytes = parsed;

        _dupCts?.Cancel();
        _dupCts = new CancellationTokenSource();

        DupScanBtn.IsEnabled = false;
        DupCancelBtn.Visibility = Visibility.Visible;
        DupProgressBar.Visibility = Visibility.Visible;
        DupStatusText.Text = "正在启动三级漏斗查重...";

        var progress = new Progress<DuplicateProgressInfo>(p =>
        {
            var countInfo = p.TotalCount > 0 ? $" ({p.ProcessedCount}/{p.TotalCount})" : $" ({p.ProcessedCount:N0} 文件)";
            DupStatusText.Text = $"{p.StageName}{countInfo}";
        });

        try
        {
            _lastDuplicateGroups = await _duplicateService.FindDuplicatesAsync(root, minBytes, progress, _dupCts.Token);
            RebuildDuplicateRows();
            DupStatusText.Text = $"查重完成 · 发现 {_lastDuplicateGroups.Count} 组完全一致的重复文件";
        }
        catch (OperationCanceledException)
        {
            DupStatusText.Text = "查重已取消";
        }
        catch (Exception ex)
        {
            DupStatusText.Text = $"查重失败: {ex.Message}";
            MessageBox.Show($"查重失败：\n{ex.Message}", "重复文件", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            DupScanBtn.IsEnabled = true;
            DupCancelBtn.Visibility = Visibility.Collapsed;
            DupProgressBar.Visibility = Visibility.Collapsed;
        }
    }

    private void DupCancel_Click(object sender, RoutedEventArgs e) => _dupCts?.Cancel();

    private void RebuildDuplicateRows()
    {
        _duplicateRows = [];
        int gIndex = 1;
        foreach (var group in _lastDuplicateGroups)
        {
            string tag = $"组 #{gIndex++} ({group.Files.Count}份)";
            string wasted = FormatHelper.FormatBytes(group.WastedBytes);
            foreach (var f in group.Files)
            {
                _duplicateRows.Add(new DuplicateFileRow
                {
                    Item = f,
                    GroupTag = tag,
                    WastedText = wasted
                });
            }
        }
        DupGrid.ItemsSource = _duplicateRows;
        UpdateDuplicateSummary();
    }

    private void DupRowCheck_Click(object sender, RoutedEventArgs e) => UpdateDuplicateSummary();

    private void UpdateDuplicateSummary()
    {
        var selected = _duplicateRows.Where(r => r.IsSelected).ToList();
        long bytes = selected.Sum(r => r.Item.SizeBytes);
        DupSummaryText.Text = $"共 {_lastDuplicateGroups.Count} 组 · 已勾选 {selected.Count} 个副本 ({FormatHelper.FormatBytes(bytes)})";
    }

    private void DupKeepNewest_Click(object sender, RoutedEventArgs e)
    {
        DuplicateFinderService.ApplyAutoSelection(_lastDuplicateGroups, DuplicateKeepStrategy.KeepNewest);
        RebuildDuplicateRows();
    }

    private void DupKeepOldest_Click(object sender, RoutedEventArgs e)
    {
        DuplicateFinderService.ApplyAutoSelection(_lastDuplicateGroups, DuplicateKeepStrategy.KeepOldest);
        RebuildDuplicateRows();
    }

    private void DupKeepShortest_Click(object sender, RoutedEventArgs e)
    {
        DuplicateFinderService.ApplyAutoSelection(_lastDuplicateGroups, DuplicateKeepStrategy.KeepShortestPath);
        RebuildDuplicateRows();
    }

    private void DupQuarantineCancel_Click(object sender, RoutedEventArgs e)
    {
        _dupQuarantineCts?.Cancel();
        DupQuarantineCancelBtn.IsEnabled = false;
        DupQuarantineCancelBtn.Content = "正在停止...";
        DupStatusText.Text = "正在安全停止重复文件隔离（已移入项会自动记账保存）...";
    }

    private async void DupQuarantine_Click(object sender, RoutedEventArgs e)
    {
        if (_isDupQuarantining) return;
        if (!EnsureNoActiveTransaction("重复文件副本移入隔离区")) return;

        var targets = _duplicateRows.Where(r => r.IsSelected).Select(r => r.FullPath).ToList();
        if (targets.Count == 0)
        {
            MessageBox.Show("请先勾选要清理的重复文件副本。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Safety check: warn if user accidentally checked EVERY file in any group
        foreach (var g in _lastDuplicateGroups)
        {
            if (g.Files.All(f => f.IsSelectedForQuarantine))
            {
                var ans = MessageBox.Show(
                    $"注意：至少有一组重复文件的「全部副本」都被勾选了（包含 {g.Files[0].FileName}），这会把所有份都移入隔离区。\n是否仍要继续？",
                    "全部副本已勾选提醒", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (ans != MessageBoxResult.Yes) return;
                break;
            }
        }

        if (!TryBeginExclusiveTransaction("重复文件副本移入隔离区", out var txScope)) return;

        _isDupQuarantining = true;
        try
        {
            _dupQuarantineCts?.Dispose();
            _dupQuarantineCts = new CancellationTokenSource();
            SetDupActionControlsEnabled(false);
            DupQuarantineCancelBtn.Content = "⏹ 停止";
            DupQuarantineCancelBtn.IsEnabled = true;
            DupQuarantineCancelBtn.Visibility = Visibility.Visible;
            DupProgressBar.Visibility = Visibility.Visible;
            var progress = new Progress<string>(msg => DupStatusText.Text = msg);

            OperationSummary summary;
            using (txScope)
            {
                summary = await Task.Run(() =>
                    _quarantineService.MoveBatchToQuarantine(targets, "DuplicateFinder", "重复文件清理副本", progress, _dupQuarantineCts.Token));
            }

            DupQuarantineCancelBtn.Visibility = Visibility.Collapsed;
            RefreshQuarantineView();
            await RefreshDashboardAsync();
            ShowOperationSummary(summary.WasCancelled ? "重复文件隔离已安全停止" : "重复文件副本已移入隔离区", summary, isPurge: false);

            // Remove ONLY actually moved items from current list (preserves untouched items if stopped early!)
            var movedSet = new HashSet<string>(summary.SucceededPaths, StringComparer.OrdinalIgnoreCase);
            foreach (var g in _lastDuplicateGroups)
                g.Files.RemoveAll(f => movedSet.Contains(f.FullPath));
            _lastDuplicateGroups.RemoveAll(g => g.Files.Count < 2);
            RebuildDuplicateRows();
        }
        finally
        {
            txScope?.Dispose();
            _isDupQuarantining = false;
            _dupQuarantineCts?.Dispose();
            _dupQuarantineCts = null;
            SetDupActionControlsEnabled(true);
            DupQuarantineCancelBtn.Visibility = Visibility.Collapsed;
            DupProgressBar.Visibility = Visibility.Collapsed;
        }
    }

    private void SetDupActionControlsEnabled(bool enabled)
    {
        DupQuarantineBtn.IsEnabled = enabled;
        DupScanBtn.IsEnabled = enabled;
        DupKeepNewestBtn.IsEnabled = enabled;
        DupKeepOldestBtn.IsEnabled = enabled;
        DupKeepShortestBtn.IsEnabled = enabled;
        DupGrid.IsEnabled = enabled;
    }

    private void DupRowLocate_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DuplicateFileRow row)
            Win32Native.OpenInExplorer(row.FullPath);
    }
}
