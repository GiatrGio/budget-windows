using System.Globalization;
using Budget.Models;
using Budget.Persistence;
using static Budget.Tests.Harness;

namespace Budget.Tests;

internal static class LedgerChecks
{
    public static async Task Run()
    {
        await Section("Money", () =>
        {
            Equal(Money.ParseDecimal("-12.34", "EUR")?.MinorUnits, -1234, "negative decimal");
            Equal(Money.ParseDecimal("12.34", "eur")?.Currency, "EUR", "currency upper-cased");
            Equal(Money.ParseDecimal("0.005", "EUR")?.MinorUnits, 0, "sub-cent rounds to even");
            Equal(Money.ParseDecimal("1234", "EUR")?.MinorUnits, 123400, "integer amount");
            Equal(Money.ParseDecimal(" 7.50 ", "EUR")?.MinorUnits, 750, "whitespace tolerated");
            Check(Money.ParseDecimal("not-a-number", "EUR") is null, "garbage rejected");
            Equal((Euro(500) + Euro(-200)).MinorUnits, 300, "addition");
        });

        await Section("Amounts as people type them", () =>
        {
            long? Dutch_(string text) => Money.ParseUserInput(text, "EUR", Dutch)?.MinorUnits;
            long? English_(string text) => Money.ParseUserInput(text, "EUR", English)?.MinorUnits;
            Equal(Dutch_("12,50"), 1_250, "comma decimal");
            Equal(Dutch_("12.50"), 1_250, "dot decimal still works");
            Equal(Dutch_("10.000"), 1_000_000, "a Dutch 10.000 is ten thousand, not ten");
            Equal(Dutch_("1.234.567"), 123_456_700, "several thousands groups");
            Equal(Dutch_("1.234,56"), 123_456, "Dutch grouping and decimal together");
            Equal(English_("1,234.56"), 123_456, "English grouping and decimal together");
            Equal(English_("10.000"), 1_000, "an English 10.000 is ten");
            Equal(English_("1,234"), 123_400, "an English 1,234 is a thousand and more");
            Equal(Dutch_("€ 2.500"), 250_000, "currency symbol and spaces ignored");
            Check(Dutch_("abc") is null, "no digits, no amount");
            Check(Dutch_("-") is null, "a lone minus is no amount");
        });

        await Section("Compact amounts", () =>
        {
            string Compact(long minor) => Euro(minor).Compact(Dutch).Replace('\u00A0', ' ');
            Equal(Compact(56_400), "€ 564", "under a thousand: whole euros");
            Equal(Compact(-5_140), "€ 51", "the sign is dropped");
            Equal(Compact(123_456), "€1,2K", "thousands fold to one decimal");
            Equal(Compact(2_010_000), "€20,1K", "tens of thousands keep a decimal");
            Equal(Compact(1_000_000), "€10K", "a round figure drops its ,0");
            Equal(Compact(12_345_600), "€123K", "hundreds of thousands drop the decimal");
            Equal(Compact(40), "€ 1", "a few cents still show as spending");
            Equal(Compact(0), "€ 0", "nothing is zero");
            Equal(Euro(-1250).Formatted(English), "-€12.50", "English currency format");
            var brackets = (CultureInfo)English.Clone();
            brackets.NumberFormat.CurrencyNegativePattern = 0;
            Equal(Euro(-1250).Formatted(brackets), "-€12.50", "no accounting brackets, whatever the region says");
        });

        await Section("Store", () =>
        {
            var folder = TempFolder();
            var path = Path.Combine(folder, "budget.sqlite");
            using (var store = new LedgerStore(path))
            {
                var ledgers = store.AllLedgers();
                Equal(ledgers.Count, 1, "a fresh database starts with one budget");
                Equal(ledgers[0].Name, "Personal", "the first budget is Personal");
                var ledger = ledgers[0].Id;
                var categories = store.AllCategories(ledger);
                Equal(categories.Count, 13, "default categories seeded");
                var connection = new BankConnection { SessionId = "sess-1", AspspName = "ING", AspspCountry = "NL", ExpiresAt = DateTime.Now.AddDays(180) };
                store.SaveConnection(connection);
                var account = new BankAccount { Uid = "acc-1", LedgerId = ledger, ConnectionId = connection.Id, Name = "ING Betaalrekening", Iban = "NL91ABNA0417164300", Currency = "EUR" };
                store.SaveAccount(account);
                Equal(store.AllAccounts().Count, 1, "account saved");
                Equal(store.AllAccounts()[0].MaskedIban, "•••• 4300", "IBANs are masked");

                var groceries = categories.First(c => c.Name == "Groceries");
                var entries = new[]
                {
                    Entry(account.Id, -4550, "Albert Heijn", note: "Boodschappen", category: groceries.Id),
                    Entry(account.Id, 180000, "Employer BV", 1)
                };
                Equal(store.InsertTransactions(entries), 2, "two entries inserted");
                Equal(store.InsertTransactions(entries), 0, "re-inserting the same entries is a no-op");
                Equal(store.Transactions(new()).Count, 2, "both entries readable");
                Equal(store.Transactions(new())[0].BookingDate, entries[1].BookingDate, "dates survive the round trip");
                Equal(store.Transactions(new() { SearchText = "Albert" }).Count, 1, "full-text search finds one");
                Equal(store.Transactions(new() { SearchText = "Alb" }).Count, 1, "prefix search works");
                Equal(store.Transactions(new() { SearchText = "nonexistent" }).Count, 0, "search excludes non-matches");
                Equal(store.Transactions(new() { SearchText = "\"* OR (" }).Count, 0, "search syntax is not interpreted");
                Equal(store.Transactions(new() { UncategorizedOnly = true }).Count, 1, "uncategorised filter");
                Equal(store.SpendingByCategory(ledger, From, To, "EUR").First(t => t.CategoryId == groceries.Id).Total.MinorUnits, -4550, "grocery total aggregated");
                var rule = new CategoryRule { CategoryId = groceries.Id, Value = "albert heijn" };
                Check(rule.Matches(entries[0]), "rule matches on counterparty text");
                Check(!rule.Matches(entries[1]), "rule does not match unrelated entry");
                store.SaveRule(rule with { Field = RuleField.CounterpartyIban, Op = RuleOperator.EqualTo });
                Equal(store.AllRules(ledger)[0].Field, RuleField.CounterpartyIban, "rule fields survive storage");
                Equal(store.AllRules(ledger)[0].Op, RuleOperator.EqualTo, "rule operators survive storage");

                var month = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Local);
                store.SaveBudgetLine(new BudgetLine { CategoryId = groceries.Id, Month = month, Limit = Euro(40_000) });
                store.SaveBudgetLine(new BudgetLine { CategoryId = groceries.Id, Month = month, Limit = Euro(45_000), RollsOver = true });
                Equal(store.BudgetLines(month, ledger).Single().Limit.MinorUnits, 45_000, "a plan is one per category and month");
            }
            using (var reopened = new LedgerStore(path))
            {
                Equal(reopened.AllLedgers().Count, 1, "re-opening does not create another budget");
                Equal(reopened.AllCategories(reopened.AllLedgers()[0].Id).Count, 13, "migrations are idempotent");
            }
            Directory.Delete(folder, recursive: true);
        });

