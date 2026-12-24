using System.IO;
using System.Windows;
using System.Windows.Controls;
using Budget.Look;
using Budget.Models;
using Budget.Sheets;
using Microsoft.Win32;

namespace Budget.Screens;

/// <summary>
/// The Mortgage tab: the house the two of you own half each. What is still owed
/// on it, who owns how much of it, and what paying it off early buys. The same
/// views as the Mortgage Tracker it came from; the tracker's plan is the sheet
/// behind "Edit plan".
/// </summary>
internal sealed partial class MortgagePage : Page
{
    private enum Tab { Overview, Repayments, Schedule }

    private Tab _tab;
    private MortgageSnapshot _snapshot = null!;

    protected override Slice Watches => Slice.Mortgage | Slice.Ledgers;

    private Mortgage Mortgage => _snapshot.Mortgage;
    private MortgageMath.Projection Projection => _snapshot.Projection;
    private MortgageMath.Position Position => _snapshot.Position;
    private string Cash(double value) => _snapshot.Money(value);

    public MortgagePage()
    {
        var scroller = ScrollingPart(() =>
        {
            if (Model.Mortgage is not { } mortgage) return null;
            _snapshot = new MortgageSnapshot(mortgage, Model.RepaymentsOn(mortgage));
            return Ui.Column(Theme.Space.Stack, _tab switch { Tab.Overview => OverviewCards(), Tab.Repayments => RepaymentCards(), _ => ScheduleCards() });
        });
        Compose("Mortgage", Subtitle, () => Model.Mortgage is not { } mortgage ? null : Ui.Row(8,
            Ui.Pills(Enum.GetValues<Tab>(), _tab, tab => tab.ToString(), tab => { _tab = tab; scroller.ScrollToTop(); Update(); }),
            Ui.Quiet("Edit plan", () => Ui.Run(App.Window.Present(new MortgagePlanSheet(mortgage)))),
            Ui.MenuButton(Ui.Capsule(new Icon("ellipsis", 12, Theme.InkMuted), null, 12, 9, Theme.Line), () =>
            [
                new("Save a backup…", () => SaveBackup(mortgage)), new("Restore from a backup…", () => Ui.Run(Restore())), Ui.MenuEntry.Divider, new("Delete mortgage…", () => Ui.Run(Delete(mortgage)), Tint: Theme.Alert)
            ], "More").Tip("Backups in the Mortgage Tracker's format, and deleting")),
            Part(() => Model.Mortgage is not null ? scroller : Empty("house.fill", MortgageStyle.Tint, "No mortgage yet",
                "Set up the mortgage you share: the house, what each of you put down, and the loan. Who pays what, who owns what, the schedule and the tax relief all follow from that. Each budget keeps its own.",
                "Set up the mortgage", () => Ui.Run(App.Window.Present(new MortgagePlanSheet(null))), "Restore a Mortgage Tracker backup…", () => Ui.Run(Restore()))));
    }

    private static string Subtitle()
    {
        if (Model.Mortgage is not { } m) return "Nothing tracked yet";
        var borrowed = Math.Max(0, m.HousePrice.MajorUnits - m.ContributionA.MajorUnits - m.ContributionB.MajorUnits);
        return $"{m.NameA} & {m.NameB} · {MortgageFormat.Money(borrowed, m.Currency)} over {m.TermYears} years at {MortgageFormat.Rate(m.InterestRate)}";
    }

    // Backups

