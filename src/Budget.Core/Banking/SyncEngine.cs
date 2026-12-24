using Budget.Models;
using Budget.Persistence;

namespace Budget.Banking;

public sealed record AccountResult(Guid AccountId, string AccountName, int Fetched, int Inserted, int AutoFiled = 0, string? Error = null);

public sealed record SyncReport(IReadOnlyList<AccountResult> Results, DateTime FinishedAt)
{
    public int TotalInserted => Results.Sum(r => r.Inserted);
    /// <summary>New entries filed because the same place had been categorised before.</summary>
    public int TotalAutoFiled => Results.Sum(r => r.AutoFiled);
    public IEnumerable<AccountResult> Failures => Results.Where(r => r.Error is not null);
}

/// <summary>
/// Pulls transactions for every connected account and files them in the ledger.
///
/// Syncing is incremental: after the first pull, only entries from shortly
/// before the newest one held are asked for. The overlap matters because banks
/// routinely backdate entries, and the store deduplicates whatever arrives twice.
/// </summary>
public sealed class SyncEngine(EnableBankingClient client, LedgerStore store)
{
    /// <summary>Banks offer from 90 days to about two years; asking for more is not an error.</summary>
    private const int InitialHistoryDays = 730;
    /// <summary>Re-fetch window before the newest known entry, to catch late bookings.</summary>
    private const int OverlapDays = 10;

    /// <summary>
    /// Records the accounts a fresh authorisation returned, new ones in
    /// <paramref name="ledgerId"/>. Returns those already filed in a different
    /// budget: they stay where they are, and the caller should say so, or the
    /// connection looks like it brought in nothing.
    /// </summary>
    public List<BankAccount> Register(BankConnection connection, IReadOnlyList<EB.Account> accounts, Guid ledgerId)
    {
        // A bank can complete authorisation and still share nothing. Checked
        // before the connection is written, so a link that would show up empty
        // forever is never saved.
        var usable = accounts.Where(a => !string.IsNullOrEmpty(a.Uid)).ToList();
        if (usable.Count == 0)
        {
            throw new BudgetException(accounts.Count == 0
                ? $"""
                   {connection.AspspName} completed the login but did not share any accounts.

                   This usually means no account was ticked on the bank's consent screen, or the account is not linked to your application in the Enable Banking control panel yet. Check both, then try connecting again.
                   """
                : $"""
                   {connection.AspspName} shared {accounts.Count} account{(accounts.Count == 1 ? "" : "s")}, but without the identifier needed to fetch them.

                   This is a bug on our side, not something you did. The raw reply is saved to last-session.json next to the database.
                   """);
        }

        store.SaveConnection(connection with { LedgerId = ledgerId });
        var keptElsewhere = new List<BankAccount>();
        foreach (var wire in usable)
        {
            // Keep the existing local id if this account has been seen before,
            // so its history stays attached to it.
            var existing = store.AccountByUid(wire.Uid!);
            store.SaveAccount(new BankAccount
            {
                Id = existing?.Id ?? Guid.NewGuid(),
                Uid = wire.Uid!,
                LedgerId = existing?.LedgerId ?? ledgerId,
                ConnectionId = connection.Id,
                Name = wire.DisplayName,
                Iban = wire.AccountId?.Iban,
                Currency = wire.Currency ?? existing?.Currency ?? "EUR",
                Product = wire.Product,
                CashAccountType = wire.CashAccountType,
                LastSyncedAt = existing?.LastSyncedAt
            });
            if (existing?.LedgerId is { } home && home != ledgerId) keptElsewhere.Add(existing);
        }
        return keptElsewhere;
    }

    /// <summary>
    /// Syncs every account in every budget. One failing does not stop the
    /// others: an expired consent on one bank should not block the rest.
    /// </summary>
    public async Task<SyncReport> SyncAll(bool fullHistory = false)
    {
        var results = new List<AccountResult>();
        try
        {
            // Each account is filed using the rules of the budget it belongs to,
            // and what that budget has already filed.
            var accounts = store.AllAccounts();
            var rules = store.RulesByLedger();
            var hideRules = store.HideRulesByLedger();
            var memories = store.CategoryMemoryByLedger();
            foreach (var account in accounts.Where(a => a.IsSyncable))
            {
                var ledger = account.LedgerId ?? Guid.Empty;
                results.Add(await Sync(
                    account, rules.GetValueOrDefault(ledger, []), hideRules.GetValueOrDefault(ledger, []),
                    memories.GetValueOrDefault(ledger) ?? new CategoryMemory(), fullHistory).ConfigureAwait(false));
            }
        }
        catch (Exception e)
        {
            results.Add(new AccountResult(Guid.Empty, "—", 0, 0, Error: e.Message));
        }
        return new SyncReport(results, DateTime.Now);
    }

