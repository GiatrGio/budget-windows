namespace Budget.Models;

public enum MortgageKind
{
    /// <summary>The same payment every month; the interest in it shrinks as the principal grows.</summary>
    Annuity,
    /// <summary>The same principal every month plus that month's interest, so the payment falls over time.</summary>
    Linear
}

/// <summary>Who a repayment came from. Split divides it by the payment ratio, as every monthly payment is.</summary>
public enum Payer { A, B, Split }

/// <summary>
/// A house two people own half each, and the mortgage on it. Each owes half
/// the purchase price and the mortgage covers the gap between what each put
/// down and that half, so whoever put down less carries a larger share of
/// every payment and the two meet at 50/50 by the end of the term.
///
/// The fields mirror the Mortgage Tracker's plan one for one, so its backups
/// come across unchanged.
/// </summary>
public sealed record Mortgage
{
    public Guid Id { get; init; } = Guid.NewGuid();
    /// <summary>Month 1 of loan year 1.</summary>
    public required YearMonth StartMonth { get; init; }
    /// <summary>The year whose eigenwoningforfait and deduction rates apply.</summary>
    public int TaxYear { get; init; } = MortgageMath.LatestTaxYear;
    public required Money HousePrice { get; init; }
    public required Money WozValue { get; init; }
    public required string NameA { get; init; }
    public required string NameB { get; init; }
    public required Money ContributionA { get; init; }
    public required Money ContributionB { get; init; }
    /// <summary>Yearly, in percent: 3.79 is 3.79%.</summary>
    public required double InterestRate { get; init; }
    public MortgageKind Kind { get; init; } = MortgageKind.Annuity;
    public int TermYears { get; init; } = 30;
    /// <summary>
    /// Extra repayments intended for months that have not happened yet, keyed
    /// by 1-based loan month. An explicit zero keeps the reinvested tax refund
    /// out of that month.
    /// </summary>
    public IReadOnlyDictionary<int, Money> PlannedExtras { get; init; } = new Dictionary<int, Money>();
    public bool ReinvestTaxBenefit { get; init; }
    public int ExitYear { get; init; } = 10;
    public required Money SalePrice { get; init; }
    /// <summary>What can be repaid early each calendar year without a penalty, as a percentage of the amount borrowed. Zero turns the check off.</summary>
    public double PenaltyFreePercent { get; init; } = 10;
    public required string Currency { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.Now;

    public string NameOf(Payer payer) => payer switch { Payer.A => NameA, Payer.B => NameB, _ => "Both" };
    public YearMonth EndMonth => StartMonth.Adding(TermYears * 12 - 1);
    public YearMonth MonthOfLoanMonth(int loanMonth) => StartMonth.Adding(loanMonth - 1);
    public int LoanMonthOf(YearMonth month) => month - StartMonth + 1;
}

/// <summary>Money put into the mortgage on top of the monthly payment, on the day it went in.</summary>
public sealed record MortgageRepayment
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid MortgageId { get; init; }
    public required DateTime Date { get; init; }
    public required Money Amount { get; init; }
    public required Payer Payer { get; init; }
    public string? Note { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.Now;
}
