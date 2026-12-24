using System.Globalization;
using System.Text.RegularExpressions;

namespace Budget.Models;

/// <summary>
/// Monetary amount stored as integer minor units (cents) to avoid binary
/// floating point drift. Negative amounts are debits, positive are credits,
/// matching the sign convention PSD2 APIs use for booked entries.
/// </summary>
public readonly partial record struct Money
{
    public long MinorUnits { get; }
    public string Currency { get; }

    public Money(long minorUnits, string currency)
    {
        MinorUnits = minorUnits;
        Currency = currency.ToUpperInvariant();
    }

    public static Money Zero(string currency) => new(0, currency);

    /// <summary>
    /// Parses the decimal string form used throughout the Enable Banking API
    /// ("-12.34"). Null rather than a guess when the input is not a plain
    /// decimal, so bad bank data surfaces instead of silently becoming 0.
    /// </summary>
    public static Money? ParseDecimal(string text, string currency)
    {
        const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        if (!decimal.TryParse(text.Trim(), style, CultureInfo.InvariantCulture, out var value)) return null;
        try
        {
            return new Money((long)Math.Round(value * 100m, 0, MidpointRounding.ToEven), currency);
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// Parses an amount as a person types it, in either convention: "12.50",
    /// "12,50", "1.234,56", "1,234.56", "10.000". Savings amounts are large
    /// enough that "10.000" must not quietly become ten euros where a dot
    /// groups thousands, so a lone separator followed by groups of exactly
    /// three digits is read the way the user's locale would write it.
    /// </summary>
    public static Money? ParseUserInput(string text, string currency, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var cleaned = new string(text.Where(c => char.IsAsciiDigit(c) || c is '.' or ',' or '-').ToArray());
        if (cleaned.Length == 0) return null;

        var lastDot = cleaned.LastIndexOf('.');
        var lastComma = cleaned.LastIndexOf(',');
        if (lastDot >= 0 && lastComma >= 0)
        {
            // Both present: whichever comes last is the decimal separator.
            var point = lastDot > lastComma ? '.' : ',';
            var grouping = point == '.' ? "," : ".";
            cleaned = cleaned.Replace(grouping, "").Replace(point, '.');
        }
        else if (lastDot >= 0 || lastComma >= 0)
        {
            var separator = lastDot >= 0 ? '.' : ',';
            var groupsOfThree = Regex.IsMatch(cleaned, $@"^-?\d{{1,3}}({Regex.Escape(separator.ToString())}\d{{3}})+$");
            var localeGroups = culture.NumberFormat.NumberGroupSeparator == separator.ToString();
            if (groupsOfThree && localeGroups)
            {
                cleaned = cleaned.Replace(separator.ToString(), "");
            }
            else
            {
                // Only the last one can be a decimal point.
                var parts = cleaned.Split(separator);
                cleaned = string.Concat(parts[..^1]) + "." + parts[^1];
            }
        }
        return ParseDecimal(cleaned, currency);
    }

    /// <summary>
    /// The nearest amount in cents. Zero for a value that is not a number at
    /// all, rather than a crash.
    /// </summary>
    public static Money FromMajorUnits(double majorUnits, string currency)
    {
        var cents = Math.Round(majorUnits * 100, MidpointRounding.AwayFromZero);
        return new Money(double.IsFinite(cents) && Math.Abs(cents) < 9e15 ? (long)cents : 0, currency);
    }

    /// <summary>Whole currency units as floating point, which the mortgage arithmetic works in.</summary>
    public double MajorUnits => MinorUnits / 100.0;
    public decimal DecimalValue => MinorUnits / 100m;
    public bool IsDebit => MinorUnits < 0;
    public Money Absolute => new(Math.Abs(MinorUnits), Currency);

    public static Money operator +(Money a, Money b) => new(a.MinorUnits + b.MinorUnits, Same(a, b));
    public static Money operator -(Money a, Money b) => new(a.MinorUnits - b.MinorUnits, Same(a, b));

    /// <summary>Mixing currencies is a programming error; conversion belongs in a dedicated FX layer.</summary>
    private static string Same(Money a, Money b) =>
        a.Currency == b.Currency
            ? a.Currency
            : throw new InvalidOperationException($"Cannot mix {a.Currency} and {b.Currency}");

    // Formatting

    public string Formatted(CultureInfo? culture = null) =>
        DecimalValue.ToString("C2", Format(culture, Currency));

    /// <summary>Whole units, no cents: "€ 1.234".</summary>
    public string Whole(CultureInfo? culture = null) =>
        Math.Round(DecimalValue, 0, MidpointRounding.ToEven).ToString("C0", Format(culture, Currency));

    /// <summary>
    /// Whole units with thousands folded: "€ 564", "€1,2K", "€20K". For places
    /// with room for five characters or so, like a calendar day. The sign is
    /// dropped; the caller shows which way the money went.
    /// </summary>
    public string Compact(CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var units = Math.Abs(MinorUnits) / 100.0;
        if (units < 1000)
        {
            // A few cents still happened; "€ 0" would say nothing did.
            var shown = units is > 0 and < 1 ? 1 : Math.Round(units, MidpointRounding.AwayFromZero);
            return shown.ToString("C0", Format(culture, Currency));
        }
        var (scaled, suffix) = units >= 1_000_000 ? (units / 1_000_000, "M") : (units / 1000, "K");
        var digits = scaled >= 100 ? "#,##0" : "#,##0.#";
        return Symbol(Currency) + scaled.ToString(digits, culture) + suffix;
    }

    public static string Symbol(string currency) => currency switch
    {
        "EUR" => "€", "USD" => "$", "GBP" => "£", "JPY" => "¥", "PLN" => "zł",
        "SEK" or "NOK" or "DKK" => "kr", "CZK" => "Kč", "HUF" => "Ft",
        "RON" => "lei", "TRY" => "₺", "UAH" => "₴", "INR" => "₹", "ILS" => "₪",
        _ => currency
    };

    private static NumberFormatInfo Format(CultureInfo? culture, string currency)
    {
        var format = (NumberFormatInfo)(culture ?? CultureInfo.CurrentCulture).NumberFormat.Clone();
        var symbol = Symbol(currency);
        // Letters run into the digits in locales that put the sign tight against them.
        if (symbol.Length > 1)
        {
            if (format.CurrencyPositivePattern == 0) symbol += "\u00A0";
            if (format.CurrencyPositivePattern == 1) symbol = "\u00A0" + symbol;
        }
        format.CurrencySymbol = symbol;
        // Accounting brackets, which some regions use, become the plain minus of the rest of the app.
        format.CurrencyNegativePattern = format.CurrencyNegativePattern switch { 0 => 1, 4 => 5, 14 => 9, 15 => 8, var other => other };
        return format;
    }

    public override string ToString() => Formatted();
}
