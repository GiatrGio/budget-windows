using System.Windows;
using Budget.Look;
using Budget.Models;

namespace Budget.Screens;

/// <summary>How far back a holdings chart looks.</summary>
internal enum HoldingRange { ThreeMonths, SixMonths, Year, All }

/// <summary>
/// Several holdings on the same dates, so they can be stacked or summed: every
/// day any of them changed, plus the start of the range and today, so each line
/// runs all the way to now.
/// </summary>
internal sealed class HoldingSeries
{
    public sealed record Total(DateTime Date, double Value, double Invested);

    public List<Total> Totals { get; } = [];
    /// <summary>Per holding, one value per date. Nothing before it existed, so stacked areas line up.</summary>
    public Dictionary<Guid, List<double>> Values { get; } = [];
    public DateTime From { get; } = DateTime.Now.StartOfDay().AddDays(-14);
    public DateTime To { get; } = DateTime.Now.StartOfDay();

    public HoldingSeries(IReadOnlyList<Holding> holdings, IReadOnlyDictionary<Guid, List<HoldingMath.Position>> timelines, HoldingRange range)
    {
        var firsts = holdings.Where(h => timelines[h.Id].Count > 0).Select(h => timelines[h.Id][0].Date).ToList();
        if (firsts.Count == 0) return;
        // Never before the first entry: a flat line at zero says nothing.
        var start = firsts.Min();
        var months = range switch { HoldingRange.ThreeMonths => 3, HoldingRange.SixMonths => 6, HoldingRange.Year => 12, _ => 0 };
        if (months > 0 && To.AddMonths(-months) > start) start = To.AddMonths(-months);

        var dates = holdings.SelectMany(h => timelines[h.Id]).Select(p => p.Date).Where(d => d > start && d <= To).Append(start).Append(To).Distinct().Order();
        foreach (var holding in holdings) Values[holding.Id] = [];
        foreach (var date in dates)
        {
            long value = 0, invested = 0;
            foreach (var holding in holdings)
            {
                var position = HoldingMath.PositionAsOf(date, timelines[holding.Id]);
                Values[holding.Id].Add((position?.Value ?? 0) / 100.0);
                value += position?.Value ?? 0;
                invested += position?.Invested ?? 0;
            }
            Totals.Add(new Total(date, value / 100.0, invested / 100.0));
        }
        // A single day of history still needs some width to be drawn in.
        if (start < To) From = start;
    }
}

internal static class HoldingCharts
{
    /// <summary>The big chart on the Savings and Stocks pages.</summary>
    public static Plot Progress(IReadOnlyList<Holding> holdings, HoldingSeries series, bool byAccount, HoldingKind kind, string currency)
    {
        var curve = kind.Curve();
        var plot = new Plot
        {
            From = Plot.Day(series.From), To = Plot.Day(series.To), Across = Plot.DateTicks(series.From, series.To), HoverColor = Theme.Ink.Fade(.35),
            Describe = day =>
            {
                var i = series.Totals.FindLastIndex(t => Plot.Day(t.Date) <= day + .5);
                if (i < 0) return null;
                var at = series.Totals[i];
                string Show(double value) => Money.FromMajorUnits(value, currency).Formatted();
                return new Plot.Tip(Plot.Day(at.Date), at.Date.DayMonthYear(), byAccount
                    ? [.. holdings.Select(h => new Plot.TipLine(h.Name, Show(series.Values[h.Id][i]), Theme.Hex(h.ColorHex)))]
                    : [new(kind.ValueLabel(), Show(at.Value), kind.Tint()), new("Put in", Show(at.Invested), Theme.InkMuted)]);
            }
        };
        if (byAccount)
        {
            var under = new double[series.Totals.Count];
            foreach (var holding in holdings)
            {
                var values = series.Values[holding.Id];
                double[] top = [.. values.Select((v, i) => under[i] + v)];
                plot.Area([.. top.Select((v, i) => new Point(Plot.Day(series.Totals[i].Date), v))], Theme.Hex(holding.ColorHex).Brush(), under, curve);
                under = top;
            }
            return plot;
        }
        List<Point> total = [.. series.Totals.Select(t => new Point(Plot.Day(t.Date), t.Value))];
        plot.Area(total, Plot.FadeDown(kind.Tint(), .28, .02), curve: curve)
            .Line(total, kind.Tint(), curve: curve)
            .Line([.. series.Totals.Select(t => new Point(Plot.Day(t.Date), t.Invested))], Theme.InkMuted.Fade(.75), 1.5, dashed: true, Curve.Steps);
        if (total.Count > 0) plot.Dot(total[^1].X, total[^1].Y, kind.Tint(), 9);
        return plot;
    }

    /// <summary>A holding's history at a glance, for its card.</summary>
    public static Plot? Spark(IReadOnlyList<HoldingMath.Position> timeline, System.Windows.Media.Color tint, HoldingKind kind)
    {
        if (timeline.Count == 0) return null;
        List<Point> points = [.. timeline.Select(p => new Point(Plot.Day(p.Date), p.Value / 100.0))];
        var today = Plot.Day(DateTime.Now.StartOfDay());
        if (points[^1].X < today) points.Add(new Point(today, points[^1].Y));
        return Sparkline.Make(points, tint, kind.Curve());
    }

    /// <summary>Every savings and stocks account in the budget, one line each, month by month.</summary>
    public static Plot Overview(IReadOnlyList<Holding> holdings, IReadOnlyDictionary<Guid, List<HoldingMath.Position>> monthly, IReadOnlyList<DateTime> months)
    {
        // The position at a month's end is dated by the month, whatever day it was last touched.
        int IndexOf(int count, int i) => months.Count - count + i;
        var plot = new Plot
        {
            From = -.5, To = months.Count - .5, HoverColor = Theme.Ink.Fade(.25), Across = [.. months.Select((m, i) => new Plot.Tick(i, m.ShortMonth()))],
            Describe = at =>
            {
                var i = Math.Clamp((int)Math.Round(at), 0, months.Count - 1);
                return new Plot.Tip(i, months[i].MonthTitle(), [.. holdings.Select(h => (h, At: i - (months.Count - monthly[h.Id].Count))).Where(x => x.At >= 0)
                    .Select(x => new Plot.TipLine(x.h.Name, new Money(monthly[x.h.Id][x.At].Value, x.h.Currency).Formatted(), Theme.Hex(x.h.ColorHex)))]);
            }
        };
        foreach (var holding in holdings)
        {
            var points = monthly[holding.Id].Select((p, i) => new Point(IndexOf(monthly[holding.Id].Count, i), p.Value / 100.0)).ToList();
            var color = Theme.Hex(holding.ColorHex);
            plot.Line(points, color, curve: Curve.Smooth);
            foreach (var point in points) plot.Dot(point.X, point.Y, color, 6);
        }
        return plot;
    }
}
