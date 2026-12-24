namespace Budget.Models;

/// <summary>
/// Month-by-month projection of a shared mortgage, tracked against the
/// repayments actually made.
///
/// This is the Mortgage Tracker's engine, by way of the Mac app's
/// MortgageMath.swift, ported line for line: the same order of operations and
/// the same rounding, JavaScript's Math.round included. All three must give
/// the same numbers for the same plan, so do not tidy the arithmetic here
/// without checking it against the original.
/// </summary>
public static class MortgageMath
{
    // Tax

    public sealed record TaxRates(
        double EigenwoningforfaitRate, double EigenwoningforfaitThreshold,
        double EigenwoningforfaitHighRate, double MaxDeductionRate);

    public const int LatestTaxYear = 2026;

    private static readonly Dictionary<int, TaxRates> RatesByYear = new()
    {
        [2024] = new(0.0035, 1_200_000, 0.0235, 0.3693),
        [2025] = new(0.0035, 1_200_000, 0.0235, 0.3748),
        [2026] = new(0.0035, 1_350_000, 0.0235, 0.3756)
    };

    /// <summary>Newest first, for pickers.</summary>
    public static IReadOnlyList<int> TaxYears { get; } = RatesByYear.Keys.OrderByDescending(y => y).ToList();

    public static TaxRates RatesFor(int year) => RatesByYear.GetValueOrDefault(year, RatesByYear[LatestTaxYear]);

    /// <summary>The notional income from owning your home that the deduction is reduced by.</summary>
    public static double Eigenwoningforfait(double wozValue, TaxRates rates)
    {
        if (wozValue <= rates.EigenwoningforfaitThreshold) return Round(wozValue * rates.EigenwoningforfaitRate);
        var basis = Round(rates.EigenwoningforfaitThreshold * rates.EigenwoningforfaitRate);
        var excess = Round((wozValue - rates.EigenwoningforfaitThreshold) * rates.EigenwoningforfaitHighRate);
        return basis + excess;
    }

    // Arithmetic

    /// <summary>JavaScript's Math.round: halves go towards positive infinity, so −2.5 becomes −2.</summary>
    public static double Round(double value)
    {
        var floor = Math.Floor(value);
        return value - floor >= 0.5 ? floor + 1 : floor;
    }

    /// <summary>
    /// A balance below half a cent is dust from floating-point arithmetic, not
    /// debt. Without this the mortgage never registers as paid off.
    /// </summary>
    private static double Settle(double balance) => balance < 0.005 ? 0 : balance;

    public static double AnnuityPayment(double principal, double monthlyRate, int months)
    {
        if (monthlyRate == 0) return principal / months;
        var growth = Math.Pow(1 + monthlyRate, months);
        return principal * monthlyRate * growth / (growth - 1);
    }

    // Results

    public sealed record Month
    {
        /// <summary>0-based from the start month.</summary>
        public required int Index { get; init; }
        public required YearMonth When { get; init; }
        public required int LoanYear { get; init; }
        public required double StartBalance { get; init; }
        public required double Interest { get; init; }
        /// <summary>Scheduled principal, extras not included.</summary>
        public required double Principal { get; init; }
        /// <summary>Scheduled payment, extras not included.</summary>
        public required double Payment { get; init; }
        /// <summary>Everything repaid on top of the payment this month.</summary>
        public required double Extra { get; init; }
        public required double LoggedExtra { get; init; }
        public required double PlannedExtra { get; init; }
        public required double LoggedA { get; init; }
        public required double LoggedB { get; init; }
        public required double EndBalance { get; init; }
        public required double PaymentA { get; init; }
        public required double PaymentB { get; init; }
        /// <summary>This loan year's tax refund spread over twelve.</summary>
        public double TaxRelief { get; internal set; }
        public required bool ExtraIsActual { get; init; }
        public required double CumPrincipalA { get; init; }
        public required double CumPrincipalB { get; init; }
        /// <summary>Cash out of pocket so far, interest included.</summary>
        public required double CumCashA { get; init; }
        public required double CumCashB { get; init; }
        /// <summary>1-based, the way planned extras are keyed.</summary>
        public int LoanMonth => Index + 1;
    }