        await Section("Budgets are kept apart", () => WithStore((store, personal, _) =>
        {
            var shared = new Ledger { Name = "Shared" };
            store.CreateLedger(shared);
            Equal(store.AllCategories(shared.Id).Count, 13, "a new budget starts with the default categories");
            var link = new BankConnection { SessionId = "joint", AspspName = "ING", AspspCountry = "NL", ExpiresAt = DateTime.Now.AddDays(90), LedgerId = personal };
            store.SaveConnection(link);
            var mine = new BankAccount { Uid = "mine", LedgerId = personal, ConnectionId = link.Id, Name = "Mine", Currency = "EUR" };
            var ours = new BankAccount { Uid = "ours", LedgerId = shared.Id, ConnectionId = link.Id, Name = "Ours", Currency = "EUR" };
            store.SaveAccount(mine);
            store.SaveAccount(ours);
            store.SaveAccount(mine with { LedgerId = shared.Id, Name = "Mine again" });
            Equal(store.AccountByUid("mine")?.LedgerId, personal, "authorising again does not move an account");
            Equal(store.AccountByUid("mine")?.Name, "Mine again", "…but refreshes its details");
            Check(store.ConnectionIdsUsedOutside(personal).Contains(link.Id), "a shared consent is known to be shared");
            Equal(store.RemoveConnection(link.Id, personal), null, "disconnecting here leaves the consent others use");
            Equal(store.AllAccounts(shared.Id).Count, 1, "…and their accounts");
            Same(store.DeleteLedger(shared.Id), ["joint"], "deleting the last user of a consent hands it back for revoking");
            Refused(() => store.DeleteLedger(personal), "the only budget cannot be deleted");

            var other = new Ledger { Name = "Other" };
            store.CreateLedger(other);
            var from = store.ManualAccount("EUR", personal);
            var groceries = store.AllCategories(personal).First(c => c.Name == "Groceries").Id;
            var special = new Category { Name = "Only here" };
            store.SaveCategory(special, personal);
            var kept = Entry(from.Id, -100, "A", category: groceries, manual: true);
            var lost = Entry(from.Id, -200, "B", category: special.Id, manual: true);
            store.InsertTransactions([kept, lost]);
            store.MoveAccount(from.Id, other.Id);
            var moved = store.Transactions(new() { LedgerId = other.Id }).ToDictionary(t => t.Id);
            Equal(moved[kept.Id].CategoryId, store.AllCategories(other.Id).First(c => c.Name == "Groceries").Id, "a moved entry keeps a category of the same name");
            Check(moved[lost.Id] is { CategoryId: null, IsCategoryManual: false }, "…and loses one the other budget does not have");
        }));

