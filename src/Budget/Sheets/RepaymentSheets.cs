using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Budget.Look;
using Budget.Models;
using Budget.Screens;

namespace Budget.Sheets;

/// <summary>Logs money put into the mortgage on top of the monthly payment, and shows what it buys before it is saved.</summary>
internal sealed class RepaymentSheet : Sheet
{
    private readonly MortgageRepayment? _editing;
    private readonly Mortgage _mortgage;
    private readonly Field _amount, _note;
    private Payer _payer;
    private DateTime _date;
    private bool _isSaving;

    protected override Slice Watches => Slice.None;
    protected override Action? DefaultAction => Draft is null || _isSaving ? null : () => Ui.Run(Save());

    public RepaymentSheet(MortgageRepayment? editing, Mortgage mortgage)
    {
        (_editing, _mortgage, SheetWidth, SheetHeight) = (editing, mortgage, 480, 660);
        (_payer, _date) = (editing?.Payer ?? Payer.Split, editing?.Date ?? DateTime.Now);
        _amount = AmountField(editing?.Amount.DecimalValue.ToString("0.##") ?? "");
        _note = new Field("Bonus, tax refund…", editing?.Note ?? "");
        _amount.Edited += Update;
        Compose(Header(editing is null ? "Log a repayment" : "Edit repayment", "Money put into the mortgage on top of the monthly payment.", 22, Ui.Badge("arrow.down.circle.fill", MortgageStyle.Tint, 40).Top()),
            Body(18, AmountBox(this, _amount, mortgage.Currency, () => _amount.Text.Trim().Length > 0 && Parsed is null), Part(PayerPicker),
                // Money that has not gone in yet belongs in the schedule's planned repayments instead.
                Ui.Row(16, Field.Labelled("Date", Field.Date(_date, date => { _date = date; Update(); }, latest: DateTime.Now)), Field.Labelled("Note", _note).Grow()),
                Part(Outcome)), Footer);
    }

    public static Field AmountField(string text) => new("0", text, 28, FontWeights.Black, Theme.Display, MortgageStyle.Tint, 0, 0);

    public static UIElement AmountBox(Sheet sheet, Field field, string currency, Func<bool> isBad)
    {
        var box = (Border)BigChoice.Amount(field, currency);
        return Ui.Column(7, Ui.Section("Amount"), box, sheet.Live(() =>
        {
            var bad = isBad();
            box.BorderBrush = (bad ? Theme.Alert : Theme.Line).Brush();
            return bad ? Ui.Label($"Enter an amount, for example {5000:N0}", 10, Theme.Alert) : null;
        }));
    }

    private Money? Parsed => Money.ParseUserInput(_amount.Text, _mortgage.Currency)?.Absolute is { MinorUnits: > 0 } amount ? amount : null;

    private MortgageRepayment? Draft
    {
        get
        {
            if (Parsed is not { } amount) return null;
            var note = _note.Text.Trim();
            return (_editing ?? new MortgageRepayment { MortgageId = _mortgage.Id, Date = _date, Amount = amount, Payer = _payer })
                with { Date = _date, Amount = amount, Payer = _payer, Note = note.Length == 0 ? null : note.Length > 200 ? note[..200] : note };
        }
    }

    private UIElement PayerPicker()
    {
        string explanation;
        if (_payer == Payer.Split)
        {
            var a = (int)MortgageMath.Round(MortgageMath.Project(_mortgage, []).RatioA * 100);
            explanation = $"Split by your payment ratio, so it lands {a}/{100 - a} between {_mortgage.NameA} and {_mortgage.NameB}.";
        }
        else explanation = $"All {(Parsed is { } amount ? MortgageFormat.Money(amount.MajorUnits, _mortgage.Currency) : "it")} of equity goes to {_mortgage.NameOf(_payer)}.".Replace("All it of equity", "All of its equity");
        return Ui.Column(8, Ui.Section("Paid by"),
            BigChoice.Make(Enum.GetValues<Payer>().Select(p => (p, _mortgage.NameOf(p), (string?)null, MortgageStyle.Of(p))), _payer, p => { _payer = p; Update(); }), Ui.Muted(explanation, wrap: true));
    }

