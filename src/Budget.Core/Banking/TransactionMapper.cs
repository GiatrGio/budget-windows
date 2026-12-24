using System.Globalization;
using Budget.Models;

namespace Budget.Banking;

/// <summary>
/// Translates Enable Banking's wire transactions into ledger entries.
///
/// The subtle part is the sign. Most banks report an unsigned magnitude and
/// carry the direction in credit_debit_indicator, but a few return an already
/// signed amount and no indicator. Getting this wrong silently inverts a whole
/// account, so both shapes are handled explicitly.
/// </summary>
public static class TransactionMapper
{
    /// <summary>Null when the entry has no usable amount or date.</summary>
    public static Transaction? Map(EB.Transaction wire, Guid accountId, string accountUid)
    {
        if (wire.TransactionAmount is not { Value: { } value, Currency: { } currency }) return null;
        if (Money.ParseDecimal(value, currency) is not { } parsed) return null;

        // Two dates for two jobs. The filed date is when the bank booked the
        // entry; it is stable across syncs, so identity is built from it and
        // nothing else is.
        if ((ParseDate(wire.BookingDate) ?? ParseDate(wire.ValueDate) ?? ParseDate(wire.TransactionDate)) is not { } filed) return null;
        // The effective date is when the money moved, the only one a person
        // recognises: weekend card payments are filed on the next business day.
        var effective = ParseDate(wire.TransactionDate) ?? filed;

        var amount = ApplySign(parsed, wire.CreditDebitIndicator);

        // For a debit the counterparty is the creditor; for a credit it is the
        // debtor. The other side covers banks that only ever fill in one.
        var name = amount.IsDebit ? wire.Creditor?.Name ?? wire.Debtor?.Name : wire.Debtor?.Name ?? wire.Creditor?.Name;
        var iban = amount.IsDebit
            ? wire.CreditorAccount?.Iban ?? wire.DebtorAccount?.Iban
            : wire.DebtorAccount?.Iban ?? wire.CreditorAccount?.Iban;
        var remittance = wire.RemittanceInformation is { } lines
            ? string.Join(" ", lines.Where(l => l is not null).Select(l => l.Trim()).Where(l => l.Length > 0))
            : null;
        var externalId = new[] { wire.EntryReference, wire.TransactionId }.FirstOrDefault(s => !string.IsNullOrEmpty(s));

        return new Transaction
        {
            AccountId = accountId,
            ExternalId = externalId,
            DedupeKey = Transaction.MakeDedupeKey(accountUid, externalId, filed, amount.MinorUnits, amount.Currency, name, remittance),
            BookingDate = effective,
            ValueDate = ParseDate(wire.ValueDate),
            Amount = amount,
            CounterpartyName = name?.Trim(),
            CounterpartyIban = iban,
            RemittanceInfo = string.IsNullOrEmpty(remittance) ? null : remittance,
            BankTransactionCode = wire.BankTransactionCode?.Description ?? wire.BankTransactionCode?.Code,
            Status = ParseStatus(wire.Status)
        };
    }

    /// <summary>With no indicator, the sign already on the amount is trusted rather than guessed at.</summary>
    private static Money ApplySign(Money amount, string? indicator)
    {
        var magnitude = Math.Abs(amount.MinorUnits);
        return indicator?.ToUpperInvariant() switch
        {
            "DBIT" or "DEBIT" => new Money(-magnitude, amount.Currency),
            "CRDT" or "CREDIT" => new Money(magnitude, amount.Currency),
            _ => amount
        };
    }

    /// <summary>ISO 20022 uses BOOK and PDNG; some banks spell the words out.</summary>
    private static TransactionStatus ParseStatus(string? raw) =>
        raw?.ToUpperInvariant() is { } status && (status.StartsWith("PDNG") || status.StartsWith("PEND"))
            ? TransactionStatus.Pending
            : TransactionStatus.Booked;

    /// <summary>Accepts both the plain day and full timestamps, since banks are not consistent about which they send.</summary>
    public static DateTime? ParseDate(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        var day = raw.Length > 10 ? raw[..10] : raw;
        return DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed.ToLocalTime()
            : Dates.ParseRfc3339(raw);
    }
}