    /// <summary>One loan year, rounded to whole units the way the original rounds it.</summary>
    public sealed record Year(
        int Number, double StartBalance, double AnnualInterest, double AnnualRepayment, double ExtraPayment,
        bool ExtraIsActual, double EndBalance, double Eigenwoningforfait, double NetDeduction, double TaxBenefit,
        double PaymentA, double PaymentB);

    /// <summary>
    /// Where the two of you stand now: the months already behind you, plus
    /// whatever has been repaid early in the month still in progress. Money
    /// that has gone in counts from the day it went in; the month's scheduled
    /// payment counts once the month is over.
    /// </summary>
    public sealed record Position(
        int MonthsElapsed, double Balance, double PrincipalRepaid, double Progress,
        double EquityA, double EquityB, double OwnershipA, double OwnershipB,
        double CashA, double CashB, double AheadA,
        double MonthlyPayment, double MonthlyA, double MonthlyB);

    /// <summary>Selling at the end of a loan year. Proceeds split by equity, not by cash paid.</summary>
    public sealed record Exit(
        int ExitYear, double SalePrice, double RemainingBalance, double NetProceeds,
        double CumulativeA, double CumulativeB, double EquityA, double EquityB, double ShareA, double ShareB,
        double ProceedsA, double ProceedsB, double NetReturnA, double NetReturnB);

    public sealed record Projection
    {
        public required double MortgageAmount { get; init; }
        public required double TotalInitialContributions { get; init; }
        public required double RatioA { get; init; }
        public required double RatioB { get; init; }
        public required double Eigenwoningforfait { get; init; }
        public required double AnnualInterest { get; init; }
        public required double NetDeduction { get; init; }
        public required double TaxBenefit { get; init; }
        public required double MaxDeductionRate { get; init; }
        public required double GrossMonthlyPayment { get; init; }
        public required double EffectiveMonthlyPayment { get; init; }
        public required double MonthlySavings { get; init; }
        public required IReadOnlyList<Month> Months { get; init; }
        public required IReadOnlyList<Year> Years { get; init; }
        public required double TotalInterestPaid { get; init; }
        public required double TotalRepaid { get; init; }
        public required double TotalPaidA { get; init; }
        public required double TotalPaidB { get; init; }
        public required double TotalContributionA { get; init; }
        public required double TotalContributionB { get; init; }
        public required double FinalOwnershipA { get; init; }
        public required double FinalOwnershipB { get; init; }
        /// <summary>The month index the balance reaches zero in; null if it never does within the term.</summary>
        public required int? PayoffMonthIndex { get; init; }
        public required YearMonth? PayoffMonth { get; init; }
        public required Position Now { get; init; }
        public required Exit? Selling { get; init; }
        public required double ActualExtraA { get; init; }
        public required double ActualExtraB { get; init; }
        public required double ActualExtraTotal { get; init; }
    }

    // Projection

