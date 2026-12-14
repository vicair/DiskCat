using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using DiskCat.App.Controls;
using DiskCat.App.Helpers;
using DiskCat.App.ViewModels;
using DiskCat.Core.Models;
using DiskCat.Core.Security;
using DiskCat.Core.Services;
using DiskCat.Core.Storage;
using Microsoft.Win32;

namespace DiskCat.App;

public partial class MainWindow : Window
{
    private readonly AppDataStore _store;
    private readonly DiskHealthService _healthService;
    private readonly QuarantineService _quarantineService;
    private readonly SpaceScannerService _scannerService;
    private readonly RuleCleanerService _ruleCleanerService;
    private readonly JunctionMoverService _moverService;
    private readonly SnapshotDiffService _snapshotService;
    private readonly DuplicateFinderService _duplicateService;
    private readonly DataGridHoverTipController _gridHoverTip;

    private ScanResult? _lastScanResult;
    private ScanNode? _currentSpaceNode;
    private CancellationTokenSource? _spaceCts;

    private List<RuleMatchRow> _junkRows = [];
    private List<RuleMatchRow> _devAiRows = [];
    private List<DuplicateGroup> _lastDuplicateGroups = [];
    private List<DuplicateFileRow> _duplicateRows = [];
    private CancellationTokenSource? _dupCts;
    private CancellationTokenSource? _snapshotCts;
    private CancellationTokenSource? _smartCts;
    private int _smartRefreshVersion;
    private List<QuarantineRow> _allQuarantineRows = [];
    private List<QuarantineRow> _visibleQuarantineRows = [];
    private CancellationTokenSource? _quarantineCts;
    private int _activeTransactions;
    private string? _activeTransactionName;
    private bool _isQuarantineBusy;

    private static readonly (string Title, string Subtitle)[] PageHeaders =
    [
        ("仪表盘总览", "实时掌握各磁盘空间健康状态、物理盘 SMART 指标与 C 盘空间趋势"),
        ("空间占用分析", "多线程高速扫描（严格跳过软链接防重复统计），支持矩形树图逐层下钻"),
        ("常见垃圾清理", "基于可编辑 rules.json 规则库，清理前先移入隔离区，绝不误删聊天记录与系统核心"),
        ("开发与 AI 缓存专清", "集中清理包管理器、大模型权重与 IDE 缓存，并检测 Docker / WSL2 虚拟磁盘"),
        ("C 盘大目录无损搬家", "5 步事务化复制校验并建立 NTFS Junction 联接，旧目录归档隔离区，支持一键搬回"),
        ("体积快照对比", "记录历史目录体积快照，一键对比精准揪出最近偷偷暴涨的文件夹"),
        ("重复文件清理", "三级漏斗极速查重（大小 → 首尾哈希 → 全量 SHA-256），按策略保留并隔离副本"),
        ("专属隔离区与审计日志", "所有清理动作均在此安全暂存，确认不影响软件运行后再手动彻底释放空间"),
        ("命中路径明细", "逐条核对清理规则实际命中的目录与文件，支持在资源管理器中直接定位")
    ];

    public MainWindow()
    {
        Resources["BoolToVis"] = new BooleanToVisibilityConverter();
        InitializeComponent();

        _store = new AppDataStore();
        _healthService = new DiskHealthService(_store);
        _quarantineService = new QuarantineService(_store);
        _scannerService = new SpaceScannerService(_store);
        _ruleCleanerService = new RuleCleanerService(_store, _quarantineService);
        _moverService = new JunctionMoverService(_store, _quarantineService);
        _snapshotService = new SnapshotDiffService(_store, _scannerService);
        _duplicateService = new DuplicateFinderService(_store);

        _gridHoverTip = new DataGridHoverTipController(this);
        _gridHoverTip.Attach(
            SpaceChildrenGrid,
            SpaceTopDirsGrid,
            SpaceTopFilesGrid,
            JunkGrid,
            DevAiGrid,
            WslVhdxGrid,
            MoverCandidatesGrid,
            ManagedJunctionsGrid,
            SnapshotDiffGrid,
            DupGrid,
            QuarantineGrid,
            AuditLogGrid,
            RulePathsGrid);

        WireTreemapEvents();
        SourceInitialized += (_, _) =>
        {
            bool isDark = Application.Current is App a && a.IsDarkTheme;
            ApplyTitleBarTheme(isDark);
        };
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
    }

    private bool EnsureNoActiveTransaction(string operationName)
    {
        if (Volatile.Read(ref _activeTransactions) == 0)
            return true;

        ShowActiveTransactionBlockedMessage(operationName);
        return false;
    }

    private bool TryBeginExclusiveTransaction(string operationName, out IDisposable? scope)
    {
        if (Interlocked.CompareExchange(ref _activeTransactions, 1, 0) != 0)
        {
            ShowActiveTransactionBlockedMessage(operationName);
            scope = null;
            return false;
        }

        Volatile.Write(ref _activeTransactionName, operationName);
        scope = new TransactionScope(this);
        return true;
    }

