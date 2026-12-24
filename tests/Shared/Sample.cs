using Budget.Models;
using Budget.Persistence;

namespace Budget.Tests;

/// <summary>
/// A made-up household with a year of spending, for looking at every screen
/// with something on it. Always the same for the same day.
/// </summary>
internal static class Sample
{
    private sealed record Habit(string Name, string Category, long Low, long High, double PerMonth);

    private static readonly Habit[] Habits =
    [
        new("Albert Heijn 1402", "Groceries", 850, 6400, 7), new("Jumbo Centrum", "Groceries", 1200, 5200, 3), new("Lidl", "Groceries", 900, 3800, 2),
        new("NS Reizigers", "Transport", 420, 2850, 4), new("Shell Zwolle", "Transport", 4200, 7100, 1), new("OV-chipkaart", "Transport", 2000, 2000, 1),
        new("Bakkerij Bartels", "Eating Out", 380, 1450, 4), new("Restaurant Gusto", "Eating Out", 2800, 8600, 2), new("Café Olivier", "Eating Out", 650, 3200, 2),
        new("Bol", "Shopping", 1299, 8995, 1.6), new("HEMA", "Shopping", 550, 3400, 1.2), new("Decathlon", "Shopping", 1999, 11900, .4),
        new("Etos", "Health", 599, 2899, 1), new("Fysio Oost", "Health", 3950, 3950, .5), new("Booking.com", "Travel", 9800, 42000, .3)
    ];

    private static readonly (string Name, string Category, long Amount, int Day)[] Fixed =
    [
        ("Van Dijk Vastgoed", "Rent & Mortgage", 129500, 1), ("Vattenfall", "Utilities", 14800, 3), ("Ziggo", "Utilities", 5250, 5), ("Vitens", "Utilities", 1840, 12),
        ("Zilveren Kruis", "Health", 14995, 2), ("Spotify", "Subscriptions", 1099, 8), ("Netflix", "Subscriptions", 1399, 14), ("Basic-Fit", "Subscriptions", 2499, 20)
    ];

