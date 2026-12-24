using System.Windows;
using System.Windows.Media;
using Budget.Look;
using Budget.Models;

namespace Budget.Screens;

/// <summary>
/// The mortgage's charts. Their points sit on month boundaries: the start of a
/// month, after the payments before it. Point 0 is the day the mortgage starts.
/// </summary>
internal static class MortgageCharts
{
    private static double At(YearMonth month) => Plot.Day(month.FirstDay);

    /// <summary>What is owed at every boundary, from the full amount down to zero.</summary>
    private static List<Point> Balances(MortgageMath.Projection projection, YearMonth start) => projection.Months.Count == 0 ? [] :
        [new Point(At(start), projection.Months[0].StartBalance), .. projection.Months.Select(m => new Point(At(m.When.Adding(1)), m.EndBalance))];

    /// <summary>January of every few years, kept clear of both edges where a centred label would be cut off.</summary>
    private static List<Plot.Tick> YearTicks(IReadOnlyList<Point> points)
    {
        if (points.Count == 0) return [];
        double from = points[0].X, to = points[^1].X;
        var stride = points.Count < 73 ? 1 : points.Count < 181 ? 2 : 5;
        var margin = (to - from) * .03;
        return [.. Enumerable.Range(Plot.Date(from).Year + 1, Math.Max(0, Plot.Date(to).Year - Plot.Date(from).Year))
            .Where(year => year % stride == 0).Select(year => new Plot.Tick(Plot.Day(new DateTime(year, 1, 1)), $"{year}"))
            .Where(tick => tick.At - from > margin && to - tick.At > margin)];
    }

    private static int Nearest(IReadOnlyList<Point> points, double day)
    {
        var best = 0;
        for (var i = 1; i < points.Count; i++) if (Math.Abs(points[i].X - day) < Math.Abs(points[best].X - day)) best = i;
        return best;
    }

    /// <summary>Where you are: after the months already paid. Nothing before the first payment or after the last, where it would sit on an edge.</summary>
    private static int? Today(MortgageSnapshot snapshot, int count) =>
        snapshot.Position.MonthsElapsed is var elapsed && elapsed > 0 && elapsed < count ? elapsed : null;

    /// <summary>What is owed over the term. The dashed line is the same mortgage with no extra repayments, so the gap is what they bought.</summary>
    public static Plot Balance(MortgageSnapshot snapshot)
    {
        var start = snapshot.Mortgage.StartMonth;
        var points = Balances(snapshot.Projection, start);
        var baseline = snapshot.HasExtras ? Balances(snapshot.Baseline, start) : [];
        var longest = points.Count >= baseline.Count ? points : baseline;
        if (longest.Count == 0) return new Plot();
        var top = Math.Max(1, Math.Max(points.Count > 0 ? points[0].Y : 0, baseline.Count > 0 ? baseline[0].Y : 0));
        var plot = new Plot
        {
            From = longest[0].X, To = longest[^1].X, YRange = (0, top * 1.02), UpCount = 4, UpLabel = v => MortgageFormat.Compact(v, snapshot.Currency), Across = YearTicks(longest),
            Describe = day =>
            {
                var i = Nearest(longest, day);
                List<Plot.TipLine> lines = [new("Owed", snapshot.Money(i < points.Count ? points[i].Y : 0), MortgageStyle.Tint)];
                if (baseline.Count > 0) lines.Add(new("Without extras", snapshot.Money(i < baseline.Count ? baseline[i].Y : 0), Theme.InkMuted));
                return new Plot.Tip(longest[i].X, MortgageFormat.Month(start.Adding(i)), lines);
            }
        };
        plot.Area(points, Plot.FadeDown(MortgageStyle.Tint, .28, .02)).Line(points, MortgageStyle.Tint).Line(baseline, Theme.InkMuted.Fade(.7), 1.5, dashed: true);
        if (Today(snapshot, points.Count) is { } today)
            plot.Upright(points[today].X, Theme.InkMuted.Fade(.6), dashed: true).Dot(points[today].X, points[today].Y, MortgageStyle.Tint, 10);
        return plot;
    }

    /// <summary>Each owner's share of what the two own, month by month. The colours meet the dashed middle line once both own half.</summary>
    public static Plot Ownership(MortgageSnapshot snapshot)
    {
        var mortgage = snapshot.Mortgage;
        double depositA = Math.Max(0, mortgage.ContributionA.MajorUnits), depositB = Math.Max(0, mortgage.ContributionB.MajorUnits);
        static double Portion(double a, double b) => a + b > 0 ? a / (a + b) : .5;
        List<Point> points = [new(At(mortgage.StartMonth), Portion(depositA, depositB)),
            .. snapshot.Projection.Months.Select(m => new Point(At(m.When.Adding(1)), Portion(depositA + m.CumPrincipalA, depositB + m.CumPrincipalB)))];
        var plot = new Plot
        {
            From = points[0].X, To = points[^1].X, YRange = (0, 1), Up = [0, .25, .5, .75, 1], UpLabel = v => MortgageFormat.Percent(v, 0), Across = YearTicks(points), HoverColor = Theme.Ink.Fade(.5),
            Describe = day =>
            {
                var i = Nearest(points, day);
                return new Plot.Tip(points[i].X, MortgageFormat.Month(mortgage.StartMonth.Adding(i)),
                    [new(mortgage.NameA, MortgageFormat.Percent(points[i].Y), MortgageStyle.PartnerA), new(mortgage.NameB, MortgageFormat.Percent(1 - points[i].Y), MortgageStyle.PartnerB)]);
            }
        };
        // Purple carries more weight than the lighter blue at the same opacity;
        // toned down, the two read as equals.
        plot.Area(points, MortgageStyle.PartnerA.Fade(.8).Brush())
            .Area([.. points.Select(p => new Point(p.X, 1))], MortgageStyle.PartnerB.Fade(.5).Brush(), [.. points.Select(p => p.Y)])
            .Level(.5, Theme.Surface.Fade(.9), 1.5, dashed: true);
        if (Today(snapshot, points.Count) is { } today) plot.Upright(points[today].X, Theme.Surface.Fade(.9));
        return plot;
    }