        await Section("Hiding", () => WithStore((store, ledger, cash) =>
        {
            var toSavings = Entry(cash, -50_000, "J Jansen", iban: "NL00 SAVE 0123 4567 89");
            var fromSavings = Entry(cash, 20_000, "J JANSEN", 1, iban: "nl00save0123456789");
            var groceries = Entry(cash, -2_000, "Albert Heijn", 2);
            store.InsertTransactions([toSavings, fromSavings, groceries]);
            TransactionFilter visible = new() { LedgerId = ledger }, hidden = visible with { HiddenOnly = true };

            store.SetExcluded(true, [toSavings.Id]);
            Equal(store.Transactions(visible).Count, 2, "a hidden entry leaves the list");
            Same(store.Transactions(hidden).Select(t => t.Id), [toSavings.Id], "…and is listed under hidden");
            Equal(store.SpendingByCategory(ledger, From, To, "EUR").Sum(t => t.Total.MinorUnits), 18_000, "a hidden entry counts towards nothing");
            Check(store.Transactions(visible with { UncategorizedOnly = true }).All(t => t.Id != toSavings.Id), "a hidden entry never asks for a category");
            store.InsertTransactions([toSavings]);
            Equal(store.Transactions(hidden).Count, 1, "a re-synced entry stays hidden");

            var rule = HideRule.Matching(toSavings)!;
            Equal(rule.CounterpartyIban, "NL00SAVE0123456789", "rules key on the normalised IBAN");
            Same(store.TransactionIds(rule, ledger, false), [fromSavings.Id], "the rule finds the transfer back, in either direction");
            store.SaveHideRule(rule, ledger);
            store.SetExcluded(true, [fromSavings.Id]);
            Equal(store.HideRules(ledger).Count, 1, "rule saved");
            Equal(store.HideRulesByLedger()[ledger].Count, 1, "rule visible to the sync engine");
            var trend = store.MonthlyNet(ledger, "EUR", 1200);
            Equal(trend.Sum(m => m.Income.MinorUnits), 0, "hidden transfers are not income");
            Equal(trend.Sum(m => m.Expense.MinorUnits), 2_000, "hidden transfers are not spending");

            var byName = HideRule.Matching(groceries)!;
            Check(byName is { CounterpartyIban: null, CounterpartyName: "albert heijn" }, "falls back to the name");
            Check(byName.Matches(Entry(cash, -1, "  ALBERT   heijn ")), "name match ignores case and spacing");
            Check(!byName.Matches(Entry(cash, -1, "Albert Heijn Online")), "but is not a substring match");
        }));

