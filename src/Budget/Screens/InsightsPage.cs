using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Budget.Look;
using Budget.Models;
using Budget.Persistence;

namespace Budget.Screens;

/// <summary>
/// Two questions, two tabs: what happened in one month, and how the months
/// compare. The month picker in the header belongs to the first and applies to
/// every card on it.
/// </summary>
internal sealed class InsightsPage : Page
{
    private bool _showsTrends;
    private DateTime _month = DateTime.Now.StartOfMonth();
    /// <summary>How far back the month picker can step; null until the first load.</summary>
    private DateTime? _earliest;
    private int _range = 3;
    private List<CategoryTotal> _spending = [], _income = [];
    private List<CounterpartyTotal> _payees = [];
    private List<DayPoint> _thisMonth = [], _lastMonth = [];
    private List<CategoryMonthPoint> _trend = [];
    private readonly HashSet<Guid> _open = [];

    public InsightsPage()
    {
        var scroller = ScrollingPart(() => _showsTrends ? Ui.Column(Theme.Space.Stack, Pace(), Trend()) : Monthly());
        Compose("Insights", () => _showsTrends ? "How your spending moves month to month" : "Where one month's money came from and went", () =>
        {
            var picker = MonthStepper.Inline(_month, _earliest, Pick);
            // Still laid out on Trends, just not shown, so switching tabs never slides the switcher sideways.
            if (_showsTrends) picker.Visibility = Visibility.Hidden;
            return Ui.Row(8, Ui.Pills([false, true], _showsTrends, trends => trends ? "Trends" : "Monthly", trends => { _showsTrends = trends; scroller.ScrollToTop(); Update(); }), picker);
        }, Part(() => Model.Transactions.Count > 0 ? scroller
            : Empty("chart.xyaxis.line", Theme.Cyan, "Nothing to chart yet", "Connect a bank or add a few transactions by hand, and the patterns show up here.")));
        Ui.Run(Load());
    }

    protected override void ModelChanged(Slice slice) => Ui.Run(Load());

    private void Pick(DateTime month)
    {
        _month = month;
        _open.Clear();
        Ui.Run(LoadMonth());
    }

    private async Task Load()
    {
        var now = DateTime.Now.StartOfMonth();
        (_thisMonth, _lastMonth, _trend) = (await Model.CumulativeSpend(now), await Model.CumulativeSpend(now.AddMonths(-1)), await Model.CategoryTrend(_range));
        await LoadMonth();
    }

    private async Task LoadMonth()
    {
        var month = _month;
        var (spending, payees, income, earliest) = (await Model.Spending(month), await Model.TopCounterparties(month, 6), await Model.Income(month), await Model.EarliestEntryMonth());
        if (month != _month) return;
        (_spending, _payees, _income, _earliest) = (spending, payees, income, earliest);
        Update();
    }

    /// <summary>One shape for every card here, with the same treatment when there is nothing in it.</summary>
    private static Border Chart(string title, string? caption, string? emptyText, Func<UIElement> content, UIElement? accessory = null) => Ui.Card(Ui.Column(12,
        Ui.Row(10, Ui.CardHeading(title, emptyText is null ? caption : null).Top().Grow(), accessory),
        emptyText is null ? content() : Ui.Placeholder(emptyText, 150)).Top());

    // Monthly

    private UIElement Monthly() => Ui.Column(Theme.Space.Stack, Spending(), Ui.Row(Theme.Space.Stack, Payees().Top().Grow(), Income().Top().Grow()));