    /// <summary>Where each loan year's money goes: interest, the scheduled principal, and anything repaid on top.</summary>
    public static Plot Years(MortgageSnapshot snapshot)
    {
        var years = snapshot.Projection.Years;
        var current = snapshot.ActiveMonth?.LoanYear;
        // Year 1, then every fifth, and the last.
        bool IsLabelled(int year) => years.Count <= 10 || year == 1 || year == years.Count || (year % 5 == 0 && years.Count - year > 1);
        var plot = new Plot
        {
            From = .4, To = years.Count + .6, UpCount = 4, UpLabel = v => MortgageFormat.Compact(v, snapshot.Currency), HoverWidth = 14, HoverColor = Theme.Ink.Fade(.12),
            Across = [.. years.Where(y => IsLabelled(y.Number)).Select(y => new Plot.Tick(y.Number, $"{y.Number}", false))],
            Describe = at =>
            {
                var year = years.FirstOrDefault(y => y.Number == (int)Math.Round(at));
                if (year is null) return null;
                var first = snapshot.Mortgage.StartMonth.Adding((year.Number - 1) * 12);
                return new Plot.Tip(year.Number, $"Year {year.Number} · {MortgageFormat.Month(first)} – {MortgageFormat.Month(first.Adding(11))}",
                [
                    new("Interest", snapshot.Money(year.AnnualInterest), MortgageStyle.Interest), new("Repaid", snapshot.Money(year.AnnualRepayment), MortgageStyle.Principal),
                    new("Extra", snapshot.Money(year.ExtraPayment), MortgageStyle.Extra), new("Tax back", snapshot.Money(year.TaxBenefit), null)
                ]);
            }
        };
        foreach (var year in years)
        {
            var strength = year.Number < current ? .55 : 1;
            var repaid = year.AnnualInterest + year.AnnualRepayment;
            plot.Bar(year.Number, 0, year.AnnualInterest, MortgageStyle.Interest.Fade(strength), .78, radius: 0)
                .Bar(year.Number, year.AnnualInterest, repaid, MortgageStyle.Principal.Fade(strength), .78, radius: 0)
                .Bar(year.Number, repaid, repaid + year.ExtraPayment, MortgageStyle.Extra.Fade(strength), .78, radius: 0);
        }
        return plot;
    }

    /// <summary>
    /// The house over the whole term: what is still owed on it, and what each of
    /// you owns. Stacked, the three always come to the price of the house.
    /// </summary>
    public static Plot House(MortgageSnapshot snapshot)
    {
        var mortgage = snapshot.Mortgage;
        double depositA = Math.Max(0, mortgage.ContributionA.MajorUnits), depositB = Math.Max(0, mortgage.ContributionB.MajorUnits);
        var owed = Balances(snapshot.Projection, mortgage.StartMonth);
        if (owed.Count == 0) return new Plot();
        List<(double A, double B)> owned = [(depositA, depositB), .. snapshot.Projection.Months.Select(m => (depositA + m.CumPrincipalA, depositB + m.CumPrincipalB))];
        double[] edge = [.. owed.Select(p => p.Y)];
        double[] withA = [.. edge.Select((value, i) => value + owned[i].A)];
        var plot = new Plot
        {
            From = owed[0].X, To = owed[^1].X, YRange = (0, Math.Max(1, mortgage.HousePrice.MajorUnits)), UpCount = 4, UpLabel = v => MortgageFormat.Compact(v, snapshot.Currency), Across = YearTicks(owed), HoverColor = Theme.Ink.Fade(.45),
            Describe = day =>
            {
                var i = Nearest(owed, day);
                return new Plot.Tip(owed[i].X, MortgageFormat.Month(mortgage.StartMonth.Adding(i)),
                [
                    new("Still owed", snapshot.Money(edge[i]), MortgageStyle.Tint), new($"{mortgage.NameA} owns", snapshot.Money(owned[i].A), MortgageStyle.PartnerA),
                    new($"{mortgage.NameB} owns", snapshot.Money(owned[i].B), MortgageStyle.PartnerB)
                ]);
            }
        };
        plot.Area(owed, MortgageStyle.Tint.Fade(.3).Brush())
            .Area([.. owed.Select((p, i) => new Point(p.X, withA[i]))], MortgageStyle.PartnerA.Fade(.8).Brush(), edge)
            .Area([.. owed.Select((p, i) => new Point(p.X, withA[i] + owned[i].B))], MortgageStyle.PartnerB.Fade(.5).Brush(), withA)
            .Line(owed, MortgageStyle.Tint, 2);
        if (Today(snapshot, owed.Count) is { } today)
            plot.Upright(owed[today].X, Theme.Surface.Fade(.9)).Dot(owed[today].X, owed[today].Y, MortgageStyle.Tint, 9);
        return plot;
    }
}
