using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DiskCat.App.Helpers;
using DiskCat.Core.Models;

namespace DiskCat.App.Controls;

/// <summary>
/// Interactive GPU-rendered Squarified Treemap for Space Analyzer with zero-latency theme-synced hover card.
/// Left-click a folder tile to drill down; right-click for Explorer / Quarantine / Junction Mover actions.
/// </summary>
public sealed class TreemapControl : FrameworkElement
{
    private sealed record TileRect(ScanNode Node, Rect Bounds, Color FillColor);

    private static readonly Color[] Palette =
    [
        Color.FromRgb(59, 130, 246),  // Blue
        Color.FromRgb(14, 165, 233),  // Sky
        Color.FromRgb(16, 185, 129),  // Emerald
        Color.FromRgb(139, 92, 246),  // Violet
        Color.FromRgb(245, 158, 11),  // Amber
        Color.FromRgb(236, 72, 153),  // Pink
        Color.FromRgb(20, 184, 166),  // Teal
        Color.FromRgb(99, 102, 241),  // Indigo
        Color.FromRgb(249, 115, 22),  // Orange
        Color.FromRgb(6, 182, 212)    // Cyan
    ];

    private ScanNode? _currentRoot;
    private readonly List<TileRect> _tiles = [];
    private TileRect? _hoveredTile;
    private Point _mousePos;
    private bool _contextMenuOpen;

    public event Action<ScanNode>? NodeDrillDownRequested;
    public event Action<ScanNode>? OpenInExplorerRequested;
    public event Action<ScanNode>? QuarantineNodeRequested;
    public event Action<ScanNode>? RelocateNodeRequested;

    public TreemapControl()
    {
        MouseMove += OnMouseMove;
        MouseLeave += (_, _) => { _hoveredTile = null; InvalidateVisual(); };
        MouseLeftButtonUp += OnMouseLeftButtonUp;
        MouseRightButtonUp += OnMouseRightButtonUp;
        SizeChanged += (_, _) => RebuildLayout();
    }

    public void SetNode(ScanNode? node)
    {
        _currentRoot = node;
        _hoveredTile = null;
        RebuildLayout();
    }

    private void RebuildLayout()
    {
        _tiles.Clear();
        if (_currentRoot is null || ActualWidth < 20 || ActualHeight < 20)
        {
            InvalidateVisual();
            return;
        }

        var items = _currentRoot.Children
            .Where(c => c.SizeBytes > 0)
            .OrderByDescending(c => c.SizeBytes)
            .Take(65)
            .ToList();

        if (items.Count == 0)
        {
            InvalidateVisual();
            return;
        }

        double totalSize = items.Sum(i => (double)i.SizeBytes);
        var bounds = new Rect(2, 2, Math.Max(1, ActualWidth - 4), Math.Max(1, ActualHeight - 4));
        Squarify(items, totalSize, bounds, 0);
        InvalidateVisual();
    }

