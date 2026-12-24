namespace Budget.Models;

public enum HoldingKind { Savings, Stocks }

/// <summary>
/// Money kept outside the day-to-day accounts, tracked by hand: what you put
/// in, and what it is worth, so its growth can be charted.
/// </summary>
public sealed record Holding
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required HoldingKind Kind { get; init; }
    public required string Name { get; init; }
    public string? Institution { get; init; }
    public required string Currency { get; init; }
    public required string ColorHex { get; init; }
    public required string SymbolName { get; init; }
    public int SortOrder { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.Now;
}

public enum HoldingEntryKind
{
    /// <summary>Money moved in (positive) or taken out (negative): changes both what it is worth and what was put in.</summary>
    Contribution,
    /// <summary>What the whole holding is worth that day. Leaves what was put in alone, so the difference is growth.</summary>
    Valuation
}

public sealed record HoldingEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid HoldingId { get; init; }
    public required HoldingEntryKind Kind { get; init; }
    public required DateTime Date { get; init; }
    public required Money Amount { get; init; }
    public string? Note { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.Now;
}

/// <summary>Turns a holding's entries into what it was worth, and what had been put in, at any point in time.</summary>
public static class HoldingMath
{
    public readonly record struct Position(DateTime Date, long Value, long Invested)
    {
        /// <summary>Interest on savings, return on stocks.</summary>
        public long Growth => Value - Invested;
        public double? GrowthRatio => Invested > 0 ? (double)Growth / Invested : null;
    }

    /// <summary>
    /// By day, and within a day money moved before values stated: "worth
    /// €10.500" on the day €500 went in already includes it.
    /// </summary>
    public static List<HoldingEntry> Ordered(IEnumerable<HoldingEntry> entries) =>
        entries.OrderBy(e => e.Date.Date).ThenBy(e => e.Kind).ThenBy(e => e.CreatedAt).ToList();

    /// <summary>The position at the end of every day that had entries, oldest first.</summary>
    public static List<Position> Timeline(IEnumerable<HoldingEntry> entries)
    {
        long value = 0, invested = 0;
        var points = new List<Position>();
        foreach (var entry in Ordered(entries))
        {
            if (entry.Kind == HoldingEntryKind.Contribution)
            {
                value += entry.Amount.MinorUnits;
                invested += entry.Amount.MinorUnits;
            }
            else value = entry.Amount.MinorUnits;

            var point = new Position(entry.Date.StartOfDay(), value, invested);
            if (points.Count > 0 && points[^1].Date == point.Date) points[^1] = point;
            else points.Add(point);
        }
        return points;
    }

    /// <summary>Null before the first entry: not existing yet is not the same as being worth nothing.</summary>
    public static Position? PositionAsOf(DateTime date, IReadOnlyList<Position> timeline)
    {
        var day = date.StartOfDay();
        for (var i = timeline.Count - 1; i >= 0; i--)
            if (timeline[i].Date <= day) return timeline[i] with { Date = day };
        return null;
    }

    /// <summary>The position at the end of each month given, or as of now for the month in progress.</summary>
    public static List<Position> Monthly(IReadOnlyList<Position> timeline, IEnumerable<DateTime> months, DateTime? now = null)
    {
        var today = now ?? DateTime.Now;
        var result = new List<Position>();
        foreach (var month in months)
        {
            var lastDay = month.AddMonths(1).AddDays(-1);
            var cutoff = lastDay < today ? lastDay : today;
            if (cutoff >= month && PositionAsOf(cutoff, timeline) is { } point) result.Add(point with { Date = month });
        }
        return result;
    }
}