    public static void Fill(LedgerStore store, DateTime? today = null)
    {
        var now = (today ?? DateTime.Now).Date.AddHours(12);
        var random = new Random(7);
        var ledger = store.AllLedgers()[0];
        var categories = store.AllCategories(ledger.Id).ToDictionary(c => c.Name, c => c.Id);
        var firstMonth = now.StartOfMonth().AddMonths(-13);

        var ing = new BankConnection { SessionId = "sample-1", AspspName = "ING", AspspCountry = "NL", AuthorizedAt = now.AddDays(-68), ExpiresAt = now.AddDays(112), LedgerId = ledger.Id };
        var bunq = new BankConnection { SessionId = "sample-2", AspspName = "bunq", AspspCountry = "NL", AuthorizedAt = now.AddDays(-171), ExpiresAt = now.AddDays(9), LedgerId = ledger.Id };
        store.SaveConnection(ing);
        store.SaveConnection(bunq);
        BankAccount Account(BankConnection bank, string uid, string name, string iban, long balance) => new()
        {
            Uid = uid, LedgerId = ledger.Id, ConnectionId = bank.Id, Name = name, Iban = iban, Currency = "EUR", LastSyncedAt = DateTime.Now.AddMinutes(-12),
            Balance = new Money(balance, "EUR"), BalanceUpdatedAt = DateTime.Now.AddMinutes(-12)
        };
        var current = Account(ing, "sample-a", "Betaalrekening", "NL02INGB0000004321", 284_317);
        var joint = Account(bunq, "sample-b", "Groceries & fun", "NL02BUNQ0000008765", 61_240);
        store.SaveAccount(current);
        store.SaveAccount(joint);
        foreach (var account in new[] { current, joint }) store.UpdateBalance(account.Id, account.Balance!.Value, DateTime.Now.AddMinutes(-12));

        var entries = new List<Transaction>();
        void Add(BankAccount account, DateTime date, long amount, string name, string? category, string? iban = null, string? note = null)
        {
            if (date > now || date < firstMonth) return;
            entries.Add(new Transaction
            {
                AccountId = account.Id, DedupeKey = $"sample|{entries.Count}", BookingDate = date, Amount = new Money(amount, "EUR"), CounterpartyName = name, CounterpartyIban = iban,
                RemittanceInfo = note, CategoryId = category is null ? null : categories[category], IsCategoryManual = category is not null, Status = date > now.AddDays(-1) ? TransactionStatus.Pending : TransactionStatus.Booked
            });
        }
        for (var month = firstMonth; month <= now; month = month.AddMonths(1))
        {
            foreach (var (name, category, amount, day) in Fixed) Add(current, month.AddDays(day - 1).AddHours(9), -amount, name, category, "NL44RABO0123456789");
            Add(current, month.AddDays(23).AddHours(8), 324_500 + (month.Month > 6 ? 9_000 : 0), "Studio Noord BV", "Salary", "NL18ABNA0484869868", "Salary");
            if (month.Month is 5 or 12) Add(current, month.AddDays(9), 41_800, "Belastingdienst", "Other Income");
            Add(current, month.AddDays(24), -35_000, "To savings", "Transfer", "NL02INGB0000009999");
            foreach (var habit in Habits)
            {
                var times = (int)habit.PerMonth + (random.NextDouble() < habit.PerMonth % 1 ? 1 : 0);
                for (var i = 0; i < times; i++)
                    Add(habit.Category is "Groceries" or "Eating Out" ? joint : current, month.AddDays(random.Next(DateTime.DaysInMonth(month.Year, month.Month))).AddHours(8 + random.Next(12)), -random.NextInt64(habit.Low, habit.High + 1), habit.Name, habit.Category);
            }
        }
        // The last few days, whatever day it is: some still without a category.
        Add(joint, now, -3_412, "Albert Heijn 1402", "Groceries");
        Add(current, now, -2_250, "Tikkie Sanne", null, note: "Bioscoop en popcorn");
        Add(joint, now.AddDays(-1), -8_640, "Restaurant Gusto", "Eating Out");
        Add(joint, now.AddDays(-1), 4_320, "Jonas de Wit", null, "NL91ABNA0417164300", "Half of dinner");
        Add(current, now.AddDays(-2), -4_795, "Boekhandel Broese", null);
        Add(joint, now.AddDays(-2), -1_180, "Bakkerij Bartels", "Eating Out");
        Add(current, now.AddDays(-3), -1_999, "Coolblue", null);
        store.InsertTransactions(entries);

        Transaction Latest(string name) => entries.Where(e => e.CounterpartyName == name).MaxBy(e => e.BookingDate)!;
        store.Combine(Latest("Restaurant Gusto").Id, [Latest("Jonas de Wit").Id]);
        store.SetExcluded(true, entries.Where(e => e.CounterpartyName == "To savings").Select(e => e.Id).ToList());
        store.SaveHideRule(new HideRule { CounterpartyIban = "NL02INGB0000009999", Label = "To savings" }, ledger.Id);

        foreach (var (name, limit, rolls) in new[] { ("Groceries", 45_000L, false), ("Eating Out", 22_000L, false), ("Transport", 16_000L, true), ("Shopping", 15_000L, true), ("Subscriptions", 6_000L, false) })
            store.SaveBudgetLine(new BudgetLine { CategoryId = categories[name], Month = now.StartOfMonth(), Limit = new Money(limit, "EUR"), RollsOver = rolls });

        void Hold(HoldingKind kind, string name, string institution, string color, string symbol, int order, long start, long monthly, double yearly)
        {
            var holding = new Holding { Kind = kind, Name = name, Institution = institution, Currency = "EUR", ColorHex = color, SymbolName = symbol, SortOrder = order };
            var list = new List<HoldingEntry>();
            var worth = (double)start;
            for (var month = firstMonth.AddMonths(-10); month <= now; month = month.AddMonths(1))
            {
                var amount = list.Count == 0 ? start : monthly;
                list.Add(new HoldingEntry { HoldingId = holding.Id, Kind = HoldingEntryKind.Contribution, Date = month.AddHours(10), Amount = new Money(amount, "EUR") });
                worth = (list.Count == 1 ? start : worth + amount) * (1 + yearly / 12 + (kind == HoldingKind.Stocks ? (random.NextDouble() - .45) * .07 : 0));
                if (month.AddDays(20) <= now) list.Add(new HoldingEntry { HoldingId = holding.Id, Kind = HoldingEntryKind.Valuation, Date = month.AddDays(20).AddHours(10), Amount = new Money((long)worth, "EUR") });
            }
            store.CreateHolding(holding, ledger.Id, list);
        }
        Hold(HoldingKind.Savings, "Rainy day", "ING", "#48D1B4", "umbrella.fill", 0, 420_000, 20_000, .017);
        Hold(HoldingKind.Savings, "Japan trip", "bunq", "#3BCDDF", "airplane", 1, 60_000, 15_000, .021);
        Hold(HoldingKind.Stocks, "World index", "DEGIRO", "#A837F7", "globe", 0, 510_000, 25_000, .08);
        Hold(HoldingKind.Stocks, "Tech fund", "Meesman", "#E08A15", "cpu.fill", 1, 140_000, 7_500, .11);

        var home = new Mortgage
        {
            StartMonth = new YearMonth(now.Year * 12 + now.Month - 1).Adding(-20), HousePrice = new Money(43_500_000, "EUR"), WozValue = new Money(41_200_000, "EUR"), NameA = "Robin", NameB = "Sam",
            ContributionA = new Money(6_000_000, "EUR"), ContributionB = new Money(2_500_000, "EUR"), InterestRate = 4.05, SalePrice = new Money(52_000_000, "EUR"), Currency = "EUR", ReinvestTaxBenefit = false,
            PlannedExtras = new Dictionary<int, Money> { [25] = new(250_000, "EUR"), [37] = new(250_000, "EUR") }
        };
        store.SaveMortgage(home, ledger.Id);
        store.SaveMortgageRepayment(new MortgageRepayment { MortgageId = home.Id, Date = now.AddMonths(-11), Amount = new Money(300_000, "EUR"), Payer = Payer.B, Note = "Bonus" });
        store.SaveMortgageRepayment(new MortgageRepayment { MortgageId = home.Id, Date = now.AddMonths(-3), Amount = new Money(150_000, "EUR"), Payer = Payer.Split });

        store.CreateLedger(new Ledger { Name = "Home together", SymbolName = "house.fill", ColorHex = "#3BCDDF", SortOrder = 1 });
    }
}