    public static Projection Project(Mortgage mortgage, IEnumerable<MortgageRepayment> repayments, DateTime? now = null)
    {
        var today = now ?? DateTime.Now;
        var rates = RatesFor(mortgage.TaxYear);
        var maxDeductionRate = rates.MaxDeductionRate;

        var housePrice = Math.Max(0, mortgage.HousePrice.MajorUnits);
        var contributionA = Math.Max(0, mortgage.ContributionA.MajorUnits);
        var contributionB = Math.Max(0, mortgage.ContributionB.MajorUnits);
        var totalInitialContributions = contributionA + contributionB;
        var mortgageAmount = Math.Max(0, housePrice - totalInitialContributions);

        var termYears = Math.Max(1, mortgage.TermYears == 0 ? 30 : mortgage.TermYears);
        var annualRate = Math.Max(0, mortgage.InterestRate) / 100;
        var monthlyRate = annualRate / 12;
        var totalMonths = termYears * 12;
        var wozValue = Math.Max(0, mortgage.WozValue.MajorUnits);

        // Payment ratio: each partner owes housePrice/2; the mortgage funds the gap.
        var ratioA = 0.5;
        var ratioB = 0.5;
        {
            var target = housePrice / 2;
            var gapA = Math.Max(0, target - contributionA);
            var gapB = Math.Max(0, target - contributionB);
            var totalGap = gapA + gapB;
            if (totalGap > 0)
            {
                ratioA = gapA / totalGap;
                ratioB = gapB / totalGap;
            }
        }

        var forfait = Eigenwoningforfait(wozValue, rates);
        var baseMonthlyAnnuity = mortgage.Kind == MortgageKind.Annuity
            ? AnnuityPayment(mortgageAmount, monthlyRate, totalMonths)
            : 0;
        var linearMonthlyPrincipal = mortgageAmount / totalMonths;

        var logged = GroupByMonth(repayments, mortgage.StartMonth, totalMonths);
        var currentIndex = Math.Max(0, new YearMonth(today) - mortgage.StartMonth);

        var months = new List<Month>(totalMonths);
        var years = new List<Year>();

        var balance = mortgageAmount;
        double cumPrincipalA = 0, cumPrincipalB = 0, cumCashA = 0, cumCashB = 0;
        double totalInterestPaid = 0, totalRepaid = 0, actualExtraA = 0, actualExtraB = 0;
        int? payoffMonthIndex = mortgageAmount <= 0 ? 0 : null;

        for (var year = 1; year <= termYears; year++)
        {
            var yearStartBalance = balance;
            var yearFirstMonthIndex = months.Count;
            double yearInterest = 0, yearRepayment = 0, yearExtra = 0, yearExtraFromLedger = 0, yearPaymentA = 0, yearPaymentB = 0;

            for (var m = 0; m < 12; m++)
            {
                var index = (year - 1) * 12 + m;
                if (balance <= 0) break;

                var startBalance = balance;
                var interest = balance * monthlyRate;
                var scheduled = mortgage.Kind == MortgageKind.Annuity
                    ? Math.Min(baseMonthlyAnnuity, balance + interest)
                    : Math.Min(linearMonthlyPrincipal + interest, balance + interest);
                var principal = scheduled - interest;

                balance = Settle(Math.Max(0, balance - principal));
                yearInterest += interest;
                yearRepayment += principal;

                var monthPaymentA = scheduled * ratioA;
                var monthPaymentB = scheduled * ratioB;
                cumPrincipalA += principal * ratioA;
                cumPrincipalB += principal * ratioB;
                cumCashA += scheduled * ratioA;
                cumCashB += scheduled * ratioB;

                // Real repayments, in the month they happened.
                double monthExtra = 0, monthLogged = 0, monthLoggedA = 0, monthLoggedB = 0, monthPlanned = 0;
                var monthExtraIsActual = false;
                if (balance > 0 && logged.TryGetValue(index, out var bucket))
                {
                    var requested = bucket.A + bucket.B + bucket.Split;
                    var applied = Math.Min(requested, balance);
                    if (applied > 0)
                    {
                        var scale = applied / requested;
                        var toA = bucket.A * scale + bucket.Split * scale * ratioA;
                        var toB = bucket.B * scale + bucket.Split * scale * ratioB;
                        balance = Settle(balance - applied);
                        monthExtra += applied;
                        monthLogged = applied;
                        monthLoggedA = toA;
                        monthLoggedB = toB;
                        monthExtraIsActual = true;
                        yearExtraFromLedger += applied;
                        cumPrincipalA += toA;
                        cumPrincipalB += toB;
                        cumCashA += toA;
                        cumCashB += toB;
                        monthPaymentA += toA;
                        monthPaymentB += toB;
                        actualExtraA += toA;
                        actualExtraB += toB;
                    }
                }

                // Planned extras, for months that have not finished yet. A month
                // already lived through takes its extras from what was logged.
                if (index >= currentIndex && balance > 0)
                {
                    var requested = 0.0;
                    if (mortgage.PlannedExtras.TryGetValue(index + 1, out var plannedAmount))
                    {
                        requested = Math.Max(0, plannedAmount.MajorUnits);
                    }
                    else if (mortgage.ReinvestTaxBenefit && m == 11)
                    {
                        // The Dutch refund arrives once a year, so it only lands on year ends.
                        var netDeductionSoFar = Math.Max(0, yearInterest - forfait);
                        requested = Math.Max(0, Round(netDeductionSoFar * maxDeductionRate));
                    }
                    var applied = Math.Min(requested, balance);
                    if (applied > 0)
                    {
                        balance = Settle(balance - applied);
                        monthExtra += applied;
                        monthPlanned = applied;
                        cumPrincipalA += applied * ratioA;
                        cumPrincipalB += applied * ratioB;
                        cumCashA += applied * ratioA;
                        cumCashB += applied * ratioB;
                        monthPaymentA += applied * ratioA;
                        monthPaymentB += applied * ratioB;
                    }
                }

                yearExtra += monthExtra;
                yearPaymentA += monthPaymentA;
                yearPaymentB += monthPaymentB;
                totalInterestPaid += interest;
                totalRepaid += principal + monthExtra;

                months.Add(new Month
                {
                    Index = index,
                    When = mortgage.StartMonth.Adding(index),
                    LoanYear = year,
                    StartBalance = startBalance,
                    Interest = interest,
                    Principal = principal,
                    Payment = scheduled,
                    Extra = monthExtra,
                    LoggedExtra = monthLogged,
                    PlannedExtra = monthPlanned,
                    LoggedA = monthLoggedA,
                    LoggedB = monthLoggedB,
                    EndBalance = balance,
                    PaymentA = monthPaymentA,
                    PaymentB = monthPaymentB,
                    ExtraIsActual = monthExtraIsActual,
                    CumPrincipalA = cumPrincipalA,
                    CumPrincipalB = cumPrincipalB,
                    CumCashA = cumCashA,
                    CumCashB = cumCashB
                });

                if (balance <= 0 && payoffMonthIndex is null) payoffMonthIndex = index;
            }

            var yearNetDeduction = Math.Max(0, yearInterest - forfait);
            var yearTaxBenefit = Round(yearNetDeduction * maxDeductionRate);

            // The refund is an annual figure; show it per month the way the Overview does.
            var perMonth = yearTaxBenefit / 12;
            for (var i = yearFirstMonthIndex; i < months.Count; i++) months[i].TaxRelief = perMonth;

            years.Add(new Year(
                year, Round(yearStartBalance), Round(yearInterest), Round(yearRepayment), Round(yearExtra),
                yearExtraFromLedger > 0, Round(balance), forfait, Round(yearNetDeduction), yearTaxBenefit,
                Round(yearPaymentA), Round(yearPaymentB)));

            if (balance <= 0) break;
        }

        var firstYear = years.FirstOrDefault();
        var taxBenefit = firstYear?.TaxBenefit ?? 0;
        var grossMonthlyPayment = 0.0;
        if (mortgageAmount > 0)
        {
            grossMonthlyPayment = mortgage.Kind == MortgageKind.Annuity
                ? Round(baseMonthlyAnnuity)
                : Round(linearMonthlyPrincipal + mortgageAmount * monthlyRate);
        }
        var monthlyTaxBenefit = Round(taxBenefit / 12);

        var finalEquityA = contributionA + cumPrincipalA;
        var finalEquityB = contributionB + cumPrincipalB;
        var finalEquityTotal = finalEquityA + finalEquityB;

        return new Projection
        {
            MortgageAmount = Round(mortgageAmount),
            TotalInitialContributions = Round(totalInitialContributions),
            RatioA = ratioA,
            RatioB = ratioB,
            Eigenwoningforfait = forfait,
            AnnualInterest = firstYear?.AnnualInterest ?? 0,
            NetDeduction = firstYear?.NetDeduction ?? 0,
            TaxBenefit = taxBenefit,
            MaxDeductionRate = maxDeductionRate,
            GrossMonthlyPayment = grossMonthlyPayment,
            EffectiveMonthlyPayment = grossMonthlyPayment - monthlyTaxBenefit,
            MonthlySavings = monthlyTaxBenefit,
            Months = months,
            Years = years,
            TotalInterestPaid = Round(totalInterestPaid),
            TotalRepaid = Round(totalRepaid),
            TotalPaidA = Round(cumCashA),
            TotalPaidB = Round(cumCashB),
            TotalContributionA = Round(contributionA + cumCashA),
            TotalContributionB = Round(contributionB + cumCashB),
            FinalOwnershipA = finalEquityTotal > 0 ? finalEquityA / finalEquityTotal : 0.5,
            FinalOwnershipB = finalEquityTotal > 0 ? finalEquityB / finalEquityTotal : 0.5,
            PayoffMonthIndex = payoffMonthIndex,
            PayoffMonth = payoffMonthIndex is { } p ? mortgage.StartMonth.Adding(p) : null,
            Now = CurrentPosition(months, currentIndex, mortgageAmount, contributionA, contributionB, ratioA, ratioB),
            Selling = ExitScenario(mortgage, months, years, contributionA, contributionB),
            ActualExtraA = Round(actualExtraA),
            ActualExtraB = Round(actualExtraB),
            ActualExtraTotal = Round(actualExtraA + actualExtraB)
        };
    }

