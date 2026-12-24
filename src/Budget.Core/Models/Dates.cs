using System.Globalization;

namespace Budget.Models;

/// <summary>
/// Calendar helpers. Dates are held as local <see cref="DateTime"/> values and
/// stored as Unix epoch seconds.
/// </summary>
public static class Dates
{
    public static DateTime StartOfMonth(this DateTime date) =>
        new(date.Year, date.Month, 1, 0, 0, 0, DateTimeKind.Local);

    public static DateTime StartOfDay(this DateTime date) => DateTime.SpecifyKind(date.Date, DateTimeKind.Local);

    public static double ToEpoch(this DateTime date) =>
        (date.ToUniversalTime() - DateTime.UnixEpoch).TotalSeconds;

    public static DateTime FromEpoch(double seconds) => DateTime.UnixEpoch.AddSeconds(seconds).ToLocalTime();

    /// <summary>"2026-09-20", in UTC: the form the bank API speaks.</summary>
    public static string UtcDay(DateTime date) =>
        date.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Rfc3339(DateTime date) =>
        date.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static DateTime? ParseRfc3339(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed.LocalDateTime
            : null;

    /// <summary>"September 2026".</summary>
    public static string MonthTitle(this DateTime date) => date.ToString("MMMM yyyy");

    /// <summary>"Sep 2026": for a control too narrow for the long form.</summary>
    public static string CompactMonth(this DateTime date) => date.ToString("MMM yyyy");

    public static string ShortMonth(this DateTime date) => date.ToString("MMM");
}

/// <summary>
/// A calendar month, numbered so that months subtract: January of year 0 is 0
/// and each month after it is one more. The mortgage counts in months, so this
/// is what it counts in.
/// </summary>
public readonly record struct YearMonth(int Index) : IComparable<YearMonth>
{
    public YearMonth(int year, int month) : this(year * 12 + (month - 1)) { }
    public YearMonth(DateTime date) : this(date.Year, date.Month) { }

    /// <summary>Reads "2026-10", the form the Mortgage Tracker writes. Null for anything else.</summary>
    public static YearMonth? Parse(string? text)
    {
        var parts = text?.Split('-') ?? [];
        if (parts.Length != 2 || parts[0].Length != 4 || parts[1].Length != 2) return null;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var year)) return null;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var month)) return null;
        return month is >= 1 and <= 12 ? new YearMonth(year, month) : null;
    }

    public int Year => Index / 12;
    public int Month => Index % 12 + 1;
    public DateTime FirstDay => new(Math.Clamp(Year, 1, 9999), Month, 1, 0, 0, 0, DateTimeKind.Local);

    public YearMonth Adding(int months) => new(Index + months);
    public int CompareTo(YearMonth other) => Index.CompareTo(other.Index);
    public static int operator -(YearMonth a, YearMonth b) => a.Index - b.Index;
    public static bool operator <(YearMonth a, YearMonth b) => a.Index < b.Index;
    public static bool operator >(YearMonth a, YearMonth b) => a.Index > b.Index;
    public static bool operator <=(YearMonth a, YearMonth b) => a.Index <= b.Index;
    public static bool operator >=(YearMonth a, YearMonth b) => a.Index >= b.Index;

    /// <summary>"2026-10".</summary>
    public override string ToString() => $"{Year:0000}-{Month:00}";
}