    /// <summary>
    /// The month's spending by category: a ring to point at beside a list to
    /// unfold. Pointing at either lights up the same category in both; clicking
    /// a slice or a row opens the entries behind it.
    /// </summary>
    private UIElement Spending()
    {
        var shares = Shares.Spending(_spending);
        var total = shares.Sum(Model.PrimaryCurrency);
        return Chart("Spending", $"{total.Formatted()} across {Ui.Plural(shares.Count, "category", "categories")}.", shares.Count == 0 ? $"Nothing spent in {_month.MonthTitle()}." : null, () =>
        {
            var ring = new Ring(shares, 260, total, "spent");
            List<BreakdownRow> rows = [];
            void Light(Share? share) { foreach (var row in rows) row.IsHighlighted = row.Share.Id == share?.Id && share is not null; }
            void Toggled(Share share, bool open) { if (open) _open.Add(share.Id ?? Guid.Empty); else _open.Remove(share.Id ?? Guid.Empty); }
            rows.AddRange(shares.Select(share => new BreakdownRow(share, _month, shares[0].Value, _open.Contains(share.Id ?? Guid.Empty), open => Toggled(share, open), showsPart: true,
                hovered: inside => { ring.Highlight(inside ? share : null); Light(inside ? share : null); })));
            ring.Hovered += Light;
            ring.Picked += share =>
            {
                var open = !_open.Contains(share.Id ?? Guid.Empty);
                Toggled(share, open);
                rows.First(r => r.Share.Id == share.Id).Open(open);
            };
            return Ui.Row(28, ring.Top(), Ui.Column(2, rows).Top().Grow());
        });
    }

    private Border Payees()
    {
        var most = Math.Max(1, _payees.Select(p => p.Total.MinorUnits).FirstOrDefault());
        return Chart("Who you paid most", null, _payees.Count == 0 ? $"Nothing paid in {_month.MonthTitle()}." : null, () => Ui.Column(9, _payees.Select((payee, i) => Ui.Row(11,
            Ui.Figure($"{i + 1}", 10, Theme.InkMuted, FontWeights.Bold).Size(14),
            Ui.Column(4,
                Ui.Row(8, Ui.Label(System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(payee.Name.ToLower()), 12, weight: FontWeights.SemiBold).Grow(), Ui.Figure(payee.Total.Formatted(), 12)),
                new ChunkyProgress((double)payee.Total.MinorUnits / most, Theme.Carousel(i), 6),
                Ui.Muted(Ui.Plural(payee.Count, "payment"), 10)).Grow()))));
    }

    private Border Income()
    {
        var shares = Shares.Income(_income);
        var total = shares.Sum(Model.PrimaryCurrency);
        return Chart("Income sources", $"{total.Formatted()} received in {_month.MonthTitle()}.",
            shares.Count == 0 ? $"No income in {_month.MonthTitle()}. Add it with the New entry button on Activity." : null, () =>
            {
                var ring = new Ring(shares, 180, total, "in", Theme.Positive);
                var rows = shares.Select(share => Ui.Box(Ui.Row(8, Ui.Dot(share.Color), Ui.Label(share.Name, 12).Grow(),
                    Ui.Figure(share.PartText, 11, Theme.InkMuted, FontWeights.Medium), Ui.Figure(share.Total.Formatted(), 12)), radius: 8, padX: 8, padY: 4)).ToList();
                ring.Hovered += lit => { for (var i = 0; i < rows.Count; i++) rows[i].Background = (lit is not null && lit.Id == shares[i].Id ? Theme.Sunken : Colors.Transparent).Brush(); };
                return Ui.Column(16, ring.Middle(), Ui.Column(2, rows).Pad(-8, 0));
            });
    }

    // Trends

    /// <summary>
    /// This month's running spend against last month's, aligned on day of month.
    /// The useful question is not "how much have I spent" but "am I ahead of
    /// where I was last time".
    /// </summary>
    private UIElement Pace() => Chart("Spending pace", PaceCaption(), _thisMonth.Count == 0 && _lastMonth.Count == 0 ? "Not enough history to compare months yet." : null, () =>
    {
        List<Point> Points(List<DayPoint> days) => [.. days.Select(d => new Point(d.Day.Day, d.Amount.MinorUnits / 100.0))];
        var (current, previous) = (Points(_thisMonth), Points(_lastMonth));
        string? At(List<Point> points, double day) => points.FindLastIndex(p => p.X <= day) is var i and >= 0 ? Money.FromMajorUnits(points[i].Y, Model.PrimaryCurrency).Formatted() : null;
        var plot = new Plot
        {
            From = 1, To = 31, Across = [.. Enumerable.Range(0, 7).Select(i => new Plot.Tick(Math.Max(1, i * 5), $"{Math.Max(1, i * 5)}"))],
            Describe = at =>
            {
                var day = Math.Clamp((int)Math.Round(at), 1, 31);
                List<Plot.TipLine> lines = [];
                if (current.Count > 0 && day <= current[^1].X && At(current, day) is { } now) lines.Add(new("This month", now, Theme.Violet));
                if (At(previous, day) is { } then) lines.Add(new("Last month", then, Theme.InkMuted));
                return lines.Count == 0 ? null : new Plot.Tip(day, $"Day {day}", lines);
            }
        };
        plot.Line(previous, Theme.InkMuted.Fade(.5), 1.5, dashed: true, Curve.Smooth).Line(current, Theme.Violet, curve: Curve.Smooth);
        return Ui.Column(10, plot.Size(height: 220), Ui.Row(16, Ui.Legend(Theme.Violet, "This month"), Ui.DashedLegend("Last month")));
    });