    /// <summary>
    /// What this repayment does, worked out against the rest as they stand, so a
    /// typo shows up here rather than as a cliff in the chart.
    /// </summary>
    private UIElement? Outcome()
    {
        if (Draft is not { } draft) return null;
        var today = DateTime.Now;
        var others = Model.RepaymentsOn(_mortgage).Where(r => r.Id != draft.Id).ToList();
        var before = MortgageMath.Project(_mortgage, others, today);
        var after = MortgageMath.Project(_mortgage, [.. others, draft], today);
        // Unrounded, month by month: the rounded totals could differ by a euro
        // for an amount with cents and look like part of it was refused.
        var applied = after.Months.Sum(m => m.LoggedExtra) - before.Months.Sum(m => m.LoggedExtra);
        var sooner = (before.PayoffMonthIndex ?? 0) - (after.PayoffMonthIndex ?? 0);
        var allowance = MortgageMath.Allowances(_mortgage, after, today).FirstOrDefault(a => a.Year == draft.Date.Year);
        string Cash(double value) => MortgageFormat.Money(value, _mortgage.Currency);
        return Ui.Box(Ui.Column(8,
            MortgagePage.OutcomeLine("arrow.down.right", Theme.Positive, $"Saves about **{Cash(before.TotalInterestPaid - after.TotalInterestPaid)}** in interest over the rest of the term."),
            sooner > 0 && after.PayoffMonth is { } end && before.PayoffMonth is { } was
                ? MortgagePage.OutcomeLine("calendar.badge.checkmark", Theme.Positive, $"The last payment moves from {MortgageFormat.Month(was)} to **{MortgageFormat.Month(end)}**, {MortgageFormat.Duration(sooner)} sooner.") : null,
            applied < draft.Amount.MajorUnits - .005 ? MortgagePage.OutcomeLine("exclamationmark.circle.fill", Theme.Amber, $"Only {Cash(applied)} of it can go in — that is all that was still owed then.") : null,
            allowance is { Excess: > .5 } over ? MortgagePage.OutcomeLine("exclamationmark.triangle.fill", Theme.Alert, $"{over.Year}'s early repayments come to {Cash(over.Used)}, {Cash(over.Excess)} over the penalty-free {Cash(over.Limit)}.") : null),
            Theme.Sunken.Fade(.7), Theme.Radius.Row, 12, 12);
    }

    private UIElement Footer() => Ui.Row(8, _editing is { } repayment ? Ui.Quiet("Delete", () => Ui.Run(Delete(repayment)), Theme.Alert) : null, Ui.Spacer(), Cancel(),
        Ui.Loud(_editing is null ? "Log it" : "Save", MortgageStyle.Tint, () => Ui.Run(Save()), enabled: DefaultAction is not null));

    private async Task Delete(MortgageRepayment repayment)
    {
        if (await Question.Confirm("Delete this repayment?", "It comes out of the balance, the schedule and who owns what.", "Delete")) await SaveAndClose(Model.DeleteRepayment(repayment));
    }

    private async Task Save()
    {
        if (Draft is not { } draft || _isSaving) return;
        _isSaving = true;
        await SaveAndClose(Model.SaveRepayment(draft));
        _isSaving = false;
    }
}

/// <summary>Plans an extra repayment for a month ahead, once or repeating, or changes one already planned.</summary>
internal sealed class PlannedExtraSheet : Sheet
{
    private enum Repeat { Once, Monthly, Yearly }

    private readonly MortgageSnapshot.PlannedRow? _editing;
    private readonly Mortgage _mortgage;
    /// <summary>The plan as it stands, worked out once for everything here.</summary>
    private readonly MortgageMath.Projection _current;
    private readonly Field _amount, _times = new("12", "12", 13, FontWeights.SemiBold);
    private YearMonth _month;
    private Repeat _repeat;
    private bool _isSaving;

