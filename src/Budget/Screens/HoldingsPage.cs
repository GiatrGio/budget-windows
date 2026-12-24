using System.Windows;
using System.Windows.Media;
using Budget.Look;
using Budget.Models;
using Budget.Sheets;

namespace Budget.Screens;

/// <summary>
/// The Savings tab and the Stocks tab: accounts kept by hand, what has gone
/// into them, what they are worth, and how that has changed.
/// </summary>
internal sealed class HoldingsPage : Page
{
    /// <summary>Enough to see the recent rhythm without a card becoming a ledger.</summary>
    private const int EntriesShown = 4;

    private readonly HoldingKind _kind;
    private HoldingRange _range = HoldingRange.All;
    private bool _byAccount;
    private readonly HashSet<Guid> _showsAll = [];

    protected override Slice Watches => Slice.Holdings | Slice.Ledgers;

    private List<Holding> Holdings => Model.HoldingsOf(_kind);

    public HoldingsPage(HoldingKind kind)
    {
        _kind = kind;
        var savings = kind == HoldingKind.Savings;
        var scroller = ScrollingPart(Body);
        Compose(kind.Title(), () => Holdings.Count == 0 ? "Nothing tracked yet" : $"{Ui.Plural(Holdings.Count, "account")} · {Total().Value.Formatted()}",
            () => Ui.Loud("New account", kind.Tint(), Create),
            Part(() => Holdings.Count > 0 ? scroller : Empty(kind.SidebarSymbol(), kind.Tint(), savings ? "No savings accounts yet" : "No stocks accounts yet",
                savings ? "Add a savings account, then record what you put in and its balance from time to time. The chart fills in as you go."
                    : "Add a brokerage account or a fund, then record what you put in and what it is worth from time to time. The chart shows how it has grown.", "Add an account", Create)));
    }

    private void Create() => Ui.Run(App.Window.Present(new HoldingEditor(null, _kind)));

    private UIElement Body() => Ui.Column(Theme.Space.Stack, [Summary(), Chart(), .. Holdings.Select(Card)]);

    // Totals

    private sealed record Totals(Money Value, Money Invested, Money? SinceLastMonth);

    /// <summary>
    /// Summed over the accounts in the budget's currency; one in another
    /// currency would make the sum meaningless, so it is left out of it.
    /// </summary>
    private Totals Total()
    {
        var currency = Model.PrimaryCurrency;
        var lastMonthEnd = DateTime.Now.StartOfMonth().AddDays(-1);
        long value = 0, invested = 0;
        long? previous = null;
        foreach (var holding in Holdings.Where(h => h.Currency == currency))
        {
            if (Model.PositionOf(holding) is { } now) (value, invested) = (value + now.Value, invested + now.Invested);
            if (Model.PositionOf(holding, lastMonthEnd) is { } then) previous = (previous ?? 0) + then.Value;
        }
        return new Totals(new Money(value, currency), new Money(invested, currency), previous is { } p ? new Money(value - p, currency) : null);
    }

    private UIElement Summary()
    {
        var total = Total();
        var holdings = Holdings;
        var growth = total.Value - total.Invested;
        // Growth only exists once a balance has been recorded; before that everything is simply what was put in.
        var hasValues = holdings.Any(h => Model.EntriesOf(h).Any(e => e.Kind == HoldingEntryKind.Valuation));
        var up = growth.MinorUnits >= 0;
        var shares = holdings.Select(h => new Share(h.Id, h.Name, h.SymbolName, Theme.Hex(h.ColorHex), new Money(Math.Max(0, Model.PositionOf(h)?.Value ?? 0), Model.PrimaryCurrency), 0)).Where(s => s.Total.MinorUnits > 0).ToList();
        return Ui.Card(Ui.Row(Theme.Space.Card,
            Ui.Column(8, Ui.Section(_kind == HoldingKind.Savings ? "In savings" : "Portfolio value"), Ui.Shrinking(Ui.Display(total.Value.Formatted(), 46)),
                Ui.Fill(new System.Windows.Controls.WrapPanel(), new UIElement?[]
                {
                    Ui.Chip($"{total.Invested.Formatted()} put in", Theme.InkMuted, "arrow.down"),
                    total.Invested.MinorUnits > 0 && hasValues
                        ? Ui.Chip($"{Signed(growth)} ({Percent(growth.MinorUnits, total.Invested.MinorUnits)}) {_kind.GrowthLabel().ToLower()}", up ? Theme.Positive : Theme.Alert, up ? "arrow.up.right" : "arrow.down.right", filled: true) : null,
                    total.SinceLastMonth is { MinorUnits: not 0 } change ? Ui.Chip($"{Signed(change)} since last month", Theme.InkMuted, "calendar") : null
                }.Select(chip => (chip as FrameworkElement)?.Pad(0, 2, 8, 2)))).Top().Grow(),
            holdings.Count > 1 && shares.Count > 0 ? new Ring(shares, 120) : null), Theme.Space.Card + 4);
    }