        await Section("Combining", () => WithStore((store, ledger, cash) =>
        {
            var eatingOut = store.AllCategories(ledger).First(c => c.Name == "Eating Out").Id;
            var dinner = Entry(cash, -4_000, "Restaurant De Kas", category: eatingOut);
            var jan = Entry(cash, 1_000, "Jan", 2, note: "Tikkie dinner");
            var piet = Entry(cash, 1_000, "Piet", 3, note: "Tikkie dinner");
            var salary = Entry(cash, 5_000, "Employer", 4);
            store.InsertTransactions([dinner, jan, piet, salary]);
            Equal(Transaction.GroupParent([jan, dinner, piet])?.Id, dinner.Id, "the largest amount heads the group");
            var early = Entry(cash, 1_000, "Early");
            Equal(Transaction.GroupParent([jan, early])?.Id, early.Id, "ties go to the earliest");
            store.Combine(dinner.Id, [jan.Id, piet.Id]);

            var visible = new TransactionFilter { LedgerId = ledger };
            Check(store.Transactions(visible).Select(t => t.Id).ToHashSet().SetEquals([dinner.Id, salary.Id]), "paybacks leave the list");
            Same(store.LinkedTransactions(ledger).Select(t => t.Id), [jan.Id, piet.Id], "…and come back as the dinner's parts");
            var eating = store.SpendingByCategory(ledger, From, To, "EUR").First(t => t.CategoryId == eatingOut);
            Equal(eating.Total.MinorUnits, -2_000, "the dinner counts at its net");
            Equal(eating.TransactionCount, 1, "…as one entry");
            Equal(store.IncomeByCategory(ledger, From, To, "EUR").Sum(t => t.Total.MinorUnits), 5_000, "paybacks are not income");
            Equal(store.CumulativeSpend(ledger, From, To, "EUR")[^1].Amount.MinorUnits, 2_000, "spending pace uses the net amount");
            Equal(store.TopCounterparties(ledger, From, To, "EUR")[0].Total.MinorUnits, 2_000, "top payees use the net amount");
            Same(store.Transactions(visible with { SearchText = "Piet" }).Select(t => t.Id), [dinner.Id], "searching for a payback finds its group");
            store.SetExcluded(true, [jan.Id]);
            Equal(store.LinkedTransactions(ledger).Count, 2, "a part cannot be hidden on its own");

            var hotel = Entry(cash, -10_000, "Hotel", 1);
            store.InsertTransactions([hotel]);
            Equal(Transaction.GroupParent([hotel, dinner], new HashSet<Guid> { dinner.Id })?.Id, dinner.Id, "an existing group head is kept");
            store.Combine(hotel.Id, [dinner.Id]);
            var flattened = store.LinkedTransactions(ledger);
            Check(flattened.Count == 3 && flattened.All(t => t.ParentId == hotel.Id), "folding a group into another flattens it");
            store.SeparateAll(hotel.Id);
            Equal(store.LinkedTransactions(ledger).Count, 0, "separating all dissolves the group");

            var dollars = Entry(cash, 500, "Friend abroad", currency: "USD");
            store.InsertTransactions([dollars]);
            Refused(() => store.Combine(dinner.Id, [dollars.Id]), "mixed currencies are refused");
            var other = new Ledger { Name = "Other" };
            store.CreateLedger(other);
            var elsewhere = Entry(store.ManualAccount("EUR", other.Id).Id, 1_000, "Elsewhere");
            store.InsertTransactions([elsewhere]);
            Refused(() => store.Combine(dinner.Id, [elsewhere.Id]), "combining across budgets is refused");
            store.Combine(dinner.Id, [jan.Id, piet.Id]);
            store.DeleteTransaction(dinner.Id);
            Check(store.Transactions(visible).Any(t => t.Id == piet.Id), "deleting a group's head frees its parts");
        }));

