using System.Windows;
using Budget.Look;
using Budget.Models;
using Budget.Screens;

namespace Budget.Sheets;

/// <summary>
/// Sets up the mortgage, or changes its plan: the two owners, the house, the
/// loan, and the selling scenario. The Mortgage Tracker's Plan tab.
/// </summary>
internal sealed class MortgagePlanSheet : Sheet
{
    private readonly Mortgage? _editing;
    private readonly string _currency;
    private readonly Field _nameA, _nameB, _house, _woz, _depositA, _depositB, _rate, _penaltyFree, _sale;
    private YearMonth _start;
    private int _term, _taxYear, _exitYear;
    private MortgageKind _kind;
    private bool _isSaving;

    protected override Slice Watches => Slice.None;
    protected override Action? DefaultAction => Draft is null || _isSaving ? null : () => Ui.Run(Save());

    public MortgagePlanSheet(Mortgage? editing)
    {
        (_editing, _currency, SheetWidth, SheetHeight) = (editing, editing?.Currency ?? Model.PrimaryCurrency, 560, 760);
        // Grouped as it is read, "600.000", which is also how it is read back.
        static string Text(Money? money) => money?.DecimalValue.ToString("#,##0.##") ?? "";
        Field Figure(string prompt, string text) => new(prompt, text, 15, FontWeights.SemiBold);
        _nameA = new Field("Your name", editing?.NameA ?? "");
        _nameB = new Field("Their name", editing?.NameB ?? "");
        _house = Figure($"{450_000:N0}", Text(editing?.HousePrice));
        _woz = Figure("The purchase price", Text(editing?.WozValue));
        _depositA = Figure("0", Text(editing?.ContributionA));
        _depositB = Figure("0", Text(editing?.ContributionB));
        _rate = Figure($"{3.79:0.00}", editing is null ? "" : MortgageFormat.FieldText(editing.InterestRate));
        _penaltyFree = Figure("10", editing is null ? "10" : MortgageFormat.FieldText(editing.PenaltyFreePercent));
        _sale = Figure("The purchase price", Text(editing?.SalePrice));
        foreach (var field in new[] { _nameA, _nameB, _house, _woz, _depositA, _depositB, _rate, _penaltyFree, _sale }) field.Edited += Update;
        _start = editing?.StartMonth ?? new YearMonth(DateTime.Now);
        (_term, _taxYear, _kind) = (editing?.TermYears ?? 30, editing?.TaxYear ?? MortgageMath.LatestTaxYear, editing?.Kind ?? MortgageKind.Annuity);
        _exitYear = Math.Min(editing?.ExitYear ?? 10, _term);

        // Terms the tracker offers, plus whatever a restored plan has.
        List<int> terms = [.. new[] { 10, 15, 20, 25, 30, _term }.Distinct().Order()];
        UIElement Named(Func<string> label, Field field) => Ui.Column(5, Part(() => Ui.Label(label(), 11, Theme.InkMuted, FontWeights.SemiBold)), field).Grow();
        Compose(Header(editing is null ? "Set up the mortgage" : "Edit the plan", "The house, what each of you put down, and the loan. You own it half each; the split of every payment follows from that.", 22, Ui.Badge("house.fill", MortgageStyle.Tint, 40).Top()),
            Body(24,
                Ui.Column(10, Ui.Section("The two of you"), Ui.Row(10, Field.Labelled("Your name", _nameA, false).Grow(), Field.Labelled("Partner's name", _nameB, false).Grow())),
                Ui.Column(10, Ui.Section("The house"),
                    Ui.Row(10, Field.Labelled("Purchase price", _house, false).Grow(), Field.Labelled("WOZ value", _woz, false).Grow()),
                    Ui.Row(10, Named(() => $"{(NameA.Length == 0 ? "You" : NameA)} put down", _depositA), Named(() => $"{(NameB.Length == 0 ? "Partner" : NameB)} put down", _depositB)),
                    Part(SplitSummary)),
                Ui.Column(12, Ui.Section("The mortgage"),
                    Ui.Column(5, Ui.Label("First payment", 11, Theme.InkMuted, FontWeights.SemiBold),
                        MortgagePieces.MonthYearPicker(_start, new YearMonth(1990, 1), new YearMonth(2060, 12), month => { _start = month; Update(); }),
                        Ui.Muted(editing?.PlannedExtras.Count > 0 ? "Months before today count as paid. Planned repayments keep their calendar months if this moves." : "Months before today count as paid.", 10, wrap: true)),
                    Ui.Row(10, Field.Labelled("Interest rate (%)", _rate, false).Grow(),
                        Field.Labelled("Term", Field.Choice("Term", terms, _term, y => $"{y} years", y => { _term = y; _exitYear = Math.Min(_exitYear, y); Update(); }), false),
                        Field.Labelled("Tax year", Field.Choice("Tax year", MortgageMath.TaxYears, _taxYear, y => $"{y}", y => { _taxYear = y; Update(); }), false)),
                    Part(() => Ui.Column(6, Ui.Label("Type", 11, Theme.InkMuted, FontWeights.SemiBold),
                        Ui.Pills(Enum.GetValues<MortgageKind>(), _kind, k => k.ToString(), k => { _kind = k; Update(); }).Left(),
                        Ui.Muted(_kind == MortgageKind.Annuity ? "The same payment every month; less of it is interest as time goes on." : "The same principal every month plus that month's interest, so payments fall over time.", 10, wrap: true)))),
                Ui.Column(10, Ui.Section("Early repayment"), Ui.Row(10, Field.Labelled("Penalty-free each year (%)", _penaltyFree, false).Size(200),
                    Ui.Muted("Of the amount borrowed, per calendar year, as your offer states it. Most Dutch lenders allow 10%. Set 0 to stop checking.", 10, wrap: true).Top().Pad(0, 20, 0, 0).Grow())),
                Ui.Column(10, Ui.Section("Selling scenario"),
                    Ui.Row(10, Part(() => Field.Labelled("Sell after", Field.Choice("Sell after", [.. Enumerable.Range(1, _term)], _exitYear, y => $"Year {y}", y => _exitYear = y), false)), Field.Labelled("Expected sale price", _sale, false).Grow()),
                    Ui.Muted("What each of you would walk away with. The Overview shows it.", 10))),
            Footer);
    }

