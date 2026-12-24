using System.Text.RegularExpressions;

namespace Budget.Models;

public enum TransactionStatus { Booked, Pending }

/// <summary>
/// A single booked or pending entry on an account. PSD2 gives no stable
/// primary key across banks, so <see cref="DedupeKey"/> is derived from the
/// content of the entry and is what the store uniques on.
/// </summary>
public sealed partial record Transaction
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid AccountId { get; init; }
    public string? ExternalId { get; init; }
    public required string DedupeKey { get; init; }

    /// <summary>
    /// When the money actually moved, not when the bank filed it. Everything
    /// the user sees, groups and budgets by is this date.
    /// </summary>
    public required DateTime BookingDate { get; init; }
    public DateTime? ValueDate { get; init; }
    public required Money Amount { get; init; }
    public string? CounterpartyName { get; init; }
    public string? CounterpartyIban { get; init; }
    public string? RemittanceInfo { get; init; }
    public string? BankTransactionCode { get; init; }
    public TransactionStatus Status { get; init; }
    public Guid? CategoryId { get; init; }
    public bool IsCategoryManual { get; init; }
    public string? Note { get; init; }
    public DateTime ImportedAt { get; init; } = DateTime.Now;

    /// <summary>
    /// Hidden from the budget entirely. Kept in the ledger so a later sync
    /// does not import it again.
    /// </summary>
    public bool IsExcluded { get; init; }

    /// <summary>
    /// Set when this entry has been folded into another one, e.g. a payback
    /// against the dinner it repays. It then adjusts its parent's amount
    /// instead of counting on its own.
    /// </summary>
    public Guid? ParentId { get; init; }

    /// <summary>Best available human label, in the order a person would want to read it.</summary>
    public string DisplayName =>
        !string.IsNullOrEmpty(CounterpartyName) ? CounterpartyName
        : !string.IsNullOrEmpty(RemittanceInfo) ? RemittanceInfo
        : Amount.IsDebit ? "Payment" : "Deposit";

    /// <summary>
    /// Which entry a combined group is kept as. The largest amount wins,
    /// because that is the real event: the €40 dinner, not the €10 paybacks.
    /// An entry that already heads a group keeps doing so, and ties go to the
    /// earliest entry.
    /// </summary>
    public static Transaction? GroupParent(IReadOnlyCollection<Transaction> items, IReadOnlySet<Guid>? existingParents = null)
    {
        var heads = items.Where(t => existingParents?.Contains(t.Id) == true).ToList();
        IEnumerable<Transaction> pool = heads.Count == 0 ? items : heads;
        return pool.OrderByDescending(t => Math.Abs(t.Amount.MinorUnits)).ThenBy(t => t.BookingDate).FirstOrDefault();
    }

    /// <summary>
    /// Stable identity for an entry, used to avoid double-importing when a
    /// pending entry is delivered again as booked, or when date windows overlap.
    /// </summary>
    public static string MakeDedupeKey(
        string accountUid, string? externalId, DateTime bookingDate, long minorUnits,
        string currency, string? counterparty, string? remittance)
    {
        if (!string.IsNullOrEmpty(externalId)) return $"{accountUid}|id:{externalId}";
        var text = string.Join(" ", new[] { counterparty, remittance }.Where(s => s is not null)).ToLowerInvariant();
        text = Whitespace().Replace(text, " ").Trim();
        return $"{accountUid}|{Dates.UtcDay(bookingDate)}|{minorUnits}|{currency}|{text}";
    }

    [GeneratedRegex(@"\s+")]
    internal static partial Regex Whitespace();
}

public enum CategoryKind
{
    Expense,
    Income,
    /// <summary>Movements between the user's own accounts, left out of every total.</summary>
    Transfer
}

public sealed record Category
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; init; }
    public Guid? ParentId { get; init; }
    public CategoryKind Kind { get; init; } = CategoryKind.Expense;
    public string ColorHex { get; init; } = "#8E8E93";
    public string SymbolName { get; init; } = "tag";
    public int SortOrder { get; init; }
}