    private void ShowActiveTransactionBlockedMessage(string requestedOperation)
    {
        var current = Volatile.Read(ref _activeTransactionName) ?? "另一项文件安全事务";
        MessageBox.Show(
            $"当前正在执行「{current}」，请等待其完成或先点击「停止」后，再执行「{requestedOperation}」。\n\n为确保隔离区清单与文件搬迁状态严格一致，同一时间仅允许执行一项清理、搬家或隔离区写操作。",
            "已有安全事务进行中",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private sealed class TransactionScope(MainWindow owner) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Volatile.Write(ref owner._activeTransactionName, null);
                Interlocked.Exchange(ref owner._activeTransactions, 0);
            }
        }
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (Volatile.Read(ref _activeTransactions) > 0)
        {
            e.Cancel = true;
            MessageBox.Show(
                "当前仍有文件搬迁、清理或隔离区安全事务正在执行中。\n\n为防止数据损坏或残留不一致状态，请等待当前安全事务完成后再关闭窗口。",
                "安全事务进行中",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        // Cancel any in-flight read-only scans and SMART queries cleanly on close
        _gridHoverTip.Dispose();
        _spaceCts?.Cancel();
        _dupCts?.Cancel();
        _snapshotCts?.Cancel();
        _smartCts?.Cancel();
    }

    private void WireTreemapEvents()
    {
        SpaceTreemap.NodeDrillDownRequested += node => FocusSpaceNode(node);
        SpaceTreemap.OpenInExplorerRequested += node => Win32Native.OpenInExplorer(node.FullPath);
        SpaceTreemap.QuarantineNodeRequested += node => QuarantineSingleScanNode(node);
        SpaceTreemap.RelocateNodeRequested += node => SendFolderToMover(node.FullPath);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        bool isDark = Application.Current is App a && a.IsDarkTheme;
        ThemeToggleButton.Content = isDark ? "☀️ 切换浅色模式" : "🌙 切换深色模式";
        ApplyTitleBarTheme(isDark);

        UpdatePrivilegeBadge();
        PopulateDefaultPaths();
        await RefreshDashboardAsync();
        RefreshQuarantineView();
        RefreshManagedJunctions();
        RefreshSnapshotLists();
        RefreshWslDisks();
    }

    private void UpdatePrivilegeBadge()
    {
        bool admin = Win32Native.IsRunningAsAdministrator();
        PrivilegeStatusText.Text = admin ? "🛡️ 管理员模式（全功能已解锁）" : "标准权限模式（日常使用足够）";
        ElevateButton.Visibility = admin ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PopulateDefaultPaths()
    {
        var drives = _healthService.GetLogicalDrives(recordHistory: false);
        SpacePathCombo.Items.Clear();
        foreach (var d in drives)
            SpacePathCombo.Items.Add(d.Name);

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
            SpacePathCombo.Items.Add(userProfile);

        if (SpacePathCombo.Items.Count > 0)
            SpacePathCombo.SelectedIndex = 0;

        DupRootBox.Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        // Suggest largest non-system drive for Junction Mover target
        var bestTargetDrive = drives
            .Where(d => !d.IsSystemDrive)
            .OrderByDescending(d => d.FreeBytes)
            .FirstOrDefault();

        MoverTargetBox.Text = bestTargetDrive is not null
            ? Path.Combine(bestTargetDrive.Name, "DiskCat_Moved")
            : @"D:\DiskCat_Moved";
    }

    private void SwitchPage(int index)
    {
        _gridHoverTip.Hide();
        UIElement[] views = [ViewDashboard, ViewSpace, ViewJunk, ViewDevAi, ViewMover, ViewSnapshot, ViewDuplicate, ViewQuarantine, ViewRulePaths];
        RadioButton[] navs = [NavDashboard, NavSpace, NavJunk, NavDevAi, NavMover, NavSnapshot, NavDuplicate, NavQuarantine, NavRulePaths];

        for (int i = 0; i < views.Length; i++)
            views[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;

        if (index >= 0 && index < navs.Length)
        {
            if (navs[index].IsChecked != true)
                navs[index].IsChecked = true;
            navs[index].BringIntoView();
        }

        if (index >= 0 && index < PageHeaders.Length)
        {
            HeaderTitleText.Text = PageHeaders[index].Title;
            HeaderSubtitleText.Text = PageHeaders[index].Subtitle;
        }

        if (index == 7) RefreshQuarantineView();
        if (index == 4) RefreshManagedJunctions();
        if (index == 5) RefreshSnapshotLists();
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (sender is RadioButton rb && int.TryParse(rb.Tag?.ToString(), out int idx))
            SwitchPage(idx);
    }

    private void TopQuarantinePill_Click(object sender, RoutedEventArgs e) => SwitchPage(7);

    private async void RefreshAllButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshDashboardAsync();
        RefreshQuarantineView();
        RefreshManagedJunctions();
        RefreshSnapshotLists();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private void ApplyTitleBarTheme(bool dark)
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int value = dark ? 1 : 0;
            // DWMWA_USE_IMMERSIVE_DARK_MODE (20 on Win11/Win10 2004+, fallback 19)
            if (DwmSetWindowAttribute(hwnd, 20, ref value, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref value, sizeof(int));
        }
        catch { }
    }

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (Application.Current is App app)
        {
            _gridHoverTip.Hide();
            bool nextDark = !app.IsDarkTheme;
            app.ApplyTheme(nextDark);
            ApplyTitleBarTheme(nextDark);
            _store.SaveSettings(new UserSettings { IsDarkTheme = nextDark });
            ThemeToggleButton.Content = nextDark ? "☀️ 切换浅色模式" : "🌙 切换深色模式";
            SpaceTrendChart.InvalidateVisual();
            SpaceTreemap.InvalidateVisual();
            RenderDriveCards(_healthService.GetLogicalDrives(recordHistory: false));
        }
    }

    private void ElevateButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureNoActiveTransaction("以管理员重启")) return;

