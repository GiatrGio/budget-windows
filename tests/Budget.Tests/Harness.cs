using System.Globalization;
using Budget.Banking;
using Budget.Models;
using Budget.Persistence;

namespace Budget.Tests;

/// <summary>
/// Checks for the logic that is expensive to get wrong. A plain console program
/// so it runs anywhere .NET does: <c>dotnet run --project tests/Budget.Tests</c>.
/// </summary>
internal static class Harness
{
    private static int _checks;
    private static int _failures;

    public static void Check(bool condition, string label)
    {
        _checks++;
        if (condition) return;
        _failures++;
        Console.WriteLine($"  FAIL {label}");
    }

    public static void Equal<T>(T actual, T expected, string label)
    {
        var same = EqualityComparer<T>.Default.Equals(actual, expected);
        Check(same, same ? label : $"{label}: got {actual}, expected {expected}");
    }

    public static void Same<T>(IEnumerable<T> actual, IEnumerable<T> expected, string label)
    {
        var (a, e) = (actual.ToList(), expected.ToList());
        Check(a.SequenceEqual(e), $"{label}: got [{string.Join(", ", a)}], expected [{string.Join(", ", e)}]");
    }

    public static void Refused(Action work, string label)
    {
        try { work(); Check(false, label); }
        catch (BudgetException) { Check(true, label); }
    }

    public static async Task Section(string name, Func<Task> work)
    {
        var (checks, failures) = (_checks, _failures);
        try { await work(); }
        catch (Exception e) { _failures++; Console.WriteLine($"  FAIL {name} threw: {e}"); }
        Console.WriteLine($"{(_failures == failures ? "ok  " : "FAIL")} {name} ({_checks - checks} checks)");
    }

    public static Task Section(string name, Action work) => Section(name, () => { work(); return Task.CompletedTask; });

    private static async Task<int> Main(string[] arguments)
    {
        // Fills a new database with made-up entries, for looking around in: Budget.exe --data <folder>
        if (arguments is ["--sample", var folder])
        {
            var path = Path.Combine(Directory.CreateDirectory(folder).FullName, "budget.sqlite");
            if (File.Exists(path)) { Console.WriteLine($"{path} is already there; choose an empty folder."); return 1; }
            using var store = new LedgerStore(path);
            Sample.Fill(store);
            return 0;
        }
        await LedgerChecks.Run();
        await MortgageChecks.Run();
        await BankChecks.Run();
        Console.WriteLine($"\n{_checks - _failures}/{_checks} checks passed");
        return _failures == 0 ? 0 : 1;
    }

    // Shared fixtures

    /// <summary>25 Feb 2026, a fixed point the store checks count days from.</summary>
    public static readonly DateTime Origin = Dates.FromEpoch(1_772_000_000);
    public static readonly DateTime From = Dates.FromEpoch(1_771_000_000);
    public static readonly DateTime To = Dates.FromEpoch(1_773_000_000);

    public static Money Euro(long minor) => new(minor, "EUR");

    public static Transaction Entry(Guid account, long minor, string? name, int day = 0, string? iban = null, string? note = null, Guid? category = null, string currency = "EUR", bool manual = false) => new()
    {
        AccountId = account, DedupeKey = Guid.NewGuid().ToString(), BookingDate = Origin.AddDays(day), Amount = new Money(minor, currency),
        CounterpartyName = name, CounterpartyIban = iban, RemittanceInfo = note, CategoryId = category, IsCategoryManual = manual
    };

    public static string TempFolder() => Directory.CreateTempSubdirectory("budget-checks-").FullName;

    public static void WithStore(Action<LedgerStore, Guid, Guid> work)
    {
        var folder = TempFolder();
        try
        {
            using var store = new LedgerStore(Path.Combine(folder, "budget.sqlite"));
            var ledger = store.AllLedgers()[0].Id;
            work(store, ledger, store.ManualAccount("EUR", ledger).Id);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    public static readonly CultureInfo Dutch = CultureInfo.GetCultureInfo("nl-NL");
    public static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-GB");
}