/// <summary>A monthly spending limit for one category, stored on the first day of the month.</summary>
public sealed record BudgetLine
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid CategoryId { get; init; }
    public required DateTime Month { get; init; }
    public required Money Limit { get; init; }
    /// <summary>Carries the unspent remainder into the next month, the way envelope budgeting works.</summary>
    public bool RollsOver { get; init; }
}

public enum RuleField { CounterpartyName, RemittanceInfo, CounterpartyIban, AnyText }
public enum RuleOperator { Contains, EqualTo, BeginsWith, Regex }

/// <summary>
/// Assigns a category to matching transactions during import. Rules never
/// overwrite a category the user set by hand.
/// </summary>
public sealed record CategoryRule
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid CategoryId { get; init; }
    public RuleField Field { get; init; } = RuleField.AnyText;
    public RuleOperator Op { get; init; } = RuleOperator.Contains;
    public required string Value { get; init; }
    public int Priority { get; init; }
    public bool IsEnabled { get; init; } = true;

    public bool Matches(Transaction t)
    {
        if (!IsEnabled || Value.Length == 0) return false;
        var subject = (Field switch
        {
            RuleField.CounterpartyName => t.CounterpartyName ?? "",
            RuleField.RemittanceInfo => t.RemittanceInfo ?? "",
            RuleField.CounterpartyIban => t.CounterpartyIban ?? "",
            _ => string.Join(" ", new[] { t.CounterpartyName, t.RemittanceInfo, t.CounterpartyIban }.Where(s => s is not null))
        }).ToLowerInvariant();
        var needle = Value.ToLowerInvariant();
        switch (Op)
        {
            case RuleOperator.Contains: return subject.Contains(needle, StringComparison.Ordinal);
            case RuleOperator.EqualTo: return subject == needle;
            case RuleOperator.BeginsWith: return subject.StartsWith(needle, StringComparison.Ordinal);
            default:
                try { return Regex.IsMatch(subject, Value, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)); }
                catch (Exception e) when (e is ArgumentException or RegexMatchTimeoutException) { return false; }
        }
    }
}

/// <summary>A payment account exposed by a bank over PSD2, plus the local metadata kept about it.</summary>
public sealed record BankAccount
{
    public Guid Id { get; init; } = Guid.NewGuid();
    /// <summary>Enable Banking's opaque identifier, used for every balance and transaction call.</summary>
    public required string Uid { get; init; }
    /// <summary>The budget this account belongs to. Its transactions go wherever it goes.</summary>
    public Guid? LedgerId { get; init; }
    /// <summary>Null for a manual account: cash, a wallet, anything keyed in by hand.</summary>
    public Guid? ConnectionId { get; init; }
    public required string Name { get; init; }
    public string? Iban { get; init; }
    public required string Currency { get; init; }
    public string? Product { get; init; }
    public string? CashAccountType { get; init; }
    public DateTime? LastSyncedAt { get; init; }
    public bool IsArchived { get; init; }
    public bool IsManual { get; init; }
    public Money? Balance { get; init; }
    public DateTime? BalanceUpdatedAt { get; init; }

    /// <summary>
    /// The full IBAN is rarely useful in a list, and having it on screen all
    /// the time is a needless shoulder-surfing risk.
    /// </summary>
    public string? MaskedIban =>
        IsManual ? null : Iban is { Length: > 4 } ? "•••• " + Iban[^4..] : Iban;

    public bool IsSyncable => !IsManual && ConnectionId is not null;
}

/// <summary>
/// One authorised link to a bank. It maps to exactly one Enable Banking
/// session, which expires and must be authorised again.
/// </summary>
public sealed record BankConnection
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string SessionId { get; init; }
    public required string AspspName { get; init; }
    public required string AspspCountry { get; init; }
    public string PsuType { get; init; } = "personal";
    public DateTime AuthorizedAt { get; init; } = DateTime.Now;
    public required DateTime ExpiresAt { get; init; }
    public string? LastError { get; init; }
    public Guid? LedgerId { get; init; }

    public bool IsExpired => ExpiresAt <= DateTime.Now;
    public int DaysUntilExpiry => (int)(ExpiresAt - DateTime.Now).TotalDays;

    /// <summary>Surfaced ahead of time so a renewal never arrives as a surprise with a gap in the data.</summary>
    public bool NeedsReauthSoon => DaysUntilExpiry <= 14;
}

