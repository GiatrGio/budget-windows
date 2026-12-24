using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Budget.Models;

public enum MerchantMatch
{
    /// <summary>The same name once the noise is gone.</summary>
    Same,
    /// <summary>One name is the other with more words after it. Probably the same place; worth asking.</summary>
    Similar
}

/// <summary>
/// Works out which transactions are "the same place", so that filing one in a
/// category can offer to file the rest too. Bank descriptions are noisy:
/// "BEA, Apple Pay Albert Heijn 1002,PAS001 NR:AB123456, 19.09.26/13:00 ZWOLLE"
/// and a plain "Albert Heijn" have to come out as one name.
/// </summary>
public static partial class MerchantName
{
    /// <summary>The merchant as a person would write it: "Albert Heijn 2204".</summary>
    public static string Display(Transaction t) => Named(t.CounterpartyName, t.RemittanceInfo) ?? t.DisplayName;

    /// <summary>
    /// The place an entry names, or null when the bank sent nothing to go on.
    /// Two entries that both fall back to "Payment" are not the same shop.
    /// </summary>
    public static string? Named(string? counterpartyName, string? remittanceInfo)
    {
        var name = counterpartyName?.Trim();
        if (!string.IsNullOrEmpty(name)) return name;
        var text = remittanceInfo?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        return CardPaymentMerchant(text) ?? text;
    }

    public static string? Key(Transaction t) => Key(t.CounterpartyName, t.RemittanceInfo);

    public static string? Key(string? counterpartyName, string? remittanceInfo) =>
        Named(counterpartyName, remittanceInfo) is { } name ? Fold(name) : null;

    public static MerchantMatch? Match(string a, string b)
    {
        if (a == b) return MerchantMatch.Same;
        var (shorter, longer) = a.Length <= b.Length ? (a, b) : (b, a);
        // Whole words only, and not for very short names: "ah" would claim
        // everything from "ah to go" to "ah pizza".
        return shorter.Length >= 4 && longer.StartsWith(shorter + " ", StringComparison.Ordinal) ? MerchantMatch.Similar : null;
    }

