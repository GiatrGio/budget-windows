using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using Budget.Look;
using Budget.Models;
using Budget.Sheets;

namespace Budget.Screens;

/// <summary>
/// The whole term: its totals, the extra repayments planned for the months
/// ahead, and every month of it, grouped by loan year.
/// </summary>
internal sealed partial class MortgagePage
{
    private const int PlannedShown = 6;
    private bool _showsAllPlanned;
    /// <summary>Years unfolded in the table; until one is touched, the year you are in and the one after it.</summary>
    private HashSet<int>? _openYears;

    private IEnumerable<UIElement?> ScheduleCards() => [Totals(), Planned(), Projection.Months.Count > 0 ? YearByYear() : null, Projection.Months.Count > 0 ? MonthByMonth() : null];

    private UIElement Totals()
    {
        var (m, p) = (Mortgage, Projection);
        return Ui.Card(Ui.Column(12, Ui.CardHeading("Totals over the full term"), Ui.Row(28,
            (MortgagePieces.FigureList(new FigureRow("Mortgage taken out", Cash(p.MortgageAmount)), new FigureRow("Total interest", Cash(p.TotalInterestPaid), Tint: Theme.Alert),
                new FigureRow("Total repaid", Cash(p.TotalRepaid)), new FigureRow("Eigenwoningforfait", Cash(p.Eigenwoningforfait), $"a year, on a WOZ of {Cash(m.WozValue.MajorUnits)}"))).Top().Grow(),
            (MortgagePieces.FigureList(new FigureRow($"{m.NameA} pays in total", Cash(p.TotalContributionA), "deposit included"), new FigureRow($"{m.NameB} pays in total", Cash(p.TotalContributionB), "deposit included"),
                new FigureRow($"{m.NameA} ends up owning", MortgageFormat.Percent(p.FinalOwnershipA), Strong: true), new FigureRow($"{m.NameB} ends up owning", MortgageFormat.Percent(p.FinalOwnershipB), Strong: true))).Top().Grow())));
    }

    // Planned

    private UIElement Planned()
    {
        var mortgage = Mortgage;
        var rows = _snapshot.PlannedRows;
        // Calendar years whose early repayments go over the penalty-free limit.
        var over = _snapshot.Allowances.Where(a => a.Excess > .5).Select(a => a.Year).ToHashSet();
        var skipped = _snapshot.SkippedRefunds;
        return Ui.Card(Ui.Column(14,
            Ui.Row(12, Ui.CardHeading("Planned extra repayments", "Money you intend to put in, in the month you intend to put it. Months already behind you take their extras from Repayments instead.").Grow(),
                Ui.Loud("Plan a repayment", MortgageStyle.Tint, () => Ui.Run(App.Window.Present(new PlannedExtraSheet(null, mortgage))), "calendar.badge.plus").Top()),
            Ui.Box(Ui.Row(12, Ui.Column(3, Ui.Label("Put the yearly tax refund back into the mortgage", 13, weight: FontWeights.SemiBold),
                Ui.Muted("The Dutch refund is annual, so it lands in the last month of each loan year. Change or skip any of them below.", wrap: true)).Grow(),
                new Switch(mortgage.ReinvestTaxBenefit, on => Ui.Run(Model.SaveMortgage(mortgage with { ReinvestTaxBenefit = on })), "Put the yearly tax refund back into the mortgage")), Theme.Sunken.Fade(.7), Theme.Radius.Row, 12, 12),
            rows.Count == 0 ? Ui.Muted("Nothing planned yet. Plan a repayment, or put the yearly tax refund back in.", 12, wrap: true) : Ui.Column(14,
                Ui.Row(8, Ui.Chip($"{rows.Count} planned · {Cash(rows.Sum(r => r.Amount))}", Theme.InkMuted, "calendar"),
                    _snapshot.PlannedInterestSaved > 1 ? Ui.Chip($"{Cash(_snapshot.PlannedInterestSaved)} interest avoided", Theme.Positive, "arrow.down.right", filled: true) : null,
                    _snapshot.PlannedMonthsSaved > 0 ? Ui.Chip($"{MortgageFormat.Duration(_snapshot.PlannedMonthsSaved)} sooner", Theme.InkMuted, "calendar.badge.checkmark") : null),
                Ui.Column(2, rows.Take(_showsAllPlanned ? int.MaxValue : PlannedShown).Select(row => PlannedRow(row, over.Contains(row.Month.Year)))),
                rows.Count > PlannedShown ? HoldingsPage.More(_showsAllPlanned, rows.Count, MortgageStyle.Tint, () => { _showsAllPlanned = !_showsAllPlanned; Update(); }) : null),
            skipped.Count == 0 ? null : Ui.Column(6, [Ui.Section("Refunds skipped"), .. skipped.Select(month => Ui.Row(8, Ui.Muted(MortgageFormat.Month(month), 12).Grow(),
                Ui.Tap(Ui.Label("Put it back", 11, MortgageStyle.Tint, FontWeights.SemiBold), () => SetPlanned(mortgage.LoanMonthOf(month), null), "Put it back")).Pad(8, 0))]),
            rows.Any(r => r.IsRefund) ? Ui.Row(6, new Icon("sparkles", 11, Theme.Positive), Ui.Muted("marks a year end filled in from that year's projected tax refund.").Grow()) : null));
    }

