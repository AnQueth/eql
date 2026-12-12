using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EqLog.Application.Sessions;
using EqLog.Overlay.ViewModels;

namespace EqLog.Overlay.Views;

/// <summary>Plots individual damage events and non-critical statistics over time.</summary>
public sealed class SpellDamageHistoryChart : Control
{
    public static readonly DependencyProperty ReportProperty = DependencyProperty.Register(
        nameof(Report), typeof(SpellDamageHistoryReport), typeof(SpellDamageHistoryChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, ReportChanged));

    public static readonly DependencyProperty RangeSelectedCommandProperty = DependencyProperty.Register(
        nameof(RangeSelectedCommand), typeof(ICommand), typeof(SpellDamageHistoryChart));

    public static readonly DependencyProperty SelectionStartedCommandProperty = DependencyProperty.Register(
        nameof(SelectionStartedCommand), typeof(ICommand), typeof(SpellDamageHistoryChart));

    public static readonly DependencyProperty SelectionVersionProperty = DependencyProperty.Register(
        nameof(SelectionVersion), typeof(int), typeof(SpellDamageHistoryChart),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender, ResetSelection));

    public static readonly DependencyProperty SelectionTargetProperty = DependencyProperty.Register(
        nameof(SelectionTarget), typeof(string), typeof(SpellDamageHistoryChart),
        new FrameworkPropertyMetadata("A", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RangeAProperty = DependencyProperty.Register(
        nameof(RangeA), typeof(SpellDamageHistoryRange), typeof(SpellDamageHistoryChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RangeBProperty = DependencyProperty.Register(
        nameof(RangeB), typeof(SpellDamageHistoryRange), typeof(SpellDamageHistoryChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private Point[] _points = [];
    private Rect _plot = Rect.Empty;
    private DateTime? _anchor;
    private double? _hoverX;
    private IReadOnlyList<(DateTime Time, string Text, Rect Bounds)> _timeLabels = [];

    internal IReadOnlyList<(DateTime Time, string Text, Rect Bounds)> TimeLabels
    {
        get
        {
            return _timeLabels;
        }
    }

    internal Rect PlotBounds
    {
        get
        {
            return _plot;
        }
    }

    internal IReadOnlyList<Point> PlotPoints
    {
        get
        {
            return _points;
        }
    }

    public SpellDamageHistoryReport? Report
    {
        get
        {
            return (SpellDamageHistoryReport?)GetValue(ReportProperty);
        }
        set
        {
            SetValue(ReportProperty, value);
        }
    }

    public ICommand? RangeSelectedCommand
    {
        get
        {
            return (ICommand?)GetValue(RangeSelectedCommandProperty);
        }
        set
        {
            SetValue(RangeSelectedCommandProperty, value);
        }
    }

    public ICommand? SelectionStartedCommand
    {
        get
        {
            return (ICommand?)GetValue(SelectionStartedCommandProperty);
        }
        set
        {
            SetValue(SelectionStartedCommandProperty, value);
        }
    }

    public int SelectionVersion
    {
        get
        {
            return (int)GetValue(SelectionVersionProperty);
        }
        set
        {
            SetValue(SelectionVersionProperty, value);
        }
    }

    public string SelectionTarget
    {
        get
        {
            return (string)GetValue(SelectionTargetProperty);
        }
        set
        {
            SetValue(SelectionTargetProperty, value);
        }
    }

    public SpellDamageHistoryRange? RangeA
    {
        get
        {
            return (SpellDamageHistoryRange?)GetValue(RangeAProperty);
        }
        set
        {
            SetValue(RangeAProperty, value);
        }
    }

    public SpellDamageHistoryRange? RangeB
    {
        get
        {
            return (SpellDamageHistoryRange?)GetValue(RangeBProperty);
        }
        set
        {
            SetValue(RangeBProperty, value);
        }
    }

    private static void ResetSelection(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var chart = (SpellDamageHistoryChart)sender;
        chart._anchor = null;
        chart._hoverX = null;
        chart.ToolTip = null;
    }

    private static void ReportChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var chart = (SpellDamageHistoryChart)sender;
        ResetSelection(sender, args);
        chart._plot = Rect.Empty;
        chart.ToolTip = null;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        drawing.DrawRectangle(Background ?? Brushes.Transparent, null, new Rect(RenderSize));
        _points = [];
        _plot = Rect.Empty;
        _timeLabels = [];
        if (ActualWidth < 130 || ActualHeight < 44)
        {
            return;
        }
        bool compactTicks = ActualHeight < 100;
        bool showLegend = ActualHeight >= 100 && ActualWidth >= 280;
        double topMargin = showLegend ? 22 : 4;
        double bottomMargin = compactTicks ? 24 : 44;
        var plot = new Rect(64, topMargin, ActualWidth - 82, ActualHeight - topMargin - bottomMargin);
        var axis = new Pen(Foreground, 1);
        drawing.DrawLine(axis, plot.BottomLeft, plot.TopLeft);
        drawing.DrawLine(axis, plot.BottomLeft, plot.BottomRight);
        if (Report is not { Events.Count: > 0, Start: { } start, End: { } end } report)
        {
            Label(drawing, "No events in this view. Select an ability or widen Past hours.", plot.Left + 8, plot.Top + 8);
            return;
        }

        _plot = plot;
        long maximum = Math.Max(1, report.Events.Max(e => e.Amount));
        double seconds = (end - start).TotalSeconds;
        var normalPen = new Pen(BorderBrush ?? Foreground, 1.5);
        var criticalPen = new Pen(TryFindResource("OverlayBad") as Brush ?? Brushes.OrangeRed, 1.5)
        {
            DashStyle = DashStyles.Dash
        };
        var meanPen = new Pen(TryFindResource("OverlayGood") as Brush ?? Brushes.MediumSeaGreen, 1.5)
        {
            DashStyle = DashStyles.Dash
        };
        var p95Pen = new Pen(Foreground, 1.5)
        {
            DashStyle = DashStyles.Dot
        };
        DrawSavedRange(drawing, RangeA, "A", TryFindResource("OverlayGood") as Brush ?? Foreground, start, end, plot);
        DrawSavedRange(drawing, RangeB, "B", BorderBrush ?? Foreground, start, end, plot);
        _points = report.Events.Select(e => new Point(
            plot.Left + (seconds > 0 ? (e.Time - start).TotalSeconds / seconds : 0.5) * plot.Width,
            plot.Bottom - (double)e.Amount / maximum * plot.Height)).ToArray();
        for (int tick = 0; tick <= 2; tick++)
        {
            if (tick == 1 && plot.Height < 50)
            {
                continue;
            }
            double y = plot.Bottom - plot.Height * tick / 2;
            Label(drawing, (maximum * (tick / 2.0)).ToString("N0"), plot.Left - 8, Math.Max(0, y - 8), right: true);
        }
        var labels = new List<(DateTime Time, string Text, Rect Bounds)>();
        int intervals = seconds > 0
            ? Math.Min(Math.Clamp((int)(plot.Width / 130), 1, 8), (int)Math.Clamp(seconds, 1, 8))
            : 0;
        for (int tick = 0; tick <= intervals; tick++)
        {
            double fraction = intervals == 0 ? 0.5 : (double)tick / intervals;
            double x = plot.Left + fraction * plot.Width;
            DateTime time = TimeAt(x, start, end);
            drawing.DrawLine(axis, new Point(x, plot.Bottom), new Point(x, plot.Bottom + 4));
            string text = time.ToString(compactTicks ? "HH:mm:ss" : "MM-dd\nHH:mm:ss", CultureInfo.InvariantCulture);
            Rect bounds = Label(drawing, text, x, plot.Bottom + 6,
                right: intervals > 0 && tick == intervals, center: intervals == 0 || tick > 0 && tick < intervals);
            labels.Add((time, text, bounds));
        }
        _timeLabels = labels;
        if (showLegend)
        {
            DrawLegend(drawing, normalPen, criticalPen, meanPen, p95Pen);
        }
        if (report.Statistics.Mean is { } mean)
        {
            double y = plot.Bottom - mean / maximum * plot.Height;
            drawing.DrawLine(meanPen, new Point(plot.Left, y), new Point(plot.Right, y));
        }
        if (report.Statistics.P95 is { } p95)
        {
            double y = plot.Bottom - (double)p95 / maximum * plot.Height;
            drawing.DrawLine(p95Pen, new Point(plot.Left, y), new Point(plot.Right, y));
        }
        DrawSeries(drawing, _points.Where((_, index) => !report.Hits[index].IsCritical).ToArray(), normalPen);
        DrawSeries(drawing, _points.Where((_, index) => report.Hits[index].IsCritical).ToArray(), criticalPen);

        if (_anchor is { } selected)
        {
            double anchorX = plot.Left + (seconds > 0 ? (selected - start).TotalSeconds / seconds : 0.5) * plot.Width;
            double hoverX = _hoverX ?? anchorX;
            var shade = (BorderBrush ?? Foreground).Clone();
            shade.Opacity = 0.18;
            drawing.DrawRectangle(shade, null,
                new Rect(Math.Min(anchorX, hoverX), plot.Top, Math.Abs(hoverX - anchorX), plot.Height));
            drawing.DrawLine(new Pen(BorderBrush ?? Foreground, 2),
                new Point(anchorX, plot.Top), new Point(anchorX, plot.Bottom));
            Label(drawing, SelectionTarget + " FROM", Math.Clamp(anchorX + 4, plot.Left, plot.Right - 65), plot.Top + 2);
            drawing.DrawLine(new Pen(BorderBrush ?? Foreground, 1),
                new Point(hoverX, plot.Top), new Point(hoverX, plot.Bottom));
        }
    }

    private void DrawLegend(DrawingContext drawing, Pen normal, Pen critical, Pen mean, Pen p95)
    {
        (string Name, Pen Pen)[] items = [("Hits", normal), ("Crits", critical), ("Mean", mean), ("P95", p95)];
        double width = (ActualWidth - 8) / items.Length;
        for (int index = 0; index < items.Length; index++)
        {
            double x = 4 + index * width;
            drawing.DrawLine(items[index].Pen, new Point(x, 8), new Point(x + 16, 8));
            Label(drawing, items[index].Name, x + 20, 0);
        }
    }

    private static void DrawSeries(DrawingContext drawing, IReadOnlyList<Point> points, Pen pen)
    {
        if (points.Count == 0)
        {
            return;
        }

        var line = new StreamGeometry();
        using (var context = line.Open())
        {
            context.BeginFigure(points[0], false, false);
            context.PolyLineTo(points.Skip(1).ToArray(), true, false);
        }
        line.Freeze();
        drawing.DrawGeometry(null, pen, line);

        var markers = new StreamGeometry();
        using (var context = markers.Open())
        {
            foreach (var point in points)
            {
                context.BeginFigure(new Point(point.X - 2.5, point.Y), true, true);
                context.ArcTo(new Point(point.X + 2.5, point.Y), new Size(2.5, 2.5), 0, false,
                    SweepDirection.Clockwise, false, false);
                context.ArcTo(new Point(point.X - 2.5, point.Y), new Size(2.5, 2.5), 0, false,
                    SweepDirection.Clockwise, false, false);
            }
        }
        markers.Freeze();
        drawing.DrawGeometry(pen.Brush, null, markers);
    }

    private void DrawSavedRange(DrawingContext drawing, SpellDamageHistoryRange? range, string name, Brush brush,
        DateTime start, DateTime end, Rect plot)
    {
        if (range is null || range.End < start || range.Start > end)
        {
            return;
        }
        double seconds = (end - start).TotalSeconds;
        double left = plot.Left + (seconds > 0 ? Math.Clamp((range.Start - start).TotalSeconds / seconds, 0, 1) : 0.5) * plot.Width;
        double right = plot.Left + (seconds > 0 ? Math.Clamp((range.End - start).TotalSeconds / seconds, 0, 1) : 0.5) * plot.Width;
        var shade = brush.Clone();
        shade.Opacity = 0.12;
        drawing.DrawRectangle(shade, null, new Rect(left, plot.Top, right - left, plot.Height));
        drawing.DrawLine(new Pen(brush, 2), new Point(left, plot.Top), new Point(left, plot.Bottom));
        drawing.DrawLine(new Pen(brush, 2), new Point(right, plot.Top), new Point(right, plot.Bottom));
        if (plot.Height >= 35)
        {
            Label(drawing, name, Math.Min(left + 4, plot.Right - 14), plot.Top + (name == "A" ? 2 : 17));
        }
    }

    private Rect Label(DrawingContext drawing, string text, double x, double y, bool right = false, bool center = false)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), Math.Min(FontSize, 12),
            Foreground, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        double left = right ? x - formatted.Width : center ? x - formatted.Width / 2 : x;
        drawing.DrawText(formatted, new Point(left, y));
        return new Rect(left, y, formatted.Width, formatted.Height);
    }

    private DateTime TimeAt(double x, DateTime start, DateTime end)
    {
        double fraction = Math.Clamp((x - _plot.Left) / _plot.Width, 0, 1);
        return start.AddSeconds(Math.Round((end - start).TotalSeconds * fraction));
    }

    internal bool SelectRangeAt(Point position)
    {
        if (_plot.IsEmpty || !_plot.Contains(position) || Report is not { Start: { } start, End: { } end })
        {
            return false;
        }
        DateTime time = TimeAt(position.X, start, end);
        if (_anchor is not { } anchor)
        {
            if (SelectionStartedCommand is { } startedCommand)
            {
                if (!startedCommand.CanExecute(time))
                {
                    return false;
                }
                startedCommand.Execute(time);
            }
            _anchor = time;
            _hoverX = position.X;
            ToolTip = null;
            InvalidateVisual();
            return true;
        }

        var range = new SpellDamageHistoryRange(time < anchor ? time : anchor, time > anchor ? time : anchor);
        _anchor = null;
        _hoverX = null;
        InvalidateVisual();
        if (RangeSelectedCommand is { } command && command.CanExecute(range))
        {
            command.Execute(range);
        }
        return true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (SelectRangeAt(e.GetPosition(this)))
        {
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_plot.IsEmpty || Report is not { Start: { } start, End: { } end } report || _points.Length != report.Events.Count)
        {
            ToolTip = null;
            return;
        }
        Point mouse = e.GetPosition(this);
        if (_anchor.HasValue && !_plot.IsEmpty)
        {
            _hoverX = Math.Clamp(mouse.X, _plot.Left, _plot.Right);
            ToolTip = $"{SelectionTarget} TO: {TimeAt(_hoverX.Value, start, end):yyyy-MM-dd HH:mm:ss}";
            InvalidateVisual();
            return;
        }
        int low = 0;
        int high = _points.Length;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (_points[middle].X < mouse.X - 8)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }
        int nearest = -1;
        double distance = 64;
        for (int index = low; index < _points.Length && _points[index].X <= mouse.X + 8; index++)
        {
            double candidate = (mouse - _points[index]).LengthSquared;
            if (candidate <= distance)
            {
                distance = candidate;
                nearest = index;
            }
        }
        ToolTip = nearest < 0 ? null
            : $"{report.Events[nearest].Time:yyyy-MM-dd HH:mm:ss}\n{report.Events[nearest].Amount:N0} damage\n{report.Events[nearest].Target}\nModifier: {report.Events[nearest].Modifier ?? "None"}\nRizlona: {report.Hits[nearest].Rizlona}";
    }
}
