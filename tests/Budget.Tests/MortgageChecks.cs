using System.Text.Json;
using System.Text.Json.Nodes;
using Budget.Models;
using static Budget.Tests.Harness;

namespace Budget.Tests;

internal static class MortgageChecks
{
    private static DateTime Noon(int year, int month, int day) => new(year, month, day, 12, 0, 0, DateTimeKind.Local);
    private static Money Euros(double amount) => Money.FromMajorUnits(amount, "EUR");

    private static Mortgage Plan(
        string start = "2024-01", int taxYear = 2026, double house = 450_000, double woz = 430_000, double a = 50_000, double b = 30_000,
        double rate = 4.0, MortgageKind kind = MortgageKind.Annuity, int term = 30, Dictionary<int, double>? extras = null,
        bool reinvest = false, int exitYear = 10, double sale = 520_000, double free = 10) => new()
    {
        StartMonth = YearMonth.Parse(start)!.Value, TaxYear = taxYear, HousePrice = Euros(house), WozValue = Euros(woz), NameA = "Me", NameB = "Partner",
        ContributionA = Euros(a), ContributionB = Euros(b), InterestRate = rate, Kind = kind, TermYears = term,
        PlannedExtras = (extras ?? []).ToDictionary(e => e.Key, e => Euros(e.Value)), ReinvestTaxBenefit = reinvest,
        ExitYear = exitYear, SalePrice = Euros(sale), PenaltyFreePercent = free, Currency = "EUR"
    };

    private static MortgageRepayment Paid(DateTime date, double amount, Payer payer) =>
        new() { MortgageId = Guid.Empty, Date = date, Amount = Euros(amount), Payer = payer };

