using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Budget.Look;
using Budget.Models;

namespace Budget.Screens;

/// <summary>One colour for the section, one for each owner, and the parts of a payment.</summary>
internal static class MortgageStyle
{
    public static Color Tint => Theme.Amber;
    public static Color PartnerA => Theme.Cyan;
    public static Color PartnerB => Theme.Violet;
    public static Color Interest => Theme.Pink;
    public static Color Principal => Theme.Amber;
    public static Color Extra => Theme.Mint;

    public static Color Of(Payer payer) => payer switch { Payer.A => PartnerA, Payer.B => PartnerB, _ => Tint };
}

/// <summary>
/// Figures for the mortgage screens: whole units throughout, rounded the way
/// the Mortgage Tracker rounds, so the two agree to the euro.
/// </summary>
internal static class MortgageFormat
{
    public static string Money(double value, string currency) => Models.Money.FromMajorUnits(MortgageMath.Round(value), currency).Whole();

    /// <summary>"+€ 4.555", "−€ 90.822".</summary>
    public static string Signed(double value, string currency)
    {
        var rounded = MortgageMath.Round(value);
        return rounded == 0 ? Money(0, currency) : (rounded > 0 ? "+" : "−") + Money(Math.Abs(rounded), currency);
    }

    /// <summary>Axis labels: "€400K".</summary>
    public static string Compact(double value, string currency) => Models.Money.FromMajorUnits(value, currency).Compact();

    public static string Percent(double ratio, int digits = 1) => Ui.Percent(ratio, digits);

    /// <summary>An interest rate given in percent: 3.79 becomes "3,79%".</summary>
    public static string Rate(double percent)
    {
        var digits = Enumerable.Range(0, 3).FirstOrDefault(d => Math.Abs(Math.Round(percent, d) - percent) < 1e-9, 3);
        return Ui.Percent(percent / 100, digits);
    }

    /// <summary>"Oct 2026".</summary>
    public static string Month(YearMonth month) => month.FirstDay.CompactMonth();

    /// <summary>"30 yr", "2 yr 3 mo", "5 mo".</summary>
    public static string Duration(int months) => (months / 12, months % 12) switch
    {
        (0, var rest) => $"{rest} mo",
        (var years, 0) => $"{years} yr",
        var (years, rest) => $"{years} yr {rest} mo"
    };

    /// <summary>A plain number as typed: "3,79", "3.79", "10 %". Null for anything else.</summary>
    public static double? ParseNumber(string text)
    {
        var cleaned = text.Replace("%", "").Trim().Replace(',', '.');
        return double.TryParse(cleaned, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
    }

    /// <summary>How a number is put back into a field: no grouping, no trailing zeros.</summary>
    public static string FieldText(double value, int digits = 3) => value.ToString("0." + new string('#', digits));
}

/// <summary>A mortgage and everything its screens show, worked out once per change rather than once per card.</summary>
internal sealed class MortgageSnapshot
{
    public Mortgage Mortgage { get; }
    public IReadOnlyList<MortgageRepayment> Repayments { get; }
    public DateTime Today { get; }
    /// <summary>The plan as it stands: what was logged, and what is planned.</summary>
    public MortgageMath.Projection Projection { get; }
    /// <summary>No extra repayments at all, what the extras are measured against.</summary>
    public MortgageMath.Projection Baseline { get; }
    private readonly MortgageMath.Projection _withoutLogged;
    private readonly MortgageMath.Projection _withoutPlanned;

    public MortgageSnapshot(Mortgage mortgage, IReadOnlyList<MortgageRepayment> repayments, DateTime? today = null)
    {
        (Mortgage, Repayments, Today) = (mortgage, repayments, today ?? DateTime.Now);
        Projection = MortgageMath.Project(mortgage, repayments, Today);
        Baseline = MortgageMath.Baseline(mortgage, Today);
        _withoutLogged = MortgageMath.Project(mortgage, [], Today);
        _withoutPlanned = MortgageMath.Project(mortgage with { PlannedExtras = new Dictionary<int, Money>(), ReinvestTaxBenefit = false }, repayments, Today);
    }