    protected override Slice Watches => Slice.None;
    protected override Action? DefaultAction => Changed() is null || _isSaving ? null : () => Ui.Run(Save());

    public PlannedExtraSheet(MortgageSnapshot.PlannedRow? editing, Mortgage mortgage)
    {
        (_editing, _mortgage, SheetWidth, SheetHeight) = (editing, mortgage, 480, 620);
        _current = MortgageMath.Project(mortgage, Model.RepaymentsOn(mortgage));
        _amount = RepaymentSheet.AmountField(editing is null ? "" : $"{MortgageMath.Round(editing.Amount):0}");
        _amount.Edited += Update;
        _times.Edited += Update;
        // From the month in progress, or the first before the start, to the last of the term.
        var first = new YearMonth(DateTime.Now) is var now && now > mortgage.StartMonth ? now : mortgage.StartMonth;
        if (first > mortgage.EndMonth) first = mortgage.EndMonth;
        _month = first;
        var times = Ui.Row(8, _times.Size(64), Part(() => Ui.Muted(LoanMonths() is { Count: > 0 } planned ? $"times · last one in {MortgageFormat.Month(_mortgage.MonthOfLoanMonth(planned[^1]))}" : "times", 12)));
        Compose(Header(editing is null ? "Plan a repayment" : "Change the plan",
                editing is null ? "Money you intend to put in on top of the payment, split by your payment ratio." : $"{MortgageFormat.Month(editing.Month)}, split by your payment ratio.", 22, Ui.Badge("calendar.badge.plus", MortgageStyle.Tint, 40).Top()),
            Body(18, RepaymentSheet.AmountBox(this, _amount, mortgage.Currency, () => _amount.Text.Trim().Length > 0 && Parsed is null),
                editing is not null ? null : Ui.Column(10, Ui.Section("When"), MortgagePieces.MonthYearPicker(first, first, mortgage.EndMonth, month => { _month = month; Update(); }),
                    Part(() => Ui.Pills(Enum.GetValues<Repeat>(), _repeat, r => r switch { Repeat.Monthly => "Every month", Repeat.Yearly => "Every year", _ => "Once" }, r => { _repeat = r; Update(); }).Left()),
                    times,
                    Part(() =>
                    {
                        times.Visibility = _repeat == Repeat.Once ? Visibility.Collapsed : Visibility.Visible;
                        _times.IsInvalid = Times is null;
                        if (_repeat == Repeat.Once) return null;
                        if (Times is not { } count) return Ui.Label($"Enter a number from 2 to {MostTimes}.", 11, Theme.Alert);
                        return LoanMonths().Count < count ? Ui.Label($"Only {LoanMonths().Count} fit before the mortgage ends in {MortgageFormat.Month(_mortgage.EndMonth)}.", 11, Theme.Amber, wrap: true) : null;
                    })),
                Part(ReplacedRefund), Part(Outcome)), Footer);
    }

    private int MostTimes => _repeat == Repeat.Yearly ? 40 : 360;
    private int? Times => int.TryParse(_times.Text.Trim(), out var count) && count >= 2 && count <= MostTimes ? count : null;

    /// <summary>Changing a planned amount to zero is how a year end's refund is skipped.</summary>
    private Money? Parsed => Money.ParseUserInput(_amount.Text, _mortgage.Currency)?.Absolute is { } amount && (amount.MinorUnits > 0 || _editing is not null) ? amount : null;

    /// <summary>The loan months this would put money into.</summary>
    private List<int> LoanMonths()
    {
        if (_editing is not null) return [_editing.LoanMonth];
        var first = _mortgage.LoanMonthOf(_month);
        var (count, step) = _repeat switch { Repeat.Once => (1, 1), Repeat.Monthly => (Times ?? 0, 1), _ => (Times ?? 0, 12) };
        return [.. Enumerable.Range(0, count).Select(i => first + i * step).Where(m => m >= 1 && m <= _mortgage.TermYears * 12)];
    }

