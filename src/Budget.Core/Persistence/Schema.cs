using Budget.Models;

namespace Budget.Persistence;

/// <summary>
/// Ordered list of schema migrations, statement for statement the Mac app's,
/// so a database made by either opens in the other. <c>user_version</c> records
/// how many have been applied; new ones are appended and never edited in place.
/// </summary>
internal static class Schema
{
    public static IReadOnlyList<string> Migrations { get; } =
        [Migration1, Migration2, Migration3(), Migration4, Migration5, Migration6(), Migration7, Migration8, Migration9];

    private const string Migration1 = """
        CREATE TABLE connections (
            id              TEXT PRIMARY KEY,
            session_id      TEXT NOT NULL,
            aspsp_name      TEXT NOT NULL,
            aspsp_country   TEXT NOT NULL,
            psu_type        TEXT NOT NULL DEFAULT 'personal',
            authorized_at   REAL NOT NULL,
            expires_at      REAL NOT NULL,
            last_error      TEXT
        );

        CREATE TABLE accounts (
            id                TEXT PRIMARY KEY,
            uid               TEXT NOT NULL UNIQUE,
            connection_id     TEXT NOT NULL REFERENCES connections(id) ON DELETE CASCADE,
            name              TEXT NOT NULL,
            iban              TEXT,
            currency          TEXT NOT NULL,
            product           TEXT,
            cash_account_type TEXT,
            last_synced_at    REAL,
            is_archived       INTEGER NOT NULL DEFAULT 0
        );

        CREATE TABLE categories (
            id          TEXT PRIMARY KEY,
            name        TEXT NOT NULL,
            parent_id   TEXT REFERENCES categories(id) ON DELETE SET NULL,
            kind        TEXT NOT NULL,
            color_hex   TEXT NOT NULL,
            symbol_name TEXT NOT NULL,
            sort_order  INTEGER NOT NULL DEFAULT 0
        );

        CREATE TABLE transactions (
            id                    TEXT PRIMARY KEY,
            account_id            TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            external_id           TEXT,
            dedupe_key            TEXT NOT NULL UNIQUE,
            booking_date          REAL NOT NULL,
            value_date            REAL,
            amount_minor          INTEGER NOT NULL,
            currency              TEXT NOT NULL,
            counterparty_name     TEXT,
            counterparty_iban     TEXT,
            remittance_info       TEXT,
            bank_transaction_code TEXT,
            status                TEXT NOT NULL DEFAULT 'booked',
            category_id           TEXT REFERENCES categories(id) ON DELETE SET NULL,
            is_category_manual    INTEGER NOT NULL DEFAULT 0,
            note                  TEXT,
            imported_at           REAL NOT NULL
        );

        CREATE INDEX idx_tx_account_date ON transactions(account_id, booking_date DESC);
        CREATE INDEX idx_tx_category     ON transactions(category_id);
        CREATE INDEX idx_tx_date         ON transactions(booking_date DESC);

        CREATE TABLE budget_lines (
            id          TEXT PRIMARY KEY,
            category_id TEXT NOT NULL REFERENCES categories(id) ON DELETE CASCADE,
            month       REAL NOT NULL,
            limit_minor INTEGER NOT NULL,
            currency    TEXT NOT NULL,
            rolls_over  INTEGER NOT NULL DEFAULT 0,
            UNIQUE(category_id, month)
        );

        CREATE TABLE category_rules (
            id          TEXT PRIMARY KEY,
            category_id TEXT NOT NULL REFERENCES categories(id) ON DELETE CASCADE,
            field       TEXT NOT NULL,
            op          TEXT NOT NULL,
            value       TEXT NOT NULL,
            priority    INTEGER NOT NULL DEFAULT 0,
            is_enabled  INTEGER NOT NULL DEFAULT 1
        );

        CREATE INDEX idx_rules_priority ON category_rules(priority DESC);
        """;