    /// <summary>
    /// An explicit zero is what keeps an automatic refund out of a year end, so
    /// skipping one stores that. An amount planned by hand is dropped, and if it
    /// sat on a year end the refund it replaced comes back.
    /// </summary>
    private void SetPlanned(int loanMonth, Money? amount)
    {
        var extras = new Dictionary<int, Money>(Mortgage.PlannedExtras);
        if (amount is { } value) extras[loanMonth] = value; else extras.Remove(loanMonth);
        Ui.Run(Model.SaveMortgage(Mortgage with { PlannedExtras = extras }));
    }

    private UIElement PlannedRow(MortgageSnapshot.PlannedRow row, bool isOver)
    {
        var mortgage = Mortgage;
        void Edit() => Ui.Run(App.Window.Present(new PlannedExtraSheet(row, mortgage)));
        var buttons = Ui.Row(6, Ui.RoundButton("pencil", "Change the amount", Edit),
            Ui.RoundButton("trash", row.IsRefund ? "Skip this year's refund" : "Remove", () => SetPlanned(row.LoanMonth, row.IsRefund ? Money.Zero(mortgage.Currency) : null))).Faded(0);
        buttons.IsKeyboardFocusWithinChanged += (_, e) => buttons.Opacity = (bool)e.NewValue ? 1 : 0;
        return Ui.Hovering(Ui.Box(Ui.Row(10, new Icon(row.IsRefund ? "sparkles" : "calendar", 13, row.IsRefund ? Theme.Positive : MortgageStyle.Tint).Size(18),
            Ui.Column(1, Ui.Label(MortgageFormat.Month(row.Month), 12, weight: FontWeights.SemiBold), Ui.Muted(row.IsRefund ? "Tax refund" : "Planned", 10)),
            isOver ? Ui.Fill(new System.Windows.Controls.Grid { Background = Brushes.Transparent }, [new Icon("exclamationmark.triangle.fill", 11, Theme.Alert)]).Tip("This calendar year's early repayments go over the penalty-free limit.") : null,
            Ui.Spacer(), buttons, Ui.Figure(Cash(row.Amount), 13, weight: FontWeights.Bold)), radius: 10, padX: 8, padY: 6), Theme.Sunken.Fade(.55), inside => buttons.Opacity = inside ? 1 : 0).OnDoubleClick(Edit);
    }

    // Year by year, month by month

    private UIElement YearByYear() => Ui.Card(Ui.Column(14,
        Ui.CardHeading("Year by year", "Where each loan year's money goes. Early on most of a payment is interest; by the end, almost all of it pays the house off. Years behind you are faded."),
        MortgageCharts.Years(_snapshot).Size(height: 200),
        Ui.Row(16, Ui.Legend(MortgageStyle.Interest, "Interest"), Ui.Legend(MortgageStyle.Principal, "Repaid"), Ui.Legend(MortgageStyle.Extra, "Extra"))));