    public MortgageMath.Position Position => Projection.Now;
    public string Currency => Mortgage.Currency;
    public YearMonth ThisMonth => new(Today);
    public string Money(double value) => MortgageFormat.Money(value, Currency);
    public bool HasStarted => ThisMonth >= Mortgage.StartMonth;

    /// <summary>The month in progress; null once nothing is owed.</summary>
    public MortgageMath.Month? ActiveMonth =>
        Position.Balance > 0 && Position.MonthsElapsed < Projection.Months.Count ? Projection.Months[Position.MonthsElapsed] : null;

    public MortgageMath.Year? ActiveYear => ActiveMonth is { } month ? Projection.Years.FirstOrDefault(y => y.Number == month.LoanYear) : null;

    /// <summary>This month's payment less this year's tax relief per month, rounded apart the way the tracker does it.</summary>
    public double EffectiveMonthlyCost => ActiveMonth is { } month ? Position.MonthlyPayment - MortgageMath.Round(month.TaxRelief) : 0;

    public int MonthsLeft => Math.Max(0, Projection.PayoffMonthIndex is { } payoff ? payoff + 1 - Position.MonthsElapsed : Mortgage.TermYears * 12 - Position.MonthsElapsed);

    // Extra repayments

    public double InterestSaved => Baseline.TotalInterestPaid - Projection.TotalInterestPaid;
    public bool HasExtras => InterestSaved > 1;
    public int MonthsSaved => Between(Baseline, Projection);
    public double LoggedInterestSaved => _withoutLogged.TotalInterestPaid - Projection.TotalInterestPaid;
    public int LoggedMonthsSaved => Between(_withoutLogged, Projection);
    public double PlannedInterestSaved => _withoutPlanned.TotalInterestPaid - Projection.TotalInterestPaid;
    public int PlannedMonthsSaved => Between(_withoutPlanned, Projection);

    private static int Between(MortgageMath.Projection longer, MortgageMath.Projection shorter) =>
        longer.PayoffMonthIndex is { } end && shorter.PayoffMonthIndex is { } sooner ? Math.Max(0, end - sooner) : 0;

    /// <summary>A month that ends up with a planned extra, capped at what is still owed then.</summary>
    public sealed record PlannedRow(int LoanMonth, YearMonth Month, double Amount, bool IsRefund);

    public List<PlannedRow> PlannedRows =>
        [.. Projection.Months.Where(m => m.PlannedExtra > 0).Select(m => new PlannedRow(m.LoanMonth, m.When, m.PlannedExtra, !Mortgage.PlannedExtras.ContainsKey(m.LoanMonth)))];

    /// <summary>Year ends still ahead whose reinvested refund was switched off by an explicit zero, so it can be brought back.</summary>
    public List<YearMonth> SkippedRefunds
    {
        get
        {
            if (!Mortgage.ReinvestTaxBenefit) return [];
            var firstOpen = Mortgage.LoanMonthOf(ThisMonth);
            return [.. Mortgage.PlannedExtras.Where(e => e.Value.MinorUnits == 0 && e.Key % 12 == 0 && e.Key >= firstOpen && e.Key <= Mortgage.TermYears * 12)
                .Select(e => e.Key).Order().Select(Mortgage.MonthOfLoanMonth)];
        }
    }

    public List<MortgageMath.Allowance> Allowances => MortgageMath.Allowances(Mortgage, Projection, Today);
}

/// <summary>Label and figure on one line, in a list of them.</summary>
internal sealed record FigureRow(string Label, string Value, string? Hint = null, Color? Tint = null, bool Strong = false);

internal static class MortgagePieces
{
    public static UIElement PartnerLabel(string name, Color color, bool trailing = false) =>
        trailing ? Ui.Row(6, Ui.Label(name, 12, weight: FontWeights.SemiBold), Ui.Dot(color)) : Ui.Row(6, Ui.Dot(color), Ui.Label(name, 12, weight: FontWeights.SemiBold));