    /// <summary>The same mortgage with every extra repayment taken out: what the extras are measured against.</summary>
    public static Projection Baseline(Mortgage mortgage, DateTime? now = null) =>
        Project(mortgage with { PlannedExtras = new Dictionary<int, Money>(), ReinvestTaxBenefit = false }, [], now);

    private sealed class Logged { public double A, B, Split; }

    private static Dictionary<int, Logged> GroupByMonth(IEnumerable<MortgageRepayment> repayments, YearMonth start, int totalMonths)
    {
        var byMonth = new Dictionary<int, Logged>();
        foreach (var repayment in repayments.OrderBy(r => r.Date).ThenBy(r => r.CreatedAt))
        {
            var amount = Math.Max(0, repayment.Amount.MajorUnits);
            if (amount <= 0) continue;
            // Repayments dated outside the term are clamped in rather than
            // dropped, so nothing logged silently disappears from the totals.
            var index = Math.Min(Math.Max(new YearMonth(repayment.Date) - start, 0), Math.Max(0, totalMonths - 1));
            if (!byMonth.TryGetValue(index, out var bucket)) byMonth[index] = bucket = new Logged();
            switch (repayment.Payer)
            {
                case Payer.A: bucket.A += amount; break;
                case Payer.B: bucket.B += amount; break;
                default: bucket.Split += amount; break;
            }
        }
        return byMonth;
    }