    // What was typed

    private string NameA => _nameA.Text.Trim();
    private string NameB => _nameB.Text.Trim();
    private Money? Amount(Field field) => Money.ParseUserInput(field.Text, _currency)?.Absolute;
    private static bool IsEmpty(Field field) => field.Text.Trim().Length == 0;
    /// <summary>Empty counts as nothing put down.</summary>
    private Money? Deposit(Field field) => IsEmpty(field) ? Money.Zero(_currency) : Amount(field);
    private Money? House => Amount(_house) is { MinorUnits: > 0 } price ? price : null;
    /// <summary>Until the municipality values a new home, its price stands in.</summary>
    private Money? Woz => IsEmpty(_woz) ? House : Amount(_woz);
    private Money? Sale => IsEmpty(_sale) ? House : Amount(_sale);
    private double? Rate => MortgageFormat.ParseNumber(_rate.Text) is { } rate and >= 0 and <= 20 ? rate : null;
    private double? PenaltyFree => IsEmpty(_penaltyFree) ? 0 : MortgageFormat.ParseNumber(_penaltyFree.Text) is { } percent and >= 0 and <= 100 ? percent : null;

    /// <summary>The plan as it would be saved, if everything in it reads.</summary>
    private Mortgage? Draft
    {
        get
        {
            if (NameA.Length == 0 || NameB.Length == 0 || House is not { } house || Woz is not { } woz || Sale is not { } sale
                || Deposit(_depositA) is not { } a || Deposit(_depositB) is not { } b || Rate is not { } rate || PenaltyFree is not { } penaltyFree) return null;
            static string Short(string name) => name.Length > 40 ? name[..40] : name;
            var plan = _editing ?? new Mortgage { StartMonth = _start, HousePrice = house, WozValue = woz, NameA = NameA, NameB = NameB, ContributionA = a, ContributionB = b, InterestRate = rate, SalePrice = sale, Currency = _currency };
            var extras = plan.PlannedExtras;
            // Planned repayments stay in the calendar months they were planned for when the start moves, rather than sliding along with it.
            if (_editing is not null && _editing.StartMonth != _start)
            {
                var shift = _editing.StartMonth - _start;
                extras = _editing.PlannedExtras.Select(e => (Month: e.Key + shift, e.Value)).Where(e => e.Month >= 1 && e.Month <= _term * 12).ToDictionary(e => e.Month, e => e.Value);
            }
            return plan with
            {
                NameA = Short(NameA), NameB = Short(NameB), HousePrice = house, WozValue = woz, ContributionA = a, ContributionB = b, StartMonth = _start, InterestRate = rate, TermYears = _term,
                TaxYear = _taxYear, Kind = _kind, PenaltyFreePercent = penaltyFree, ExitYear = Math.Min(_exitYear, _term), SalePrice = sale, PlannedExtras = extras
            };
        }
    }

