using System.Text;
using Budget.Models;

namespace Budget.Persistence;

public sealed record TransactionFilter
{
    /// <summary>Null reaches every budget; the UI always sets it.</summary>
    public Guid? LedgerId { get; init; }
    public DateTime? From { get; init; }
    public DateTime? To { get; init; }
    public string? SearchText { get; init; }
    public bool UncategorizedOnly { get; init; }
    /// <summary>Hidden entries are a separate list, not a subset of the normal one.</summary>
    public bool HiddenOnly { get; init; }
    /// <summary>High enough that Activity shows everything rather than silently truncating.</summary>
    public int Limit { get; init; } = 5_000;
}

public sealed record CategoryTotal(Guid? CategoryId, Money Total, int TransactionCount);

/// <summary>One entry behind a category's total. The amount is net of anything combined into it.</summary>
public sealed record CategoryEntry(Guid Id, DateTime BookingDate, string Name, Money Amount, bool IsCombined);

public sealed record MonthNet(DateTime Month, Money Income, Money Expense);
public sealed record DayPoint(DateTime Day, Money Amount);
/// <summary>Positive magnitudes, both.</summary>
public sealed record DayTotal(DateTime Day, Money Spent, Money Received);
public sealed record CounterpartyTotal(string Name, Money Total, int Count);
public sealed record CategoryMonthPoint(DateTime Month, Guid? CategoryId, Money Total);

public sealed partial class LedgerStore
{
    /// <summary>
    /// Inserts entries that are not already present, returning how many rows
    /// changed. Existing rows keep their category, notes, hiding and combining,
    /// so those survive a sync of an overlapping date range.
    /// </summary>
    public int InsertTransactions(IReadOnlyCollection<Transaction> transactions) =>
        transactions.Count == 0 ? 0 : Locked(() => _db.Transaction(() => transactions.Sum(t => _db.Run(
            """
            INSERT INTO transactions (
                id, account_id, external_id, dedupe_key, booking_date, value_date,
                amount_minor, currency, counterparty_name, counterparty_iban,
                remittance_info, bank_transaction_code, status, category_id,
                is_category_manual, note, imported_at, is_excluded
            ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
            ON CONFLICT(dedupe_key) DO UPDATE SET
                booking_date = excluded.booking_date,
                status = CASE
                    WHEN transactions.status = 'pending' AND excluded.status = 'booked'
                    THEN excluded.status
                    ELSE transactions.status
                END
            WHERE transactions.booking_date <> excluded.booking_date
               OR (transactions.status = 'pending' AND excluded.status = 'booked')
            """,
            t.Id, t.AccountId, t.ExternalId, t.DedupeKey, t.BookingDate, t.ValueDate,
            t.Amount.MinorUnits, t.Amount.Currency, t.CounterpartyName, t.CounterpartyIban,
            t.RemittanceInfo, t.BankTransactionCode, Raw.Of(t.Status), t.CategoryId,
            t.IsCategoryManual, t.Note, t.ImportedAt, t.IsExcluded))));

    /// <summary>
    /// Top-level entries only. Entries combined into another come back through
    /// <see cref="LinkedTransactions"/>, nested under their parent.
    /// </summary>
    public List<Transaction> Transactions(TransactionFilter filter) => Locked(() =>
    {
        var clauses = new List<string> { "t.parent_id IS NULL", "t.is_excluded = ?" };
        var parameters = new List<object?> { filter.HiddenOnly };
        if (filter.LedgerId is { } ledger)
        {
            clauses.Add("t.account_id IN (SELECT id FROM accounts WHERE ledger_id = ?)");
            parameters.Add(ledger);
        }
        if (filter.From is { } from) { clauses.Add("t.booking_date >= ?"); parameters.Add(from); }
        if (filter.To is { } to) { clauses.Add("t.booking_date < ?"); parameters.Add(to); }
        if (filter.UncategorizedOnly) clauses.Add("t.category_id IS NULL");
        if (filter.SearchText?.Trim() is { Length: > 0 } search)
        {
            // A hit on a linked entry surfaces its parent, so a payback can
            // still be found after it was folded into the dinner.
            clauses.Add(
                """
                t.id IN (
                    SELECT COALESCE(x.parent_id, x.id)
                      FROM transactions_fts
                      JOIN transactions x ON x.rowid = transactions_fts.rowid
                     WHERE transactions_fts MATCH ?
                )
                """);
            parameters.Add(FtsQuery(search));
        }
        parameters.Add(filter.Limit);
        return _db.Query(
            $"""
            SELECT t.* FROM transactions t
             WHERE {string.Join(" AND ", clauses)}
             ORDER BY t.booking_date DESC, t.rowid DESC LIMIT ?;
            """, [.. parameters]).Select(DecodeTransaction).ToList();
    });