    private string PaceCaption()
    {
        // Compare like with like: last month's total by the same day.
        var then = _lastMonth.LastOrDefault(d => d.Day.Day <= DateTime.Now.Day)?.Amount.MinorUnits ?? 0;
        if (then <= 0) return "No comparison available for last month.";
        var ratio = ((_thisMonth.LastOrDefault()?.Amount.MinorUnits ?? 0) - then) / (double)then;
        if (Math.Abs(ratio) < .02) return "Almost exactly in line with last month.";
        var percent = $"{Math.Abs(ratio) * 100:0}%";
        return ratio > 0 ? $"{percent} ahead of last month at this point." : $"{percent} behind last month at this point — spending less.";
    }

    /// <summary>
    /// Only the top few categories get their own band; the rest are folded into
    /// "Other" so the chart stays readable instead of becoming confetti.
    /// </summary>
    private UIElement Trend() => Chart("Category trend", "Your biggest categories, month by month.", _trend.Count == 0 ? "Not enough history yet." : null, () =>
    {
        var months = _trend.Select(p => p.Month).Distinct().Order().ToList();
        var kept = _trend.GroupBy(p => p.CategoryId ?? Guid.Empty).OrderByDescending(g => g.Sum(p => p.Total.MinorUnits)).Take(5).Select(g => g.Key).ToList();
        var bands = _trend.GroupBy(p => kept.Contains(p.CategoryId ?? Guid.Empty) ? p.CategoryId ?? Guid.Empty : (Guid?)null)
            .OrderBy(g => g.Key is { } id ? kept.IndexOf(id) : int.MaxValue)
            .Select(g =>
            {
                var category = Model.CategoryById(g.Key);
                var byMonth = g.GroupBy(p => p.Month).ToDictionary(m => m.Key, m => m.Sum(p => p.Total.MinorUnits) / 100.0);
                return (Name: g.Key is null ? "Other" : category?.Name ?? "Uncategorised", Color: g.Key is null ? Theme.InkMuted.Fade(.45) : category.Tint(), Values: months.Select(m => byMonth.GetValueOrDefault(m)).ToArray());
            }).ToList();
        var single = months.Count == 1;
        var plot = new Plot
        {
            From = single ? -.5 : 0, To = single ? .5 : months.Count - 1, Across = [.. months.Select((m, i) => new Plot.Tick(i, m.ShortMonth()))],
            Describe = at =>
            {
                var i = Math.Clamp((int)Math.Round(at), 0, months.Count - 1);
                return new Plot.Tip(i, months[i].MonthTitle(), [.. bands.Where(b => b.Values[i] > 0).Reverse().Select(b => new Plot.TipLine(b.Name, Money.FromMajorUnits(b.Values[i], Model.PrimaryCurrency).Formatted(), b.Color))]);
            }
        };
        var under = new double[months.Count];
        foreach (var (_, color, values) in bands)
        {
            double[] top = [.. values.Select((v, i) => under[i] + v)];
            if (single) plot.Bar(0, under[0], top[0], color, 60, radius: 0);
            else plot.Area([.. top.Select((v, i) => new Point(i, v))], color.Brush(), under, Curve.Smooth);
            under = top;
        }
        return Ui.Column(10, plot.Size(height: 260), Ui.Fill(new WrapPanel(), bands.Select(b => Ui.Legend(b.Color, b.Name).Pad(0, 0, 14, 4))));
    }, Ui.Pills([3, 6, 12], _range, months => $"{months} months", months => { _range = months; Ui.Run(Load()); }));
}