    /// <summary>
    /// Full-text search over the free-text fields, kept in sync by triggers so the
    /// index can never drift from the ledger.
    /// </summary>
    private const string Migration2 = """
        CREATE VIRTUAL TABLE transactions_fts USING fts5(
            counterparty_name,
            remittance_info,
            note,
            content='transactions',
            content_rowid='rowid'
        );

        CREATE TRIGGER transactions_fts_insert AFTER INSERT ON transactions BEGIN
            INSERT INTO transactions_fts(rowid, counterparty_name, remittance_info, note)
            VALUES (new.rowid, new.counterparty_name, new.remittance_info, new.note);
        END;

        CREATE TRIGGER transactions_fts_delete AFTER DELETE ON transactions BEGIN
            INSERT INTO transactions_fts(transactions_fts, rowid, counterparty_name, remittance_info, note)
            VALUES ('delete', old.rowid, old.counterparty_name, old.remittance_info, old.note);
        END;

        CREATE TRIGGER transactions_fts_update AFTER UPDATE ON transactions BEGIN
            INSERT INTO transactions_fts(transactions_fts, rowid, counterparty_name, remittance_info, note)
            VALUES ('delete', old.rowid, old.counterparty_name, old.remittance_info, old.note);
            INSERT INTO transactions_fts(rowid, counterparty_name, remittance_info, note)
            VALUES (new.rowid, new.counterparty_name, new.remittance_info, new.note);
        END;
        """;

    /// <summary>
    /// Makes room for accounts that are not backed by a bank. connection_id has to
    /// become nullable, which SQLite cannot do in place, so the table is rebuilt;
    /// LedgerStore.Migrate disables foreign keys around this, or the DROP would cascade
    /// into transactions.
    /// </summary>
    private const string Migration4 = """
        CREATE TABLE accounts_rebuilt (
            id                TEXT PRIMARY KEY,
            uid               TEXT NOT NULL UNIQUE,
            connection_id     TEXT REFERENCES connections(id) ON DELETE CASCADE,
            name              TEXT NOT NULL,
            iban              TEXT,
            currency          TEXT NOT NULL,
            product           TEXT,
            cash_account_type TEXT,
            last_synced_at    REAL,
            is_archived       INTEGER NOT NULL DEFAULT 0,
            is_manual         INTEGER NOT NULL DEFAULT 0
        );

        INSERT INTO accounts_rebuilt (
            id, uid, connection_id, name, iban, currency,
            product, cash_account_type, last_synced_at, is_archived, is_manual
        )
        SELECT id, uid, connection_id, name, iban, currency,
               product, cash_account_type, last_synced_at, is_archived, 0
          FROM accounts;

        DROP TABLE accounts;
        ALTER TABLE accounts_rebuilt RENAME TO accounts;

        CREATE INDEX idx_accounts_connection ON accounts(connection_id);
        """;

    /// <summary>
    /// Balances are a snapshot cached alongside the account, refreshed on each sync.
    /// </summary>
    private const string Migration5 = """
        ALTER TABLE accounts ADD COLUMN balance_minor_units INTEGER;
        ALTER TABLE accounts ADD COLUMN balance_currency TEXT;
        ALTER TABLE accounts ADD COLUMN balance_updated_at REAL;
        """;

    /// <summary>
    /// Separate budgets. Accounts and categories carry the ledger; everything else
    /// reaches it through them. A connection's ledger_id does not cascade, because one
    /// bank consent can cover accounts in different budgets.
    /// </summary>
    private static string Migration6()
    {
        var personal = SqliteConnection.Key(Guid.NewGuid());
        return $$"""
            CREATE TABLE ledgers (
                id          TEXT PRIMARY KEY,
                name        TEXT NOT NULL,
                symbol_name TEXT NOT NULL,
                color_hex   TEXT NOT NULL,
                sort_order  INTEGER NOT NULL DEFAULT 0,
                created_at  REAL NOT NULL
            );

            INSERT INTO ledgers (id, name, symbol_name, color_hex, sort_order, created_at)
            VALUES ('{{personal}}', 'Personal', 'person.fill', '#A837F7', 0,
                    (julianday('now') - 2440587.5) * 86400.0);

            ALTER TABLE accounts    ADD COLUMN ledger_id TEXT REFERENCES ledgers(id) ON DELETE CASCADE;
            ALTER TABLE categories  ADD COLUMN ledger_id TEXT REFERENCES ledgers(id) ON DELETE CASCADE;
            ALTER TABLE connections ADD COLUMN ledger_id TEXT REFERENCES ledgers(id) ON DELETE SET NULL;

            UPDATE accounts    SET ledger_id = '{{personal}}';
            UPDATE categories  SET ledger_id = '{{personal}}';
            UPDATE connections SET ledger_id = '{{personal}}';

            CREATE INDEX idx_accounts_ledger   ON accounts(ledger_id);
            CREATE INDEX idx_categories_ledger ON categories(ledger_id);
            """;
    }