    /// <summary>Every entry in a budget that has been combined into another, oldest first.</summary>
    public List<Transaction> LinkedTransactions(Guid ledgerId) => Locked(() => _db.Query(
        """
        SELECT t.* FROM transactions t
         WHERE t.parent_id IS NOT NULL
           AND t.account_id IN (SELECT id FROM accounts WHERE ledger_id = ?)
         ORDER BY t.booking_date ASC, t.rowid ASC;
        """, ledgerId).Select(DecodeTransaction).ToList());

    /// <summary>Escapes user input for FTS5 and makes the trailing token a prefix query.</summary>
    private static string FtsQuery(string text)
    {
        var cleaned = new StringBuilder(text.Length);
        foreach (var c in text) cleaned.Append(char.IsLetterOrDigit(c) ? c : ' ');
        var tokens = cleaned.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return tokens.Length == 0
            ? "\"\""
            : string.Join(" AND ", tokens.Select((token, i) => i == tokens.Length - 1 ? $"\"{token}\"*" : $"\"{token}\""));
    }

    public void SetCategory(Guid? categoryId, IReadOnlyCollection<Guid> ids, bool manual)
    {
        if (ids.Count == 0) return;
        Locked(() => _db.Transaction(() =>
        {
            foreach (var chunk in ids.Chunk(400))
                _db.Run($"UPDATE transactions SET category_id = ?, is_category_manual = ? WHERE id IN ({Placeholders(chunk.Length)});",
                    Params(chunk, categoryId, manual));
        }));
    }

    /// <summary>
    /// Hides or restores entries. The category is kept, so restoring one puts it
    /// back where it was. Linked entries are skipped: they follow their parent.
    /// </summary>
    public void SetExcluded(bool excluded, IReadOnlyCollection<Guid> ids)
    {
        if (ids.Count == 0) return;
        Locked(() => _db.Transaction(() =>
        {
            foreach (var chunk in ids.Chunk(400))
                _db.Run($"UPDATE transactions SET is_excluded = ? WHERE parent_id IS NULL AND id IN ({Placeholders(chunk.Length)});",
                    Params(chunk, excluded));
        }));
    }

    /// <summary>Latest booking date held for an account, hidden and linked entries included, for the next fetch.</summary>
    public DateTime? LatestBookingDate(Guid accountId) => Locked(() =>
        _db.Query("SELECT MAX(booking_date) AS latest FROM transactions WHERE account_id = ?;", accountId)[0].DateOrNull("latest"));

    private static Transaction DecodeTransaction(Row row) => new()
    {
        Id = row.Id("id"),
        AccountId = row.Id("account_id"),
        ExternalId = row.TextOrNull("external_id"),
        DedupeKey = row.Text("dedupe_key"),
        BookingDate = row.Date("booking_date"),
        ValueDate = row.DateOrNull("value_date"),
        Amount = new Money(row.Long("amount_minor"), row.Text("currency")),
        CounterpartyName = row.TextOrNull("counterparty_name"),
        CounterpartyIban = row.TextOrNull("counterparty_iban"),
        RemittanceInfo = row.TextOrNull("remittance_info"),
        BankTransactionCode = row.TextOrNull("bank_transaction_code"),
        Status = Raw.Parse(row.Text("status"), TransactionStatus.Booked),
        CategoryId = row.IdOrNull("category_id"),
        IsCategoryManual = row.Bool("is_category_manual"),
        Note = row.TextOrNull("note"),
        ImportedAt = row.Date("imported_at"),
        IsExcluded = row.Bool("is_excluded"),
        ParentId = row.IdOrNull("parent_id")
    };

    // Combining