    private static Position CurrentPosition(
        List<Month> months, int currentIndex, double mortgageAmount,
        double contributionA, double contributionB, double ratioA, double ratioB)
    {
        var monthsElapsed = Math.Min(currentIndex, months.Count);
        var last = monthsElapsed > 0 ? months[monthsElapsed - 1] : null;

        // Repaid early in the month still in progress: it has gone in, so it counts now.
        var inProgress = monthsElapsed < months.Count ? months[monthsElapsed] : null;
        var loggedA = inProgress?.LoggedA ?? 0;
        var loggedB = inProgress?.LoggedB ?? 0;

        var balance = Math.Max(0, (last?.EndBalance ?? mortgageAmount) - loggedA - loggedB);
        var principalRepaid = mortgageAmount - balance;
        var equityA = contributionA + (last?.CumPrincipalA ?? 0) + loggedA;
        var equityB = contributionB + (last?.CumPrincipalB ?? 0) + loggedB;
        var equityTotal = equityA + equityB;

        // The month in progress, or the last one if the term is over.
        var active = months.Count == 0 ? null : months[Math.Min(monthsElapsed, months.Count - 1)];
        var monthlyPayment = balance > 0 ? active?.Payment ?? 0 : 0;

        return new Position(
            monthsElapsed, Round(balance), Round(principalRepaid),
            mortgageAmount > 0 ? principalRepaid / mortgageAmount : 1,
            Round(equityA), Round(equityB),
            equityTotal > 0 ? equityA / equityTotal : 0.5,
            equityTotal > 0 ? equityB / equityTotal : 0.5,
            Round((last?.CumCashA ?? 0) + loggedA),
            Round((last?.CumCashB ?? 0) + loggedB),
            Round(equityA - equityTotal / 2),
            Round(monthlyPayment), Round(monthlyPayment * ratioA), Round(monthlyPayment * ratioB));
    }