        await Section("Same place, different description", () =>
        {
            Transaction Card(string text) => Entry(Guid.NewGuid(), -500, null, note: text);
            Transaction Named(string name, string? note = null) => Entry(Guid.NewGuid(), -500, name, note: note);
            var jumbo = Card("BEA, Apple Pay Jumbo Voorbeeldl.,PAS001 NR:AB1C23, 19.09.26/12:00 ZWOLLE");
            Equal(MerchantName.Display(jumbo), "Jumbo Voorbeeldl.", "card payment noise is stripped for display");
            Equal(MerchantName.Key(jumbo), "jumbo voorbeeldl", "…and folded for comparison");
            Equal(MerchantName.Key(Card("BEA, Apple Pay Albert Heijn 1002,PAS001 NR:AB123456, 19.09.26/13:00 ZWOLLE")), "albert heijn", "store numbers are dropped");
            Equal(MerchantName.Key(Card("BEA, Apple Pay ALBERT HEIJN 1001,PAS001 NR:AB12CD34, 02.09.26/09:00 ZWOLLE")), "albert heijn", "case and branch number do not matter");
            Equal(MerchantName.Key(Card("BEA, Betaalpas LIDL,PAS001 NR:12345678, 21.09.26/14:00 ZWOLLE")), "lidl", "Betaalpas prefix stripped");
            Equal(MerchantName.Key(Card("GEA, Betaalpas Geldmaat Zwolle,PAS001 NR:1, 01.09.26/10:00 ZWOLLE")), "geldmaat zwolle", "cash machines too");
            Equal(MerchantName.Key(Card("eCom, Apple Pay Uber *Eats,PAS001 NR:9, 03.09.26/20:00 AMSTERDAM")), "uber eats", "online card payments too");
            Equal(MerchantName.Key(Named("Sportschool Zwolle B.V.", "Incasso 2026-09 ref 881")), "sportschool zwolle b v", "a counterparty name wins over the description");
            Check(MerchantName.Key(Named("12345")) is null, "a name of only digits matches nothing");
            Equal(MerchantName.Key(Named("Καφές")), MerchantName.Key(Named("ΚΑΦΕΣ")), "Greek names fold case and accents");
            Equal(MerchantName.Match("jumbo", "jumbo voorbeeldl"), MerchantMatch.Similar, "a bare name is similar to its branch");
            Check(MerchantName.Match("jumbo stationsplein", "jumbo voorbeeldl") is null, "two different branches do not match");
            Check(MerchantName.Match("ah", "ah to go") is null, "very short names do not prefix-match");
            Check(MerchantName.Match("alber", "albert heijn") is null, "never by partial words");
        });

        await Section("Filing new entries where the last ones went", () =>
        {
            Guid groceries = Guid.NewGuid(), eatingOut = Guid.NewGuid(), subscriptions = Guid.NewGuid();
            CategorizedEntry Filed(string? name, Guid category, bool manual = false, int day = 0, string? iban = null) => new(name, iban, null, category, manual, Origin.AddDays(day));
            Transaction Arriving(string? name, string? iban = null, string? note = null) => Entry(Guid.NewGuid(), -1_000, name, iban: iban, note: note);
            var memory = new CategoryMemory([
                Filed("Albert Heijn 1001", groceries, true), Filed("ALBERT HEIJN 1002", groceries, true, 1),
                Filed("Spotify AB", subscriptions, day: 2, iban: "NL55 INGB 0000 0000 01")]);
            Equal(memory.CategoryFor(Arriving(null, note: "BEA, Apple Pay Albert Heijn 1003,PAS001 NR:AB1, 19.09.26/13:00 ZWOLLE")), groceries, "a card payment lands where the same shop went before");
            Equal(memory.CategoryFor(Arriving("Spotify AB")), subscriptions, "a rule's choice is learned from too");
            Equal(memory.CategoryFor(Arriving(null, "nl55ingb0000000001")), subscriptions, "an entry with no name is recognised by its IBAN");
            Check(memory.CategoryFor(Arriving("Etos")) is null, "a place never seen before is left alone");
            Check(memory.CategoryFor(Arriving(null)) is null, "an entry with nothing to go on matches nothing");
            Equal(memory.PlaceCount, 3, "one place per name, plus the IBAN it was also seen by");
            Equal(new CategoryMemory([Filed("Jumbo", eatingOut), Filed("Jumbo", eatingOut, day: 1), Filed("Jumbo", eatingOut, day: 2), Filed("Jumbo", groceries, true, 3)])
                .CategoryFor(Arriving("Jumbo")), groceries, "one filed by hand outranks three filed by a rule");
            Equal(new CategoryMemory([Filed("Kiosk", eatingOut, true), Filed("Kiosk", groceries, true, 1), Filed("Kiosk", groceries, true, 2)])
                .CategoryFor(Arriving("Kiosk")), groceries, "where a place has gone both ways, the usual one wins");
            Equal(new CategoryMemory([Filed("Jumbo Voorbeeldl.", groceries, true)]).CategoryFor(Arriving("Jumbo")), groceries, "a bare name follows the branch it matches");
            Check(new CategoryMemory([Filed("Jumbo Voorbeeldl.", groceries, true), Filed("Jumbo Foodmarkt Cafe", eatingOut, true)])
                .CategoryFor(Arriving("Jumbo")) is null, "unless the branches disagree, when nothing is guessed");
        });