    /// <summary>
    /// Every month of the term, grouped by loan year. Each year's row carries
    /// its totals, so with the years folded the table is the yearly schedule.
    /// </summary>
    private UIElement MonthByMonth()
    {
        var (months, years) = (Projection.Months, Projection.Years);
        var currentYear = _snapshot.ActiveMonth?.LoanYear;
        var open = _openYears ?? [currentYear ?? 1, (currentYear ?? 1) + 1];
        var allOpen = years.All(y => open.Contains(y.Number));
        var byYear = months.ToLookup(m => m.LoanYear);
        void Set(HashSet<int> opened) { _openYears = opened; Update(); }

        List<UIElement> lines = [Line(Ui.Label("MONTH", 10, Theme.InkMuted, FontWeights.Bold), new Cells("Column headings",
            [.. new[] { "Opening", "Interest", "Repaid", "Extra", "Tax back", Mortgage.NameA, Mortgage.NameB, "Closing" }.Select(t => new Cell(t.ToUpper(), Theme.InkMuted, FontWeights.Bold))], 10), 9)];
        foreach (var year in years)
        {
            var isOpen = open.Contains(year.Number);
            lines.Add(Ui.Divider());
            lines.Add(YearLine(year, isOpen, year.Number == currentYear, _snapshot.Position.MonthsElapsed >= Math.Min(year.Number * 12, months.Count),
                () => Set(isOpen ? [.. open.Where(y => y != year.Number)] : [.. open, year.Number])));
            if (isOpen) lines.AddRange(byYear[year.Number].Select(MonthLine));
        }
        var table = new ClippedBorder { Child = Ui.Column(0, lines), Background = Theme.Sunken.Fade(.35).Brush(), CornerRadius = new CornerRadius(Theme.Radius.Tile) };
        return Ui.Card(Ui.Column(12,
            Ui.Row(12, Ui.CardHeading("Month by month", $"{months.Count} months, {MortgageFormat.Month(Mortgage.StartMonth)} to {MortgageFormat.Month(months[^1].When)}. Click a year to fold it.").Grow(),
                Ui.Quiet(allOpen ? "Fold all years" : "Unfold all years", () => Set(allOpen ? [] : [.. years.Select(y => y.Number)])).Top()),
            table,
            Ui.Muted($"Interest is deductible above the eigenwoningforfait of {Cash(Projection.Eigenwoningforfait)}, at a capped {MortgageFormat.Percent(Projection.MaxDeductionRate, 2)} for {Mortgage.TaxYear}. The refund itself is annual — “tax back” shows that year's refund spread over twelve, the same monthly figure the Overview uses, and it assumes you earn enough to use the full deduction.", wrap: true)));
    }

    private static UIElement Line(FrameworkElement first, Cells cells, double padY) => Ui.Row(6, first.Size(118), cells.Grow()).Pad(12, padY);

    private UIElement YearLine(MortgageMath.Year year, bool isOpen, bool isCurrent, bool isPast, Action toggle)
    {
        var start = Mortgage.StartMonth.Adding((year.Number - 1) * 12);
        var ink = isPast ? Theme.InkMuted : Theme.Ink;
        Cell Plain(double value, Color? color = null) => new(Cash(value), color ?? ink, FontWeights.Bold);
        var name = Ui.Row(6, new Icon(isOpen ? "chevron.down" : "chevron.right", 9, Theme.InkMuted),
            Ui.Column(0, Ui.Label($"Year {year.Number}", 12, ink, FontWeights.Bold), Ui.Muted($"{MortgageFormat.Month(start)} – {MortgageFormat.Month(start.Adding(11))}", 9)).Grow());
        var line = Line(name, new Cells($"Year {year.Number}",
        [
            Plain(year.StartBalance), Plain(year.AnnualInterest, Theme.Alert), Plain(year.AnnualRepayment),
            year.ExtraPayment > 0 ? Plain(year.ExtraPayment, year.ExtraIsActual ? MortgageStyle.Tint : ink) : new Cell("—", Theme.InkMuted.Fade(.6), FontWeights.Bold),
            Plain(year.TaxBenefit, Theme.Positive), Plain(year.PaymentA), Plain(year.PaymentB), Plain(year.EndBalance)
        ]), 8);
        var box = Ui.Box(line, isCurrent ? MortgageStyle.Tint.Fade(.1) : Theme.Sunken.Fade(.45), 0);
        if (!isCurrent)
        {
            box.MouseEnter += (_, _) => box.Background = Theme.Sunken.Fade(.8).Brush();
            box.MouseLeave += (_, _) => box.Background = Theme.Sunken.Fade(.45).Brush();
        }
        return Ui.Tap(box, toggle, $"Year {year.Number}").Tip(isOpen ? $"Fold year {year.Number}" : $"Show year {year.Number} month by month");
    }

