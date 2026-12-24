using System.Windows;
using System.Windows.Controls;
using Budget.Look;
using Budget.Models;
using Budget.Persistence;
using Budget.Shell;

namespace Budget.Screens;

internal sealed class OverviewPage : Page
{
    /// <summary>Beyond this many the rest wait behind "Show more", so the card keeps its height next to the calendar.</summary>
    private const int CategoriesShown = 9;

    private DateTime _month = DateTime.Now.StartOfMonth();
    private List<CategoryTotal> _spending = [];
    private List<MonthNet> _trend = [];
    private List<DayTotal> _days = [];
    private readonly HashSet<Guid> _open = [];
    private bool _showsEveryCategory;

    public OverviewPage()
    {
        Compose("Overview", () => _month.MonthTitle(), () => MonthStepper.Make(_month, Pick), ScrollingPart(Body));
        Ui.Run(Load());
    }

    protected override void ModelChanged(Slice slice) => Ui.Run(Load());

    private void Pick(DateTime month)
    {
        _month = month;
        _open.Clear();
        _showsEveryCategory = false;
        Ui.Run(Load());
    }

    private async Task Load()
    {
        var month = _month;
        var (spending, days, trend) = (await Model.Spending(month), await Model.DailyTotals(month), await Model.MonthlyTrend());
        // Stepping quickly, the answer for a month already left behind is dropped.
        if (month != _month) return;
        (_spending, _days, _trend) = (spending, days, trend);
        Update();
    }

    private UIElement Body() => Ui.Column(Theme.Space.Stack,
        Hero(),
        // Both about the month on screen, so they sit together.
        Ui.Row(Theme.Space.Stack, SpendingCalendar.Make(_month, _days, Model.PrimaryCurrency, Pick).Grow(), Breakdown().Grow()),
        Model.Accounts.Count > 0 ? Accounts() : null,
        HoldingsCard(),
        Model.Mortgage is { } mortgage ? MortgageCard(new MortgageSnapshot(mortgage, Model.RepaymentsOn(mortgage))) : null,
        Trend());

    // Hero

    /// <summary>The one number the app exists to tell you, at a size you cannot miss.</summary>
    private UIElement Hero()
    {
        var currency = Model.PrimaryCurrency;
        var spent = new Money(-_spending.Sum(t => Math.Min(0, t.Total.MinorUnits)), currency);
        var received = new Money(_spending.Sum(t => Math.Max(0, t.Total.MinorUnits)), currency);
        var net = received - spent;
        var shares = Shares.Spending(_spending);
        return Ui.Card(Ui.Row(Theme.Space.Card,
            Ui.Column(6,
                Ui.Section("Spent this month"),
                Ui.Shrinking(Ui.Display(spent.Formatted(), 52)),
                Ui.Row(8,
                    Ui.Chip($"{received.Formatted()} in", Theme.Positive, "arrow.down"),
                    Ui.Chip(net.IsDebit ? $"{net.Absolute.Formatted()} over" : $"{net.Formatted()} left over", net.IsDebit ? Theme.Alert : Theme.Mint, net.IsDebit ? "exclamationmark" : "checkmark", filled: true)).Pad(0, 2, 0, 0)).Top().Grow(),
            shares.Count > 0 ? new Ring(shares, 132) : null), Theme.Space.Card + 4);
    }

    private UIElement Breakdown()
    {
        var shares = Shares.Spending(_spending);
        var shown = _showsEveryCategory ? shares : [.. shares.Take(CategoriesShown)];
        return Ui.Card(Ui.Column(14,
            Ui.Section("Where it went"),
            shares.Count == 0 ? Ui.Placeholder("Nothing spent yet this month.") : Ui.Column(2, shown.Select(share =>
            {
                var key = share.Id ?? Guid.Empty;
                return new BreakdownRow(share, _month, shares[0].Value, _open.Contains(key), open => { if (open) _open.Add(key); else _open.Remove(key); });
            })).Pad(-8, 0),
            shares.Count > shown.Count ? Ui.Quiet($"Show {shares.Count - shown.Count} more", () => { _showsEveryCategory = true; Update(); }).Left() : null).Top());
    }

    // Accounts

    /// <summary>What is in each account right now, as the banks last reported it: not "what did I do", but "what have I got".</summary>
    private static UIElement Accounts()
    {
        var balances = Model.Accounts.Where(a => a.Balance is not null).Select(a => a.Balance!.Value).ToList();
        // Summing euros and pounds into one number would be a lie, so then there is no total.
        var total = balances.Count > 0 && balances.All(b => b.Currency == balances[0].Currency) ? new Money(balances.Sum(b => b.MinorUnits), balances[0].Currency) : (Money?)null;
        var stamp = Model.Accounts.Max(a => a.BalanceUpdatedAt);
        return Ui.Card(Ui.Column(12,
            Ui.Row(8, Ui.Section("Your money").Grow(), stamp is { } newest ? Ui.Muted($"as of {newest:d MMM, HH:mm}", 10) : null),
            total is { } sum ? Ui.Shrinking(Ui.Display(sum.Formatted(), 34)) : null,
            Ui.Lined(Model.Accounts.Select(AccountRow))));
    }