    /// <summary>
    /// Folds entries into a parent: the group then counts once, on the parent's
    /// date and in its category, with everyone's amounts summed. Groups never
    /// nest; anything already folded into a child moves up to the new parent.
    /// </summary>
    public void Combine(Guid parentId, IEnumerable<Guid> childIds)
    {
        var children = childIds.Where(id => id != parentId).Distinct().ToList();
        if (children.Count == 0) return;
        Locked(() =>
        {
            Guid[] ids = [parentId, .. children];
            var rows = _db.Query(
                $"""
                SELECT t.currency AS currency, a.ledger_id AS ledger_id
                  FROM transactions t JOIN accounts a ON a.id = t.account_id
                 WHERE t.id IN ({Placeholders(ids.Length)});
                """, Params(ids));
            if (rows.Count != ids.Length)
                throw new BudgetException("Some of those transactions no longer exist. Reload and try again.");
            if (rows.Select(r => r.TextOrNull("currency")).Distinct().Count() != 1)
                throw new BudgetException("Only transactions in the same currency can be combined.");
            if (rows.Select(r => r.TextOrNull("ledger_id")).Distinct().Count() != 1)
                throw new BudgetException("Only transactions from the same budget can be combined.");

            var marks = Placeholders(children.Count);
            _db.Transaction(() =>
            {
                _db.Run("UPDATE transactions SET parent_id = NULL WHERE id = ?;", parentId);
                _db.Run($"UPDATE transactions SET parent_id = ? WHERE parent_id IN ({marks});", Params(children, parentId));
                // A hidden entry folded into a visible one is plainly meant to
                // count, so linking un-hides it.
                _db.Run($"UPDATE transactions SET parent_id = ?, is_excluded = 0 WHERE id IN ({marks});", Params(children, parentId));
            });
        });
    }

    public void Separate(Guid id) => Locked(() => _db.Run("UPDATE transactions SET parent_id = NULL WHERE id = ?;", id));
    public void SeparateAll(Guid parentId) => Locked(() => _db.Run("UPDATE transactions SET parent_id = NULL WHERE parent_id = ?;", parentId));

    // Manual entry

    /// <summary>
    /// The account a budget's manual entries are filed under, created on first
    /// use so the user never has to set one up.
    /// </summary>
    public BankAccount ManualAccount(string currency, Guid ledgerId) => Locked(() =>
    {
        var code = currency.ToUpperInvariant();
        var existing = _db.Query(
            "SELECT * FROM accounts WHERE is_manual = 1 AND ledger_id = ? AND currency = ? ORDER BY rowid LIMIT 1;",
            ledgerId, code).Select(DecodeAccount).FirstOrDefault();
        if (existing is not null) return existing;

        // Uid is unique across the whole database, so it names the budget.
        var account = new BankAccount
        {
            Uid = $"manual:{SqliteConnection.Key(ledgerId)}:{code}",
            LedgerId = ledgerId,
            Name = "Cash & Manual",
            Currency = code,
            IsManual = true
        };
        SaveAccountRow(account);
        return account;
    });

    /// <summary>
    /// Manual entries get a unique dedupe key: two identical cash purchases on
    /// the same day are two real transactions, not a duplicate.
    /// </summary>
    public void InsertManualTransaction(Transaction t) =>
        InsertTransactions([t with { DedupeKey = $"manual|{SqliteConnection.Key(t.Id)}" }]);

    /// <summary>Full update of a single entry from the editor. Hiding and combining have their own calls.</summary>
    public void UpdateTransaction(Transaction t) => Locked(() => _db.Run(
        """
        UPDATE transactions SET
            account_id         = ?,
            booking_date       = ?,
            value_date         = ?,
            amount_minor       = ?,
            currency           = ?,
            counterparty_name  = ?,
            remittance_info    = ?,
            category_id        = ?,
            is_category_manual = ?,
            note               = ?
        WHERE id = ?
        """,
        t.AccountId, t.BookingDate, t.ValueDate, t.Amount.MinorUnits, t.Amount.Currency,
        t.CounterpartyName, t.RemittanceInfo, t.CategoryId, t.IsCategoryManual, t.Note, t.Id));

    public void DeleteTransaction(Guid id) => Locked(() => _db.Run("DELETE FROM transactions WHERE id = ?;", id));

    // Analytics
    //
    // Every figure below reads ledger_entries, never transactions: that view is
    // where hidden entries drop out and combined ones collapse into a single net
    // amount, so no total can forget either rule.