    /// <summary>
    /// Hiding and combining. Every total reads ledger_entries, so the two rules live in
    /// exactly one place: hidden entries do not exist, and an entry linked into another
    /// is part of its parent's amount.
    /// </summary>
    private const string Migration7 = """
        ALTER TABLE transactions ADD COLUMN is_excluded INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE transactions ADD COLUMN parent_id TEXT REFERENCES transactions(id) ON DELETE SET NULL;

        CREATE INDEX idx_tx_parent ON transactions(parent_id);

        CREATE TABLE hide_rules (
            id                TEXT PRIMARY KEY,
            ledger_id         TEXT NOT NULL REFERENCES ledgers(id) ON DELETE CASCADE,
            counterparty_iban TEXT,
            counterparty_name TEXT,
            label             TEXT NOT NULL,
            created_at        REAL NOT NULL
        );

        CREATE INDEX idx_hide_rules_ledger ON hide_rules(ledger_id);

        CREATE VIEW ledger_entries AS
        SELECT t.id                AS id,
               a.ledger_id         AS ledger_id,
               t.account_id        AS account_id,
               t.booking_date      AS booking_date,
               t.currency          AS currency,
               t.category_id       AS category_id,
               t.counterparty_name AS counterparty_name,
               t.remittance_info   AS remittance_info,
               t.amount_minor + COALESCE(
                   (SELECT SUM(c.amount_minor) FROM transactions c WHERE c.parent_id = t.id), 0
               )                   AS amount_minor
          FROM transactions t
          JOIN accounts a ON a.id = t.account_id
         WHERE t.parent_id IS NULL
           AND t.is_excluded = 0;
        """;

    /// <summary>
    /// Savings and stocks, kept by hand.
    /// </summary>
    private const string Migration8 = """
        CREATE TABLE holdings (
            id          TEXT PRIMARY KEY,
            ledger_id   TEXT NOT NULL REFERENCES ledgers(id) ON DELETE CASCADE,
            kind        TEXT NOT NULL,
            name        TEXT NOT NULL,
            institution TEXT,
            currency    TEXT NOT NULL,
            color_hex   TEXT NOT NULL,
            symbol_name TEXT NOT NULL,
            sort_order  INTEGER NOT NULL DEFAULT 0,
            created_at  REAL NOT NULL
        );

        CREATE INDEX idx_holdings_ledger ON holdings(ledger_id);

        CREATE TABLE holding_entries (
            id           TEXT PRIMARY KEY,
            holding_id   TEXT NOT NULL REFERENCES holdings(id) ON DELETE CASCADE,
            kind         TEXT NOT NULL,
            date         REAL NOT NULL,
            amount_minor INTEGER NOT NULL,
            note         TEXT,
            created_at   REAL NOT NULL
        );

        CREATE INDEX idx_holding_entries_holding ON holding_entries(holding_id, date);
        """;

