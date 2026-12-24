using Budget.Models;

namespace Budget.Persistence;

/// <summary>
/// Owns the single SQLite connection and serialises every read and write. No
/// other type holds a database handle.
///
/// The database holds every budget (<see cref="Ledger"/>). Anything the UI
/// reads is scoped to one of them; only syncing works across all at once,
/// because a bank consent is not tied to a budget.
/// </summary>
public sealed partial class LedgerStore : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly Lock _gate = new();

    public LedgerStore(string path)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
        _db = new SqliteConnection(path);
        try { Migrate(); }
        catch { _db.Dispose(); throw; }
    }

    public void Dispose() { lock (_gate) _db.Dispose(); }

    private T Locked<T>(Func<T> work) { lock (_gate) return work(); }
    private void Locked(Action work) { lock (_gate) work(); }

    private void Migrate()
    {
        var applied = _db.UserVersion;
        if (applied > Schema.Migrations.Count)
            throw new BudgetException("This database was made by a newer version of Budget. Update the app to open it.");
        if (applied == Schema.Migrations.Count) return;

        // Foreign keys must be off while migrations run: one that rebuilds a
        // parent table drops it, and with enforcement on that DROP would cascade
        // and erase the transaction history. The pragma is a no-op inside a
        // transaction, so it is set outside the loop.
        _db.Execute("PRAGMA foreign_keys = OFF;");
        try
        {
            for (var index = applied; index < Schema.Migrations.Count; index++)
            {
                _db.Transaction(() =>
                {
                    _db.Execute(Schema.Migrations[index]);
                    var violations = _db.Query("PRAGMA foreign_key_check;");
                    if (violations.Count > 0) throw new SqliteFailure($"migration {index + 1} left {violations.Count} orphaned row(s)");
                });
                _db.UserVersion = index + 1;
            }
        }
        finally { _db.Execute("PRAGMA foreign_keys = ON;"); }

        // A brand-new database: the migrations have created the first budget,
        // which starts with the default categories.
        if (applied != 0) return;
        _db.Transaction(() =>
        {
            if (_db.Query("SELECT id FROM ledgers ORDER BY sort_order, created_at LIMIT 1;").FirstOrDefault() is not { } first) return;
            foreach (var category in Schema.DefaultCategories()) InsertCategoryRow(category, first.Id("id"));
        });
    }

    private static string Placeholders(int count) => string.Join(", ", Enumerable.Repeat("?", count));
    private static object?[] Params(IEnumerable<Guid> ids, params object?[] before) => [.. before, .. ids.Select(id => (object?)id)];

    // Ledgers

    public List<Ledger> AllLedgers() => Locked(() => _db.Query("SELECT * FROM ledgers ORDER BY sort_order, created_at;").Select(row => new Ledger
    {
        Id = row.Id("id"),
        Name = row.Text("name"),
        SymbolName = row.Text("symbol_name"),
        ColorHex = row.Text("color_hex"),
        SortOrder = row.Int("sort_order"),
        CreatedAt = row.Date("created_at")
    }).ToList());

    /// <summary>Creates a budget and gives it the default categories, so it is usable straight away.</summary>
    public void CreateLedger(Ledger ledger) => Locked(() => _db.Transaction(() =>
    {
        SaveLedgerRow(ledger);
        foreach (var category in Schema.DefaultCategories()) InsertCategoryRow(category, ledger.Id);
    }));

    public void UpdateLedger(Ledger ledger) => Locked(() => SaveLedgerRow(ledger));

    private void SaveLedgerRow(Ledger ledger) => _db.Run(
        """
        INSERT INTO ledgers (id, name, symbol_name, color_hex, sort_order, created_at)
        VALUES (?, ?, ?, ?, ?, ?)
        ON CONFLICT(id) DO UPDATE SET
            name        = excluded.name,
            symbol_name = excluded.symbol_name,
            color_hex   = excluded.color_hex,
            sort_order  = excluded.sort_order
        """,
        ledger.Id, ledger.Name, ledger.SymbolName, ledger.ColorHex, ledger.SortOrder, ledger.CreatedAt);

    /// <summary>
    /// Deletes a budget with everything in it. A bank connection can span
    /// budgets, so one is removed only once none of its accounts remain
    /// anywhere. Returns the provider session ids of the connections that went,
    /// so the caller can revoke them.
    /// </summary>
    public List<string> DeleteLedger(Guid id) => Locked(() => _db.Transaction(() =>
    {
        if (_db.Query("SELECT COUNT(*) AS n FROM ledgers;")[0].Long("n") <= 1)
            throw new BudgetException("This is your only budget, so it cannot be deleted. Create another one first.");

        var touched = _db.Query(
            """
            SELECT DISTINCT connection_id AS id FROM accounts
             WHERE ledger_id = ? AND connection_id IS NOT NULL
            UNION
            SELECT id FROM connections WHERE ledger_id = ?;
            """, id, id).Select(row => row.IdOrNull("id")).OfType<Guid>().ToList();

        _db.Run("DELETE FROM ledgers WHERE id = ?;", id);
        return touched.Select(DeleteConnectionIfUnused).OfType<string>().ToList();
    }));

    private string? DeleteConnectionIfUnused(Guid id)
    {
        if (_db.Query("SELECT COUNT(*) AS n FROM accounts WHERE connection_id = ?;", id)[0].Long("n") > 0) return null;
        var session = _db.Query("SELECT session_id FROM connections WHERE id = ?;", id).FirstOrDefault()?.TextOrNull("session_id");
        _db.Run("DELETE FROM connections WHERE id = ?;", id);
        return session;
    }

    // Connections

    public void SaveConnection(BankConnection c) => Locked(() => _db.Run(
        """
        INSERT INTO connections (id, session_id, aspsp_name, aspsp_country, psu_type, authorized_at, expires_at, last_error, ledger_id)
        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)
        ON CONFLICT(id) DO UPDATE SET
            session_id = excluded.session_id,
            expires_at = excluded.expires_at,
            last_error = excluded.last_error
        """,
        c.Id, c.SessionId, c.AspspName, c.AspspCountry, c.PsuType, c.AuthorizedAt, c.ExpiresAt, c.LastError, c.LedgerId));

    /// <summary>
    /// Connections with at least one account in this budget, plus any it
    /// created that have no accounts left at all, so a stale link can still be
    /// seen and removed. With no budget, every connection.
    /// </summary>
    public List<BankConnection> AllConnections(Guid? ledgerId = null) => Locked(() =>
    {
        var rows = ledgerId is { } id
            ? _db.Query(
                """
                SELECT c.* FROM connections c
                 WHERE EXISTS (SELECT 1 FROM accounts a WHERE a.connection_id = c.id AND a.ledger_id = ?)
                    OR (c.ledger_id = ? AND NOT EXISTS (SELECT 1 FROM accounts a WHERE a.connection_id = c.id))
                 ORDER BY c.aspsp_name;
                """, id, id)
            : _db.Query("SELECT * FROM connections ORDER BY aspsp_name;");
        return rows.Select(row => new BankConnection
        {
            Id = row.Id("id"),
            SessionId = row.Text("session_id"),
            AspspName = row.Text("aspsp_name"),
            AspspCountry = row.Text("aspsp_country"),
            PsuType = row.Text("psu_type"),
            AuthorizedAt = row.Date("authorized_at"),
            ExpiresAt = row.Date("expires_at"),
            LastError = row.TextOrNull("last_error"),
            LedgerId = row.IdOrNull("ledger_id")
        }).ToList();
    });

    /// <summary>Connections that also feed accounts in some other budget, so the UI can say those are left alone.</summary>
    public HashSet<Guid> ConnectionIdsUsedOutside(Guid ledgerId) => Locked(() => _db.Query(
        """
        SELECT DISTINCT connection_id AS id FROM accounts
         WHERE connection_id IS NOT NULL AND ledger_id IS NOT ?;
        """, ledgerId).Select(row => row.IdOrNull("id")).OfType<Guid>().ToHashSet());

    /// <summary>
    /// Disconnects a bank from one budget. Accounts the same consent shares
    /// into other budgets keep syncing, so the connection itself only goes once
    /// nothing uses it; its session id is returned when it does.
    /// </summary>
    public string? RemoveConnection(Guid id, Guid fromLedger) => Locked(() => _db.Transaction(() =>
    {
        _db.Run("DELETE FROM accounts WHERE connection_id = ? AND ledger_id = ?;", id, fromLedger);
        return DeleteConnectionIfUnused(id);
    }));

    // Accounts

    /// <summary>
    /// Inserts or refreshes an account. One that already exists keeps its
    /// budget: authorising a bank again from another budget must not quietly
    /// move accounts out of the one they were filed in.
    /// </summary>
    public void SaveAccount(BankAccount account) => Locked(() => SaveAccountRow(account));

    private void SaveAccountRow(BankAccount a) => _db.Run(
        """
        INSERT INTO accounts (id, uid, ledger_id, connection_id, name, iban, currency, product, cash_account_type, last_synced_at, is_archived, is_manual)
        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
        ON CONFLICT(uid) DO UPDATE SET
            connection_id     = excluded.connection_id,
            name              = excluded.name,
            iban              = excluded.iban,
            currency          = excluded.currency,
            product           = excluded.product,
            cash_account_type = excluded.cash_account_type,
            is_manual         = excluded.is_manual
        """,
        a.Id, a.Uid, a.LedgerId, a.ConnectionId, a.Name, a.Iban, a.Currency, a.Product, a.CashAccountType,
        a.LastSyncedAt, a.IsArchived, a.IsManual);

    /// <summary>Accounts in one budget, or in all of them, which only syncing wants.</summary>
    public List<BankAccount> AllAccounts(Guid? ledgerId = null, bool includeArchived = false) => Locked(() =>
    {
        var clauses = new List<string>();
        var parameters = new List<object?>();
        if (ledgerId is { } id) { clauses.Add("ledger_id = ?"); parameters.Add(id); }
        if (!includeArchived) clauses.Add("is_archived = 0");
        var filter = clauses.Count == 0 ? "" : " WHERE " + string.Join(" AND ", clauses);
        return _db.Query($"SELECT * FROM accounts{filter} ORDER BY name;", [.. parameters]).Select(DecodeAccount).ToList();
    });

    public BankAccount? AccountByUid(string uid) =>
        Locked(() => _db.Query("SELECT * FROM accounts WHERE uid = ?;", uid).Select(DecodeAccount).FirstOrDefault());

    public void MarkAccountSynced(Guid id, DateTime at) =>
        Locked(() => _db.Run("UPDATE accounts SET last_synced_at = ? WHERE id = ?;", at, id));

    /// <summary>
    /// Moves an account and its whole history into another budget. A transaction
    /// keeps its category when the destination has one of the same name and kind,
    /// and becomes uncategorised otherwise. Combined entries whose halves now sit
    /// in different budgets are split apart.
    /// </summary>
    public void MoveAccount(Guid id, Guid toLedger) => Locked(() => _db.Transaction(() =>
    {
        _db.Run("UPDATE accounts SET ledger_id = ? WHERE id = ?;", toLedger, id);
        _db.Run(
            """
            UPDATE transactions SET category_id = (
                SELECT target.id
                  FROM categories source
                  JOIN categories target
                    ON LOWER(target.name) = LOWER(source.name) AND target.kind = source.kind
                 WHERE source.id = transactions.category_id AND target.ledger_id = ?
                 LIMIT 1
            )
            WHERE account_id = ? AND category_id IS NOT NULL;
            """, toLedger, id);
        _db.Run("UPDATE transactions SET is_category_manual = 0 WHERE account_id = ? AND category_id IS NULL;", id);
        _db.Run(
            """
            UPDATE transactions SET parent_id = NULL
             WHERE parent_id IS NOT NULL
               AND (SELECT a.ledger_id FROM accounts a WHERE a.id = transactions.account_id)
                IS NOT (SELECT a.ledger_id FROM transactions p JOIN accounts a ON a.id = p.account_id
                         WHERE p.id = transactions.parent_id);
            """);
    }));

    private static BankAccount DecodeAccount(Row row) => new()
    {
        Id = row.Id("id"),
        Uid = row.Text("uid"),
        LedgerId = row.IdOrNull("ledger_id"),
        ConnectionId = row.IdOrNull("connection_id"),
        Name = row.Text("name"),
        Iban = row.TextOrNull("iban"),
        Currency = row.Text("currency"),
        Product = row.TextOrNull("product"),
        CashAccountType = row.TextOrNull("cash_account_type"),
        LastSyncedAt = row.DateOrNull("last_synced_at"),
        IsArchived = row.Bool("is_archived"),
        IsManual = row.Bool("is_manual"),
        Balance = row.LongOrNull("balance_minor_units") is { } minor ? new Money(minor, row.TextOrNull("balance_currency") ?? "EUR") : null,
        BalanceUpdatedAt = row.DateOrNull("balance_updated_at")
    };

    public void UpdateBalance(Guid id, Money balance, DateTime at) => Locked(() => _db.Run(
        """
        UPDATE accounts
           SET balance_minor_units = ?, balance_currency = ?, balance_updated_at = ?
         WHERE id = ?;
        """, balance.MinorUnits, balance.Currency, at, id));

    // Hide rules

    public void SaveHideRule(HideRule rule, Guid ledgerId) => Locked(() => _db.Run(
        """
        INSERT INTO hide_rules (id, ledger_id, counterparty_iban, counterparty_name, label, created_at)
        VALUES (?, ?, ?, ?, ?, ?)
        ON CONFLICT(id) DO UPDATE SET
            counterparty_iban = excluded.counterparty_iban,
            counterparty_name = excluded.counterparty_name,
            label             = excluded.label
        """, rule.Id, ledgerId, rule.CounterpartyIban, rule.CounterpartyName, rule.Label, rule.CreatedAt));

    public List<HideRule> HideRules(Guid ledgerId) => Locked(() =>
        _db.Query("SELECT * FROM hide_rules WHERE ledger_id = ? ORDER BY created_at;", ledgerId).Select(DecodeHideRule).ToList());

    /// <summary>Every budget's hide rules, for the sync engine, which files into all of them at once.</summary>
    public Dictionary<Guid, List<HideRule>> HideRulesByLedger() => Locked(() =>
        _db.Query("SELECT * FROM hide_rules ORDER BY created_at;")
            .Where(row => row.IdOrNull("ledger_id") is not null)
            .GroupBy(row => row.Id("ledger_id"))
            .ToDictionary(g => g.Key, g => g.Select(DecodeHideRule).ToList()));

    public void DeleteHideRule(Guid id) => Locked(() => _db.Run("DELETE FROM hide_rules WHERE id = ?;", id));

    /// <summary>
    /// Top-level entries a rule matches, among either the visible or the hidden
    /// ones. Matching happens in code so it is exactly the comparison the sync
    /// engine uses.
    /// </summary>
    public List<Guid> TransactionIds(HideRule rule, Guid ledgerId, bool hidden) => Locked(() => _db.Query(
        """
        SELECT id, counterparty_name, counterparty_iban FROM transactions
         WHERE parent_id IS NULL AND is_excluded = ?
           AND account_id IN (SELECT id FROM accounts WHERE ledger_id = ?);
        """, hidden, ledgerId)
        .Where(row => rule.Matches(row.TextOrNull("counterparty_name"), row.TextOrNull("counterparty_iban")))
        .Select(row => row.Id("id")).ToList());

    private static HideRule DecodeHideRule(Row row) => new()
    {
        Id = row.Id("id"),
        CounterpartyIban = row.TextOrNull("counterparty_iban"),
        CounterpartyName = row.TextOrNull("counterparty_name"),
        Label = row.Text("label"),
        CreatedAt = row.Date("created_at")
    };

    // Holdings

    public List<Holding> Holdings(Guid ledgerId) => Locked(() =>
        _db.Query("SELECT * FROM holdings WHERE ledger_id = ? ORDER BY sort_order, created_at;", ledgerId).Select(row => new Holding
        {
            Id = row.Id("id"),
            Kind = Raw.Parse(row.Text("kind"), HoldingKind.Savings),
            Name = row.Text("name"),
            Institution = row.TextOrNull("institution"),
            Currency = row.Text("currency"),
            ColorHex = row.Text("color_hex"),
            SymbolName = row.Text("symbol_name"),
            SortOrder = row.Int("sort_order"),
            CreatedAt = row.Date("created_at")
        }).ToList());

    /// <summary>Creates a holding with its opening entries as one change, so an account never exists half-made.</summary>
    public void CreateHolding(Holding h, Guid ledgerId, IEnumerable<HoldingEntry> entries) => Locked(() => _db.Transaction(() =>
    {
        _db.Run(
            """
            INSERT INTO holdings (id, ledger_id, kind, name, institution, currency, color_hex, symbol_name, sort_order, created_at)
            VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?);
            """, h.Id, ledgerId, Raw.Of(h.Kind), h.Name, h.Institution, h.Currency, h.ColorHex, h.SymbolName, h.SortOrder, h.CreatedAt);
        foreach (var entry in entries) SaveHoldingEntryRow(entry);
    }));

    /// <summary>Renames or restyles a holding. Its budget and kind stay as they were.</summary>
    public void UpdateHolding(Holding h) => Locked(() => _db.Run(
        """
        UPDATE holdings
           SET name = ?, institution = ?, color_hex = ?, symbol_name = ?, sort_order = ?
         WHERE id = ?;
        """, h.Name, h.Institution, h.ColorHex, h.SymbolName, h.SortOrder, h.Id));

    public void DeleteHolding(Guid id) => Locked(() => _db.Run("DELETE FROM holdings WHERE id = ?;", id));

    public List<HoldingEntry> HoldingEntries(Guid ledgerId) => Locked(() => _db.Query(
        """
        SELECT e.*, h.currency AS holding_currency FROM holding_entries e
          JOIN holdings h ON h.id = e.holding_id
         WHERE h.ledger_id = ?
         ORDER BY e.date, e.created_at;
        """, ledgerId).Select(row => new HoldingEntry
        {
            Id = row.Id("id"),
            HoldingId = row.Id("holding_id"),
            Kind = Raw.Parse(row.Text("kind"), HoldingEntryKind.Contribution),
            Date = row.Date("date"),
            Amount = new Money(row.Long("amount_minor"), row.Text("holding_currency")),
            Note = row.TextOrNull("note"),
            CreatedAt = row.Date("created_at")
        }).ToList());

    public void SaveHoldingEntry(HoldingEntry entry) => Locked(() => SaveHoldingEntryRow(entry));

    private void SaveHoldingEntryRow(HoldingEntry e) => _db.Run(
        """
        INSERT INTO holding_entries (id, holding_id, kind, date, amount_minor, note, created_at)
        VALUES (?, ?, ?, ?, ?, ?, ?)
        ON CONFLICT(id) DO UPDATE SET
            kind         = excluded.kind,
            date         = excluded.date,
            amount_minor = excluded.amount_minor,
            note         = excluded.note;
        """, e.Id, e.HoldingId, Raw.Of(e.Kind), e.Date, e.Amount.MinorUnits, e.Note, e.CreatedAt);

    public void DeleteHoldingEntry(Guid id) => Locked(() => _db.Run("DELETE FROM holding_entries WHERE id = ?;", id));

    // Mortgages

    public List<Mortgage> Mortgages(Guid ledgerId) => Locked(() =>
    {
        var extras = _db.Query(
            """
            SELECT x.mortgage_id, x.loan_month, x.amount_minor, m.currency FROM mortgage_planned_extras x
              JOIN mortgages m ON m.id = x.mortgage_id
             WHERE m.ledger_id = ?;
            """, ledgerId)
            .GroupBy(row => row.Id("mortgage_id"))
            .ToDictionary(g => g.Key, g => g.ToDictionary(
                row => row.Int("loan_month"), row => new Money(row.Long("amount_minor"), row.Text("currency"))));

        return _db.Query("SELECT * FROM mortgages WHERE ledger_id = ? ORDER BY created_at;", ledgerId).Select(row =>
        {
            var currency = row.Text("currency");
            Money Cash(string column) => new(row.Long(column), currency);
            var start = row.Text("start_month");
            return new Mortgage
            {
                Id = row.Id("id"),
                StartMonth = YearMonth.Parse(start) ?? throw new SqliteFailure($"Column start_month was not a YYYY-MM month: {start}"),
                TaxYear = row.Int("tax_year"),
                HousePrice = Cash("house_price_minor"),
                WozValue = Cash("woz_value_minor"),
                NameA = row.Text("name_a"),
                NameB = row.Text("name_b"),
                ContributionA = Cash("contribution_a_minor"),
                ContributionB = Cash("contribution_b_minor"),
                InterestRate = row.Double("interest_rate"),
                Kind = Raw.Parse(row.Text("kind"), MortgageKind.Annuity),
                TermYears = row.Int("term_years"),
                PlannedExtras = extras.GetValueOrDefault(row.Id("id"), []),
                ReinvestTaxBenefit = row.Bool("reinvest_tax_benefit"),
                ExitYear = row.Int("exit_year"),
                SalePrice = Cash("sale_price_minor"),
                PenaltyFreePercent = row.Double("penalty_free_percent"),
                Currency = currency,
                CreatedAt = row.Date("created_at")
            };
        }).ToList();
    });

    public void SaveMortgage(Mortgage mortgage, Guid ledgerId) =>
        Locked(() => _db.Transaction(() => SaveMortgageRows(mortgage, ledgerId)));

    /// <summary>Replaces a mortgage's plan and its whole repayment history together: what restoring a backup does.</summary>
    public void ReplaceMortgage(Mortgage mortgage, Guid ledgerId, IEnumerable<MortgageRepayment> repayments) => Locked(() => _db.Transaction(() =>
    {
        SaveMortgageRows(mortgage, ledgerId);
        _db.Run("DELETE FROM mortgage_repayments WHERE mortgage_id = ?;", mortgage.Id);
        foreach (var repayment in repayments)
        {
            // The same backup restored into a second budget carries the same
            // ids. Those rows belong to the first budget's mortgage; an upsert
            // would edit them there and leave this one empty.
            var taken = _db.Query("SELECT 1 FROM mortgage_repayments WHERE id = ?;", repayment.Id).Count > 0;
            SaveRepaymentRow(repayment with { MortgageId = mortgage.Id, Id = taken ? Guid.NewGuid() : repayment.Id });
        }
    }));

    public void DeleteMortgage(Guid id) => Locked(() => _db.Run("DELETE FROM mortgages WHERE id = ?;", id));

    private void SaveMortgageRows(Mortgage m, Guid ledgerId)
    {
        _db.Run(
            """
            INSERT INTO mortgages (
                id, ledger_id, start_month, tax_year, house_price_minor, woz_value_minor,
                name_a, name_b, contribution_a_minor, contribution_b_minor, interest_rate, kind,
                term_years, reinvest_tax_benefit, exit_year, sale_price_minor, penalty_free_percent,
                currency, created_at
            )
            VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
            ON CONFLICT(id) DO UPDATE SET
                start_month          = excluded.start_month,
                tax_year             = excluded.tax_year,
                house_price_minor    = excluded.house_price_minor,
                woz_value_minor      = excluded.woz_value_minor,
                name_a               = excluded.name_a,
                name_b               = excluded.name_b,
                contribution_a_minor = excluded.contribution_a_minor,
                contribution_b_minor = excluded.contribution_b_minor,
                interest_rate        = excluded.interest_rate,
                kind                 = excluded.kind,
                term_years           = excluded.term_years,
                reinvest_tax_benefit = excluded.reinvest_tax_benefit,
                exit_year            = excluded.exit_year,
                sale_price_minor     = excluded.sale_price_minor,
                penalty_free_percent = excluded.penalty_free_percent,
                currency             = excluded.currency;
            """,
            m.Id, ledgerId, m.StartMonth.ToString(), m.TaxYear, m.HousePrice.MinorUnits, m.WozValue.MinorUnits,
            m.NameA, m.NameB, m.ContributionA.MinorUnits, m.ContributionB.MinorUnits, m.InterestRate, Raw.Of(m.Kind),
            m.TermYears, m.ReinvestTaxBenefit, m.ExitYear, m.SalePrice.MinorUnits, m.PenaltyFreePercent, m.Currency, m.CreatedAt);
        _db.Run("DELETE FROM mortgage_planned_extras WHERE mortgage_id = ?;", m.Id);
        foreach (var (loanMonth, amount) in m.PlannedExtras)
            _db.Run("INSERT INTO mortgage_planned_extras (mortgage_id, loan_month, amount_minor) VALUES (?, ?, ?);", m.Id, loanMonth, amount.MinorUnits);
    }

    public List<MortgageRepayment> MortgageRepayments(Guid ledgerId) => Locked(() => _db.Query(
        """
        SELECT r.*, m.currency AS mortgage_currency FROM mortgage_repayments r
          JOIN mortgages m ON m.id = r.mortgage_id
         WHERE m.ledger_id = ?
         ORDER BY r.date, r.created_at;
        """, ledgerId).Select(row => new MortgageRepayment
        {
            Id = row.Id("id"),
            MortgageId = row.Id("mortgage_id"),
            Date = row.Date("date"),
            Amount = new Money(row.Long("amount_minor"), row.Text("mortgage_currency")),
            Payer = Raw.Parse(row.Text("payer"), Payer.Split),
            Note = row.TextOrNull("note"),
            CreatedAt = row.Date("created_at")
        }).ToList());

    public void SaveMortgageRepayment(MortgageRepayment repayment) => Locked(() => SaveRepaymentRow(repayment));

    private void SaveRepaymentRow(MortgageRepayment r) => _db.Run(
        """
        INSERT INTO mortgage_repayments (id, mortgage_id, date, amount_minor, payer, note, created_at)
        VALUES (?, ?, ?, ?, ?, ?, ?)
        ON CONFLICT(id) DO UPDATE SET
            date         = excluded.date,
            amount_minor = excluded.amount_minor,
            payer        = excluded.payer,
            note         = excluded.note;
        """, r.Id, r.MortgageId, r.Date, r.Amount.MinorUnits, Raw.Of(r.Payer), r.Note, r.CreatedAt);

    public void DeleteMortgageRepayment(Guid id) => Locked(() => _db.Run("DELETE FROM mortgage_repayments WHERE id = ?;", id));

    // Categories and rules

    public void SaveCategory(Category category, Guid ledgerId) => Locked(() => InsertCategoryRow(category, ledgerId));

    private void InsertCategoryRow(Category c, Guid ledgerId) => _db.Run(
        """
        INSERT INTO categories (id, name, parent_id, kind, color_hex, symbol_name, sort_order, ledger_id)
        VALUES (?, ?, ?, ?, ?, ?, ?, ?)
        ON CONFLICT(id) DO UPDATE SET
            name        = excluded.name,
            parent_id   = excluded.parent_id,
            kind        = excluded.kind,
            color_hex   = excluded.color_hex,
            symbol_name = excluded.symbol_name,
            sort_order  = excluded.sort_order
        """, c.Id, c.Name, c.ParentId, Raw.Of(c.Kind), c.ColorHex, c.SymbolName, c.SortOrder, ledgerId);

    public List<Category> AllCategories(Guid ledgerId) => Locked(() =>
        _db.Query("SELECT * FROM categories WHERE ledger_id = ? ORDER BY sort_order, name;", ledgerId).Select(row => new Category
        {
            Id = row.Id("id"),
            Name = row.Text("name"),
            ParentId = row.IdOrNull("parent_id"),
            Kind = Raw.Parse(row.Text("kind"), CategoryKind.Expense),
            ColorHex = row.Text("color_hex"),
            SymbolName = row.Text("symbol_name"),
            SortOrder = row.Int("sort_order")
        }).ToList());

    public void DeleteCategory(Guid id) => Locked(() => _db.Run("DELETE FROM categories WHERE id = ?;", id));

    public void SaveRule(CategoryRule r) => Locked(() => _db.Run(
        """
        INSERT INTO category_rules (id, category_id, field, op, value, priority, is_enabled)
        VALUES (?, ?, ?, ?, ?, ?, ?)
        ON CONFLICT(id) DO UPDATE SET
            category_id = excluded.category_id,
            field       = excluded.field,
            op          = excluded.op,
            value       = excluded.value,
            priority    = excluded.priority,
            is_enabled  = excluded.is_enabled
        """, r.Id, r.CategoryId, Raw.Of(r.Field), Raw.Of(r.Op), r.Value, r.Priority, r.IsEnabled));

    /// <summary>A budget's rules, highest priority first. Rules belong to a budget through their category.</summary>
    public List<CategoryRule> AllRules(Guid ledgerId) => RulesByLedger().GetValueOrDefault(ledgerId, []);

    public Dictionary<Guid, List<CategoryRule>> RulesByLedger() => Locked(() => _db.Query(
        """
        SELECT r.*, c.ledger_id AS rule_ledger_id FROM category_rules r
          JOIN categories c ON c.id = r.category_id
         ORDER BY r.priority DESC, r.rowid;
        """)
        .Where(row => row.IdOrNull("rule_ledger_id") is not null)
        .GroupBy(row => row.Id("rule_ledger_id"))
        .ToDictionary(g => g.Key, g => g.Select(row => new CategoryRule
        {
            Id = row.Id("id"),
            CategoryId = row.Id("category_id"),
            Field = Raw.Parse(row.Text("field"), RuleField.AnyText),
            Op = Raw.Parse(row.Text("op"), RuleOperator.Contains),
            Value = row.Text("value"),
            Priority = row.Int("priority"),
            IsEnabled = row.Bool("is_enabled")
        }).ToList()));

    public void DeleteRule(Guid id) => Locked(() => _db.Run("DELETE FROM category_rules WHERE id = ?;", id));

    /// <summary>
    /// What each budget's automatic filing learns from. Hidden entries and ones
    /// combined into another are left out: neither carries a category that
    /// stands on its own.
    /// </summary>
    public Dictionary<Guid, CategoryMemory> CategoryMemoryByLedger() => Locked(() => _db.Query(
        """
        SELECT a.ledger_id AS ledger_id,
               t.counterparty_name, t.counterparty_iban, t.remittance_info,
               t.category_id, t.is_category_manual, t.booking_date
          FROM transactions t
          JOIN accounts a ON a.id = t.account_id
         WHERE t.category_id IS NOT NULL
           AND t.parent_id IS NULL
           AND t.is_excluded = 0
         ORDER BY t.booking_date ASC;
        """)
        .Where(row => row.IdOrNull("ledger_id") is not null && row.IdOrNull("category_id") is not null)
        .GroupBy(row => row.Id("ledger_id"))
        .ToDictionary(g => g.Key, g => new CategoryMemory(g.Select(row => new CategorizedEntry(
            row.TextOrNull("counterparty_name"), row.TextOrNull("counterparty_iban"), row.TextOrNull("remittance_info"),
            row.Id("category_id"), row.Bool("is_category_manual"), row.Date("booking_date"))))));

    /// <summary>Which of these entries the ledger already holds, so a sync can report only on the new ones.</summary>
    public HashSet<string> KnownDedupeKeys(IEnumerable<string> keys) => Locked(() =>
    {
        var known = new HashSet<string>();
        // Bound the statement size rather than binding thousands of parameters.
        foreach (var chunk in keys.Chunk(400))
        {
            foreach (var row in _db.Query($"SELECT dedupe_key FROM transactions WHERE dedupe_key IN ({Placeholders(chunk.Length)});", [.. chunk]))
                known.Add(row.Text("dedupe_key"));
        }
        return known;
    });

    // Budget lines

    public void SaveBudgetLine(BudgetLine line) => Locked(() => _db.Run(
        """
        INSERT INTO budget_lines (id, category_id, month, limit_minor, currency, rolls_over)
        VALUES (?, ?, ?, ?, ?, ?)
        ON CONFLICT(category_id, month) DO UPDATE SET
            limit_minor = excluded.limit_minor,
            currency    = excluded.currency,
            rolls_over  = excluded.rolls_over
        """, line.Id, line.CategoryId, line.Month, line.Limit.MinorUnits, line.Limit.Currency, line.RollsOver));

    public List<BudgetLine> BudgetLines(DateTime month, Guid ledgerId) => Locked(() => _db.Query(
        """
        SELECT b.* FROM budget_lines b
          JOIN categories c ON c.id = b.category_id
         WHERE b.month = ? AND c.ledger_id = ?;
        """, month, ledgerId).Select(row => new BudgetLine
        {
            Id = row.Id("id"),
            CategoryId = row.Id("category_id"),
            Month = row.Date("month"),
            Limit = new Money(row.Long("limit_minor"), row.Text("currency")),
            RollsOver = row.Bool("rolls_over")
        }).ToList());
}

/// <summary>Enums as the Mac app stores them: the case name in lower camel case, with IBAN kept in capitals.</summary>
internal static class Raw
{
    public static string Of<T>(T value) where T : struct, Enum => value switch
    {
        RuleField.CounterpartyIban => "counterpartyIBAN",
        RuleOperator.EqualTo => "equals",
        _ => char.ToLowerInvariant(value.ToString()[0]) + value.ToString()[1..]
    };

    public static T Parse<T>(string text, T fallback) where T : struct, Enum
    {
        foreach (var value in Enum.GetValues<T>())
            if (Of(value) == text) return value;
        return fallback;
    }
}
