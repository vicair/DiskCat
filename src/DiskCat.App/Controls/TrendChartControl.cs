using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using DiskCat.App.Helpers;
using DiskCat.Core.Models;

namespace DiskCat.App.Controls;

/// <summary>
/// Vector area + line trend chart for C: free space history on the Dashboard.
/// </summary>
public sealed class TrendChartControl : FrameworkElement
{
    private List<SpaceHistoryPoint> _points = [];
    private List<Point> _screenPoints = [];
    private int _hoverIndex = -1;

    public TrendChartControl()
    {
        MouseMove += OnMouseMove;
        MouseLeave += (_, _) => { _hoverIndex = -1; InvalidateVisual(); };
    }

    public void SetData(List<SpaceHistoryPoint> points)
    {
        _points = points.OrderBy(p => p.Timestamp).TakeLast(30).ToList();
        _hoverIndex = -1;
        InvalidateVisual();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_screenPoints.Count == 0) return;
        var pos = e.GetPosition(this);
        int closest = -1;
        double bestDist = 28;
        for (int i = 0; i < _screenPoints.Count; i++)
        {
            double dist = Math.Abs(_screenPoints[i].X - pos.X);
            if (dist < bestDist)
            {
                bestDist = dist;
                closest = i;
            }
        }
        if (closest != _hoverIndex)
        {
            _hoverIndex = closest;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        _screenPoints.Clear();

        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 60 || h < 50) return;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface(new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var borderBrush = TryFindResource("BorderSubtleBrush") as Brush ?? Brushes.LightGray;
        var mutedBrush = TryFindResource("TextMutedBrush") as Brush ?? Brushes.Gray;
        var primaryBrush = TryFindResource("TextPrimaryBrush") as Brush ?? Brushes.Black;
        var cardBrush = TryFindResource("CardBgBrush") as Brush ?? Brushes.White;
        var accentColor = TryFindResource("AccentColor") is Color c ? c : Color.FromRgb(37, 99, 235);

        const double padLeft = 56;
        const double padRight = 18;
        const double padTop = 18;
        const double padBottom = 28;
        double plotW = Math.Max(10, w - padLeft - padRight);
        double plotH = Math.Max(10, h - padTop - padBottom);

        if (_points.Count == 0)
        {
            var emptyText = new FormattedText("暂无历史空间记录，刷新仪表盘后自动开始记录", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 12.5, mutedBrush, dpi);
            dc.DrawText(emptyText, new Point((w - emptyText.Width) / 2, (h - emptyText.Height) / 2));
            return;
        }

        double minGb = _points.Min(p => p.FreeBytes / (1024.0 * 1024.0 * 1024.0));
        double maxGb = _points.Max(p => p.FreeBytes / (1024.0 * 1024.0 * 1024.0));
        double span = Math.Max(2.0, (maxGb - minGb) * 1.4);
        double yMin = Math.Max(0, minGb - span * 0.25);
        double yMax = yMin + Math.Max(span, maxGb - yMin + 1.0);

        // Horizontal gridlines
        var gridPen = new Pen(borderBrush, 1) { DashStyle = DashStyles.Dash };
        for (int g = 0; g <= 3; g++)
        {
            double frac = g / 3.0;
            double y = padTop + plotH * (1.0 - frac);
            double gbVal = yMin + (yMax - yMin) * frac;
            dc.DrawLine(gridPen, new Point(padLeft, y), new Point(padLeft + plotW, y));

            var lbl = new FormattedText($"{gbVal:F1} GB", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 11, mutedBrush, dpi);
            dc.DrawText(lbl, new Point(padLeft - lbl.Width - 8, y - lbl.Height / 2));
        }

        // Compute screen points
        for (int i = 0; i < _points.Count; i++)
        {
            double x = _points.Count == 1
                ? padLeft + plotW / 2.0
                : padLeft + plotW * i / (_points.Count - 1);
            double gb = _points[i].FreeBytes / (1024.0 * 1024.0 * 1024.0);
            double y = padTop + plotH * (1.0 - (gb - yMin) / (yMax - yMin));
            _screenPoints.Add(new Point(x, y));
        }

        // Area gradient fill & line
        if (_screenPoints.Count >= 2)
        {
            var areaFig = new PathFigure { StartPoint = new Point(_screenPoints[0].X, padTop + plotH), IsClosed = true };
            foreach (var pt in _screenPoints) areaFig.Segments.Add(new LineSegment(pt, false));
            areaFig.Segments.Add(new LineSegment(new Point(_screenPoints[^1].X, padTop + plotH), false));

            var areaBrush = new LinearGradientBrush(
                Color.FromArgb(85, accentColor.R, accentColor.G, accentColor.B),
                Color.FromArgb(4, accentColor.R, accentColor.G, accentColor.B),
                new Point(0, 0), new Point(0, 1));
            dc.DrawGeometry(areaBrush, null, new PathGeometry([areaFig]));

            var lineFig = new PathFigure { StartPoint = _screenPoints[0], IsClosed = false };
            for (int i = 1; i < _screenPoints.Count; i++)
                lineFig.Segments.Add(new LineSegment(_screenPoints[i], true));
            var linePen = new Pen(new SolidColorBrush(accentColor), 2.4) { LineJoin = PenLineJoin.Round };
            dc.DrawGeometry(null, linePen, new PathGeometry([lineFig]));
        }
        else
        {
            // Single baseline point hint
            var pt = _screenPoints[0];
            var guidePen = new Pen(new SolidColorBrush(Color.FromArgb(120, accentColor.R, accentColor.G, accentColor.B)), 1.5) { DashStyle = DashStyles.Dot };
            dc.DrawLine(guidePen, new Point(padLeft, pt.Y), new Point(padLeft + plotW, pt.Y));

            var hint = new FormattedText("已记录首个基准点，后续打开或清理后将自动连成趋势曲线", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 11.5, mutedBrush, dpi);
            dc.DrawText(hint, new Point(padLeft + 8, padTop + 4));
        }

        // Data dots
        var accentBrush = new SolidColorBrush(accentColor);
        var dotPen = new Pen(cardBrush, 2);

        for (int i = 0; i < _screenPoints.Count; i++)
        {
            bool hovered = i == _hoverIndex;
            double r = hovered ? 5.5 : 3.4;
            dc.DrawEllipse(accentBrush, dotPen, _screenPoints[i], r, r);
        }

        // Dynamic pixel-width collision-avoidance X-axis labels (always keeps first & last crisp with >= 12px gap)
        if (_points.Count > 0)
        {
            const double minLabelGap = 12.0;
            double labelY = padTop + plotH + 7;

            FormattedText MakeXLabel(int idx) => new(
                _points[idx].Timestamp.ToString("MM-dd HH:mm"),
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                10.5,
                mutedBrush,
                dpi);

            double ClampLabelX(int idx, double textW) =>
                Math.Clamp(_screenPoints[idx].X - textW / 2.0, padLeft, Math.Max(padLeft, padLeft + plotW - textW));

            var firstLabel = MakeXLabel(0);
            double firstX = ClampLabelX(0, firstLabel.Width);
            dc.DrawText(firstLabel, new Point(firstX, labelY));
            double lastRightX = firstX + firstLabel.Width;

            if (_points.Count > 1)
            {
                int lastIdx = _points.Count - 1;
                var lastLabel = MakeXLabel(lastIdx);
                double lastX = ClampLabelX(lastIdx, lastLabel.Width);

                for (int i = 1; i < lastIdx; i++)
                {
                    var midLabel = MakeXLabel(i);
                    double midX = ClampLabelX(i, midLabel.Width);
                    if (midX >= lastRightX + minLabelGap && (midX + midLabel.Width + minLabelGap) <= lastX)
                    {
                        dc.DrawText(midLabel, new Point(midX, labelY));
                        lastRightX = midX + midLabel.Width;
                    }
                }

                if (lastX >= lastRightX + minLabelGap)
                {
                    dc.DrawText(lastLabel, new Point(lastX, labelY));
                }
            }
        }

        // Hover callout pill
        if (_hoverIndex >= 0 && _hoverIndex < _points.Count)
        {
            var pt = _screenPoints[_hoverIndex];
            var data = _points[_hoverIndex];
            var tipStr = $"{data.Timestamp:MM-dd HH:mm}  可用 {FormatHelper.FormatBytes(data.FreeBytes)}";
            var tipText = new FormattedText(tipStr, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 11.5, primaryBrush, dpi);
            double boxW = tipText.Width + 16;
            double boxH = tipText.Height + 10;
            double bx = Math.Clamp(pt.X - boxW / 2, padLeft, w - boxW - 6);
            double by = Math.Max(4, pt.Y - boxH - 12);

            dc.DrawRoundedRectangle(cardBrush, new Pen(accentBrush, 1.2), new Rect(bx, by, boxW, boxH), 6, 6);
            dc.DrawText(tipText, new Point(bx + 8, by + 5));
        }
    }
}
