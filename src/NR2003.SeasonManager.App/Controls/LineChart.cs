using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace NR2003.SeasonManager.App.Controls;

public sealed record ChartSeries(string Name, Color Color, IReadOnlyList<double> Values, bool Dashed = false);

/// <summary>Lightweight, dependency-free line chart (points progression etc.). Rendered directly in OnRender.</summary>
public sealed class LineChart : FrameworkElement
{
    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(nameof(Series), typeof(IReadOnlyList<ChartSeries>), typeof(LineChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty XLabelPrefixProperty = DependencyProperty.Register(nameof(XLabelPrefix), typeof(string), typeof(LineChart),
        new FrameworkPropertyMetadata("R", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MarkerXProperty = DependencyProperty.Register(nameof(MarkerX), typeof(int), typeof(LineChart),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<ChartSeries>? Series { get => (IReadOnlyList<ChartSeries>?)GetValue(SeriesProperty); set => SetValue(SeriesProperty, value); }
    public string XLabelPrefix { get => (string)GetValue(XLabelPrefixProperty); set => SetValue(XLabelPrefixProperty, value); }
    /// <summary>Optional vertical marker (e.g. first postseason race), 1-based; 0 = none.</summary>
    public int MarkerX { get => (int)GetValue(MarkerXProperty); set => SetValue(MarkerXProperty, value); }

    public static readonly Color[] Palette =
    [
        Color.FromRgb(0x42, 0xC8, 0xFA), Color.FromRgb(0xFF, 0xB7, 0x5A), Color.FromRgb(0x26, 0xD6, 0xA0), Color.FromRgb(0xFF, 0x6B, 0x7A),
        Color.FromRgb(0xB4, 0x8C, 0xFF), Color.FromRgb(0xFF, 0xD5, 0x4F), Color.FromRgb(0x4F, 0x8B, 0xFF), Color.FromRgb(0xE6, 0x5C, 0xC8),
    ];

    private static readonly Brush TextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xAF, 0xC1, 0xDC)));
    private static readonly Pen GridPen = FrozenPen(new SolidColorBrush(Color.FromArgb(0x55, 0x27, 0x49, 0x6E)), 1);
    private static readonly Pen MarkerPen = FrozenPen(new SolidColorBrush(Color.FromArgb(0xAA, 0xFF, 0xB7, 0x5A)), 1, dashed: true);
    private static readonly Typeface Face = new("Segoe UI");

    private static Brush Frozen(Brush b) { b.Freeze(); return b; }
    private static Pen FrozenPen(Brush b, double w, bool dashed = false)
    {
        var p = new Pen(b, w);
        if (dashed) p.DashStyle = DashStyles.Dash;
        p.Freeze();
        return p;
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width, double.IsInfinity(availableSize.Height) ? 220 : availableSize.Height);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var series = Series?.Where(s => s.Values.Count > 0).ToList();
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (series is null || series.Count == 0)
        {
            var ft = Text("No results yet — import a race to see the chart.", 12, dpi);
            dc.DrawText(ft, new Point((RenderSize.Width - ft.Width) / 2, (RenderSize.Height - ft.Height) / 2));
            return;
        }

        const double left = 48, top = 10, bottom = 26;
        var legendH = 22.0;
        var w = Math.Max(10, RenderSize.Width - left - 12);
        var h = Math.Max(10, RenderSize.Height - top - bottom - legendH);
        var n = series.Max(s => s.Values.Count);
        var max = Math.Max(1, series.Max(s => s.Values.Max()));
        var min = Math.Min(0, series.Min(s => s.Values.Min()));
        var step = NiceStep((max - min) / 4);
        max = Math.Ceiling(max / step) * step;
        min = Math.Floor(min / step) * step;

        double X(int i) => left + (n <= 1 ? w / 2 : w * i / (n - 1));
        double Y(double v) => top + h - (v - min) / (max - min) * h;

        for (var v = min; v <= max + 1e-9; v += step)
        {
            dc.DrawLine(GridPen, new Point(left, Y(v)), new Point(left + w, Y(v)));
            var ft = Text(v.ToString("N0", CultureInfo.CurrentCulture), 10, dpi);
            dc.DrawText(ft, new Point(left - ft.Width - 6, Y(v) - ft.Height / 2));
        }
        var every = Math.Max(1, (int)Math.Ceiling(n / Math.Max(1, w / 36)));
        for (var i = 0; i < n; i += every)
        {
            var ft = Text($"{XLabelPrefix}{i + 1}", 10, dpi);
            dc.DrawText(ft, new Point(X(i) - ft.Width / 2, top + h + 6));
        }
        if (MarkerX > 0 && MarkerX <= n)
            dc.DrawLine(MarkerPen, new Point(X(MarkerX - 1), top), new Point(X(MarkerX - 1), top + h));

        foreach (var s in series)
        {
            var brush = new SolidColorBrush(s.Color);
            brush.Freeze();
            var pen = new Pen(brush, 2.2) { LineJoin = PenLineJoin.Round };
            if (s.Dashed) pen.DashStyle = DashStyles.Dash;
            pen.Freeze();
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(X(0), Y(s.Values[0])), false, false);
                for (var i = 1; i < s.Values.Count; i++) ctx.LineTo(new Point(X(i), Y(s.Values[i])), true, true);
            }
            geo.Freeze();
            dc.DrawGeometry(null, pen, geo);
            dc.DrawEllipse(brush, null, new Point(X(s.Values.Count - 1), Y(s.Values[^1])), 3.5, 3.5);
        }

        // legend
        var lx = left;
        var ly = RenderSize.Height - legendH + 4;
        foreach (var s in series)
        {
            var brush = new SolidColorBrush(s.Color);
            brush.Freeze();
            var ft = Text(s.Name, 11, dpi);
            if (lx + ft.Width + 26 > RenderSize.Width) break;
            dc.DrawRoundedRectangle(brush, null, new Rect(lx, ly + 4, 12, 4), 2, 2);
            dc.DrawText(ft, new Point(lx + 16, ly - 2));
            lx += ft.Width + 30;
        }
    }

    private static double NiceStep(double raw)
    {
        if (raw <= 0) return 1;
        var mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var f = raw / mag;
        return (f <= 1 ? 1 : f <= 2 ? 2 : f <= 5 ? 5 : 10) * mag;
    }

    private static FormattedText Text(string s, double size, double dpi) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, TextBrush, dpi);
}