        await Section("Days, months and unfolding a category", () => WithStore((store, ledger, cash) =>
        {
            var categories = store.AllCategories(ledger);
            var transfer = categories.First(c => c.Kind == CategoryKind.Transfer).Id;
            var groceries = categories.First(c => c.Name == "Groceries").Id;
            var lunch = Entry(cash, -1_500, "Lunch");
            var coffee = Entry(cash, -350, "Coffee");
            var salary = Entry(cash, 250_000, "Employer");
            var dinner = Entry(cash, -8_400, "Dinner", 2, category: groceries);
            var tikkie = Entry(cash, 5_600, "Tikkie", 3);
            var savings = Entry(cash, -100_000, "Savings", 4, category: transfer);
            var hidden = Entry(cash, -99_900, "Own account", 5, category: groceries);
            store.InsertTransactions([lunch, coffee, salary, dinner, tikkie, savings, hidden]);
            store.Combine(dinner.Id, [tikkie.Id]);
            store.SetExcluded(true, [hidden.Id]);
            var days = store.DailyTotals(ledger, From, To, "EUR").ToDictionary(d => d.Day);
            Equal(days[Origin.StartOfDay()].Spent.MinorUnits, 1_850, "a day's spending is summed");
            Equal(days[Origin.StartOfDay()].Received.MinorUnits, 250_000, "money in is kept apart");
            Equal(days[Origin.AddDays(2).StartOfDay()].Spent.MinorUnits, 2_800, "a combined dinner counts at its net, on its own day");
            Equal(days.Count, 2, "paybacks, transfers and hidden entries are not days of their own");
            var filed = store.Entries(ledger, groceries, From, To, "EUR");
            Check(filed.Single() is { IsCombined: true, Amount.MinorUnits: -2_800, Name: "Dinner" }, "a category unfolds into its entries at their net");
            Equal(store.Entries(ledger, null, From, To, "EUR").Count, 3, "the uncategorised bucket unfolds too");
            Equal(store.EarliestBookingDate(ledger), lunch.BookingDate, "month stepping stops at the first entry");
            var memory = store.CategoryMemoryByLedger()[ledger];
            Equal(memory.CategoryFor(Entry(cash, -1, "Dinner")), groceries, "the ledger remembers where it filed a place");
            Check(memory.CategoryFor(Entry(cash, -1, "Own account")) is null, "a hidden entry teaches nothing");
        }));

        await Section("Ring hit test", () =>
        {
            int? Hit(double x, double y, double width = 200, params double[] values) => RingHitTest.Index(x, y, width, 200, values.Length == 0 ? [3, 1] : values, 0.5);
            Equal(Hit(100, 15), 0, "twelve o'clock starts the first slice");
            Equal(Hit(180, 100), 0, "three o'clock is still the first");
            Equal(Hit(25, 90), 1, "past three quarters is the second slice");
            Check(Hit(100, 100) is null, "the hole hits nothing");
            Check(Hit(5, 5) is null, "nor the corners");
            Equal(Hit(240, 100, 300), 0, "a wide frame centres the ring");
            Check(Hit(180, 100, 200, 0, 0) is null, "nor does one with nothing in it");
        });