    private static void SaveBackup(Mortgage mortgage)
    {
        var dialog = new SaveFileDialog { FileName = MortgageBackup.SuggestedFilename(DateTime.Now), DefaultExt = ".json", Filter = "Mortgage Tracker backup (*.json)|*.json" };
        if (dialog.ShowDialog(App.Window) != true) return;
        try { File.WriteAllText(dialog.FileName, new MortgageBackup(mortgage, Model.RepaymentsOn(mortgage)).Encoded()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Model.ErrorMessage = e.Message; }
    }

    /// <summary>Reads and checks the file first, so a wrong one is caught before anything is replaced; asks before replacing a mortgage already here.</summary>
    private static async Task Restore()
    {
        var dialog = new OpenFileDialog { DefaultExt = ".json", Filter = "Mortgage Tracker backup (*.json)|*.json|All files|*.*" };
        if (dialog.ShowDialog(App.Window) != true) return;
        try
        {
            var json = await File.ReadAllTextAsync(dialog.FileName);
            var backup = MortgageBackup.Read(json, Guid.NewGuid(), Model.PrimaryCurrency, DateTime.Now);
            if (Model.Mortgage is { } here)
            {
                var plan = backup.Mortgage;
                if (!await Question.Confirm("Replace the mortgage with this backup?",
                    $"The backup has {plan.NameA} & {plan.NameB}'s mortgage from {MortgageFormat.Month(plan.StartMonth)} with {Ui.Plural(backup.Repayments.Count, "repayment")}. It replaces the plan and all {Ui.Plural(Model.RepaymentsOn(here).Count, "repayment")} logged here.", "Replace")) return;
            }
            await Model.RestoreMortgage(json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BudgetException) { Model.ErrorMessage = e.Message; }
    }

    private static async Task Delete(Mortgage mortgage)
    {
        if (await Question.Confirm("Delete the mortgage?",
            $"The plan and all {Ui.Plural(Model.RepaymentsOn(mortgage).Count, "logged repayment")} are removed from this budget. This cannot be undone — save a backup first if you might want them back.", "Delete"))
            await Model.DeleteMortgage(mortgage);
    }

    // Overview

    private IEnumerable<UIElement?> OverviewCards() =>
    [
        Hero(), Stats(), Balance(),
        Ui.Row(Theme.Space.Stack, Ownership().Grow(), OutOfPocket().Grow()),
        Projection.Months.Count > 0 ? OwnershipTrend() : null,
        Projection.ActualExtraTotal > 0 || _snapshot.HasExtras ? Extras() : null,
        Projection.Selling is { } exit ? Selling(exit) : null
    ];

    private UIElement Hero()
    {
        var start = MortgageFormat.Month(Mortgage.StartMonth);
        return Ui.Card(Ui.Column(16,
            Ui.Row(Theme.Space.Card, Ui.Column(8, Ui.Section("Still owed"), Ui.Shrinking(Ui.Display(Cash(Position.Balance), 46))).Top().Grow(),
                Ui.Column(4, Ui.Display(MortgageFormat.Percent(Position.Progress), 28, Theme.Positive).Right(), Ui.Muted("paid off", 12).Right()).Top()),
            new ChunkyProgress(Position.Progress, Theme.Positive, 12),
            Ui.Row(8, Ui.Chip($"{Cash(Position.PrincipalRepaid)} of {Cash(Projection.MortgageAmount)} repaid", Theme.InkMuted, "arrow.down"),
                Ui.Chip(_snapshot.HasStarted ? $"Started {start} · {MortgageFormat.Duration(Position.MonthsElapsed)} in" : $"Starts {start}", Theme.InkMuted, "calendar"))), Theme.Space.Card + 4);
    }

    /// <summary>
    /// The tracker shows the first loan year's tax figures for as long as the
    /// mortgage runs; these follow the loan year you are in, which is the same
    /// in year 1 and more useful after it.
    /// </summary>
    private UIElement Stats()
    {
        var year = _snapshot.ActiveYear;
        var relief = _snapshot.ActiveMonth is { } month ? MortgageMath.Round(month.TaxRelief) : 0;
        return Ui.Row(Theme.Space.Stack,
            MortgagePieces.Stat(_snapshot.HasStarted ? "This month" : "First payment", Cash(Position.MonthlyPayment), $"{Mortgage.NameA} {Cash(Position.MonthlyA)} · {Mortgage.NameB} {Cash(Position.MonthlyB)}").Grow(),
            MortgagePieces.Stat("Effective cost", Cash(_snapshot.EffectiveMonthlyCost), $"after {Cash(relief)}/mo tax relief", MortgageStyle.Tint).Grow(),
            MortgagePieces.Stat("Time left", MortgageFormat.Duration(_snapshot.MonthsLeft), Projection.PayoffMonth is { } payoff ? $"paid off {MortgageFormat.Month(payoff)}" : "to the end of the term").Grow(),
            MortgagePieces.Stat("Tax benefit", Cash(year?.TaxBenefit ?? 0), year is null ? "nothing left to deduct" : $"loan year {year.Number}, deducted at {MortgageFormat.Percent(Projection.MaxDeductionRate)}", Theme.Positive).Grow());
    }

    private UIElement Balance() => Ui.Card(Ui.Column(14,
        Ui.CardHeading("Balance over time", "Where you are now, and where this plan lands. Hover to read any month."),
        Projection.Months.Count == 0 ? Ui.Placeholder("Nothing to chart — the deposits cover the whole house, so there is no mortgage on this plan.", 120) : MortgageCharts.Balance(_snapshot).Size(height: 240),
        Ui.Row(16, Ui.Legend(MortgageStyle.Tint, "What you owe"), _snapshot.HasExtras ? Ui.DashedLegend("Without extra repayments") : null,
            Position is { MonthsElapsed: > 0, Balance: > 0 } ? Ui.Figure($"Today: {Cash(Position.Balance)} left", 11, Theme.InkMuted, FontWeights.Medium) : null)));

    private UIElement Ownership() => Ui.Card(Ui.Column(16,
        Ui.CardHeading("Who owns what, today", "Deposit plus the principal each of you has repaid."),
        MortgagePieces.SplitBar(Mortgage, Position.EquityA, Position.EquityB), AheadNote()).Top());

    /// <summary>
    /// Who is ahead, and whether it evens out. The payment ratio closes the gap
    /// by the end of the term on its own, unless something shifts the end point:
    /// a repayment credited to one of you, or a deposit of more than half the
    /// house. In that case this says where it lands instead.
    /// </summary>
    private UIElement AheadNote()
    {
        var ahead = Position.AheadA;
        var isEven = Math.Abs(ahead) < 500;
        var (leader, other) = ahead >= 0 ? (Mortgage.NameA, Mortgage.NameB) : (Mortgage.NameB, Mortgage.NameA);
        var lead = $"**{leader}** is **{Cash(Math.Abs(ahead) * 2)}** ahead of {other} in equity.";
        // A repayment credited to one of you shifts the end point by tenths of a
        // percent, and then it does not close on its own; below that is noise.
        var meets = Math.Abs(Projection.FinalOwnershipA - .5) < .0005;
        var text = isEven ? "You are even — equity is split down the middle right now."
            : meets ? $"{lead} That closes on its own: {other} carries the larger share of every payment until you both own half the house."
            : $"{lead} At the end of the term the split lands at {MortgageFormat.Percent(Projection.FinalOwnershipA)} / {MortgageFormat.Percent(Projection.FinalOwnershipB)} rather than half each.";
        return Ui.Box(Ui.Row(10, new Icon("scalemass.fill", 13, isEven ? Theme.Positive : Theme.InkMuted).Top(), Ui.Rich(text).Grow()), isEven ? Theme.Positive.Fade(.12) : Theme.Sunken.Fade(.7), Theme.Radius.Row, 12, 12);
    }

    private UIElement OutOfPocket()
    {
        double depositA = Mortgage.ContributionA.MajorUnits, depositB = Mortgage.ContributionB.MajorUnits;
        return Ui.Card(Ui.Column(16,
            Ui.CardHeading("Cash out of pocket", "Deposit plus everything paid into the mortgage since the start, interest included."),
            MortgagePieces.SplitBar(Mortgage, depositA + Position.CashA, depositB + Position.CashB),
            MortgagePieces.FigureList(
                new FigureRow($"{Mortgage.NameA} — deposit", Cash(depositA)), new FigureRow($"{Mortgage.NameA} — paid since", Cash(Position.CashA)),
                new FigureRow($"{Mortgage.NameB} — deposit", Cash(depositB)), new FigureRow($"{Mortgage.NameB} — paid since", Cash(Position.CashB)),
                new FigureRow("Share of each payment", $"{MortgageFormat.Percent(Projection.RatioA)} / {MortgageFormat.Percent(Projection.RatioB)}", $"{Mortgage.NameA} / {Mortgage.NameB}"))).Top());
    }

    private UIElement OwnershipTrend() => Ui.Card(Ui.Column(14,
        Ui.CardHeading("Ownership over time", "Each of you as a share of what you own together. Whoever put down less pays more of every instalment, so the line moves to the middle as the mortgage is paid off."),
        MortgageCharts.Ownership(_snapshot).Size(height: 190),
        Ui.Row(16, Ui.Legend(MortgageStyle.PartnerA, Mortgage.NameA), Ui.Legend(MortgageStyle.PartnerB, Mortgage.NameB), Ui.DashedLegend("Half each"))));

    private UIElement Extras()
    {
        UIElement Figure(string symbol, System.Windows.Media.Color tint, string value, string label) =>
            Ui.Box(Ui.Row(10, Ui.Badge(symbol, tint, 32).Top(), Ui.Column(2, Ui.Shrinking(Ui.Figure(value, 18, weight: FontWeights.Bold)), Ui.Muted(label)).Grow()), Theme.Sunken.Fade(.7), Theme.Radius.Tile, 14, 14).Grow();
        return Ui.Card(Ui.Column(14, Ui.CardHeading("What the extra repayments bought you"),
            Ui.Row(12, Figure("banknote.fill", MortgageStyle.Tint, Cash(Projection.ActualExtraTotal), "logged so far"),
                Figure("arrow.down.right", Theme.Positive, Cash(Math.Max(0, _snapshot.InterestSaved)), "interest avoided"),
                Figure("calendar.badge.checkmark", Theme.Positive, _snapshot.MonthsSaved > 0 ? MortgageFormat.Duration(_snapshot.MonthsSaved) : "—", "off the term")),
            Ui.Muted("Compared with the same mortgage without any extra repayments. Includes both what you have logged and what the schedule plans for the months ahead.", wrap: true)));
    }

    private UIElement Selling(MortgageMath.Exit exit)
    {
        var mortgage = Mortgage;
        System.Windows.Media.Color Sign(double value) => value >= 0 ? Theme.Positive : Theme.Alert;
        FigureRow Return(string name, double value, double putIn) => new($"{name} net return", MortgageFormat.Signed(value, mortgage.Currency), $"proceeds less the {Cash(putIn)} put in", Sign(value));
        var year = Ui.MenuButton(Ui.Capsule(Ui.Row(6, Ui.Label($"Year {exit.ExitYear}", 13, weight: FontWeights.SemiBold), new Icon("chevron.down", 8, Theme.InkMuted)), null, 15, 7, Theme.Line),
            () => Enumerable.Range(1, Math.Max(1, mortgage.TermYears)).Select(y => new Ui.MenuEntry($"After year {y}", () => Ui.Run(Model.SaveMortgage(mortgage with { ExitYear = y })), Checked: y == exit.ExitYear)), "Year of the sale");
        return Ui.Card(Ui.Column(14,
            Ui.Row(12, Ui.CardHeading($"If you sold after year {exit.ExitYear}", $"At {Cash(exit.SalePrice)}, in {MortgageFormat.Month(mortgage.StartMonth.Adding(exit.ExitYear * 12))}. Change the price under Edit plan.").Grow(), year.Top()),
            Ui.Row(28,
                (MortgagePieces.FigureList(new FigureRow("Sale price", Cash(exit.SalePrice)), new FigureRow("Mortgage still owed", "−" + Cash(exit.RemainingBalance), Tint: Theme.Alert),
                    new FigureRow("Net proceeds", Cash(exit.NetProceeds), Tint: Sign(exit.NetProceeds), Strong: true))).Top().Grow(),
                (MortgagePieces.FigureList(
                    new FigureRow($"{mortgage.NameA} takes", Cash(exit.ProceedsA), $"{MortgageFormat.Percent(exit.ShareA)} of proceeds", Strong: true),
                    new FigureRow($"{mortgage.NameB} takes", Cash(exit.ProceedsB), $"{MortgageFormat.Percent(exit.ShareB)} of proceeds", Strong: true),
                    Return(mortgage.NameA, exit.NetReturnA, exit.CumulativeA), Return(mortgage.NameB, exit.NetReturnB, exit.CumulativeB))).Top().Grow()),
            Ui.Muted("Proceeds split by equity — deposit plus principal repaid — not by total cash paid: interest is the cost of borrowing and buys no ownership. “Put in” is each deposit plus every payment until the sale, interest included.", wrap: true)));
    }
}