    private void Squarify(List<ScanNode> items, double totalSize, Rect rect, int colorOffset)
    {
        int idx = 0;
        var remainingRect = rect;
        double remainingTotal = totalSize;

        while (idx < items.Count && remainingRect.Width > 3 && remainingRect.Height > 3 && remainingTotal > 0)
        {
            bool horizontalRow = remainingRect.Width >= remainingRect.Height;
            double side = horizontalRow ? remainingRect.Height : remainingRect.Width;

            var row = new List<ScanNode>();
            double rowSum = 0;
            double bestWorst = double.MaxValue;

            while (idx < items.Count)
            {
                var candidate = items[idx];
                double nextSum = rowSum + candidate.SizeBytes;
                double nextWorst = ComputeWorstAspect(row, candidate, nextSum, remainingTotal, remainingRect, side);

                if (row.Count == 0 || nextWorst <= bestWorst)
                {
                    row.Add(candidate);
                    rowSum = nextSum;
                    bestWorst = nextWorst;
                    idx++;
                }
                else
                {
                    break;
                }
            }

            double rowFraction = rowSum / remainingTotal;
            double stripThickness = (horizontalRow ? remainingRect.Width : remainingRect.Height) * rowFraction;
            double cursor = horizontalRow ? remainingRect.Y : remainingRect.X;

            foreach (var node in row)
            {
                double itemFrac = rowSum > 0 ? node.SizeBytes / rowSum : 0;
                double itemLen = side * itemFrac;

                Rect tileRect = horizontalRow
                    ? new Rect(remainingRect.X, cursor, stripThickness, itemLen)
                    : new Rect(cursor, remainingRect.Y, itemLen, stripThickness);

                var inset = new Rect(
                    tileRect.X + 1.5,
                    tileRect.Y + 1.5,
                    Math.Max(0, tileRect.Width - 3),
                    Math.Max(0, tileRect.Height - 3));

                if (inset.Width >= 2 && inset.Height >= 2)
                {
                    var baseColor = Palette[Math.Abs(node.Name.GetHashCode() + colorOffset) % Palette.Length];
                    if (!node.IsDirectory)
                    {
                        baseColor = Color.FromRgb(
                            (byte)Math.Min(255, baseColor.R + 28),
                            (byte)Math.Min(255, baseColor.G + 28),
                            (byte)Math.Min(255, baseColor.B + 28));
                    }
                    _tiles.Add(new TileRect(node, inset, baseColor));
                }

                cursor += itemLen;
            }

            remainingRect = horizontalRow
                ? new Rect(remainingRect.X + stripThickness, remainingRect.Y, Math.Max(0, remainingRect.Width - stripThickness), remainingRect.Height)
                : new Rect(remainingRect.X, remainingRect.Y + stripThickness, remainingRect.Width, Math.Max(0, remainingRect.Height - stripThickness));

            remainingTotal -= rowSum;
            colorOffset++;
        }
    }

    private static double ComputeWorstAspect(
        List<ScanNode> currentRow,
        ScanNode candidate,
        double nextSum,
        double remainingTotal,
        Rect remainingRect,
        double side)
    {
        double areaScale = (remainingRect.Width * remainingRect.Height) / remainingTotal;
        double rowArea = nextSum * areaScale;
        if (rowArea <= 0 || side <= 0) return double.MaxValue;

        double thickness = rowArea / side;
        double worst = 0;

        void Consider(long sz)
        {
            double a = sz * areaScale;
            if (a <= 0 || thickness <= 0) return;
            double len = a / thickness;
            double ratio = Math.Max(len / thickness, thickness / len);
            if (ratio > worst) worst = ratio;
        }

        foreach (var n in currentRow) Consider(n.SizeBytes);
        Consider(candidate.SizeBytes);
        return worst;
    }