    /// <summary>How something divides between the two owners: a two-colour bar, with each side's share and amount underneath.</summary>
    public static UIElement SplitBar(Mortgage mortgage, double a, double b)
    {
        var shareA = a + b > 0 ? a / (a + b) : .5;
        UIElement Side(double ratio, double value, bool leading)
        {
            var percent = Ui.Figure(MortgageFormat.Percent(ratio), 13, weight: FontWeights.Bold);
            var amount = Ui.Figure(MortgageFormat.Money(value, mortgage.Currency), 11, Theme.InkMuted, FontWeights.Medium);
            return leading ? Ui.Row(6, percent, amount) : Ui.Row(6, amount, percent);
        }
        return Ui.Column(8,
            Ui.Row(8, PartnerLabel(mortgage.NameA, MortgageStyle.PartnerA), Ui.Spacer(), PartnerLabel(mortgage.NameB, MortgageStyle.PartnerB, true)),
            Ui.Row(shareA is > 0 and < 1 ? 3 : 0,
                shareA > 0 ? Ui.Box(null, MortgageStyle.PartnerA, 5).Size(height: 10).Grow(shareA) : null,
                shareA < 1 ? Ui.Box(null, MortgageStyle.PartnerB, 5).Size(height: 10).Grow(1 - shareA) : null),
            Ui.Row(8, Side(shareA, a, true), Ui.Spacer(), Side(1 - shareA, b, false)));
    }

    public static Stack FigureList(params IEnumerable<FigureRow> rows) => Ui.Lined(rows.Select(row => Ui.Row(12,
        Ui.Column(1, Ui.Muted(row.Label, 12), row.Hint is null ? null : Ui.Label(row.Hint, 10, Theme.InkMuted.Fade(.85))).Grow(),
        Ui.Figure(row.Value, 13, row.Tint, row.Strong ? FontWeights.Bold : FontWeights.SemiBold)).Pad(0, 8)));

    /// <summary>A figure in a card of its own, with what it means underneath.</summary>
    public static Border Stat(string label, string value, string detail, Color? tint = null) => Ui.Card(Ui.Column(6,
        Ui.Shrinking(Ui.Section(label)), Ui.Shrinking(Ui.Figure(value, 26, tint, FontWeights.Bold)), Ui.Muted(detail, wrap: true)).Top());

    /// <summary>Picks a calendar month as a month and a year, within a range.</summary>
    public static UIElement MonthYearPicker(YearMonth selected, YearMonth first, YearMonth last, Action<YearMonth> pick)
    {
        var holder = new Decorator();
        void Build(YearMonth current)
        {
            void Set(YearMonth month)
            {
                var kept = month < first ? first : month > last ? last : month;
                Build(kept);
                pick(kept);
            }
            var months = Enumerable.Range(1, 12).Where(m => new YearMonth(current.Year, m) >= first && new YearMonth(current.Year, m) <= last).ToList();
            var monthBox = new ComboBox { ItemsSource = months.Select(m => CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(m)).ToList(), SelectedIndex = months.IndexOf(current.Month), MinWidth = 120, FontSize = 13 }.Named("Month");
            var years = Enumerable.Range(first.Year, last.Year - first.Year + 1).ToList();
            var yearBox = new ComboBox { ItemsSource = years, SelectedIndex = years.IndexOf(current.Year), MinWidth = 86, FontSize = 13 }.Named("Year");
            monthBox.SelectionChanged += (_, _) => { if (monthBox.SelectedIndex >= 0) Set(new YearMonth(current.Year, months[monthBox.SelectedIndex])); };
            yearBox.SelectionChanged += (_, _) => { if (yearBox.SelectedIndex >= 0) Set(new YearMonth(years[yearBox.SelectedIndex], current.Month)); };
            holder.Child = Ui.Row(6, monthBox, yearBox);
        }
        Build(selected);
        return holder;
    }
}
