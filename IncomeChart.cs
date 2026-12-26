using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace TuanTimer;

internal sealed class IncomeChart : FrameworkElement
{
    private const int GoldPerMillion = 1_000_000;
    private const int BaseTick = 50 * GoldPerMillion;
    private const double PointRadius = 3;
    private const double HoverRadius = 9;
    private IReadOnlyList<IncomeDay> days = [];
    private BigInteger[] dailyValues = [];
    private Point[] markerPositions = [];
    private DateOnly today;
    private DateOnly firstDate;
    private BigInteger maximum;
    private BigInteger tick;
    private double labelWidth;
    private int hoveredIndex = -1;
    private readonly ToolTip valueTip = new() { Placement = PlacementMode.MousePoint, IsHitTestVisible = false };
    private readonly Brush line = new SolidColorBrush(Color.FromRgb(238, 191, 74));
    private readonly Pen axis = new(new SolidColorBrush(Color.FromRgb(115, 123, 139)), 1);
    private readonly Pen graph;

    internal IncomeChart()
    {
        graph = new Pen(line, 2);
        valueTip.PlacementTarget = this;
        MouseLeave += (_, _) => ClearHover();
        Unloaded += (_, _) => ClearHover();
    }

    internal void SetDays(IReadOnlyList<IncomeDay> value)
    {
        days = value;
        RefreshSeries(DateOnly.FromDateTime(DateTime.Now));
    }

    internal void RefreshDate()
    {
        var date = DateOnly.FromDateTime(DateTime.Now);
        if (days.Count > 0 && today != date) RefreshSeries(date);
    }

    private void RefreshSeries(DateOnly date)
    {
        today = date;
        ClearHover();
        markerPositions = [];
        if (days.Count == 0)
        {
            dailyValues = [];
            MinWidth = 0;
        }
        else
        {
            firstDate = days[0].Date;
            int lastDay = Math.Max(today.DayNumber, days[^1].Date.DayNumber);
            dailyValues = new BigInteger[lastDay - firstDate.DayNumber + 1];
            foreach (var day in days)
                dailyValues[day.Date.DayNumber - firstDate.DayNumber] = day.Daily;

            BigInteger peak = dailyValues.Max();
            // Keep 50M ticks for ordinary values, and widen them for outliers.
            tick = peak <= 10 * BaseTick ? BaseTick : (peak + 5 * BaseTick - 1) / (5 * BaseTick) * BaseTick;
            maximum = BigInteger.Max(5, (peak + tick - 1) / tick) * tick;

            labelWidth = 0;
            for (int i = 0; i < dailyValues.Length; i++)
                labelWidth = Math.Max(labelWidth, FormatText(DateLabel(i)).Width);
            MinWidth = LeftMargin() + labelWidth + 12 + (dailyValues.Length - 1) * (labelWidth + 10);
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        markerPositions = [];
        if (dailyValues.Length == 0)
        {
            dc.DrawText(FormatText("No dated sales with known values"), new Point(8, 8));
            return;
        }

        double left = LeftMargin() + labelWidth / 2, right = ActualWidth - labelWidth / 2 - 12;
        const double top = 12;
        double bottom = ActualHeight - 46;
        if (right <= left || bottom <= top) return;
        dc.DrawLine(axis, new Point(left, top), new Point(left, bottom));
        dc.DrawLine(axis, new Point(left, bottom), new Point(right, bottom));

        double ValueY(BigInteger value) =>
            bottom - (bottom - top) * (double)(value * 1_000_000 / maximum) / 1_000_000;
        for (BigInteger value = 0; value <= maximum; value += tick)
        {
            double y = ValueY(value);
            var label = FormatText(GoldTickLabel(value));
            dc.DrawLine(axis, new Point(left - 4, y), new Point(left, y));
            dc.DrawText(label, new Point(left - 8 - label.Width, y - label.Height / 2));
        }
        var yTitle = FormatText("Daily listing value (gold)");
        dc.PushTransform(new TranslateTransform(4, top + (bottom - top + yTitle.Width) / 2));
        dc.PushTransform(new RotateTransform(-90));
        dc.DrawText(yTitle, new Point());
        dc.Pop();
        dc.Pop();

        markerPositions = new Point[dailyValues.Length];
        for (int i = 0; i < dailyValues.Length; i++)
        {
            double x = dailyValues.Length == 1 ? (left + right) / 2 :
                left + (right - left) * i / (dailyValues.Length - 1);
            markerPositions[i] = new Point(x, ValueY(dailyValues[i]));
            var date = FormatText(DateLabel(i));
            dc.DrawLine(axis, new Point(x, bottom), new Point(x, bottom + 4));
            dc.DrawText(date, new Point(x - date.Width / 2, bottom + 6));
        }

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(markerPositions[0], false, false);
            foreach (var point in markerPositions.Skip(1)) context.LineTo(point, true, false);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, graph, geometry);
        foreach (var point in markerPositions)
            dc.DrawEllipse(line, null, point, PointRadius, PointRadius);

        var xTitle = FormatText("Sale observation date");
        dc.DrawText(xTitle, new Point((left + right - xTitle.Width) / 2, bottom + 25));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (markerPositions.Length == 0) return;
        var mouse = e.GetPosition(this);
        int index = markerPositions.Length == 1 ? 0 : (int)Math.Round(
            Math.Clamp((mouse.X - markerPositions[0].X) / (markerPositions[^1].X - markerPositions[0].X), 0, 1) *
            (markerPositions.Length - 1));
        if ((mouse - markerPositions[index]).LengthSquared > HoverRadius * HoverRadius)
        {
            ClearHover();
            return;
        }
        if (hoveredIndex == index) return;
        valueTip.IsOpen = false;
        hoveredIndex = index;
        valueTip.Content = $"{firstDate.AddDays(index):MM/dd/yy} · {GoldDisplay.Format(dailyValues[index])}g";
        valueTip.IsOpen = true;
    }

    private void ClearHover()
    {
        hoveredIndex = -1;
        valueTip.IsOpen = false;
    }

    private double LeftMargin() => 34 + FormatText(GoldTickLabel(maximum)).Width;
    private string DateLabel(int index) => firstDate.AddDays(index).ToString("MM/dd/yy", CultureInfo.InvariantCulture);

    private static string GoldTickLabel(BigInteger value) => value.IsZero ? "0" :
        $"{GoldDisplay.Format(value / GoldPerMillion)}M";

    private FormattedText FormatText(string value) => new(value, CultureInfo.CurrentCulture,
        FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
}