    private static string Signed(Money amount) => (amount.MinorUnits >= 0 ? "+" : "−") + amount.Absolute.Formatted();
    private static string Percent(long growth, long invested) => (growth >= 0 ? "+" : "−") + Ui.Percent(Math.Abs((double)growth / invested), 1);

    // Chart

    private UIElement Chart()
    {
        var holdings = Holdings;
        var byAccount = _byAccount && holdings.Count > 1;
        var series = new HoldingSeries(holdings, holdings.ToDictionary(h => h.Id, h => Model.Timeline(h)), _range);
        return Ui.Card(Ui.Column(14,
            Ui.Row(8, Ui.Section("Progress").Grow(),
                holdings.Count > 1 ? Ui.Pills([false, true], _byAccount, by => by ? "By account" : "Total", by => { _byAccount = by; Update(); }) : null,
                Ui.Pills(Enum.GetValues<HoldingRange>(), _range, r => r switch { HoldingRange.ThreeMonths => "3M", HoldingRange.SixMonths => "6M", HoldingRange.Year => "1Y", _ => "All" }, r => { _range = r; Update(); })),
            series.Totals.Count == 0 ? Ui.Placeholder("Record an entry to start the chart.", 250) : HoldingCharts.Progress(holdings, series, byAccount, _kind, Model.PrimaryCurrency).Size(height: 250),
            byAccount ? Ui.Row(16, holdings.Select(h => Ui.Legend(Theme.Hex(h.ColorHex), h.Name))) : Ui.Row(16, Ui.Legend(_kind.Tint(), _kind.ValueLabel()), Ui.DashedLegend("Put in"))));
    }

    // An account