    private TileRect? HitTestTile(Point pos)
    {
        foreach (var t in _tiles)
        {
            if (t.Bounds.Contains(pos)) return t;
        }
        return null;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_contextMenuOpen) return;
        _mousePos = e.GetPosition(this);
        var hit = HitTestTile(_mousePos);
        _hoveredTile = hit;
        Cursor = hit is not null && hit.Node.IsDirectory ? Cursors.Hand : Cursors.Arrow;
        InvalidateVisual();
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var hit = HitTestTile(e.GetPosition(this));
        if (hit is not null && hit.Node.IsDirectory)
        {
            NodeDrillDownRequested?.Invoke(hit.Node);
        }
    }

    private void OnMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var hit = HitTestTile(e.GetPosition(this));
        if (hit is null) return;
        if (hit.Node.Name.StartsWith("[其余 ", StringComparison.Ordinal)) return;

        var menu = new ContextMenu();
        if (hit.Node.IsDirectory)
        {
            var drill = new MenuItem { Header = $"进入目录: {hit.Node.Name}" };
            drill.Click += (_, _) => NodeDrillDownRequested?.Invoke(hit.Node);
            menu.Items.Add(drill);
        }

        var open = new MenuItem { Header = "在资源管理器中定位" };
        open.Click += (_, _) => OpenInExplorerRequested?.Invoke(hit.Node);
        menu.Items.Add(open);

        var quar = new MenuItem { Header = "移入专属隔离区（可随时还原）" };
        quar.Click += (_, _) => QuarantineNodeRequested?.Invoke(hit.Node);
        menu.Items.Add(quar);

        if (hit.Node.IsDirectory)
        {
            var move = new MenuItem { Header = "发送到「无损搬家」迁往其他盘" };
            move.Click += (_, _) => RelocateNodeRequested?.Invoke(hit.Node);
            menu.Items.Add(move);
        }

        _contextMenuOpen = true;
        _hoveredTile = null;
        InvalidateVisual();
        menu.Closed += (_, _) => { _contextMenuOpen = false; };
        menu.IsOpen = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var bg = TryFindResource("CardAltBgBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(248, 250, 252));
        dc.DrawRoundedRectangle(bg, null, new Rect(0, 0, ActualWidth, ActualHeight), 8, 8);

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var fontFamily = new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI");
        var typefaceBold = new Typeface(fontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var typefaceReg = new Typeface(fontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        if (_tiles.Count == 0)
        {
            var muted = TryFindResource("TextMutedBrush") as Brush ?? Brushes.Gray;
            var msg = new FormattedText("选择一个盘符或目录并点击「开始扫描」，这里将展示交互式空间矩形树图（Treemap）",
                CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typefaceReg, 13, muted, dpi);
            dc.DrawText(msg, new Point(Math.Max(12, (ActualWidth - msg.Width) / 2), Math.Max(12, (ActualHeight - msg.Height) / 2)));
            return;
        }

        var hoverPen = new Pen(Brushes.White, 2.2);

        foreach (var tile in _tiles)
        {
            bool isHovered = ReferenceEquals(tile, _hoveredTile);
            var fill = new SolidColorBrush(isHovered
                ? Color.FromRgb((byte)Math.Max(0, tile.FillColor.R - 18), (byte)Math.Max(0, tile.FillColor.G - 18), (byte)Math.Max(0, tile.FillColor.B - 18))
                : tile.FillColor);

            dc.DrawRoundedRectangle(fill, isHovered ? hoverPen : null, tile.Bounds, 5, 5);

            if (tile.Bounds.Width >= 56 && tile.Bounds.Height >= 26)
            {
                dc.PushClip(new RectangleGeometry(new Rect(tile.Bounds.X + 4, tile.Bounds.Y + 3, tile.Bounds.Width - 8, tile.Bounds.Height - 6)));
                string prefix = tile.Node.IsDirectory ? "📁 " : "";
                var titleFt = new FormattedText(prefix + tile.Node.Name, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typefaceBold, 11.5, Brushes.White, dpi)
                {
                    MaxTextWidth = Math.Max(10, tile.Bounds.Width - 10),
                    Trimming = TextTrimming.CharacterEllipsis,
                    MaxLineCount = 1
                };
                dc.DrawText(titleFt, new Point(tile.Bounds.X + 6, tile.Bounds.Y + 5));

                if (tile.Bounds.Height >= 44)
                {
                    var sizeFt = new FormattedText(FormatHelper.FormatBytes(tile.Node.SizeBytes), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typefaceReg, 10.5, new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), dpi)
                    {
                        MaxTextWidth = Math.Max(10, tile.Bounds.Width - 10),
                        Trimming = TextTrimming.CharacterEllipsis,
                        MaxLineCount = 1
                    };
                    dc.DrawText(sizeFt, new Point(tile.Bounds.X + 6, tile.Bounds.Y + 23));
                }

                dc.Pop();
            }
        }

        // Zero-latency in-canvas floating info card (syncs theme on the exact same frame!)
        if (_hoveredTile is not null && _currentRoot is not null && !_contextMenuOpen)
        {
            DrawHoverCard(dc, _hoveredTile.Node, dpi, typefaceBold, typefaceReg);
        }
    }

    private void DrawHoverCard(DrawingContext dc, ScanNode node, double dpi, Typeface typefaceBold, Typeface typefaceReg)
    {
        var cardBg = TryFindResource("CardBgBrush") as Brush ?? Brushes.White;
        var accentBrush = TryFindResource("AccentBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(37, 99, 235));
        var primaryBrush = TryFindResource("TextPrimaryBrush") as Brush ?? Brushes.Black;
        var secondaryBrush = TryFindResource("TextSecondaryBrush") as Brush ?? Brushes.DimGray;
        var mutedBrush = TryFindResource("TextMutedBrush") as Brush ?? Brushes.Gray;

        double maxTextW = Math.Min(380, Math.Max(180, ActualWidth - 44));
        double pct = _currentRoot!.SizeBytes > 0 ? node.SizeBytes * 100.0 / _currentRoot.SizeBytes : 0;
        string kind = node.IsDirectory ? $"文件夹 · {node.FileCount:N0} 个文件" : "文件";
        string hint = node.IsDirectory ? "左键点击下钻 · 右键定位 / 隔离 / 搬家" : "右键定位或移入隔离区";

        var titleFt = new FormattedText(node.Name, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typefaceBold, 13, primaryBrush, dpi)
        {
            MaxTextWidth = maxTextW,
            Trimming = TextTrimming.CharacterEllipsis,
            MaxLineCount = 1
        };
        var pathFt = new FormattedText(node.FullPath, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typefaceReg, 11.5, secondaryBrush, dpi)
        {
            MaxTextWidth = maxTextW,
            Trimming = TextTrimming.CharacterEllipsis,
            MaxLineCount = 1
        };
        var statFt = new FormattedText($"大小：{FormatHelper.FormatBytes(node.SizeBytes)} ({pct:F1}%)  ·  {kind}", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typefaceBold, 12, accentBrush, dpi)
        {
            MaxTextWidth = maxTextW,
            Trimming = TextTrimming.CharacterEllipsis,
            MaxLineCount = 1
        };
        var hintFt = new FormattedText(hint, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typefaceReg, 11, mutedBrush, dpi)
        {
            MaxTextWidth = maxTextW,
            Trimming = TextTrimming.CharacterEllipsis,
            MaxLineCount = 1
        };

        const double padX = 12;
        const double padY = 9;
        double contentW = Math.Max(Math.Max(titleFt.Width, pathFt.Width), Math.Max(statFt.Width, hintFt.Width));
        double boxW = Math.Min(ActualWidth - 12, contentW + padX * 2);
        double boxH = padY * 2 + titleFt.Height + 2 + pathFt.Height + 4 + statFt.Height + 3 + hintFt.Height;

        // Place near cursor and flip if near right/bottom edge
        double bx = _mousePos.X + 16;
        if (bx + boxW > ActualWidth - 6) bx = _mousePos.X - boxW - 14;
        bx = Math.Clamp(bx, 6, Math.Max(6, ActualWidth - boxW - 6));

        double by = _mousePos.Y + 16;
        if (by + boxH > ActualHeight - 6) by = _mousePos.Y - boxH - 14;
        by = Math.Clamp(by, 6, Math.Max(6, ActualHeight - boxH - 6));

        // Subtle shadow + crisp card
        var shadowBrush = new SolidColorBrush(Color.FromArgb(65, 0, 0, 0));
        dc.DrawRoundedRectangle(shadowBrush, null, new Rect(bx + 2, by + 3, boxW, boxH), 9, 9);
        dc.DrawRoundedRectangle(cardBg, new Pen(accentBrush, 1.3), new Rect(bx, by, boxW, boxH), 9, 9);

        double cy = by + padY;
        dc.DrawText(titleFt, new Point(bx + padX, cy));
        cy += titleFt.Height + 2;
        dc.DrawText(pathFt, new Point(bx + padX, cy));
        cy += pathFt.Height + 4;
        dc.DrawText(statFt, new Point(bx + padX, cy));
        cy += statFt.Height + 3;
        dc.DrawText(hintFt, new Point(bx + padX, cy));
    }
}