    private UIElement MonthLine(MortgageMath.Month month)
    {
        var isPast = month.Index < _snapshot.Position.MonthsElapsed;
        var isNow = month.When == _snapshot.ThisMonth;
        var ink = isPast ? Theme.InkMuted : Theme.Ink;
        var fade = isPast ? .6 : 1;
        Cell Plain(double value, Color? color = null, FontWeight? weight = null) => new(Cash(value), color ?? ink, weight ?? FontWeights.Medium);
        // Logged money is marked as actual, so the plan and the past can be told apart.
        var extra = month.Extra <= 0 ? new Cell("—", Theme.InkMuted.Fade(.5), FontWeights.Medium)
            : month.ExtraIsActual ? new Cell(Cash(month.Extra) + " ✓", MortgageStyle.Tint, FontWeights.Bold) : Plain(month.Extra);
        var name = Ui.Row(6, Ui.Label(MortgageFormat.Month(month.When), 12, ink), isNow ? Ui.Capsule(Ui.Label("NOW", 8, Colors.White, FontWeights.Black), MortgageStyle.Tint, 5, 2).Align(y: VerticalAlignment.Center) : null).Pad(15, 0, 0, 0);
        var line = Line(name, new Cells(MortgageFormat.Month(month.When),
        [
            Plain(month.StartBalance), Plain(month.Interest, Theme.Alert.Fade(fade)), Plain(month.Principal), extra, Plain(month.TaxRelief, Theme.Positive.Fade(fade)),
            Plain(month.PaymentA), Plain(month.PaymentB), Plain(month.EndBalance, weight: FontWeights.Bold)
        ]), 6);
        return isNow ? Ui.Box(line, MortgageStyle.Tint.Fade(.14), 0) : line;
    }

    private readonly record struct Cell(string Text, Color Color, FontWeight Weight);

    /// <summary>
    /// The figures of one line, right-aligned in equal columns, so every line's
    /// fall in the same place. Drawn rather than built from text blocks: with
    /// every year open there are nearly three thousand of them.
    /// </summary>
    private sealed class Cells : FrameworkElement
    {
        private const double Gap = 6;
        private readonly Cell[] _cells;
        private readonly double _size;

        public Cells(string name, Cell[] cells, double size = 12)
        {
            (_cells, _size) = (cells, size);
            AutomationProperties.SetName(this, $"{name}: {string.Join(", ", cells.Select(c => c.Text))}");
            VerticalAlignment = VerticalAlignment.Center;
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
        protected override Size MeasureOverride(Size available) => new(0, Math.Ceiling(_size * 1.36));
        protected override void OnRenderSizeChanged(SizeChangedInfo info) { base.OnRenderSizeChanged(info); InvalidateVisual(); }

        protected override void OnRender(DrawingContext context)
        {
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var width = Math.Max(1, (ActualWidth - Gap * (_cells.Length - 1)) / _cells.Length);
            for (var i = 0; i < _cells.Length; i++)
            {
                var cell = _cells[i];
                FormattedText Set(double size) => new(cell.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(Theme.Text, FontStyles.Normal, cell.Weight, FontStretches.Normal), size, cell.Color.Brush(), dpi);
                var text = Set(_size);
                if (text.Width > width) text = Set(Math.Max(_size * .72, _size * width / text.Width));
                if (text.Width > width) { text.MaxTextWidth = width; text.MaxLineCount = 1; text.Trimming = TextTrimming.CharacterEllipsis; }
                context.DrawText(text, new Point(i * (width + Gap) + width - Math.Min(width, text.Width), (ActualHeight - text.Height) / 2));
            }
        }
    }
}
