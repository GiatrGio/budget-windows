using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Budget.Models;

/// <summary>
/// The Mortgage Tracker's backup file: <c>{ "plan": {…}, "ledger": […] }</c>.
/// Everything read is checked the way the tracker checks it, so a file it
/// would accept means the same thing here, and in the Mac app.
/// </summary>
public sealed record MortgageBackup(Mortgage Mortgage, IReadOnlyList<MortgageRepayment> Repayments)
{
    /// <summary>
    /// Reads a backup into a mortgage with the given id (an existing one's, to
    /// restore over it), in a currency the tracker does not record because it
    /// only knows euros.
    /// </summary>
    public static MortgageBackup Read(string json, Guid id, string currency, DateTime createdAt, DateTime? now = null)
    {
        JsonObject? root;
        try { root = JsonNode.Parse(json) as JsonObject; }
        catch (Exception e) when (e is JsonException or ArgumentException) { root = null; }
        if (root is null) throw new BudgetException("That file is not a Mortgage Tracker backup: it is not JSON.");
        if (root["plan"] is not JsonObject plan)
            throw new BudgetException("That file does not look like a Mortgage Tracker backup: there is no plan in it.");

        double Num(string key, double fallback, double min, double max) => Number(plan[key], fallback, min, max);
        Money Cash(string key, double fallback) => Money.FromMajorUnits(Num(key, fallback, 0, 100_000_000), currency);
        string Name(string key, string fallback)
        {
            var text = Truncated(Text(plan[key]), 40);
            return string.IsNullOrEmpty(text) ? fallback : text;
        }

        // Keyed by 1-based loan month, so the ceiling is the longest term in months.
        var plannedExtras = new Dictionary<int, Money>();
        foreach (var (key, value) in plan["plannedExtras"] as JsonObject ?? [])
        {
            if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var month) || month is < 1 or > 480) continue;
            var amount = Number(value, double.NaN, double.MinValue, double.MaxValue);
            if (double.IsFinite(amount))
                plannedExtras[month] = Money.FromMajorUnits(Math.Clamp(amount, 0, 10_000_000), currency);
        }

        var termYears = (int)MortgageMath.Round(Num("termYears", 30, 1, 40));
        var mortgage = new Mortgage
        {
            Id = id,
            StartMonth = YearMonth.Parse(Text(plan["startMonth"])) ?? new YearMonth(now ?? DateTime.Now),
            TaxYear = (int)MortgageMath.Round(Num("taxYear", MortgageMath.LatestTaxYear, 2024, 2026)),
            HousePrice = Cash("housePrice", 450_000),
            WozValue = Cash("wozValue", 420_000),
            NameA = Name("nameA", "You"),
            NameB = Name("nameB", "Partner"),
            ContributionA = Cash("contributionA", 50_000),
            ContributionB = Cash("contributionB", 50_000),
            InterestRate = Num("interestRate", 4, 0, 20),
            Kind = Text(plan["mortgageType"]) == "linear" ? MortgageKind.Linear : MortgageKind.Annuity,
            TermYears = termYears,
            PlannedExtras = plannedExtras,
            ReinvestTaxBenefit = plan["reinvestTaxBenefit"] is JsonValue flag && flag.TryGetValue(out bool reinvest) && reinvest,
            ExitYear = (int)MortgageMath.Round(Num("exitYear", 10, 1, termYears)),
            SalePrice = Cash("salePrice", 500_000),
            PenaltyFreePercent = Num("penaltyFreePercent", 10, 0, 100),
            Currency = currency,
            CreatedAt = createdAt
        };

        var repayments = new List<MortgageRepayment>();
        var seen = new HashSet<Guid>();
        var offset = -1;
        foreach (var raw in (root["ledger"] as JsonArray ?? []).Take(1000))
        {
            offset++;
            if (raw is not JsonObject entry || Day(Text(entry["date"])) is not { } date) continue;
            var amount = Number(entry["amount"], double.NaN, double.MinValue, double.MaxValue);
            if (!double.IsFinite(amount) || amount <= 0) continue;

            // Keeping the tracker's ids means the same repayment keeps its
            // identity across a round trip.
            if (!Guid.TryParse(Text(entry["id"]), out var entryId)) entryId = Guid.NewGuid();
            while (!seen.Add(entryId)) entryId = Guid.NewGuid();

            var note = Truncated(Text(entry["note"]), 200);
            repayments.Add(new MortgageRepayment
            {
                Id = entryId,
                MortgageId = id,
                Date = date,
                Amount = Money.FromMajorUnits(Math.Min(amount, 100_000_000), currency),
                Payer = Text(entry["payer"]) switch { "a" => Payer.A, "b" => Payer.B, _ => Payer.Split },
                Note = string.IsNullOrEmpty(note) ? null : note,
                // Keeps the file's order for repayments on the same day.
                CreatedAt = createdAt.AddMilliseconds(offset)
            });
        }
        return new MortgageBackup(mortgage, repayments);
    }

    /// <summary>The file the tracker's "Restore from file" reads.</summary>
    public string Encoded()
    {
        var m = Mortgage;
        var extras = new JsonObject();
        foreach (var (month, amount) in m.PlannedExtras.OrderBy(e => e.Key))
            extras[month.ToString(CultureInfo.InvariantCulture)] = amount.MajorUnits;
        var ledger = new JsonArray();
        foreach (var r in Repayments.OrderBy(r => r.Date).ThenBy(r => r.CreatedAt))
        {
            ledger.Add(new JsonObject
            {
                ["amount"] = r.Amount.MajorUnits,
                ["date"] = DayString(r.Date),
                ["id"] = r.Id.ToString("D"),
                ["note"] = r.Note ?? "",
                ["payer"] = r.Payer.ToString().ToLowerInvariant()
            });
        }
        var root = new JsonObject
        {
            ["ledger"] = ledger,
            ["plan"] = new JsonObject
            {
                ["contributionA"] = m.ContributionA.MajorUnits,
                ["contributionB"] = m.ContributionB.MajorUnits,
                ["exitYear"] = m.ExitYear,
                ["housePrice"] = m.HousePrice.MajorUnits,
                ["interestRate"] = m.InterestRate,
                ["mortgageType"] = m.Kind.ToString().ToLowerInvariant(),
                ["nameA"] = m.NameA,
                ["nameB"] = m.NameB,
                ["penaltyFreePercent"] = m.PenaltyFreePercent,
                ["plannedExtras"] = extras,
                ["reinvestTaxBenefit"] = m.ReinvestTaxBenefit,
                ["salePrice"] = m.SalePrice.MajorUnits,
                ["startMonth"] = m.StartMonth.ToString(),
                ["taxYear"] = m.TaxYear,
                ["termYears"] = m.TermYears,
                ["wozValue"] = m.WozValue.MajorUnits
            }
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    public static string SuggestedFilename(DateTime date) => $"mortgage-tracker-{DayString(date)}.json";

    // Parsing

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static string? Truncated(string? text, int length)
    {
        text = text?.Trim();
        return text is { } t && t.Length > length ? t[..length] : text;
    }

    /// <summary>
    /// JavaScript's Number(value) for the shapes JSON can hold, clamped to a
    /// range; anything else is the fallback.
    /// </summary>
    private static double Number(JsonNode? node, double fallback, double min, double max)
    {
        double? parsed = null;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out bool flag)) parsed = flag ? 1 : 0;
            else if (value.GetValueKind() == JsonValueKind.Number) parsed = value.GetValue<double>();
            else if (Text(node)?.Trim() is { } text)
                parsed = text.Length == 0 ? 0
                    : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
        }
        return parsed is { } p && double.IsFinite(p) ? Math.Clamp(p, min, max) : fallback;
    }

    /// <summary>
    /// "2026-09-20" as noon that day. A day past the month's end is pulled back
    /// into the month rather than rolling over into the next one.
    /// </summary>
    private static DateTime? Day(string? text)
    {
        var parts = text?.Split('-') ?? [];
        if (parts.Length != 3 || parts[0].Length != 4 || parts[1].Length != 2 || parts[2].Length != 2) return null;
        if (!parts.All(p => p.All(char.IsAsciiDigit))) return null;
        int year = int.Parse(parts[0], CultureInfo.InvariantCulture),
            month = int.Parse(parts[1], CultureInfo.InvariantCulture),
            day = int.Parse(parts[2], CultureInfo.InvariantCulture);
        if (year < 1 || month is < 1 or > 12 || day is < 1 or > 31) return null;
        return new DateTime(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)), 12, 0, 0, DateTimeKind.Local);
    }

    private static string DayString(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>An error whose message was written for a person to read.</summary>
public class BudgetException(string message, Exception? inner = null) : Exception(message, inner);
