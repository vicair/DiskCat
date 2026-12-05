using System.Globalization;
using System.Windows;
using System.Windows.Media;
using DiskCat.App.Helpers;

namespace DiskCat.App.Controls;

/// <summary>
/// High-DPI vector circular progress / capacity donut gauge for dashboard drive cards.
/// </summary>
public sealed class RingGaugeControl : FrameworkElement
{
    public static readonly DependencyProperty PercentageProperty = DependencyProperty.Register(
        nameof(Percentage), typeof(double), typeof(RingGaugeControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SubLabelProperty = DependencyProperty.Register(
        nameof(SubLabel), typeof(string), typeof(RingGaugeControl),
        new FrameworkPropertyMetadata("已用", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness), typeof(double), typeof(RingGaugeControl),
        new FrameworkPropertyMetadata(9.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Percentage
    {
        get => (double)GetValue(PercentageProperty);
        set => SetValue(PercentageProperty, value);
    }

    public string SubLabel
    {
        get => (string)GetValue(SubLabelProperty);
        set => SetValue(SubLabelProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 4 || h <= 4) return;

        double pct = Math.Clamp(Percentage, 0, 100);
        double size = Math.Min(w, h);
        double thickness = Math.Clamp(StrokeThickness, 4, size / 4);
        double radius = (size - thickness) / 2.0;
        var center = new Point(w / 2.0, h / 2.0);

        var trackBrush = TryFindResource("BorderSubtleBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(226, 232, 240));
        var textBrush = TryFindResource("TextPrimaryBrush") as Brush ?? Brushes.Black;
        var mutedBrush = TryFindResource("TextMutedBrush") as Brush ?? Brushes.Gray;

        var trackPen = new Pen(trackBrush, thickness);
        dc.DrawEllipse(null, trackPen, center, radius, radius);

        var arcBrush = TryFindResource(FormatHelper.StatusBrushKey(pct)) as Brush
            ?? new SolidColorBrush(FormatHelper.StatusColor(pct));

        var arcPen = new Pen(arcBrush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };

        if (pct >= 99.9)
        {
            dc.DrawEllipse(null, arcPen, center, radius, radius);
        }
        else if (pct > 0.2)
        {
            double angle = pct / 100.0 * 360.0;
            double startRad = -Math.PI / 2.0;
            double endRad = startRad + angle * Math.PI / 180.0;

            var startPt = new Point(center.X + radius * Math.Cos(startRad), center.Y + radius * Math.Sin(startRad));
            var endPt = new Point(center.X + radius * Math.Cos(endRad), center.Y + radius * Math.Sin(endRad));

            var fig = new PathFigure { StartPoint = startPt, IsClosed = false };
            fig.Segments.Add(new ArcSegment(endPt, new Size(radius, radius), 0, angle > 180.0, SweepDirection.Clockwise, true));
            var geom = new PathGeometry([fig]);
            dc.DrawGeometry(null, arcPen, geom);
        }

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var pctText = new FormattedText(
            $"{pct:F0}%",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            Math.Max(12, size * 0.22),
            textBrush,
            dpi);

        dc.DrawText(pctText, new Point(center.X - pctText.Width / 2.0, center.Y - pctText.Height * 0.72));

        if (!string.IsNullOrEmpty(SubLabel))
        {
            var subText = new FormattedText(
                SubLabel,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                Math.Max(10, size * 0.12),
                mutedBrush,
                dpi);
            dc.DrawText(subText, new Point(center.X - subText.Width / 2.0, center.Y + pctText.Height * 0.22));
        }
    }
}