        var app = Application.Current as App;
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return;
            app?.ReleaseSingleInstanceMutex();
            Process.Start(new ProcessStartInfo(exePath, "--elevated-restart") { UseShellExecute = true, Verb = "runas" });
            Close();
        }
        catch
        {
            // User declined UAC prompt: re-acquire single-instance mutex
            app?.TryReacquireSingleInstanceMutex();
        }
    }

    // ==================== DASHBOARD ====================

    private async Task RefreshDashboardAsync()
    {
        var drives = _healthService.GetLogicalDrives(recordHistory: true);
        var stats = _store.LoadDashboardStats();
        var qEntries = _quarantineService.GetAllEntries();
        var junctions = _moverService.GetManagedJunctions();

        var sysDrive = drives.FirstOrDefault(d => d.IsSystemDrive) ?? drives.FirstOrDefault();
        if (sysDrive is not null)
        {
            KpiSystemFreeText.Text = FormatHelper.FormatBytes(sysDrive.FreeBytes);
            KpiSystemFreeText.SetResourceReference(TextBlock.ForegroundProperty, FormatHelper.StatusBrushKey(sysDrive.UsedPercent));
            KpiSystemDetailText.Text = $"总容量 {FormatHelper.FormatBytes(sysDrive.TotalBytes)} · 已用 {sysDrive.UsedPercent:F1}%";
        }

        long qBytes = qEntries.Sum(x => x.SizeBytes);
        KpiQuarantineSizeText.Text = FormatHelper.FormatBytes(qBytes);
        KpiQuarantineCountText.Text = $"共 {qEntries.Count} 项，随时可还原或清空";

        KpiFreedTotalText.Text = FormatHelper.FormatBytes(stats.TotalFreedBytes);
        KpiCleanRunsText.Text = $"累计完成 {stats.TotalCleanRuns} 次彻底释放";

        KpiJunctionCountText.Text = $"{junctions.Count} 个";
        KpiJunctionSavedText.Text = $"已为 C 盘无损腾出 {FormatHelper.FormatBytes(junctions.Sum(j => j.SizeBytes))}";

        UpdateQuarantineBadges(qEntries.Count, qBytes);
        RenderDriveCards(drives);

        var sysName = sysDrive?.Name ?? "C:\\";
        var trendPoints = stats.SpaceHistory
            .Where(p => string.Equals(p.DriveName, sysName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        SpaceTrendChart.SetData(trendPoints);

        // Single-flight async physical disk SMART query (cancels prior in-flight powershell.exe if user refreshes repeatedly)
        _smartCts?.Cancel();
        _smartCts?.Dispose();
        _smartCts = new CancellationTokenSource();
        var smartToken = _smartCts.Token;
        int myVersion = Interlocked.Increment(ref _smartRefreshVersion);

        HealthRefreshHint.Text = "正在查询 SMART...";
        var disks = await _healthService.GetPhysicalDiskHealthAsync(smartToken);
        if (!smartToken.IsCancellationRequested && myVersion == Volatile.Read(ref _smartRefreshVersion))
        {
            RenderPhysicalDisks(disks);
        }
    }

    private void UpdateQuarantineBadges(int count, long totalBytes)
    {
        TopQuarantineSummaryText.Text = $"{count} 项 ({FormatHelper.FormatBytes(totalBytes)})";
        SidebarQuarantineCount.Text = count.ToString();
        SidebarQuarantineBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderDriveCards(List<DriveOverview> drives)
    {
        DrivesCardsPanel.Children.Clear();
        foreach (var d in drives)
        {
            var card = new Border
            {
                Width = 220,
                Margin = new Thickness(0, 0, 12, 10),
                Padding = new Thickness(14, 12, 14, 12),
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            card.SetResourceReference(Border.BackgroundProperty, "CardAltBgBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var ring = new RingGaugeControl
            {
                Width = 64,
                Height = 64,
                Percentage = d.UsedPercent,
                SubLabel = "已用",
                StrokeThickness = 7
            };
            Grid.SetColumn(ring, 0);
            grid.Children.Add(ring);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            info.Children.Add(new TextBlock
            {
                Text = $"{d.Name.TrimEnd('\\')}  {d.VolumeLabel}",
                FontWeight = FontWeights.Bold,
                FontSize = 13.5,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var freeTb = new TextBlock
            {
                Text = $"可用 {FormatHelper.FormatBytes(d.FreeBytes)}",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 3, 0, 2)
            };
            freeTb.SetResourceReference(TextBlock.ForegroundProperty, FormatHelper.StatusBrushKey(d.UsedPercent));
            info.Children.Add(freeTb);

            var totalTb = new TextBlock
            {
                Text = $"共 {FormatHelper.FormatBytes(d.TotalBytes)} · {d.DriveFormat}",
                FontSize = 11
            };
            totalTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            info.Children.Add(totalTb);

            Grid.SetColumn(info, 1);
            grid.Children.Add(info);
            card.Child = grid;

            var drivePath = d.Name;
            card.MouseLeftButtonUp += (_, _) =>
            {
                SpacePathCombo.Text = drivePath;
                SwitchPage(1);
                _ = StartSpaceScanAsync(drivePath);
            };

            DrivesCardsPanel.Children.Add(card);
        }
    }

    private void RenderPhysicalDisks(List<PhysicalDiskHealth> disks)
    {
        PhysicalDisksPanel.Children.Clear();
        if (disks.Count == 0)
        {
            HealthRefreshHint.Text = "未获取到硬件 SMART";
            var tb = new TextBlock
            {
                Text = "当前权限或虚拟化磁盘暂不支持直接读取物理 SMART 指标，逻辑磁盘监控正常工作。",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            PhysicalDisksPanel.Children.Add(tb);
            return;
        }

        HealthRefreshHint.Text = $"已检测 {disks.Count} 块物理盘";
        foreach (var disk in disks)
        {
            var box = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 8)
            };
            box.SetResourceReference(Border.BackgroundProperty, "CardAltBgBrush");
            box.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

            var sp = new StackPanel();
            var top = new DockPanel();
            top.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(disk.FriendlyName) ? "物理存储设备" : disk.FriendlyName,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            bool healthy = string.Equals(disk.HealthStatus, "Healthy", StringComparison.OrdinalIgnoreCase);
            var badge = new Border
            {
                Background = new SolidColorBrush(healthy ? Color.FromRgb(5, 150, 105) : Color.FromRgb(217, 119, 6)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(8, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right
            };
            DockPanel.SetDock(badge, Dock.Right);
            badge.Child = new TextBlock { Text = healthy ? "健康" : disk.HealthStatus, Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold };
            top.Children.Insert(0, badge);
            sp.Children.Add(top);

            var details = new List<string>
            {
                $"{disk.MediaType} ({disk.BusType})",
                FormatHelper.FormatBytes(disk.SizeBytes)
            };
            if (disk.TemperatureC.HasValue) details.Add($"温度 {disk.TemperatureC}°C");
            if (disk.WearPercent.HasValue) details.Add($"磨损 {disk.WearPercent}%");
            if (disk.PowerOnHours.HasValue && disk.PowerOnHours > 0) details.Add($"通电 {disk.PowerOnHours}h");

            var sub = new TextBlock
            {
                Text = string.Join("  ·  ", details),
                FontSize = 11.5,
                Margin = new Thickness(0, 5, 0, 0)
            };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            sp.Children.Add(sub);

            box.Child = sp;
            PhysicalDisksPanel.Children.Add(box);
        }
    }

    private void QuickScanC_Click(object sender, RoutedEventArgs e)
    {
        SpacePathCombo.Text = "C:\\";
        SwitchPage(1);
        _ = StartSpaceScanAsync("C:\\");
    }

    private void QuickScanJunk_Click(object sender, RoutedEventArgs e)
    {
        SwitchPage(2);
        _ = RunJunkScanAsync();
    }

    private void QuickScanDevAi_Click(object sender, RoutedEventArgs e)
    {
        SwitchPage(3);
        _ = RunDevAiScanAsync();
    }

    private void QuickOpenMover_Click(object sender, RoutedEventArgs e)
    {
        SwitchPage(4);
        MoverScanCandidates_Click(sender, e);
    }

    // ==================== SPACE ANALYZER ====================

    private void SpaceBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择要分析空间占用的目录" };
        if (dlg.ShowDialog() == true)
            SpacePathCombo.Text = dlg.FolderName;
    }

    private async void SpaceScan_Click(object sender, RoutedEventArgs e)
    {
        var target = SpacePathCombo.Text.Trim();
        if (string.IsNullOrWhiteSpace(target)) return;
        await StartSpaceScanAsync(target);
    }

    private void SpaceCancel_Click(object sender, RoutedEventArgs e) => _spaceCts?.Cancel();

    private async Task StartSpaceScanAsync(string targetPath)
    {
        _spaceCts?.Cancel();
        _spaceCts = new CancellationTokenSource();
        var ct = _spaceCts.Token;

        SpaceScanBtn.IsEnabled = false;
        SpaceCancelBtn.Visibility = Visibility.Visible;
        SpaceProgressBar.Visibility = Visibility.Visible;
        SpaceSaveSnapshotBtn.IsEnabled = false;
        SpaceStatusText.Text = $"正在扫描 {targetPath} ...";

        var progress = new Progress<ScanProgressInfo>(p =>
        {
            SpaceStatusText.Text = $"已扫 {p.FilesScanned:N0} 文件 / {p.FoldersScanned:N0} 目录 · {FormatHelper.FormatBytes(p.TotalBytesScanned)} · 跳过软链/受限 {p.SkippedCount}";
        });

        try
        {
            var result = await _scannerService.ScanAsync(targetPath, progress, ct);
            _lastScanResult = result;
            FocusSpaceNode(result.Root);

            SpaceTopDirsGrid.ItemsSource = result.TopDirectories.Select(d => ToSpaceRow(d, result.Root.SizeBytes)).ToList();
            SpaceTopFilesGrid.ItemsSource = result.TopFiles.Select(f => ToSpaceRow(f, result.Root.SizeBytes)).ToList();

            SpaceStatusText.Text = $"完成！耗时 {result.Elapsed.TotalSeconds:F1}s · {result.TotalFiles:N0} 文件 · 共 {FormatHelper.FormatBytes(result.Root.SizeBytes)}（跳过 {result.SkippedEntries} 项软链/无权限）";
            SpaceSaveSnapshotBtn.IsEnabled = true;
        }
        catch (OperationCanceledException)
        {
            SpaceStatusText.Text = "扫描已取消";
        }
        catch (Exception ex)
        {
            SpaceStatusText.Text = $"扫描失败: {ex.Message}";
            MessageBox.Show($"扫描失败：\n{ex.Message}", "空间分析", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            SpaceScanBtn.IsEnabled = true;
            SpaceCancelBtn.Visibility = Visibility.Collapsed;
            SpaceProgressBar.Visibility = Visibility.Collapsed;
        }
    }

    private void FocusSpaceNode(ScanNode node)
    {
        _currentSpaceNode = node;
        SpaceBreadcrumbText.Text = $"{node.FullPath}  ({FormatHelper.FormatBytes(node.SizeBytes)})";
        SpaceUpBtn.IsEnabled = node.Parent is not null;
        SpaceTreemap.SetNode(node);

        SpaceChildrenGrid.ItemsSource = node.Children
            .Select(c => ToSpaceRow(c, node.SizeBytes))
            .ToList();
    }

    private static SpaceItemRow ToSpaceRow(ScanNode node, long parentBytes)
    {
        double pct = parentBytes > 0 ? Math.Round(node.SizeBytes * 100.0 / parentBytes, 1) : 0;
        return new SpaceItemRow
        {
            Node = node,
            PercentValue = pct,
            PercentText = $"{pct:F1}%"
        };
    }

    private void SpaceUp_Click(object sender, RoutedEventArgs e)
    {
        if (_currentSpaceNode?.Parent is not null)
            FocusSpaceNode(_currentSpaceNode.Parent);
    }

    private void SpaceGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGrid dg && dg.SelectedItem is SpaceItemRow row && row.Node.IsDirectory)
            FocusSpaceNode(row.Node);
    }

    private void SpaceRowLocate_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SpaceItemRow row)
            Win32Native.OpenInExplorer(row.FullPath);
    }

    private void SpaceRowQuarantine_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SpaceItemRow row)
            QuarantineSingleScanNode(row.Node);
    }

    private void SpaceRowMove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SpaceItemRow row)
        {
            if (!row.Node.IsDirectory)
            {
                MessageBox.Show("无损搬家仅支持文件夹目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            SendFolderToMover(row.FullPath);
        }
    }

    private void SendFolderToMover(string folderPath)
    {
        MoverSourceBox.Text = folderPath;
        SwitchPage(4);
    }

    private async void QuarantineSingleScanNode(ScanNode node)
    {
        if (!EnsureNoActiveTransaction("空间占用单条移入隔离区")) return;

        var confirm = MessageBox.Show(
            $"确定将以下项目移入「专属隔离区」？\n\n{node.FullPath}\n大小：{FormatHelper.FormatBytes(node.SizeBytes)}\n\n移入后不会立即彻底删除，你随时可以在隔离区一键还原。",
            "移入隔离区确认",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        if (!TryBeginExclusiveTransaction("空间占用单条移入隔离区", out var txScope)) return;

        QuarantineEntry? entry;
        string? err = null;
        try
        {
            using (txScope)
            {
                entry = await Task.Run(() =>
                    _quarantineService.MoveToQuarantine(node.FullPath, "SpaceAnalyzer", "从空间占用分析手动移入", out err));
            }
        }
        finally
        {
            txScope?.Dispose();
        }

        if (entry is null)
        {
            MessageBox.Show($"未能移入隔离区：\n{err}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        RemoveNodeFromLastScanAndRefreshUi(node);
        RefreshQuarantineView();
        await RefreshDashboardAsync();
        MessageBox.Show($"已安全移入隔离区！\n可在左侧「专属隔离区」随时还原或确认后彻底释放空间。", "已隔离", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void RemoveNodeFromLastScanAndRefreshUi(ScanNode quarantinedNode)
    {
        if (_lastScanResult is null) return;

        var normTarget = PathGuard.Normalize(quarantinedNode.FullPath);
        long removedBytes = quarantinedNode.SizeBytes;
        int removedFiles = quarantinedNode.IsDirectory ? quarantinedNode.FileCount : Math.Max(1, quarantinedNode.FileCount);
        int removedFolders = quarantinedNode.IsDirectory ? 1 + quarantinedNode.FolderCount : 0;

        // Locate the tree node (direct Parent reference or path fallback)
        ScanNode? treeNode = quarantinedNode.Parent is not null
            ? quarantinedNode
            : FindScanNodeByPath(_lastScanResult.Root, normTarget);

        if (treeNode?.Parent is not null)
        {
            bool removedDirectly = treeNode.Parent.Children.Remove(treeNode);
            if (!removedDirectly && !treeNode.IsDirectory)
            {
                AdjustAggregateRemainderChild(treeNode.Parent, removedBytes, removedFiles);
            }

            DeductAncestors(treeNode.Parent, removedBytes, removedFiles, removedFolders);
        }
        else if (!string.Equals(PathGuard.Normalize(_lastScanResult.Root.FullPath), normTarget, StringComparison.OrdinalIgnoreCase))
        {
            // Fallback for aggregated small file whose exact ScanNode was folded into "[其余 N 个较小文件]"
            var parentPath = Path.GetDirectoryName(normTarget);
            if (!string.IsNullOrEmpty(parentPath))
            {
                var parentNode = FindScanNodeByPath(_lastScanResult.Root, PathGuard.Normalize(parentPath));
                if (parentNode is not null)
                {
                    if (!quarantinedNode.IsDirectory)
                        AdjustAggregateRemainderChild(parentNode, removedBytes, removedFiles);
                    DeductAncestors(parentNode, removedBytes, removedFiles, removedFolders);
                }
            }
        }

        _lastScanResult.TotalFiles = Math.Max(0, _lastScanResult.TotalFiles - removedFiles);
        _lastScanResult.TotalFolders = Math.Max(0, _lastScanResult.TotalFolders - removedFolders);

        // Synchronously prune TopFiles and TopDirectories (including descendants of a quarantined folder)
        _lastScanResult.TopFiles.RemoveAll(f => PathGuard.IsSubPathOrEqual(f.FullPath, normTarget));
        _lastScanResult.TopDirectories.RemoveAll(d => PathGuard.IsSubPathOrEqual(d.FullPath, normTarget));

        SpaceTopDirsGrid.ItemsSource = _lastScanResult.TopDirectories
            .Select(d => ToSpaceRow(d, _lastScanResult.Root.SizeBytes))
            .ToList();
        SpaceTopFilesGrid.ItemsSource = _lastScanResult.TopFiles
            .Select(f => ToSpaceRow(f, _lastScanResult.Root.SizeBytes))
            .ToList();

        // If current focus was the quarantined folder or one of its descendants, step back to nearest surviving parent
        var focus = _currentSpaceNode ?? _lastScanResult.Root;
        while (focus.Parent is not null && PathGuard.IsSubPathOrEqual(focus.FullPath, normTarget))
        {
            focus = focus.Parent;
        }
        if (PathGuard.IsSubPathOrEqual(focus.FullPath, normTarget))
            focus = _lastScanResult.Root;

        FocusSpaceNode(focus);
    }

    private static ScanNode? FindScanNodeByPath(ScanNode root, string normalizedPath)
    {
        if (string.Equals(PathGuard.Normalize(root.FullPath), normalizedPath, StringComparison.OrdinalIgnoreCase))
            return root;

        var stack = new Stack<ScanNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            foreach (var child in cur.Children)
            {
                if (child.Name.StartsWith("[其余 ", StringComparison.Ordinal))
                    continue;
                var childNorm = PathGuard.Normalize(child.FullPath);
                if (string.Equals(childNorm, normalizedPath, StringComparison.OrdinalIgnoreCase))
                    return child;
                if (child.IsDirectory && PathGuard.IsSubPathOrEqual(normalizedPath, childNorm))
                    stack.Push(child);
            }
        }
        return null;
    }

    private static void AdjustAggregateRemainderChild(ScanNode parentDir, long removedBytes, int removedFiles)
    {
        var agg = parentDir.Children.FirstOrDefault(c => !c.IsDirectory && c.Name.StartsWith("[其余 ", StringComparison.Ordinal));
        if (agg is null) return;

        agg.SizeBytes = Math.Max(0, agg.SizeBytes - removedBytes);
        agg.FileCount = Math.Max(0, agg.FileCount - removedFiles);
        if (agg.FileCount <= 0)
            parentDir.Children.Remove(agg);
        else
            agg.Name = $"[其余 {agg.FileCount} 个较小文件]";
    }

    private static void DeductAncestors(ScanNode startParent, long removedBytes, int removedFiles, int removedFolders)
    {
        var cur = startParent;
        while (cur is not null)
        {
            cur.SizeBytes = Math.Max(0, cur.SizeBytes - removedBytes);
            cur.FileCount = Math.Max(0, cur.FileCount - removedFiles);
            cur.FolderCount = Math.Max(0, cur.FolderCount - removedFolders);
            cur = cur.Parent;
        }
    }

    private void SpaceSaveSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (_lastScanResult is null) return;
        var meta = _snapshotService.SaveFromScanResult(_lastScanResult);
        RefreshSnapshotLists();
        MessageBox.Show($"已保存目录体积快照：\n{meta.Label}\n共记录 {meta.TrackedDirectories} 个目录。", "快照已保存", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ==================== QUARANTINE VAULT & AUDIT LOG ====================

    private void RefreshQuarantineView()
    {
        var entries = _quarantineService.GetAllEntries();
        _allQuarantineRows = entries.Select(e => new QuarantineRow { Entry = e }).ToList();
        ApplyQuarantineFilter();

        long totalBytes = entries.Sum(e => e.SizeBytes);
        UpdateQuarantineBadges(entries.Count, totalBytes);

        AuditLogGrid.ItemsSource = _store.LoadAuditLogs(200)
            .Select(a => new AuditLogRow { Entry = a })
            .ToList();
    }

    private void ApplyQuarantineFilter()
    {
        var kw = QuarantineSearchBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(kw))
        {
            _visibleQuarantineRows = _allQuarantineRows.ToList();
        }
        else
        {
            _visibleQuarantineRows = _allQuarantineRows
                .Where(r => r.DisplayName.Contains(kw, StringComparison.OrdinalIgnoreCase)
                         || r.OriginalPath.Contains(kw, StringComparison.OrdinalIgnoreCase)
                         || r.SourceModule.Contains(kw, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var visibleSet = new HashSet<QuarantineRow>(_visibleQuarantineRows);
            foreach (var hidden in _allQuarantineRows)
            {
                if (!visibleSet.Contains(hidden) && hidden.IsSelected)
                    hidden.IsSelected = false;
            }
        }

        QuarantineGrid.ItemsSource = _visibleQuarantineRows;
        UpdateQuarantineHeaderInfo();
    }

    private void UpdateQuarantineHeaderInfo()
    {
        if (_allQuarantineRows.Count == 0)
        {
            QuarantineHeaderInfo.Text = "隔离区当前为空";
            return;
        }

        var kw = QuarantineSearchBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(kw))
        {
            long totalBytes = _allQuarantineRows.Sum(e => e.Entry.SizeBytes);
            QuarantineHeaderInfo.Text = $"共 {_allQuarantineRows.Count} 项 · 暂存 {FormatHelper.FormatBytes(totalBytes)}";
        }
        else
        {
            long visBytes = _visibleQuarantineRows.Sum(e => e.Entry.SizeBytes);
            QuarantineHeaderInfo.Text = $"筛选显示 {_visibleQuarantineRows.Count}/{_allQuarantineRows.Count} 项 · 可见 {FormatHelper.FormatBytes(visBytes)}";
        }
    }

    private void SetQuarantineControlsEnabled(bool enabled)
    {
        QuarantineSearchBox.IsEnabled = enabled;
        QuarantineSelectAllBtn.IsEnabled = enabled;
        QuarantineRestoreBtn.IsEnabled = enabled;
        QuarantineOpenVaultBtn.IsEnabled = enabled;
        QuarantineOpenOriginalBtn.IsEnabled = enabled;
        QuarantinePurgeExpiredBtn.IsEnabled = enabled;
        QuarantinePurgeSelectedBtn.IsEnabled = enabled;
        QuarantinePurgeAllBtn.IsEnabled = enabled;
        QuarantineGrid.IsEnabled = enabled;
    }

    private void DataGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid) return;
        var row = FindAncestorDataGridRow(e.OriginalSource as DependencyObject);
        if (row is null || row.Item is null) return;

        if (grid.SelectionMode != DataGridSelectionMode.Single)
            grid.SelectedItems.Clear();

        grid.SelectedItem = row.Item;
        grid.CurrentItem = row.Item;
        row.IsSelected = true;
        row.Focus();
    }

    private static DataGridRow? FindAncestorDataGridRow(DependencyObject? source)
    {
        var cur = source;
        while (cur is not null)
        {
            if (cur is DataGridRow row) return row;
            if (cur is DataGridColumnHeader or ScrollBar or DataGrid) return null;

            cur = cur is Visual or Visual3D
                ? VisualTreeHelper.GetParent(cur)
                : LogicalTreeHelper.GetParent(cur);
        }
        return null;
    }

    private void QuarantineOpenVault_Click(object sender, RoutedEventArgs e)
    {
        if (_isQuarantineBusy) return;
        if (QuarantineGrid.SelectedItem is not QuarantineRow row)
        {
            MessageBox.Show("请先在隔离区列表中左键或右键选中一条记录，再点击「查看隔离区实体」。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var status = Win32Native.TryOpenInExplorer(row.QuarantinePath, fallbackToExistingAncestor: false, out _);
        if (status == ExplorerLocateStatus.NotFound)
        {
            MessageBox.Show(
                $"未找到隔离区实体文件或目录（可能已被外部移动、删除，或所在磁盘未就绪）：\n\n{row.QuarantinePath}",
                "定位隔离区实体失败",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        else if (status == ExplorerLocateStatus.Failed)
        {
            MessageBox.Show(
                $"无法启动资源管理器打开以下隔离区实体：\n\n{row.QuarantinePath}",
                "打开资源管理器失败",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void QuarantineOpenOriginal_Click(object sender, RoutedEventArgs e)
    {
        if (_isQuarantineBusy) return;
        if (QuarantineGrid.SelectedItem is not QuarantineRow row)
        {
            MessageBox.Show("请先在隔离区列表中左键或右键选中一条记录，再点击「定位原目录」。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var status = Win32Native.TryOpenInExplorer(row.OriginalPath, fallbackToExistingAncestor: true, out var resolvedPath);
        if (status == ExplorerLocateStatus.NotFound)
        {
            MessageBox.Show(
                $"原路径及其所有上级目录均不存在（对应磁盘或目录可能已移除）：\n\n{row.OriginalPath}",
                "定位原目录失败",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        else if (status == ExplorerLocateStatus.Failed)
        {
            MessageBox.Show(
                $"无法启动资源管理器打开以下路径：\n\n{resolvedPath ?? row.OriginalPath}",
                "打开资源管理器失败",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void QuarantineSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyQuarantineFilter();

    private void QuarantineSelectAll_Click(object sender, RoutedEventArgs e)
    {
        if (_visibleQuarantineRows.Count == 0) return;
        bool anyUnchecked = _visibleQuarantineRows.Any(r => !r.IsSelected);
        foreach (var r in _visibleQuarantineRows) r.IsSelected = anyUnchecked;
    }

    private void QuarantineCancel_Click(object sender, RoutedEventArgs e)
    {
        _quarantineCts?.Cancel();
        QuarantineCancelBtn.IsEnabled = false;
        QuarantineCancelBtn.Content = "正在停止...";
        QuarantineHeaderInfo.Text = "正在安全停止（当前单步完成后立即保存清单）...";
    }

    private void BeginQuarantineBatchUi()
    {
        _quarantineCts?.Dispose();
        _quarantineCts = new CancellationTokenSource();
        SetQuarantineControlsEnabled(false);
        QuarantineCancelBtn.Content = "⏹ 停止";
        QuarantineCancelBtn.IsEnabled = true;
        QuarantineCancelBtn.Visibility = Visibility.Visible;
        QuarantineProgressBar.Visibility = Visibility.Visible;
    }

    private void EndQuarantineBatchUi()
    {
        _isQuarantineBusy = false;
        _quarantineCts?.Dispose();
        _quarantineCts = null;
        SetQuarantineControlsEnabled(true);
        QuarantineCancelBtn.Visibility = Visibility.Collapsed;
        QuarantineProgressBar.Visibility = Visibility.Collapsed;
    }

    private async void QuarantineRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_isQuarantineBusy) return;
        if (!EnsureNoActiveTransaction("隔离区还原")) return;

        var selected = _visibleQuarantineRows.Where(r => r.IsSelected).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("请先在当前可见列表中勾选要还原的隔离条目。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        long bytes = selected.Sum(x => x.Entry.SizeBytes);
        string filterHint = string.IsNullOrWhiteSpace(QuarantineSearchBox.Text.Trim()) ? "" : "\n（仅操作当前搜索筛选可见的已勾选项）";
        if (MessageBox.Show(
            $"确定还原选中的 {selected.Count} 项隔离内容（共 {FormatHelper.FormatBytes(bytes)}）回原路径？{filterHint}",
            "隔离区还原确认", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        if (!TryBeginExclusiveTransaction("隔离区还原", out var txScope)) return;

        _isQuarantineBusy = true;
        try
        {
            BeginQuarantineBatchUi();
            var progress = new Progress<string>(msg => QuarantineHeaderInfo.Text = msg);
            var ids = selected.Select(r => r.Entry.Id).ToList();
            OperationSummary summary;
            using (txScope)
            {
                summary = await Task.Run(() => _quarantineService.RestoreEntries(ids, progress, _quarantineCts!.Token));
            }
            QuarantineCancelBtn.Visibility = Visibility.Collapsed;
            RefreshQuarantineView();
            await RefreshDashboardAsync();
            ShowOperationSummary(summary.WasCancelled ? "隔离区还原已安全停止" : "隔离区还原结果", summary, isPurge: false);
        }
        finally
        {
            txScope?.Dispose();
            EndQuarantineBatchUi();
        }
    }

    private async void QuarantinePurgeExpired_Click(object sender, RoutedEventArgs e)
    {
        if (_isQuarantineBusy) return;
        if (!EnsureNoActiveTransaction("清空过期隔离条目")) return;

        var expired = _allQuarantineRows.Where(r => r.IsExpired).ToList();
        if (expired.Count == 0)
        {
            MessageBox.Show("当前没有超过保留期（7天）的隔离条目。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        long bytes = expired.Sum(x => x.Entry.SizeBytes);
        if (MessageBox.Show($"确定彻底删除 {expired.Count} 项已超 7 天的隔离文件（将真正释放 {FormatHelper.FormatBytes(bytes)}）？\n彻底删除后无法还原。",
            "彻底清空确认", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        if (!TryBeginExclusiveTransaction("清空过期隔离条目", out var txScope)) return;

        _isQuarantineBusy = true;
        try
        {
            BeginQuarantineBatchUi();
            var progress = new Progress<string>(msg => QuarantineHeaderInfo.Text = msg);
            OperationSummary summary;
            using (txScope)
            {
                summary = await Task.Run(() => _quarantineService.PurgeExpiredEntries(progress, _quarantineCts!.Token));
            }
            QuarantineCancelBtn.Visibility = Visibility.Collapsed;
            RefreshQuarantineView();
            await RefreshDashboardAsync();
            ShowOperationSummary(summary.WasCancelled ? "清理过期条目已安全停止" : "已彻底清空过期条目", summary, isPurge: true);
        }
        finally
        {
            txScope?.Dispose();
            EndQuarantineBatchUi();
        }
    }

    private async void QuarantinePurgeSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_isQuarantineBusy) return;
        if (!EnsureNoActiveTransaction("彻底删除选中隔离条目")) return;

        var selected = _visibleQuarantineRows.Where(r => r.IsSelected).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("请先在当前可见列表中勾选要彻底删除的隔离条目。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        long bytes = selected.Sum(x => x.Entry.SizeBytes);
        string filterHint = string.IsNullOrWhiteSpace(QuarantineSearchBox.Text.Trim()) ? "" : "\n（仅操作当前搜索筛选可见的已勾选项，隐藏项不受影响）";
        if (MessageBox.Show($"确定彻底删除选中的 {selected.Count} 项隔离内容（将真正释放 {FormatHelper.FormatBytes(bytes)} 磁盘空间）？{filterHint}\n\n注意：彻底删除后不可恢复！",
            "永久删除确认", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        if (!TryBeginExclusiveTransaction("彻底删除选中隔离条目", out var txScope)) return;

        _isQuarantineBusy = true;
        try
        {
            BeginQuarantineBatchUi();
            var progress = new Progress<string>(msg => QuarantineHeaderInfo.Text = msg);
            var ids = selected.Select(x => x.Entry.Id).ToList();
            OperationSummary summary;
            using (txScope)
            {
                summary = await Task.Run(() => _quarantineService.PurgeEntries(ids, progress, _quarantineCts!.Token));
            }
            QuarantineCancelBtn.Visibility = Visibility.Collapsed;
            RefreshQuarantineView();
            await RefreshDashboardAsync();
            ShowOperationSummary(summary.WasCancelled ? "彻底删除已安全停止" : "已彻底删除选中项", summary, isPurge: true);
        }
        finally
        {
            txScope?.Dispose();
            EndQuarantineBatchUi();
        }
    }

    private async void QuarantinePurgeAll_Click(object sender, RoutedEventArgs e)
    {
        if (_isQuarantineBusy || _allQuarantineRows.Count == 0) return;
        if (!EnsureNoActiveTransaction("清空全部隔离区")) return;

        long bytes = _allQuarantineRows.Sum(x => x.Entry.SizeBytes);
        if (MessageBox.Show($"确定彻底清空整个隔离区的全部 {_allQuarantineRows.Count} 项文件（将真正释放 {FormatHelper.FormatBytes(bytes)}）？\n\n注意：清空后不可恢复！",
            "清空全部隔离区", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        if (!TryBeginExclusiveTransaction("清空全部隔离区", out var txScope)) return;

        _isQuarantineBusy = true;
        try
        {
            BeginQuarantineBatchUi();
            var progress = new Progress<string>(msg => QuarantineHeaderInfo.Text = msg);
            var ids = _allQuarantineRows.Select(x => x.Entry.Id).ToList();
            OperationSummary summary;
            using (txScope)
            {
                summary = await Task.Run(() => _quarantineService.PurgeEntries(ids, progress, _quarantineCts!.Token));
            }
            QuarantineCancelBtn.Visibility = Visibility.Collapsed;
            RefreshQuarantineView();
            await RefreshDashboardAsync();
            ShowOperationSummary(summary.WasCancelled ? "清空隔离区已安全停止" : "隔离区已彻底清空", summary, isPurge: true);
        }
        finally
        {
            txScope?.Dispose();
            EndQuarantineBatchUi();
        }
    }

    private static void ShowOperationSummary(string title, OperationSummary summary, bool isPurge)
    {
        var actionWord = isPurge ? "彻底释放" : "处理";
        var msg = summary.WasCancelled
            ? $"⏹ 操作已安全停止\n已成功{actionWord} {summary.SucceededCount} 项（{FormatHelper.FormatBytes(summary.AffectedBytes)}），已全部安全记账。\n剩余 {summary.RemainingCount} 项未处理，保持原状。"
            : $"成功{actionWord} {summary.SucceededCount} 项（{FormatHelper.FormatBytes(summary.AffectedBytes)}）";
        if (summary.SkippedCount > 0)
        {
            msg += $"\n\n跳过 {summary.SkippedCount} 项（可能被占用或受系统保护）：\n";
            msg += string.Join("\n", summary.Failures.Take(6).Select(f => $"• {Path.GetFileName(f.Path)}: {f.Reason}"));
            if (summary.Failures.Count > 6) msg += $"\n... 以及其余 {summary.Failures.Count - 6} 项（详见审计日志）";
        }
        var icon = (summary.SkippedCount > 0 || summary.WasCancelled) ? MessageBoxImage.Warning : MessageBoxImage.Information;
        MessageBox.Show(msg, title, MessageBoxButton.OK, icon);
    }
}