    private static UIElement AccountRow(BankAccount account, int index)
    {
        var subtitle = account.MaskedIban ?? account.Product ?? (account.IsManual ? "Manual" : null);
        // A synced account without a balance means the bank withheld it.
        var amount = account.Balance is { } balance
            ? Ui.Figure(balance.Formatted(), 13, balance.IsDebit ? Theme.Alert : Theme.Ink, FontWeights.Bold)
            : Ui.Muted(account.LastSyncedAt is null ? "Not synced" : "—");
        return Ui.Row(11, Ui.Badge(account.IsManual ? "banknote.fill" : "building.columns.fill", Theme.Carousel(index), 30),
            Ui.Column(1, Ui.Label(account.Name, 12, weight: FontWeights.SemiBold), subtitle is null ? null : Ui.Muted(subtitle, 10)).Align(y: VerticalAlignment.Center).Grow(), amount).Pad(0, 9);
    }

    // Savings and stocks

    private UIElement HoldingsCard()
    {
        List<Holding> holdings = [.. Model.HoldingsOf(HoldingKind.Savings), .. Model.HoldingsOf(HoldingKind.Stocks)];
        var months = HoldingMonths(holdings);
        var monthly = holdings.ToDictionary(h => h.Id, h => HoldingMath.Monthly(Model.Timeline(h), months));
        var hasHistory = monthly.Values.Any(m => m.Count > 0);
        var currency = Model.PrimaryCurrency;
        var held = holdings.Where(h => h.Currency == currency).Select(h => (Holding: h, Value: Model.PositionOf(h)?.Value ?? 0)).ToList();
        var total = new Money(held.Sum(h => h.Value), currency);

        UIElement body;
        if (!hasHistory) body = Ui.Placeholder("Add a savings or stocks account, and how it grows month by month shows up here.");
        else if (holdings.Count > 1 && Model.Settings.HoldingsByAccount) body = HoldingsSplit([.. held.Where(h => h.Value > 0).OrderByDescending(h => h.Value)], total);
        else body = Ui.Column(14, HoldingCharts.Overview(holdings, monthly, months).Size(height: 220),
            Ui.Fill(new Tiles { MinCellWidth = 210, Spacing = 14, RowSpacing = 8 }, holdings.Select(holding => Ui.Row(7,
                Ui.Dot(Theme.Hex(holding.ColorHex)), Ui.Label(holding.Name, 12),
                Model.PositionOf(holding) is { } position ? Ui.Figure(new Money(position.Value, holding.Currency).Formatted(), 12, Theme.InkMuted) : null))));

        return Ui.Card(Ui.Column(14,
            Ui.Row(8, Ui.Section("Savings & stocks").Grow(),
                hasHistory ? Ui.Muted($"{total.Formatted()} across {Ui.Plural(holdings.Count, "account")}") : null,
                hasHistory && holdings.Count > 1 ? Ui.Pills([false, true], Model.Settings.HoldingsByAccount, by => by ? "By account" : "Over time", by => { Model.Settings.HoldingsByAccount = by; Model.Settings.Save(); Update(); }).Pad(8, -6, 0, -6) : null),
            body));
    }

    /// <summary>
    /// Up to the last twelve months, starting no earlier than anything was
    /// recorded, but always a few, so a new account sits in a chart rather than
    /// alone in the middle of one.
    /// </summary>
    private static List<DateTime> HoldingMonths(List<Holding> holdings)
    {
        var now = DateTime.Now.StartOfMonth();
        var earliest = holdings.SelectMany(h => Model.Timeline(h).Take(1)).Select(p => p.Date.StartOfMonth()).DefaultIfEmpty(now).Min();
        var from = earliest < now.AddMonths(-2) ? earliest : now.AddMonths(-2);
        if (from < now.AddMonths(-11)) from = now.AddMonths(-11);
        var months = new List<DateTime>();
        for (var month = from; month <= now; month = month.AddMonths(1)) months.Add(month);
        return months;
    }