    /// <summary>
    /// Case, accents and punctuation go, and so do words that are only digits:
    /// store numbers and stray references.
    /// </summary>
    public static string? Fold(string text)
    {
        var folded = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            // A Greek word ends in ς in lower case but Σ in capitals.
            folded.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) is 'ς' ? 'σ' : char.ToLowerInvariant(c) : ' ');
        }
        var words = folded.ToString()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !w.All(char.IsNumber))
            .ToList();
        return words.Count == 0 ? null : string.Join(" ", words).Normalize(NormalizationForm.FormC);
    }

    /// <summary>
    /// Pulls the merchant out of an ABN AMRO card payment description. BEA is a
    /// payment in a shop, GEA a cash machine, eCom an online payment. Null for
    /// anything else.
    /// </summary>
    public static string? CardPaymentMerchant(string text)
    {
        var kind = CardKind().Match(text);
        if (!kind.Success) return null;
        var rest = Wallet().Replace(text[kind.Length..], "", 1);
        // Everything from the card number on is per-payment detail.
        var card = CardNumber().Match(rest);
        if (card.Success) rest = rest[..card.Index];
        else if (rest.IndexOf(',') is >= 0 and var comma) rest = rest[..comma];
        rest = rest.Trim();
        return rest.Length == 0 ? null : rest;
    }

    [GeneratedRegex(@"^(BEA|GEA|eCom)\s*,\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CardKind();

    [GeneratedRegex(@"^(Apple Pay|Google Pay|Garmin Pay|Fitbit Pay|Betaalpas)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Wallet();

    [GeneratedRegex(@",\s*PAS\d*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CardNumber();
}

/// <summary>An entry that already carries a category, reduced to what automatic filing learns from it.</summary>
public sealed record CategorizedEntry(
    string? CounterpartyName, string? CounterpartyIban, string? RemittanceInfo,
    Guid CategoryId, bool IsManual, DateTime BookingDate);

/// <summary>
/// Where a budget has been filing each place it pays, so that entries arriving
/// from a sync land in the same category. A place is recognised by its folded
/// merchant name; the IBAN is a second key used only when the name says
/// nothing, since an IBAN can belong to a payment processor.
///
/// Where a place has been filed in more than one category, the one chosen by
/// hand wins, and the most used within that. Nothing here overrides an
/// existing category.
/// </summary>
public sealed class CategoryMemory
{
    private readonly Dictionary<string, Guid> _byName = [];
    private readonly Dictionary<string, Guid> _byIban = [];

    public CategoryMemory(IEnumerable<CategorizedEntry>? entries = null)
    {
        var names = new Dictionary<string, Dictionary<Guid, Vote>>();
        var ibans = new Dictionary<string, Dictionary<Guid, Vote>>();
        foreach (var entry in entries ?? [])
        {
            if (MerchantName.Key(entry.CounterpartyName, entry.RemittanceInfo) is { } key) Record(entry, names, key);
            if (HideRule.NormalizedIban(entry.CounterpartyIban) is { } iban) Record(entry, ibans, iban);
        }
        foreach (var (key, votes) in names) _byName[key] = Winner(votes);
        foreach (var (key, votes) in ibans) _byIban[key] = Winner(votes);
    }

    public bool IsEmpty => _byName.Count == 0 && _byIban.Count == 0;
    public int PlaceCount => _byName.Count + _byIban.Count;

    /// <summary>The category this budget has been putting this place in, or null when it has not seen it before.</summary>
    public Guid? CategoryFor(Transaction t)
    {
        if (MerchantName.Key(t) is { } key)
        {
            if (_byName.TryGetValue(key, out var exact)) return exact;
            if (AgreedNeighbour(key) is { } near) return near;
        }
        return HideRule.NormalizedIban(t.CounterpartyIban) is { } iban && _byIban.TryGetValue(iban, out var found) ? found : null;
    }

    /// <summary>
    /// "Jumbo" against a remembered "Jumbo Voorbeeldl.", and the other way
    /// round. Only answers when every near-enough name agrees, so the app never
    /// guesses between two categories on a partial name.
    /// </summary>
    private Guid? AgreedNeighbour(string key)
    {
        Guid? agreed = null;
        foreach (var (known, category) in _byName)
        {
            if (MerchantName.Match(key, known) is null) continue;
            if (agreed is not null && agreed != category) return null;
            agreed = category;
        }
        return agreed;
    }

    private sealed class Vote
    {
        public int Manual;
        public int Automatic;
        public DateTime Latest = DateTime.MinValue;
        public int Weight => Manual > 0 ? Manual : Automatic;
    }

    private static void Record(CategorizedEntry entry, Dictionary<string, Dictionary<Guid, Vote>> all, string key)
    {
        if (!all.TryGetValue(key, out var votes)) all[key] = votes = [];
        if (!votes.TryGetValue(entry.CategoryId, out var vote)) votes[entry.CategoryId] = vote = new Vote();
        if (entry.IsManual) vote.Manual++; else vote.Automatic++;
        if (entry.BookingDate > vote.Latest) vote.Latest = entry.BookingDate;
    }

    /// <summary>Hand-filed first, then most used, then most recent; the id only keeps ties stable.</summary>
    private static Guid Winner(Dictionary<Guid, Vote> votes)
    {
        var handFiled = votes.Where(v => v.Value.Manual > 0).ToList();
        return (handFiled.Count == 0 ? votes.ToList() : handFiled)
            .OrderByDescending(v => v.Value.Weight)
            .ThenByDescending(v => v.Value.Latest)
            .ThenByDescending(v => v.Key.ToString("D"), StringComparer.Ordinal)
            .First().Key;
    }
}
