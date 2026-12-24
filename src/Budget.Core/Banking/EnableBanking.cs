using System.Text.Json;
using System.Text.Json.Serialization;

namespace Budget.Banking;

/// <summary>
/// Wire types for the Enable Banking API. They mirror the API shape exactly and
/// are translated into the app's own models at the edge, so a change on their
/// side never ripples into the ledger.
/// </summary>
public static class EB
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    public sealed record AspspList(List<Aspsp>? Aspsps);

    /// <summary>A bank, in PSD2's vocabulary.</summary>
    public sealed record Aspsp(
        string Name, string Country, string? Logo = null, List<string>? PsuTypes = null,
        long? MaximumConsentValidity = null, bool? Beta = null, string? Bic = null)
    {
        /// <summary>Most banks cap consent at 180 days; that is the fallback when one does not say.</summary>
        [JsonIgnore] public TimeSpan ConsentValidity => TimeSpan.FromSeconds(MaximumConsentValidity ?? 180L * 24 * 60 * 60);
        [JsonIgnore] public bool SupportsPersonal => PsuTypes is null || PsuTypes.Contains("personal");
    }

    public sealed record AuthRequest(Access Access, AspspRef Aspsp, string State, string RedirectUrl, string PsuType);
    public sealed record Access(string? ValidUntil);
    public sealed record AspspRef(string Name, string Country);
    public sealed record AuthResponse(string? Url);
    public sealed record SessionRequest(string Code);
    public sealed record Session(string? SessionId, List<Account>? Accounts, Access? Access);

    public sealed record Account(
        string? Uid = null, AccountId? AccountId = null, string? Name = null, string? Product = null,
        string? Currency = null, string? CashAccountType = null)
    {
        /// <summary>Banks are inconsistent about which of these they fill in; this picks the most readable.</summary>
        [JsonIgnore]
        public string DisplayName =>
            !string.IsNullOrEmpty(Name) ? Name
            : !string.IsNullOrEmpty(Product) ? Product
            : AccountId?.Iban is { Length: > 4 } iban ? $"Account •••• {iban[^4..]}"
            : "Account";
    }

    public sealed record AccountId(string? Iban);
    public sealed record BalanceList(List<Balance>? Balances);
    public sealed record Balance(Amount? BalanceAmount, string? BalanceType);
    public sealed record Amount(string? Currency, [property: JsonPropertyName("amount")] string? Value);
    public sealed record TransactionPage(List<Transaction>? Transactions, string? ContinuationKey);

    public sealed record Transaction(
        string? EntryReference = null, string? TransactionId = null, Amount? TransactionAmount = null,
        Party? Creditor = null, AccountReference? CreditorAccount = null,
        Party? Debtor = null, AccountReference? DebtorAccount = null,
        string? BookingDate = null, string? ValueDate = null, string? TransactionDate = null,
        string? Status = null, string? CreditDebitIndicator = null, List<string>? RemittanceInformation = null,
        BankTransactionCode? BankTransactionCode = null);

    public sealed record Party(string? Name);
    public sealed record AccountReference(string? Iban);
    public sealed record BankTransactionCode(string? Description, string? Code);
    public sealed record ErrorResponse(string? Message, string? Error, JsonElement? Detail)
    {
        [JsonIgnore]
        public string? DisplayMessage =>
            Message ?? (Detail is { ValueKind: JsonValueKind.String } detail ? detail.GetString() : null) ?? Error;
    }
}