    /// <summary>
    /// A mortgage shared by two owners: the plan, the extras planned by loan month, and
    /// the repayments made. The start is stored as YYYY-MM because it is a calendar
    /// month, not a moment.
    /// </summary>
    private const string Migration9 = """
        CREATE TABLE mortgages (
            id                   TEXT PRIMARY KEY,
            ledger_id            TEXT NOT NULL REFERENCES ledgers(id) ON DELETE CASCADE,
            start_month          TEXT NOT NULL,
            tax_year             INTEGER NOT NULL,
            house_price_minor    INTEGER NOT NULL,
            woz_value_minor      INTEGER NOT NULL,
            name_a               TEXT NOT NULL,
            name_b               TEXT NOT NULL,
            contribution_a_minor INTEGER NOT NULL,
            contribution_b_minor INTEGER NOT NULL,
            interest_rate        REAL NOT NULL,
            kind                 TEXT NOT NULL,
            term_years           INTEGER NOT NULL,
            reinvest_tax_benefit INTEGER NOT NULL DEFAULT 0,
            exit_year            INTEGER NOT NULL,
            sale_price_minor     INTEGER NOT NULL,
            penalty_free_percent REAL NOT NULL DEFAULT 10,
            currency             TEXT NOT NULL,
            created_at           REAL NOT NULL
        );

        CREATE INDEX idx_mortgages_ledger ON mortgages(ledger_id);

        CREATE TABLE mortgage_planned_extras (
            mortgage_id  TEXT NOT NULL REFERENCES mortgages(id) ON DELETE CASCADE,
            loan_month   INTEGER NOT NULL,
            amount_minor INTEGER NOT NULL,
            PRIMARY KEY (mortgage_id, loan_month)
        );

        CREATE TABLE mortgage_repayments (
            id           TEXT PRIMARY KEY,
            mortgage_id  TEXT NOT NULL REFERENCES mortgages(id) ON DELETE CASCADE,
            date         REAL NOT NULL,
            amount_minor INTEGER NOT NULL,
            payer        TEXT NOT NULL,
            note         TEXT,
            created_at   REAL NOT NULL
        );

        CREATE INDEX idx_mortgage_repayments_mortgage ON mortgage_repayments(mortgage_id, date);
        """;

    /// <summary>
    /// Repaints the seeded categories onto the app's palette. A no-op on a new
    /// database; it is here so databases from the Mac app migrate the same way.
    /// </summary>
    private static string Migration3() => string.Join("\n", DefaultCategories().Select(c => $"""
        UPDATE categories
           SET color_hex = '{c.ColorHex}', symbol_name = '{c.SymbolName}'
         WHERE name = '{c.Name.Replace("'", "''")}' AND color_hex LIKE '#%' AND color_hex IN (
             '#34C759','#FF9500','#FFCC00','#5AC8FA','#FF375F','#AF52DE',
             '#FF3B30','#5856D6','#00C7BE','#8E8E93','#30D158','#32ADE6','#98989D'
         );
        """));

    /// <summary>
    /// A fresh copy of the starting categories, with new ids each time, so
    /// budgeting is usable before the user defines anything.
    /// </summary>
    public static List<Category> DefaultCategories() =>
    [
        new() { Name = "Groceries", Kind = CategoryKind.Expense, ColorHex = "#48D1B4", SymbolName = "cart.fill", SortOrder = 0 },
        new() { Name = "Rent & Mortgage", Kind = CategoryKind.Expense, ColorHex = "#A837F7", SymbolName = "house.fill", SortOrder = 1 },
        new() { Name = "Utilities", Kind = CategoryKind.Expense, ColorHex = "#E08A15", SymbolName = "bolt.fill", SortOrder = 2 },
        new() { Name = "Transport", Kind = CategoryKind.Expense, ColorHex = "#3BCDDF", SymbolName = "tram.fill", SortOrder = 3 },
        new() { Name = "Eating Out", Kind = CategoryKind.Expense, ColorHex = "#E05885", SymbolName = "fork.knife", SortOrder = 4 },
        new() { Name = "Shopping", Kind = CategoryKind.Expense, ColorHex = "#C880FC", SymbolName = "bag.fill", SortOrder = 5 },
        new() { Name = "Health", Kind = CategoryKind.Expense, ColorHex = "#FF7A70", SymbolName = "cross.case.fill", SortOrder = 6 },
        new() { Name = "Subscriptions", Kind = CategoryKind.Expense, ColorHex = "#8F46E5", SymbolName = "repeat", SortOrder = 7 },
        new() { Name = "Travel", Kind = CategoryKind.Expense, ColorHex = "#57E1EA", SymbolName = "airplane", SortOrder = 8 },
        new() { Name = "Fees & Interest", Kind = CategoryKind.Expense, ColorHex = "#7A7B83", SymbolName = "percent", SortOrder = 9 },
        new() { Name = "Salary", Kind = CategoryKind.Income, ColorHex = "#099073", SymbolName = "banknote.fill", SortOrder = 10 },
        new() { Name = "Other Income", Kind = CategoryKind.Income, ColorHex = "#48D1B4", SymbolName = "arrow.down.circle.fill", SortOrder = 11 },
        new() { Name = "Transfer", Kind = CategoryKind.Transfer, ColorHex = "#93939E", SymbolName = "arrow.left.arrow.right", SortOrder = 12 },
    ];
}