    /// <summary>Spend per category over a half-open range. Transfers are left out.</summary>
    public List<CategoryTotal> SpendingByCategory(Guid ledgerId, DateTime from, DateTime to, string currency) => Locked(() => _db.Query(
        """
        SELECT t.category_id AS category_id,
               SUM(t.amount_minor) AS total,
               COUNT(*) AS count
        FROM ledger_entries t
        LEFT JOIN categories c ON c.id = t.category_id
        WHERE t.ledger_id = ?
          AND t.booking_date >= ? AND t.booking_date < ?
          AND t.currency = ?
          AND (c.kind IS NULL OR c.kind != 'transfer')
        GROUP BY t.category_id
        ORDER BY total ASC;
        """, ledgerId, from, to, currency).Select(row => Total(row, currency)).ToList());

    /// <summary>Income per category for a period: the mirror of <see cref="SpendingByCategory"/>.</summary>
    public List<CategoryTotal> IncomeByCategory(Guid ledgerId, DateTime from, DateTime to, string currency) => Locked(() => _db.Query(
        """
        SELECT t.category_id AS category_id,
               SUM(t.amount_minor) AS total,
               COUNT(*) AS count
          FROM ledger_entries t
          LEFT JOIN categories c ON c.id = t.category_id
         WHERE t.ledger_id = ?
           AND t.booking_date >= ? AND t.booking_date < ?
           AND t.currency = ? AND t.amount_minor > 0
           AND (c.kind IS NULL OR c.kind != 'transfer')
         GROUP BY t.category_id
         ORDER BY total DESC;
        """, ledgerId, from, to, currency).Select(row => Total(row, currency)).ToList());

    private static CategoryTotal Total(Row row, string currency) =>
        new(row.IdOrNull("category_id"), new Money(row.LongOrNull("total") ?? 0, currency), row.Int("count"));

    /// <summary>The entries behind one category's figure for a period, newest first; they add up to it.</summary>
    public List<CategoryEntry> Entries(Guid ledgerId, Guid? categoryId, DateTime from, DateTime to, string currency) => Locked(() => _db.Query(
        """
        SELECT t.id AS id, t.booking_date AS booking_date,
               t.counterparty_name AS counterparty_name, t.remittance_info AS remittance_info,
               t.amount_minor AS amount_minor,
               EXISTS (SELECT 1 FROM transactions c WHERE c.parent_id = t.id) AS is_combined
          FROM ledger_entries t
         WHERE t.ledger_id = ?
           AND t.booking_date >= ? AND t.booking_date < ?
           AND t.currency = ?
           AND t.category_id IS ?
         ORDER BY t.booking_date DESC, t.amount_minor ASC;
        """, ledgerId, from, to, currency, categoryId).Select(row =>
        {
            var minor = row.Long("amount_minor");
            var name = MerchantName.Named(row.TextOrNull("counterparty_name"), row.TextOrNull("remittance_info"))
                ?? (minor < 0 ? "Payment" : "Deposit");
            return new CategoryEntry(row.Id("id"), row.Date("booking_date"), name, new Money(minor, currency), row.Bool("is_combined"));
        }).ToList());

    private static DateTime TrendStart(int months) => DateTime.Now.StartOfMonth().AddMonths(-(months - 1));

    /// <summary>Net movement per month for the trend chart, oldest first.</summary>
    public List<MonthNet> MonthlyNet(Guid ledgerId, string currency, int months) => Locked(() => _db.Query(
        """
        SELECT t.booking_date AS booking_date, t.amount_minor AS amount_minor
        FROM ledger_entries t
        LEFT JOIN categories c ON c.id = t.category_id
        WHERE t.ledger_id = ? AND t.booking_date >= ? AND t.currency = ?
          AND (c.kind IS NULL OR c.kind != 'transfer')
        """, ledgerId, TrendStart(months), currency)
        .GroupBy(row => row.Date("booking_date").StartOfMonth())
        .OrderBy(g => g.Key)
        .Select(g =>
        {
            var amounts = g.Select(row => row.Long("amount_minor")).ToList();
            return new MonthNet(g.Key,
                new Money(amounts.Where(a => a >= 0).Sum(), currency),
                new Money(-amounts.Where(a => a < 0).Sum(), currency));
        }).ToList());