    /// <summary>What the numbers so far come to, so the split is visible while it is being set up.</summary>
    private UIElement? SplitSummary()
    {
        _house.IsInvalid = !IsEmpty(_house) && House is null;
        _woz.IsInvalid = !IsEmpty(_woz) && Woz is null;
        _sale.IsInvalid = !IsEmpty(_sale) && Sale is null;
        _depositA.IsInvalid = Deposit(_depositA) is null;
        _depositB.IsInvalid = Deposit(_depositB) is null;
        _rate.IsInvalid = !IsEmpty(_rate) && Rate is null;
        _penaltyFree.IsInvalid = PenaltyFree is null;
        if (House is not { } house || Deposit(_depositA) is not { } a || Deposit(_depositB) is not { } b) return null;
        var projection = MortgageMath.Project(new Mortgage
        {
            StartMonth = _start, HousePrice = house, WozValue = Woz ?? house, NameA = NameA, NameB = NameB, ContributionA = a, ContributionB = b,
            InterestRate = Rate ?? 0, Kind = _kind, TermYears = _term, SalePrice = house, Currency = _currency
        }, []);
        string Cash(double value) => MortgageFormat.Money(value, _currency);
        return Ui.Box(Ui.Column(10,
            MortgagePieces.FigureList(new FigureRow("Deposits together", Cash(projection.TotalInitialContributions)), new FigureRow("Mortgage needed", Cash(projection.MortgageAmount), Strong: true),
                new FigureRow("Share of each payment", $"{MortgageFormat.Percent(projection.RatioA)} / {MortgageFormat.Percent(projection.RatioB)}", $"{(NameA.Length == 0 ? "You" : NameA)} / {(NameB.Length == 0 ? "partner" : NameB)}")),
            Ui.Row(8, new Icon("info.circle.fill", 12, MortgageStyle.Tint).Top(),
                Ui.Muted($"You each own half, so you each owe {Cash(house.MajorUnits / 2)}. Whoever put down less covers a proportionally larger share of every payment, so you meet at 50/50 by the end of the term.", wrap: true).Grow())), Theme.Surface, Theme.Radius.Tile, 14, 14, Theme.Line);
    }

    /// <summary>Says what is still needed, rather than leaving a dead button.</summary>
    private UIElement Footer()
    {
        var missing = Draft is not null ? null : NameA.Length == 0 || NameB.Length == 0 ? "Both names are needed." : House is null ? "Enter the purchase price." : Rate is null ? "Enter the interest rate, 0 to 20%." : "Check the amounts in red.";
        return Ui.Row(8, Ui.Muted(missing).Grow(), Cancel(), Ui.Loud(_editing is null ? "Set up" : "Save", MortgageStyle.Tint, () => Ui.Run(Save()), enabled: DefaultAction is not null));
    }

    private async Task Save()
    {
        if (Draft is not { } plan || _isSaving) return;
        _isSaving = true;
        await SaveAndClose(Model.SaveMortgage(plan));
        _isSaving = false;
    }
}
