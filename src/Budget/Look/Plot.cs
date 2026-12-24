using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Budget.Look;

internal enum Curve
{
    Linear,
    /// <summary>Holds each value until the next one.</summary>
    Steps,
    /// <summary>Rounded, without ever overshooting the points.</summary>
    Smooth
}

/// <summary>
/// A chart on two axes. Screens describe it in their own units, dates counted
/// in days, and it does the scaling, the grid, the labels and the card that
/// follows the pointer.
/// </summary>
internal sealed class Plot : Grid
{
    public readonly record struct Tick(double At, string Label, bool Grid = true);
    public readonly record struct TipLine(string Label, string Value, Color? Color);
    public sealed record Tip(double At, string Title, IReadOnlyList<TipLine> Lines);

    private sealed record Axes(Func<double, double> X, Func<double, double> Y, Rect Area);

    private readonly List<Action<DrawingContext, Axes>> _marks = [];
    private readonly Drawing _drawing;
    private readonly Canvas _overlay = new() { IsHitTestVisible = false, ClipToBounds = false };
    private double _low, _high;
    private bool _hasValues;
    private (double Low, double High)? _fixedY;
    private double? _hoverAt;

    public double From { get; init; }
    public double To { get; init; } = 1;
    public IReadOnlyList<Tick> Across { get; init; } = [];
    /// <summary>Given, these are the only marks up the side.</summary>
    public IReadOnlyList<double>? Up { get; init; }
    public int UpCount { get; init; } = 5;
    public Func<double, string> UpLabel { get; init; } = value => value.ToString("#,##0.##");
    public bool ShowsAxes { get; init; } = true;
    public (double Low, double High)? YRange { init => _fixedY = value; }

    /// <summary>What to show for a point across the chart; null shows nothing.</summary>
    public Func<double, Tip?>? Describe { get; init; }
    public double HoverWidth { get; init; } = 1;
    public Color HoverColor { get; init; } = Theme.Ink.Fade(.4);

    public Plot()
    {
        _drawing = new Drawing(this);
        Background = Brushes.Transparent;
        Children.Add(_drawing);
        Children.Add(_overlay);
        MouseMove += (_, e) => Hover(e.GetPosition(this));
        MouseLeave += (_, _) => Hover(null);
        SnapsToDevicePixels = true;
    }

    // What can be drawn

    private void Include(IEnumerable<double> values)
    {
        foreach (var value in values)
        {
            (_low, _high) = _hasValues ? (Math.Min(_low, value), Math.Max(_high, value)) : (Math.Min(0, value), value);
            _hasValues = true;
        }
    }