    /// <summary>The plan with this in it: an edit sets the month's amount, a new one adds to whatever that month already has.</summary>
    private Mortgage? Changed()
    {
        if (Parsed is not { } amount || LoanMonths() is not { Count: > 0 } months) return null;
        var extras = new Dictionary<int, Money>(_mortgage.PlannedExtras);
        foreach (var month in months)
        {
            if (_editing is null) extras[month] = extras.GetValueOrDefault(month, Money.Zero(amount.Currency)) + amount;
            // Zero only means something on a year end that would take the refund; anywhere else it is simply nothing planned.
            else if (amount.MinorUnits == 0 && !(_mortgage.ReinvestTaxBenefit && month % 12 == 0)) extras.Remove(month);
            else extras[month] = amount;
        }
        return _mortgage with { PlannedExtras = extras };
    }

    private static Border Note(string symbol, Color tint, string text) => Ui.Box(MortgagePage.OutcomeLine(symbol, tint, text), Theme.Sunken.Fade(.7), Theme.Radius.Row, 12, 12);

    /// <summary>Says so when planning into a year end that otherwise takes the reinvested refund.</summary>
    private UIElement? ReplacedRefund()
    {
        if (_editing is not null) return null;
        var months = LoanMonths().ToHashSet();
        return _current.Months.FirstOrDefault(m => m.PlannedExtra > 0 && months.Contains(m.LoanMonth) && !_mortgage.PlannedExtras.ContainsKey(m.LoanMonth)) is not { } refund ? null
            : Note("sparkles", Theme.Positive, $"{MortgageFormat.Month(refund.When)} is a year end, when the {MortgageFormat.Money(refund.PlannedExtra, _mortgage.Currency)} tax refund goes back in. A planned amount there replaces it — add the two together to put both in.");
    }

    private UIElement? Outcome()
    {
        if (Changed() is not { } changed) return null;
        var today = DateTime.Now;
        var after = MortgageMath.Project(changed, Model.RepaymentsOn(_mortgage), today);
        var saved = _current.TotalInterestPaid - after.TotalInterestPaid;
        var sooner = (_current.PayoffMonthIndex ?? 0) - (after.PayoffMonthIndex ?? 0);
        var years = LoanMonths().Select(m => _mortgage.MonthOfLoanMonth(m).Year).ToHashSet();
        string Cash(double value) => MortgageFormat.Money(value, _mortgage.Currency);
        return Ui.Column(8, [
            Math.Abs(saved) < 1 ? null : saved > 0 ? Note("arrow.down.right", Theme.Positive, $"Saves about **{Cash(saved)}** in interest over the term.")
                : Note("arrow.up.right", Theme.InkMuted, $"Costs about {Cash(-saved)} more interest than the plan as it is."),
            sooner > 0 && after.PayoffMonth is { } end ? Note("calendar.badge.checkmark", Theme.Positive, $"Mortgage-free in **{MortgageFormat.Month(end)}**, {MortgageFormat.Duration(sooner)} sooner.") : null,
            .. MortgageMath.Allowances(changed, after, today).Where(a => years.Contains(a.Year) && a.Excess > .5)
                .Select(a => Note("exclamationmark.triangle.fill", Theme.Alert, $"{a.Year}'s early repayments would come to {Cash(a.Used)}, {Cash(a.Excess)} over the penalty-free {Cash(a.Limit)}."))]);
    }

    private UIElement Footer() => Ui.Row(8, Ui.Spacer(), Cancel(), Ui.Loud(_editing is null ? "Plan it" : "Save", MortgageStyle.Tint, () => Ui.Run(Save()), enabled: DefaultAction is not null));

    private async Task Save()
    {
        if (Changed() is not { } changed || _isSaving) return;
        _isSaving = true;
        await SaveAndClose(Model.SaveMortgage(changed));
        _isSaving = false;
    }
}