        await Section("Savings and stocks", () => WithStore((store, personal, _) =>
        {
            var id = Guid.NewGuid();
            var start = Origin.StartOfDay();
            HoldingEntry Put(long minor, int day, int created = 0) => new() { HoldingId = id, Kind = HoldingEntryKind.Contribution, Date = start.AddDays(day), Amount = Euro(minor), CreatedAt = Origin.AddSeconds(created) };
            HoldingEntry Worth(long minor, int day, int created = 0) => Put(minor, day, created) with { Kind = HoldingEntryKind.Valuation };
            var timeline = HoldingMath.Timeline([Put(100_000, 0), Worth(105_000, 30), Put(50_000, 45), Put(-20_000, 50), Worth(140_000, 60)]);
            Same(timeline.Select(p => p.Value), [100_000, 105_000, 155_000, 135_000, 140_000], "value follows every entry");
            Same(timeline.Select(p => p.Invested), [100_000, 100_000, 150_000, 130_000, 130_000], "a value update leaves what was put in alone");
            Equal(timeline[^1].Growth, 10_000, "growth is value less what went in");
            Check(HoldingMath.PositionAsOf(start.AddDays(-1), timeline) is null, "nothing before the first entry");
            Equal(HoldingMath.PositionAsOf(start.AddDays(40), timeline)?.Value, 105_000, "between entries, the last one holds");
            var sameDay = HoldingMath.Timeline([Worth(210_000, 0, 1), Put(10_000, 0, 2), Put(200_000, -1)]);
            Equal(sameDay[^1].Value, 210_000, "a same-day value already includes that day's deposit");
            Equal(sameDay[^1].Invested, 210_000, "…and the deposit still counts as put in");
            var month = start.StartOfMonth();
            var monthly = HoldingMath.Monthly(timeline, Enumerable.Range(-1, 5).Select(i => month.AddMonths(i)), start.AddDays(400));
            Equal(monthly.Count, 4, "one point per month from the first entry on");
            Equal(monthly[^1].Value, 140_000, "the latest month shows the latest value");

            var saver = new Holding { Kind = HoldingKind.Savings, Name = "Spaarrekening", Institution = "ING", Currency = "EUR", ColorHex = "#34A853", SymbolName = "banknote.fill" };
            var interest = Worth(501_250, 31) with { HoldingId = saver.Id };
            store.CreateHolding(saver, personal, [Put(500_000, 0) with { HoldingId = saver.Id, Note = "Opening balance" }]);
            store.SaveHoldingEntry(interest);
            store.SaveHoldingEntry(interest with { Amount = Euro(501_500) });
            Equal(store.HoldingEntries(personal).Count, 2, "editing an entry does not duplicate it");
            Equal(store.HoldingEntries(personal)[^1].Amount.MinorUnits, 501_500, "the edit is kept");
            store.DeleteHolding(saver.Id);
            Equal(store.HoldingEntries(personal).Count, 0, "deleting an account takes its entries with it");
        }));

        await Section("Syncing on its own", () =>
        {
            var now = Origin;
            var interval = SyncSchedule.AutomaticInterval;
            Check(SyncSchedule.IsDue(null, null, now), "a bank never synced syncs as the app opens");
            Check(SyncSchedule.IsDue(now - interval, null, now), "so does one last synced a full interval ago");
            Check(!SyncSchedule.IsDue(now - interval + TimeSpan.FromMinutes(1), null, now), "one synced within the interval is left alone");
            Check(!SyncSchedule.IsDue(now - 3 * interval, now.AddMinutes(-1), now), "a sync that just failed is not retried");
            Check(!SyncSchedule.IsDue(now.AddMinutes(-1), now - 3 * interval, now), "a recent success counts whatever this run tried");
        });
    }
}