    public async Task<AccountResult> Sync(
        BankAccount account, IReadOnlyList<CategoryRule> rules, IReadOnlyList<HideRule> hideRules, CategoryMemory memory, bool fullHistory = false)
    {
        try
        {
            var from = !fullHistory && store.LatestBookingDate(account.Id) is { } latest
                ? latest.AddDays(-OverlapDays)
                : DateTime.Now.AddDays(-InitialHistoryDays);
            var wires = await client.AllTransactions(account.Uid, from).ConfigureAwait(false);

            var mapped = new List<Transaction>(wires.Count);
            var autoFiled = new HashSet<string>();
            foreach (var wire in wires)
            {
                // A single malformed entry should not sink the whole account.
                if (TransactionMapper.Map(wire, account.Id, account.Uid) is not { } t) continue;
                // Only decides for entries not seen before: the store keeps an
                // existing row's hidden flag, so un-hiding by hand sticks.
                var hidden = hideRules.Any(rule => rule.Matches(t));
                // A rule the user wrote is the stronger statement, so the
                // learned category only fills in what the rules left open.
                var category = Categorize(t, rules);
                if (category is null && !hidden)
                {
                    category = memory.CategoryFor(t);
                    if (category is not null) autoFiled.Add(t.DedupeKey);
                }
                mapped.Add(t with { IsExcluded = hidden, CategoryId = category });
            }

            // Asked before the insert, so what is reported as filed
            // automatically counts only entries that were actually new.
            var alreadyHeld = store.KnownDedupeKeys(autoFiled);
            var inserted = store.InsertTransactions(mapped);
            store.MarkAccountSynced(account.Id, DateTime.Now);

            // Best effort: a bank that refuses balances should still get its
            // transactions filed.
            try
            {
                if (PreferredBalance(await client.Balances(account.Uid).ConfigureAwait(false)) is { } balance)
                    store.UpdateBalance(account.Id, balance, DateTime.Now);
            }
            catch (BudgetException) { /* the transactions are in, which is what matters */ }

            autoFiled.ExceptWith(alreadyHeld);
            return new AccountResult(account.Id, account.Name, wires.Count, inserted, autoFiled.Count);
        }
        catch (Exception e)
        {
            return new AccountResult(account.Id, account.Name, 0, 0, Error: e.Message);
        }
    }

    /// <summary>First matching rule wins; they arrive already sorted by priority.</summary>
    private static Guid? Categorize(Transaction t, IReadOnlyList<CategoryRule> rules) =>
        rules.FirstOrDefault(rule => rule.Matches(t))?.CategoryId;

    /// <summary>Applies a budget's rules to its entries without a category, after the rules change.</summary>
    public int RecategorizeUncategorized(Guid ledgerId)
    {
        var rules = store.AllRules(ledgerId);
        if (rules.Count == 0) return 0;
        var updated = 0;
        foreach (var t in store.Transactions(new TransactionFilter { LedgerId = ledgerId, UncategorizedOnly = true, Limit = 10_000 }))
        {
            if (Categorize(t, rules) is not { } category) continue;
            store.SetCategory(category, [t.Id], manual: false);
            updated++;
        }
        return updated;
    }

    /// <summary>
    /// Banks report several balance types and rarely the same set. This prefers
    /// what a person means by "how much have I got": the spendable figure,
    /// falling back through the booked ones.
    /// </summary>
    private static readonly string[] BalancePreference = ["ITAV", "CLAV", "ITBD", "CLBD", "XPCD", "VALU", "OTHR"];

    public static Money? PreferredBalance(IReadOnlyList<EB.Balance> balances)
    {
        if (balances.Count == 0) return null;
        var chosen = BalancePreference.Select(type => balances.FirstOrDefault(b => b.BalanceType == type)).FirstOrDefault(b => b is not null) ?? balances[0];
        return chosen.BalanceAmount is { Value: { } value, Currency: { } currency } ? Money.ParseDecimal(value, currency) : null;
    }
}