/// <summary>
/// One self-contained budget with its own accounts, categories, plans and hide
/// rules. Called a budget everywhere in the UI; the code says ledger because
/// "budget" already means a monthly category limit here.
/// </summary>
public sealed record Ledger
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; init; }
    public string SymbolName { get; init; } = "person.fill";
    public string ColorHex { get; init; } = "#A837F7";
    public int SortOrder { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.Now;
}

/// <summary>
/// "Always hide this counterparty". Matches on IBAN when the bank supplied
/// one, since names drift while an account number does not; card payments
/// carry no IBAN, so those fall back to the name.
/// </summary>
public sealed record HideRule
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string? CounterpartyIban { get; init; }
    public string? CounterpartyName { get; init; }
    public required string Label { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.Now;

    /// <summary>The rule that would hide this and everything like it, or null when there is nothing stable to match on.</summary>
    public static HideRule? Matching(Transaction t)
    {
        if (NormalizedIban(t.CounterpartyIban) is { } iban) return new HideRule { CounterpartyIban = iban, Label = t.DisplayName };
        if (FoldedName(t.CounterpartyName) is { } name) return new HideRule { CounterpartyName = name, Label = t.DisplayName };
        return null;
    }

    public bool Matches(Transaction t) => Matches(t.CounterpartyName, t.CounterpartyIban);

    public bool Matches(string? name, string? iban)
    {
        if (CounterpartyIban is not null) return NormalizedIban(iban) == NormalizedIban(CounterpartyIban);
        if (CounterpartyName is not null) return FoldedName(name) == FoldedName(CounterpartyName);
        return false;
    }

    /// <summary>Banks disagree on spacing and case.</summary>
    public static string? NormalizedIban(string? raw)
    {
        if (raw is null) return null;
        var cleaned = new string(raw.ToUpperInvariant().Where(c => !char.IsWhiteSpace(c)).ToArray());
        return cleaned.Length == 0 ? null : cleaned;
    }

    public static string? FoldedName(string? raw)
    {
        if (raw is null) return null;
        var folded = Transaction.Whitespace().Replace(raw.ToLowerInvariant(), " ").Trim();
        return folded.Length == 0 ? null : folded;
    }
}

/// <summary>
/// When the app syncs by itself: as it opens, and as it comes back to the
/// front, unless something synced recently. PSD2 lets banks cap unattended
/// syncs at four per account a day; two hours apart keeps inside that.
/// </summary>
public static class SyncSchedule
{
    public static readonly TimeSpan AutomaticInterval = TimeSpan.FromHours(2);

    public static bool IsDue(DateTime? lastSynced, DateTime? lastAttempt, DateTime now)
    {
        var latest = lastSynced is { } a && lastAttempt is { } b ? (a > b ? a : b) : lastSynced ?? lastAttempt;
        return latest is null || now - latest >= AutomaticInterval;
    }
}

/// <summary>Which slice of a ring chart is under a point; the first slice starts at twelve o'clock, clockwise.</summary>
public static class RingHitTest
{
    public static int? Index(double x, double y, double width, double height, IReadOnlyList<double> values, double innerRatio, double slack = 4)
    {
        var total = values.Sum(v => Math.Max(v, 0));
        if (total <= 0 || width <= 0 || height <= 0) return null;
        var dx = x - width / 2;
        var dy = y - height / 2;
        var outer = Math.Min(width, height) / 2;
        var distance = Math.Sqrt(dx * dx + dy * dy);
        if (distance < outer * innerRatio || distance > outer + slack) return null;

        var angle = Math.Atan2(dx, -dy);
        if (angle < 0) angle += 2 * Math.PI;
        var target = angle / (2 * Math.PI) * total;
        var running = 0.0;
        for (var i = 0; i < values.Count; i++)
        {
            running += Math.Max(values[i], 0);
            if (target < running) return i;
        }
        return values.Count - 1;
    }
}