    private UIElement Card(Holding holding)
    {
        var tint = Theme.Hex(holding.ColorHex);
        var timeline = Model.Timeline(holding);
        // Newest first, as a history reads.
        var entries = HoldingMath.Ordered(Model.EntriesOf(holding)).AsEnumerable().Reverse().ToList();
        var position = Model.PositionOf(holding);
        string Show(long amount) => new Money(amount, holding.Currency).Formatted();
        void Edit(HoldingEntry entry) => Ui.Run(App.Window.Present(new HoldingEntryEditor(entry, holding)));

        var header = Ui.Row(12, Ui.Badge(holding.SymbolName, tint, 42).Top(),
            Ui.Column(3, Ui.Heading(holding.Name), string.IsNullOrEmpty(holding.Institution) ? null : Ui.Muted(holding.Institution)).Top().Grow(),
            position is { } now
                ? Ui.Column(3, Ui.Figure(Show(now.Value), 20, weight: FontWeights.Bold).Right(), Ui.Muted($"{holding.Kind.ValueLabel().ToLower()} now", 10).Right())
                : Ui.Muted("Nothing recorded yet", 12).Top());

        UIElement? stats = null;
        if (position is { } p)
        {
            var hasValues = entries.Any(e => e.Kind == HoldingEntryKind.Valuation);
            stats = Ui.Row(10, Pill("Put in", Show(p.Invested), Theme.Ink),
                p.Invested > 0 && hasValues ? Pill(holding.Kind.GrowthLabel(), $"{Signed(new Money(p.Growth, holding.Currency))} · {Percent(p.Growth, p.Invested)}", p.Growth >= 0 ? Theme.Positive : Theme.Alert) : null,
                entries.Count > 0 ? Pill("Last entry", entries[0].Date.DayMonthYear(), Theme.Ink) : null);
        }

        var all = _showsAll.Contains(holding.Id);
        UIElement history = entries.Count == 0
            ? Ui.Muted("Add what you have put in so far, or what it is worth today, to start the chart.", 12, wrap: true)
            : Ui.Column(4,
                Ui.Row(8, Ui.Section("History").Grow(), Ui.Muted(Ui.Plural(entries.Count, "entry", "entries"), 10)).Pad(0, 0, 0, 4),
                Ui.Column(0, entries.Take(all ? int.MaxValue : EntriesShown).Select(entry => EntryRow(entry, holding.Kind, tint, () => Edit(entry)))),
                entries.Count > EntriesShown ? More(all, entries.Count, tint, () => { if (!_showsAll.Remove(holding.Id)) _showsAll.Add(holding.Id); Update(); }) : null);

        return Ui.Card(Ui.Column(16, header, HoldingCharts.Spark(timeline, tint, holding.Kind)?.Size(height: 64), stats, Ui.Divider(), history,
            Ui.Row(8, Ui.Loud("Add entry", tint, () => Ui.Run(App.Window.Present(new HoldingEntryEditor(null, holding))), "plus"), Ui.Spacer(),
                Ui.Quiet("Edit account", () => Ui.Run(App.Window.Present(new HoldingEditor(holding, holding.Kind))), Theme.InkMuted))));
    }

    /// <summary>"Show all 12" under a shortened list.</summary>
    public static UIElement More(bool showsAll, int count, Color tint, Action toggle) =>
        Ui.Tap(Ui.Label(showsAll ? "Show fewer" : $"Show all {count}", 11, tint, FontWeights.SemiBold).Pad(0, 4), toggle, showsAll ? "Show fewer" : $"Show all {count}").Left();

    private static UIElement Pill(string label, string value, Color color) =>
        Ui.Box(Ui.Column(2, Ui.Muted(label, 10), Ui.Shrinking(Ui.Figure(value, 13, color))), Theme.Sunken.Fade(.7), Theme.Radius.Row, 12, 8).Grow();

    private static UIElement EntryRow(HoldingEntry entry, HoldingKind kind, Color tint, Action edit)
    {
        var isValue = entry.Kind == HoldingEntryKind.Valuation;
        var isIn = entry.Amount.MinorUnits >= 0;
        var pencil = Ui.RoundButton("pencil", "Edit this entry", edit).Faded(0);
        pencil.IsKeyboardFocusedChanged += (_, e) => pencil.Opacity = (bool)e.NewValue ? 1 : 0;
        return Ui.Hovering(Ui.Box(Ui.Row(10,
            new Icon(isValue ? "equal.circle.fill" : isIn ? "arrow.down.circle.fill" : "arrow.up.circle.fill", 16, isValue ? tint : isIn ? Theme.Positive : Theme.InkMuted).Size(20),
            Ui.Column(1, Ui.Label(isValue ? $"{kind.ValueLabel()} update" : isIn ? "Put in" : "Took out", 12, weight: FontWeights.SemiBold),
                Ui.Muted(entry.Date.DayMonthYear() + (string.IsNullOrEmpty(entry.Note) ? "" : $" · {entry.Note}"), 10)).Align(y: VerticalAlignment.Center).Grow(),
            pencil, Ui.Figure(isValue ? entry.Amount.Formatted() : Signed(entry.Amount), 13, !isValue && isIn ? Theme.Positive : Theme.Ink, FontWeights.Bold)), radius: 10, padX: 8, padY: 6),
            Theme.Sunken.Fade(.55), inside => pencil.Opacity = inside ? 1 : 0).OnDoubleClick(edit);
    }
}