    public static async Task Run()
    {
        await Section("Mortgage: matches the Mortgage Tracker", () =>
        {
            Equal(MortgageMath.Round(2.5), 3, "halves round up, as JavaScript rounds");
            Equal(MortgageMath.Round(-2.5), -2, "…negative halves too");
            Equal(MortgageMath.Round(0.49999999999999994), 0, "…and just under a half stays down");
            var r = MortgageMath.Project(Plan("2026-03", house: 520_000, woz: 465_000, a: 0, b: 150_000, rate: 4.15, sale: 560_000), [], Noon(2026, 2, 27));
            Equal(r.MortgageAmount, 370_000, "mortgage is the gap the deposits leave");
            Equal(r.GrossMonthlyPayment, 1_799, "monthly payment");
            Equal(r.Now.MonthlyA, 1_264, "…of which A pays");
            Equal(r.TaxBenefit, 5_111, "first year's tax benefit");
            Equal(r.EffectiveMonthlyPayment, 1_373, "effective monthly cost");
            Equal(r.PayoffMonth?.ToString(), "2056-02", "paid off at the end of the term");
            Equal(r.TotalInterestPaid, 277_490, "interest over the term");
            Equal(r.Selling?.ProceedsA, 63_666, "A's proceeds, split by equity");
            Equal(r.Selling?.NetReturnA, -87_998, "A's net return can be a loss");
        });

        await Section("Mortgage: 300 random plans give the Mac app's figures", () =>
        {
            // Made by the Mac app's own MortgageMath.swift; see docs/PORTING.md.
            var cases = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "mac-mortgage-figures.json")))!.AsArray();
            var today = Noon(2026, 9, 20);
            Equal(cases.Count, 300, "all plans read");
            for (var i = 0; i < cases.Count; i++)
            {
                var backup = MortgageBackup.Read(cases[i]!["backup"]!.ToJsonString(), Guid.NewGuid(), "EUR", DateTime.Now);
                var p = MortgageMath.Project(backup.Mortgage, backup.Repayments, today);
                var (q, x) = (p.Now, p.Selling!);
                double[] figures =
                [
                    p.MortgageAmount, p.RatioA, p.Eigenwoningforfait, p.TaxBenefit, p.GrossMonthlyPayment, p.EffectiveMonthlyPayment, p.TotalInterestPaid, p.TotalRepaid,
                    p.TotalPaidA, p.TotalPaidB, p.TotalContributionA, p.TotalContributionB, p.FinalOwnershipA, p.PayoffMonthIndex ?? -1, p.ActualExtraA, p.ActualExtraB,
                    q.MonthsElapsed, q.Balance, q.PrincipalRepaid, q.Progress, q.EquityA, q.EquityB, q.OwnershipA, q.CashA, q.CashB, q.AheadA, q.MonthlyPayment, q.MonthlyA, q.MonthlyB,
                    x.RemainingBalance, x.NetProceeds, x.CumulativeA, x.CumulativeB, x.EquityA, x.ProceedsA, x.ProceedsB, x.NetReturnA, x.NetReturnB,
                    p.Months.Count, p.Months.Sum(m => m.TaxRelief), p.Months.Sum(m => m.Extra),
                    .. p.Years.SelectMany(y => new[] { y.AnnualInterest, y.ExtraPayment, y.EndBalance, y.PaymentA, y.PaymentB })
                ];
                Match(figures, cases[i]!["figures"]!, $"plan {i}");
                Match([.. MortgageMath.Allowances(backup.Mortgage, p, today).SelectMany(a => new[] { a.Year, a.Limit, a.Logged, a.Planned })],
                    cases[i]!["allowances"]!, $"plan {i} allowances");
            }
        });

        await Section("Mortgage: tracking", () =>
        {
            var today = Noon(2026, 9, 20);
            var none = MortgageMath.Project(Plan(), [], today);
            Equal(none.Now.MonthsElapsed, 32, "position counts only finished months");
            Equal(none.Now.Balance, MortgageMath.Round(none.Months[31].EndBalance), "…and the balance after them");
            var past = MortgageMath.Project(Plan(extras: new() { [12] = 25_000 }), [], today);
            Equal(past.Now.Balance, none.Now.Balance, "a plan for a month gone by is ignored");
            var suppressed = MortgageMath.Project(Plan(extras: new() { [60] = 0 }, reinvest: true), [], today);
            Equal(suppressed.Months[59].Extra, 0, "an explicit zero keeps the refund out");
            var thisMonth = MortgageMath.Project(Plan(), [Paid(Noon(2026, 9, 10), 10_000, Payer.A)], today);
            Equal(thisMonth.Now.Balance, none.Now.Balance - 10_000, "this month's repayment comes off what is owed straight away");
            Equal(thisMonth.Now.EquityA, none.Now.EquityA + 10_000, "…and adds to the payer's equity");
            var plan = Plan(extras: new() { [37] = 30_000, [40] = 20_000 });
            var year = MortgageMath.Allowances(plan, MortgageMath.Project(plan, [], today), today).First(a => a.Year == 2027);
            Equal(year.Excess, 13_000, "the penalty-free allowance flags what goes over");
        });

        await Section("Mortgage: backups and storage", () => WithStore((store, ledger, _) =>
        {
            const string file = """
                {
                  "plan": {
                    "startMonth": "2026-03", "taxYear": 2026, "housePrice": 520000, "wozValue": 465000,
                    "nameA": "  Robin ", "nameB": "Sam", "contributionA": 0, "contributionB": 150000,
                    "interestRate": 4.15, "mortgageType": "annuity", "termYears": 30,
                    "plannedExtras": { "12": 5000, "24": 0, "999": 100, "x": 5 },
                    "reinvestTaxBenefit": true, "exitYear": 50, "salePrice": "560000"
                  },
                  "ledger": [
                    { "id": "0b6f1b8e-8b1f-4c3e-9d57-3f1a2b3c4d5e", "date": "2027-02-31", "amount": 1500.5, "payer": "a", "note": " Bonus " },
                    { "id": "not-a-uuid", "date": "2027-03-01", "amount": 750, "payer": "someone", "note": "" },
                    { "id": "zero", "date": "2027-03-01", "amount": 0, "payer": "b", "note": "" },
                    { "id": "bad-date", "date": "2027-3-1", "amount": 10, "payer": "b", "note": "" }
                  ]
                }
                """;
            var backup = MortgageBackup.Read(file, Guid.NewGuid(), "EUR", DateTime.Now);
            var m = backup.Mortgage;
            Equal(m.NameA, "Robin", "names trimmed");
            Equal(m.SalePrice.MinorUnits, 56_000_000, "numeric strings read as numbers");
            Equal(m.ExitYear, 30, "selling year clamped to the term");
            Same(m.PlannedExtras.Keys.Order(), [12, 24], "planned extras outside any term dropped");
            Equal(m.PlannedExtras[24].MinorUnits, 0, "an explicit zero kept");
            Equal(backup.Repayments.Count, 2, "repayments without an amount or a date skipped");
            Equal(new YearMonth(backup.Repayments[0].Date).ToString(), "2027-02", "a day past the month's end stays in its month");
            Equal(backup.Repayments[0].Note, "Bonus", "note trimmed");
            Equal(backup.Repayments[1].Payer, Payer.Split, "an unknown payer is split");
            Equal(MortgageBackup.Read(backup.Encoded(), m.Id, "EUR", m.CreatedAt).Encoded(), backup.Encoded(), "a written backup reads back the same");
            Refused(() => MortgageBackup.Read("[1, 2]", Guid.NewGuid(), "EUR", DateTime.Now), "a file without a plan is refused");
            Refused(() => MortgageBackup.Read("not json", Guid.NewGuid(), "EUR", DateTime.Now), "a file that is not JSON is refused");

            store.ReplaceMortgage(m, ledger, backup.Repayments);
            var other = new Ledger { Name = "Other" };
            store.CreateLedger(other);
            store.ReplaceMortgage(m with { Id = Guid.NewGuid() }, other.Id, backup.Repayments);
            Equal(store.MortgageRepayments(ledger).Count, 2, "one backup in two budgets: the first keeps its own");
            Equal(store.MortgageRepayments(other.Id).Count, 2, "…and so does the second");
            Equal(new MortgageBackup(store.Mortgages(ledger)[0], store.MortgageRepayments(ledger)).Encoded(), backup.Encoded(), "a stored plan comes back intact");
            store.DeleteMortgage(m.Id);
            Equal(store.MortgageRepayments(ledger).Count, 0, "deleting a mortgage takes its repayments with it");
        }));
    }

    private static void Match(double[] actual, JsonNode expected, string label)
    {
        var figures = expected.AsArray().Select(n => n!.GetValue<double>()).ToArray();
        var off = Enumerable.Range(0, Math.Min(actual.Length, figures.Length))
            .Where(i => Math.Abs(actual[i] - figures[i]) > Math.Max(1e-6, Math.Abs(figures[i]) * 1e-10)).ToList();
        Check(actual.Length == figures.Length && off.Count == 0,
            $"{label}: {actual.Length} of {figures.Length} figures, off at {string.Join(", ", off.Take(5).Select(i => $"[{i}] {actual[i]} vs {figures[i]}"))}");
    }
}