    public Plot Line(IReadOnlyList<Point> points, Color color, double width = 2.5, bool dashed = false, Curve curve = Curve.Linear)
    {
        if (points.Count == 0) return this;
        Include(points.Select(p => p.Y));
        _marks.Add((context, axes) =>
        {
            var pen = new Pen(color.Brush(), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            if (dashed) { pen.DashStyle = new DashStyle([4 / width, 4 / width], 0); pen.DashCap = PenLineCap.Flat; }
            context.DrawGeometry(null, pen, Trace([.. points.Select(p => new Point(axes.X(p.X), axes.Y(p.Y)))], null, curve));
        });
        return this;
    }

    /// <summary>Filled between two edges, or down to the axis.</summary>
    public Plot Area(IReadOnlyList<Point> top, Brush fill, IReadOnlyList<double>? bottom = null, Curve curve = Curve.Linear)
    {
        if (top.Count == 0) return this;
        Include(top.Select(p => p.Y));
        _marks.Add((context, axes) =>
        {
            Point[] upper = [.. top.Select(p => new Point(axes.X(p.X), axes.Y(p.Y)))];
            Point[] lower = [.. top.Select((p, i) => new Point(axes.X(p.X), axes.Y(bottom?[i] ?? _low)))];
            context.DrawGeometry(fill, null, Trace(upper, lower, curve));
        });
        return this;
    }

    public Plot Dot(double x, double y, Color color, double diameter = 8)
    {
        Include([y]);
        _marks.Add((context, axes) => context.DrawEllipse(color.Brush(), null, new Point(axes.X(x), axes.Y(y)), diameter / 2, diameter / 2));
        return this;
    }

    public Plot Upright(double x, Color color, double width = 1, bool dashed = false)
    {
        _marks.Add((context, axes) => context.DrawLine(RulePen(color, width, dashed), new Point(axes.X(x), axes.Area.Top), new Point(axes.X(x), axes.Area.Bottom)));
        return this;
    }

    public Plot Level(double y, Color color, double width = 1, bool dashed = false)
    {
        _marks.Add((context, axes) => context.DrawLine(RulePen(color, width, dashed), new Point(axes.Area.Left, axes.Y(y)), new Point(axes.Area.Right, axes.Y(y))));
        return this;
    }

    /// <summary>A bar centred on <paramref name="x"/>, nudged sideways in pixels. The width is in pixels too, or a share of a unit when below one.</summary>
    public Plot Bar(double x, double from, double to, Color color, double width, double offset = 0, double radius = 4)
    {
        Include([from, to]);
        _marks.Add((context, axes) =>
        {
            var pixels = width < 1 ? Math.Abs(axes.X(1) - axes.X(0)) * width : width;
            var (top, bottom) = (axes.Y(Math.Max(from, to)), axes.Y(Math.Min(from, to)));
            if (bottom - top < .01) return;
            var round = Math.Min(radius, Math.Min(pixels, bottom - top) / 2);
            context.DrawRoundedRectangle(color.Brush(), null, new Rect(axes.X(x) + offset - pixels / 2, top, pixels, bottom - top), round, round);
        });
        return this;
    }

    private static Pen RulePen(Color color, double width, bool dashed) => new(color.Brush(), width) { DashStyle = dashed ? new DashStyle([4 / width, 3 / width], 0) : DashStyles.Solid };

    public static Brush FadeDown(Color color, double from, double to)
    {
        var brush = new LinearGradientBrush(color.Fade(from), color.Fade(to), 90);
        brush.Freeze();
        return brush;
    }

    // Curves

    private static StreamGeometry Trace(Point[] points, Point[]? back, Curve curve)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(points[0], back is not null, back is not null);
            Follow(context, points, curve);
            if (back is not null)
            {
                Array.Reverse(back);
                context.LineTo(back[0], false, false);
                // Coming back, a step falls at the other end.
                if (curve == Curve.Steps)
                    for (var i = 1; i < back.Length; i++) { context.LineTo(new Point(back[i - 1].X, back[i].Y), false, false); context.LineTo(back[i], false, false); }
                else Follow(context, back, curve);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    private static void Follow(StreamGeometryContext context, Point[] p, Curve curve)
    {
        if (curve == Curve.Smooth && p.Length > 2)
        {
            var n = p.Length;
            var slope = new double[n - 1];
            for (var i = 0; i < n - 1; i++) slope[i] = p[i + 1].X == p[i].X ? 0 : (p[i + 1].Y - p[i].Y) / (p[i + 1].X - p[i].X);
            var tangent = new double[n];
            (tangent[0], tangent[^1]) = (slope[0], slope[^1]);
            for (var i = 1; i < n - 1; i++) tangent[i] = slope[i - 1] * slope[i] <= 0 ? 0 : 2 * slope[i - 1] * slope[i] / (slope[i - 1] + slope[i]);
            for (var i = 0; i < n - 1; i++)
            {
                var third = (p[i + 1].X - p[i].X) / 3;
                context.BezierTo(new Point(p[i].X + third, p[i].Y + tangent[i] * third), new Point(p[i + 1].X - third, p[i + 1].Y - tangent[i + 1] * third), p[i + 1], true, true);
            }
            return;
        }
        for (var i = 1; i < p.Length; i++)
        {
            if (curve == Curve.Steps) context.LineTo(new Point(p[i].X, p[i - 1].Y), true, true);
            context.LineTo(p[i], true, true);
        }
    }

    // Axes

    /// <summary>Round numbers covering the range, about as many as asked for.</summary>
    private static List<double> RoundMarks(double low, double high, int count)
    {
        var span = high - low;
        if (!(span > 0)) return [low];
        var rough = span / count;
        var power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        var step = new[] { 1, 2, 2.5, 5, 10 }.Select(m => m * power).First(s => s >= rough * .999);
        var marks = new List<double>();
        for (var at = Math.Floor(low / step + 1e-9) * step; ; at += step)
        {
            marks.Add(Math.Abs(at) < step * 1e-9 ? 0 : at);
            if (at >= high - step * 1e-9) break;
        }
        return marks;
    }

    private sealed class Drawing(Plot plot) : FrameworkElement
    {
        protected override void OnRender(DrawingContext context) => plot.Render(context, RenderSize);
        protected override void OnRenderSizeChanged(SizeChangedInfo info) { base.OnRenderSizeChanged(info); InvalidateVisual(); }
    }

    private Axes? _axes;

    private void Render(DrawingContext context, Size size)
    {
        if (size.Width < 40 || size.Height < 20) return;
        var marks = Up ?? (ShowsAxes || _fixedY is null ? RoundMarks(_fixedY?.Low ?? _low, _fixedY?.High ?? (_high > _low ? _high : _low + 1), UpCount) : []);
        var (low, high) = _fixedY ?? (marks[0], marks[^1]);
        _low = low;
        var labels = ShowsAxes ? marks.Where(m => m >= low - 1e-9 && m <= high * 1.0000001).Select(m => (At: m, Text: Write(UpLabel(m)))).ToList() : [];
        var left = labels.Count > 0 ? labels.Max(l => l.Text.Width) + 8 : 0;
        var area = ShowsAxes ? new Rect(left, 7, Math.Max(1, size.Width - left - 8), Math.Max(1, size.Height - 7 - 20)) : new Rect(2, 2, size.Width - 4, size.Height - 4);
        var (xSpan, ySpan) = (To > From ? To - From : 1, high > low ? high - low : 1);
        var axes = _axes = new Axes(x => area.Left + (x - From) / xSpan * area.Width, y => area.Bottom - (y - low) / ySpan * area.Height, area);

        var hairline = new Pen(Theme.Line.Brush(), 1);
        foreach (var (at, text) in labels)
        {
            var y = Math.Round(axes.Y(at)) + .5;
            context.DrawLine(hairline, new Point(area.Left, y), new Point(area.Right, y));
            context.DrawText(text, new Point(left - 8 - text.Width, y - text.Height / 2));
        }
        if (ShowsAxes)
        {
            foreach (var tick in Across)
            {
                var x = axes.X(tick.At);
                if (x < area.Left - 1 || x > area.Right + 1) continue;
                if (tick.Grid) context.DrawLine(hairline, new Point(Math.Round(x) + .5, area.Top), new Point(Math.Round(x) + .5, area.Bottom));
                if (tick.Label.Length == 0) continue;
                var text = Write(tick.Label);
                context.DrawText(text, new Point(Math.Clamp(x - text.Width / 2, 0, Math.Max(0, size.Width - text.Width)), area.Bottom + 5));
            }
        }
        foreach (var mark in _marks) mark(context, axes);
        if (_hoverAt is { } hover)
            context.DrawLine(new Pen(HoverColor.Brush(), HoverWidth), new Point(axes.X(hover), area.Top), new Point(axes.X(hover), area.Bottom));
    }

    private FormattedText Write(string text) => new(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface(Theme.Text, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal), 10, Theme.InkMuted.Brush(), VisualTreeHelper.GetDpi(this).PixelsPerDip);

    /// <summary>A tick for each month begun, or every few when there are many.</summary>
    public static List<Tick> DateTicks(DateTime from, DateTime to)
    {
        var days = (to - from).TotalDays;
        var ticks = new List<Tick>();
        if (days <= 62)
        {
            var step = Math.Max(1, (int)Math.Ceiling(days / 6));
            for (var day = from.Date; day <= to; day = day.AddDays(step)) ticks.Add(new(Day(day), day.ToString("d MMM")));
            return ticks;
        }
        var months = days / 30.4;
        var stride = months <= 7 ? 1 : months <= 14 ? 2 : months <= 21 ? 3 : months <= 42 ? 6 : 12 * (int)Math.Ceiling(months / 96);
        var first = new DateTime(from.Year, 1, 1);
        for (var month = first; month <= to; month = month.AddMonths(stride))
            if (month >= from) ticks.Add(new(Day(month), stride >= 12 || month.Month == 1 ? month.ToString("yyyy") : month.ToString("MMM")));
        return ticks;
    }

    public static double Day(DateTime date) => (date - new DateTime(2000, 1, 1)).TotalDays;
    public static DateTime Date(double day) => new DateTime(2000, 1, 1).AddDays(day);

    // Pointing at it

    private void Hover(Point? point)
    {
        if (Describe is null || _axes is not { } axes) return;
        var tip = point is { } p && p.X >= axes.Area.Left - 4 && p.X <= axes.Area.Right + 4
            ? Describe(Math.Clamp(From + (p.X - axes.Area.Left) / axes.Area.Width * (To - From), From, To)) : null;
        if (tip?.At == _hoverAt) return;
        _hoverAt = tip?.At;
        _overlay.Children.Clear();
        _drawing.InvalidateVisual();
        if (tip is null) return;

        var lines = tip.Lines.Select(line => Ui.Row(6,
            line.Color is { } color ? Ui.Dot(color, 6) : Ui.Gap(6), Ui.Muted(line.Label, 10).Grow(), Ui.Figure(line.Value, 11)));
        var card = Ui.Box(Ui.Column(4, [Ui.Label(tip.Title, 11, weight: FontWeights.Bold), .. lines]), Theme.Surface, 12, 10, 10, Theme.Line).Size(200);
        Canvas.SetLeft(card, Math.Clamp(axes.X(tip.At) - 100, 0, Math.Max(0, ActualWidth - 200)));
        Canvas.SetTop(card, 0);
        _overlay.Children.Add(card);
    }
}

/// <summary>A sparkline: a line over a soft fill, scaled to its own range.</summary>
internal static class Sparkline
{
    public static Plot Make(IReadOnlyList<Point> points, Color tint, Curve curve)
    {
        double low = points.Min(p => p.Y), high = points.Max(p => p.Y);
        var padding = Math.Max((high - low) * .15, Math.Max(Math.Abs(high) * .02, 1));
        var single = points.Count == 1;
        var plot = new Plot { ShowsAxes = false, YRange = (low - padding, high + padding), From = single ? points[0].X - 1 : points[0].X, To = single ? points[0].X + 1 : points[^1].X };
        if (single) return plot.Dot(points[0].X, points[0].Y, tint, 7);
        return plot.Area(points, Plot.FadeDown(tint, .22, 0), curve: curve).Line(points, tint, 2, curve: curve);
    }
}

/// <summary>One category's, or one account's, share of a whole.</summary>
internal sealed record Share(Guid? Id, string Name, string Symbol, Color Color, Models.Money Total, double Part)
{
    public double Value => Total.MinorUnits / 100.0;
    /// <summary>"47%", or "&lt;1%" for a sliver that would otherwise read as nothing.</summary>
    public string PartText => Part is > 0 and < .005 ? "<1%" : Ui.Percent(Part);
}

/// <summary>
/// A ring you can point at. The slice under the pointer stands out and the
/// middle names it; clicking a slice hands it on.
/// </summary>
internal sealed class Ring : Grid
{
    private const double Inner = .6;
    private readonly IReadOnlyList<Share> _shares;
    private readonly Models.Money? _total;
    private readonly string _caption;
    private readonly Color _totalTint;
    private readonly Disc _disc;
    private readonly Decorator _centre = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    private int? _hovered;

    public event Action<Share?>? Hovered;
    public event Action<Share>? Picked;

    /// <param name="total">Named in the middle; without one the ring is only a picture.</param>
    public Ring(IReadOnlyList<Share> shares, double size, Models.Money? total = null, string caption = "", Color? totalTint = null)
    {
        (_shares, _total, _caption, _totalTint) = (shares, total, caption, totalTint ?? Theme.Ink);
        Width = Height = size;
        Background = Brushes.Transparent;
        _disc = new Disc(this);
        _centre.MaxWidth = size * Inner * .84;
        Children.Add(_disc);
        Children.Add(_centre);
        if (total is null) { IsHitTestVisible = false; return; }
        MouseMove += (_, e) => Point(At(e.GetPosition(this)));
        MouseLeave += (_, _) => Point(null);
        MouseLeftButtonUp += (_, e) => { if (At(e.GetPosition(this)) is { } index) Picked?.Invoke(_shares[index]); };
        DrawCentre();
    }

    private int? At(Point point) => Models.RingHitTest.Index(point.X, point.Y, ActualWidth, ActualHeight, [.. _shares.Select(s => s.Value)], Inner);

    private void Point(int? index)
    {
        if (index == _hovered) return;
        Highlight(index);
        Hovered?.Invoke(index is { } i ? _shares[i] : null);
    }

    /// <summary>Lights up a slice from outside, when its row is under the pointer.</summary>
    public void Highlight(Share? share)
    {
        var index = share is null ? -1 : _shares.ToList().FindIndex(s => s.Id == share.Id);
        Highlight(index < 0 ? null : index);
    }

    private void Highlight(int? index)
    {
        _hovered = index;
        _disc.InvalidateVisual();
        DrawCentre();
    }

    private void DrawCentre()
    {
        if (_total is not { } total) return;
        _centre.Child = _hovered is { } i && _shares[i] is var share
            ? Ui.Column(1, Ui.Label(share.Name, 11, Theme.InkMuted, FontWeights.SemiBold, wrap: true).Centered(),
                Ui.Shrinking(Ui.Figure(share.Total.Formatted(), 17, weight: FontWeights.Bold), HorizontalAlignment.Center),
                Ui.Label(share.PartText, 11, share.Color, FontWeights.SemiBold).Middle())
            : Ui.Column(0, Ui.Shrinking(Ui.Figure(total.Compact(), 22, _totalTint, FontWeights.Bold), HorizontalAlignment.Center), Ui.Muted(_caption).Middle());
    }

    private sealed class Disc(Ring ring) : FrameworkElement
    {
        protected override void OnRender(DrawingContext context)
        {
            var whole = ring._shares.Sum(s => s.Value);
            if (whole <= 0) return;
            var centre = new Point(ActualWidth / 2, ActualHeight / 2);
            var radius = Math.Min(ActualWidth, ActualHeight) / 2;
            var pointed = ring._total is not null;
            double at = 0;
            for (var i = 0; i < ring._shares.Count; i++)
            {
                var share = ring._shares[i];
                var sweep = share.Value / whole * 360;
                var outer = !pointed || ring._hovered == i ? radius : radius * .94;
                var color = ring._hovered is null || ring._hovered == i ? share.Color : share.Color.Fade(.3);
                context.DrawGeometry(color.Brush(), null, Slice(centre, radius * Inner, outer, at, sweep, ring._shares.Count > 1 ? 1.5 : 0));
                at += sweep;
            }
        }

        /// <param name="gap">Half the space between slices, the same width all the way out.</param>
        private static Geometry Slice(Point centre, double inner, double outer, double start, double sweep, double gap)
        {
            if (sweep >= 359.99)
                return new CombinedGeometry(GeometryCombineMode.Exclude, new EllipseGeometry(centre, outer, outer), new EllipseGeometry(centre, inner, inner));
            Point On(double radius, double degrees) => new(centre.X + radius * Math.Sin(degrees * Math.PI / 180), centre.Y - radius * Math.Cos(degrees * Math.PI / 180));
            double Trim(double radius) => Math.Min(sweep * .4, Math.Asin(Math.Min(1, gap / radius)) * 180 / Math.PI);
            var (o, i) = (Trim(outer), Trim(inner));
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                context.BeginFigure(On(outer, start + o), true, true);
                context.ArcTo(On(outer, start + sweep - o), new Size(outer, outer), 0, sweep - 2 * o > 180, SweepDirection.Clockwise, true, true);
                context.LineTo(On(inner, start + sweep - i), true, true);
                context.ArcTo(On(inner, start + i), new Size(inner, inner), 0, sweep - 2 * i > 180, SweepDirection.Counterclockwise, true, true);
            }
            geometry.Freeze();
            return geometry;
        }
    }
}