    private static Exit? ExitScenario(Mortgage mortgage, List<Month> months, List<Year> years, double contributionA, double contributionB)
    {
        if (mortgage.ExitYear < 1) return null;
        var exitYear = Math.Min(mortgage.ExitYear, Math.Max(1, years.Count));
        // When the deposits already covered the house there are no months to
        // walk, and the position is simply what each of them put in.
        var monthIndex = Math.Min(exitYear * 12, months.Count) - 1;
        var point = monthIndex >= 0 ? months[monthIndex] : null;

        var remainingBalance = point?.EndBalance ?? 0;
        var equityA = contributionA + (point?.CumPrincipalA ?? 0);
        var equityB = contributionB + (point?.CumPrincipalB ?? 0);
        var totalEquity = equityA + equityB;
        var shareA = totalEquity > 0 ? equityA / totalEquity : 0.5;
        var shareB = totalEquity > 0 ? equityB / totalEquity : 0.5;

        var salePrice = Math.Max(0, mortgage.SalePrice.MajorUnits);
        var netProceeds = salePrice - remainingBalance;
        var proceedsA = netProceeds * shareA;
        var proceedsB = netProceeds * shareB;
        var cumulativeA = contributionA + (point?.CumCashA ?? 0);
        var cumulativeB = contributionB + (point?.CumCashB ?? 0);

        return new Exit(
            exitYear, Round(salePrice), Round(remainingBalance), Round(netProceeds),
            Round(cumulativeA), Round(cumulativeB), Round(equityA), Round(equityB), shareA, shareB,
            Round(proceedsA), Round(proceedsB), Round(proceedsA - cumulativeA), Round(proceedsB - cumulativeB));
    }

    // Beyond the tracker

    /// <summary>Early repayment against what the lender allows without a penalty, in one calendar year.</summary>
    public sealed record Allowance(int Year, double Limit, double Logged, double Planned)
    {
        public double Used => Logged + Planned;
        public double Remaining => Math.Max(0, Limit - Used);
        public double Excess => Math.Max(0, Used - Limit);
    }

    /// <summary>
    /// Each calendar year with any early repayment in it. Empty when the check
    /// is off. The current year is always in it, so there is something to show
    /// before anything is repaid.
    /// </summary>
    public static List<Allowance> Allowances(Mortgage mortgage, Projection projection, DateTime? now = null)
    {
        if (mortgage.PenaltyFreePercent <= 0 || projection.MortgageAmount <= 0) return [];
        var limit = projection.MortgageAmount * mortgage.PenaltyFreePercent / 100;
        var byYear = new SortedDictionary<int, Allowance>();
        var thisYear = (now ?? DateTime.Now).Year;
        if (thisYear >= mortgage.StartMonth.Year && thisYear <= mortgage.EndMonth.Year)
            byYear[thisYear] = new Allowance(thisYear, limit, 0, 0);
        foreach (var month in projection.Months.Where(m => m.Extra > 0))
        {
            var entry = byYear.GetValueOrDefault(month.When.Year) ?? new Allowance(month.When.Year, limit, 0, 0);
            byYear[month.When.Year] = entry with
            {
                Logged = entry.Logged + month.LoggedExtra,
                Planned = entry.Planned + month.PlannedExtra
            };
        }
        return byYear.Values.ToList();
    }
}