    /// <summary>Money out and money in per day. The same rules as every other figure.</summary>
    public List<DayTotal> DailyTotals(Guid ledgerId, DateTime from, DateTime to, string currency) => Locked(() => _db.Query(
        """
        SELECT t.booking_date AS booking_date, t.amount_minor AS amount_minor
          FROM ledger_entries t
          LEFT JOIN categories c ON c.id = t.category_id
         WHERE t.ledger_id = ?
           AND t.booking_date >= ? AND t.booking_date < ?
           AND t.currency = ?
           AND (c.kind IS NULL OR c.kind != 'transfer');
        """, ledgerId, from, to, currency)
        .GroupBy(row => row.Date("booking_date").StartOfDay())
        .OrderBy(g => g.Key)
        .Select(g =>
        {
            var amounts = g.Select(row => row.Long("amount_minor")).ToList();
            return new DayTotal(g.Key,
                new Money(-amounts.Where(a => a < 0).Sum(), currency),
                new Money(amounts.Where(a => a >= 0).Sum(), currency));
        }).ToList());

    /// <summary>Running total of spending through a period, one point per day that had any.</summary>
    public List<DayPoint> CumulativeSpend(Guid ledgerId, DateTime from, DateTime to, string currency) => Locked(() =>
    {
        long running = 0;
        return _db.Query(
            """
            SELECT t.booking_date AS booking_date, t.amount_minor AS amount_minor
              FROM ledger_entries t
              LEFT JOIN categories c ON c.id = t.category_id
             WHERE t.ledger_id = ?
               AND t.booking_date >= ? AND t.booking_date < ?
               AND t.currency = ?
               AND t.amount_minor < 0
               AND (c.kind IS NULL OR c.kind != 'transfer')
             ORDER BY t.booking_date ASC;
            """, ledgerId, from, to, currency)
            .GroupBy(row => row.Date("booking_date").StartOfDay())
            .OrderBy(g => g.Key)
            .Select(g => new DayPoint(g.Key, new Money(running += g.Sum(row => Math.Abs(row.Long("amount_minor"))), currency)))
            .ToList();
    });

    /// <summary>The first day this budget has anything booked on; null for an empty one.</summary>
    public DateTime? EarliestBookingDate(Guid ledgerId) => Locked(() =>
        _db.Query("SELECT MIN(booking_date) AS first FROM ledger_entries WHERE ledger_id = ?;", ledgerId)[0].DateOrNull("first"));

    /// <summary>
    /// Who you actually paid, largest first. Names arrive with inconsistent
    /// casing and padding, so they are folded before grouping.
    /// </summary>
    public List<CounterpartyTotal> TopCounterparties(Guid ledgerId, DateTime from, DateTime to, string currency, int limit = 8) => Locked(() => _db.Query(
        """
        SELECT TRIM(LOWER(COALESCE(NULLIF(t.counterparty_name, ''), t.remittance_info, 'Unknown'))) AS key,
               MIN(COALESCE(NULLIF(t.counterparty_name, ''), t.remittance_info, 'Unknown')) AS label,
               SUM(ABS(t.amount_minor)) AS total,
               COUNT(*) AS count
          FROM ledger_entries t
          LEFT JOIN categories c ON c.id = t.category_id
         WHERE t.ledger_id = ?
           AND t.booking_date >= ? AND t.booking_date < ?
           AND t.currency = ?
           AND t.amount_minor < 0
           AND (c.kind IS NULL OR c.kind != 'transfer')
         GROUP BY key
         ORDER BY total DESC
         LIMIT ?;
        """, ledgerId, from, to, currency, limit)
        .Select(row => new CounterpartyTotal(row.TextOrNull("label") ?? "Unknown", new Money(row.LongOrNull("total") ?? 0, currency), row.Int("count")))
        .ToList());

    /// <summary>Spend per category per month, flat; the view decides which categories are worth drawing.</summary>
    public List<CategoryMonthPoint> CategoryTrend(Guid ledgerId, int months, string currency) => Locked(() => _db.Query(
        """
        SELECT t.booking_date AS booking_date,
               t.category_id  AS category_id,
               t.amount_minor AS amount_minor
          FROM ledger_entries t
          LEFT JOIN categories c ON c.id = t.category_id
         WHERE t.ledger_id = ? AND t.booking_date >= ? AND t.currency = ? AND t.amount_minor < 0
           AND (c.kind IS NULL OR c.kind != 'transfer');
        """, ledgerId, TrendStart(months), currency)
        .GroupBy(row => (Month: row.Date("booking_date").StartOfMonth(), Category: row.IdOrNull("category_id")))
        .OrderBy(g => g.Key.Month)
        .Select(g => new CategoryMonthPoint(g.Key.Month, g.Key.Category, new Money(g.Sum(row => Math.Abs(row.Long("amount_minor"))), currency)))
        .ToList());
}