    /// <summary>How what is held now splits across the accounts. Pointing at a slice, or at its row, names it in the middle.</summary>
    private static UIElement HoldingsSplit(List<(Holding Holding, long Value)> held, Money total)
    {
        var shares = held.Select(h => new Share(h.Holding.Id, h.Holding.Name, h.Holding.SymbolName, Theme.Hex(h.Holding.ColorHex), new Money(h.Value, total.Currency),
            total.MinorUnits > 0 ? (double)h.Value / total.MinorUnits : 0)).ToList();
        var ring = new Ring(shares, 230, total, "held");
        var rows = held.Select((item, i) => Ui.Hovering(Ui.Box(Ui.Row(11, Ui.Badge(shares[i].Symbol, shares[i].Color, 30),
            Ui.Column(6,
                Ui.Row(8, Ui.Label(item.Holding.Name, 12, weight: FontWeights.SemiBold), Ui.Muted(item.Holding.Institution ?? item.Holding.Kind.Title()).Grow(),
                    Ui.Figure(shares[i].Total.Formatted(), 13), Ui.Label(shares[i].PartText, 11, shares[i].Color, FontWeights.SemiBold).Size(36).Align(HorizontalAlignment.Right)),
                new ChunkyProgress(shares[i].Part, shares[i].Color, 5)).Grow()), radius: Theme.Radius.Row, padX: 10, padY: 8), Theme.Sunken, inside => ring.Highlight(inside ? shares[i] : null))).ToList();
        ring.Hovered += share => { for (var i = 0; i < rows.Count; i++) rows[i].Background = (share?.Id == shares[i].Id ? Theme.Sunken : System.Windows.Media.Colors.Transparent).Brush(); };
        return Ui.Row(32, ring, Ui.Column(2, rows).Align(y: VerticalAlignment.Center).Grow()).Pad(0, 6);
    }

    // Mortgage

    private static UIElement MortgageCard(MortgageSnapshot snapshot)
    {
        var (mortgage, now) = (snapshot.Mortgage, snapshot.Position);
        var relief = snapshot.ActiveMonth is { } month ? MortgageMath.Round(month.TaxRelief) : 0;
        return Ui.Card(Ui.Column(14,
            Ui.Row(8, Ui.Section("Mortgage").Grow(), Ui.Quiet("View mortgage", () => App.Window.Show(Section.Mortgage), Theme.InkMuted, trailing: "chevron.right")),
            Ui.Row(10, Ui.Display(snapshot.Money(now.Balance), 34), Ui.Muted("still owed", 12).Bottom().Pad(0, 0, 0, 8).Grow(),
                Ui.Chip($"{MortgageFormat.Percent(now.Progress)} paid off", Theme.Positive, "checkmark", now.Progress > 0)),
            snapshot.Projection.Months.Count == 0
                ? Ui.Placeholder("The deposits cover the whole house, so there is nothing owed to chart.", 120)
                : Ui.Column(12, MortgageCharts.House(snapshot).Size(height: 210),
                    Ui.Row(16, Ui.Legend(MortgageStyle.Tint, "Still owed"), Ui.Legend(MortgageStyle.PartnerA, $"{mortgage.NameA} owns"), Ui.Legend(MortgageStyle.PartnerB, $"{mortgage.NameB} owns"),
                        Ui.Spacer(), Ui.Muted($"Together: the {snapshot.Money(mortgage.HousePrice.MajorUnits)} house"))),
            Ui.Row(10,
                Ui.FigureTile(snapshot.HasStarted ? "This month" : "First payment", snapshot.Money(now.MonthlyPayment), $"{mortgage.NameA} {snapshot.Money(now.MonthlyA)} · {mortgage.NameB} {snapshot.Money(now.MonthlyB)}").Grow(),
                Ui.FigureTile("After tax relief", snapshot.Money(snapshot.EffectiveMonthlyCost), $"{snapshot.Money(relief)} a month back").Grow(),
                Ui.FigureTile("Mortgage-free", snapshot.Projection.PayoffMonth is { } payoff ? MortgageFormat.Month(payoff) : "—", now.Balance > 0 ? $"in {MortgageFormat.Duration(snapshot.MonthsLeft)}" : "paid off").Grow(),
                Ui.FigureTile("Owned today", $"{MortgageFormat.Percent(now.OwnershipA, 0)} / {MortgageFormat.Percent(now.OwnershipB, 0)}", $"{mortgage.NameA} / {mortgage.NameB}").Grow())));
    }

    // Trend

    private UIElement Trend()
    {
        if (_trend.Count == 0) return Ui.Card(Ui.Column(14, Ui.Section("Last 12 months"), Ui.Placeholder("Not enough history yet.")));
        var plot = new Plot
        {
            From = -.5, To = _trend.Count - .5, Across = [.. _trend.Select((m, i) => new Plot.Tick(i, m.Month.ShortMonth(), false))],
            HoverColor = System.Windows.Media.Colors.Transparent,
            Describe = at => _trend.ElementAtOrDefault((int)Math.Round(at)) is { } month
                ? new Plot.Tip(Math.Round(at), month.Month.MonthTitle(), [new("Out", month.Expense.Formatted(), Theme.Violet), new("In", month.Income.Formatted(), Theme.Cyan)]) : null
        };
        for (var i = 0; i < _trend.Count; i++)
            plot.Bar(i, 0, _trend[i].Expense.MajorUnits, Theme.Violet, 9, -5.5).Bar(i, 0, _trend[i].Income.MajorUnits, Theme.Cyan, 9, 5.5);
        return Ui.Card(Ui.Column(14, Ui.Section("Last 12 months"), plot.Size(height: 176), Ui.Row(14, Ui.Legend(Theme.Violet, "Out"), Ui.Legend(Theme.Cyan, "In"))));
    }
}
