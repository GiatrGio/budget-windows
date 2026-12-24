using Budget.Models;
using SQLitePCL;

namespace Budget.Persistence;

public sealed class SqliteFailure(string message, string sql = "")
    : Exception(sql.Length == 0 ? message : $"{message}\nSQL: {sql}");

/// <summary>One row of a result set, addressed by column name.</summary>
public sealed class Row(Dictionary<string, object?> values)
{
    private T Get<T>(string column) =>
        values.GetValueOrDefault(column) is T value ? value : throw new SqliteFailure($"Column {column} was not a {typeof(T).Name}");

    public long Long(string column) => Get<long>(column);
    public long? LongOrNull(string column) => values.GetValueOrDefault(column) as long?;
    public int Int(string column) => (int)Long(column);
    public bool Bool(string column) => Long(column) != 0;
    public string Text(string column) => Get<string>(column);
    public string? TextOrNull(string column) => values.GetValueOrDefault(column) as string;

    public double? DoubleOrNull(string column) => values.GetValueOrDefault(column) switch
    {
        double d => d,
        long l => l,
        _ => null
    };

    public double Double(string column) => DoubleOrNull(column) ?? throw new SqliteFailure($"Column {column} was not a number");
    public DateTime Date(string column) => Dates.FromEpoch(Double(column));
    public DateTime? DateOrNull(string column) => DoubleOrNull(column) is { } d ? Dates.FromEpoch(d) : null;
    public Guid Id(string column) => Guid.Parse(Text(column));
    public Guid? IdOrNull(string column) => Guid.TryParse(TextOrNull(column), out var id) ? id : null;
}

/// <summary>
/// A single SQLite connection. Not thread safe on its own; it is owned by
/// <see cref="LedgerStore"/>, which serialises all access to it.
/// </summary>
public sealed class SqliteConnection : IDisposable
{
    private readonly sqlite3 _handle;

    static SqliteConnection() => Batteries_V2.Init();

    public SqliteConnection(string path)
    {
        var flags = raw.SQLITE_OPEN_READWRITE | raw.SQLITE_OPEN_CREATE | raw.SQLITE_OPEN_FULLMUTEX;
        if (raw.sqlite3_open_v2(path, out _handle, flags, null) != raw.SQLITE_OK)
        {
            var message = raw.sqlite3_errmsg(_handle).utf8_to_string();
            _handle.Dispose();
            throw new SqliteFailure($"Could not open database: {message}");
        }
        // WAL keeps reads from blocking the sync writer; foreign keys are off by
        // default in SQLite and cascade deletes rely on them.
        Execute("PRAGMA busy_timeout = 5000;");
        Execute("PRAGMA journal_mode = WAL;");
        Execute("PRAGMA foreign_keys = ON;");
    }

    public void Dispose() => _handle.Dispose();

    private string LastError => raw.sqlite3_errmsg(_handle).utf8_to_string();

    /// <summary>Runs one or more statements that return no rows.</summary>
    public void Execute(string sql)
    {
        if (raw.sqlite3_exec(_handle, sql) != raw.SQLITE_OK) throw new SqliteFailure(LastError, sql);
    }

    public int Run(string sql, params object?[] parameters)
    {
        using var statement = Prepare(sql, parameters);
        var result = raw.sqlite3_step(statement);
        if (result != raw.SQLITE_DONE && result != raw.SQLITE_ROW) throw new SqliteFailure(LastError, sql);
        return raw.sqlite3_changes(_handle);
    }

    public List<Row> Query(string sql, params object?[] parameters)
    {
        using var statement = Prepare(sql, parameters);
        var count = raw.sqlite3_column_count(statement);
        var names = Enumerable.Range(0, count).Select(i => raw.sqlite3_column_name(statement, i).utf8_to_string()).ToArray();
        var rows = new List<Row>();
        while (true)
        {
            var result = raw.sqlite3_step(statement);
            if (result == raw.SQLITE_DONE) return rows;
            if (result != raw.SQLITE_ROW) throw new SqliteFailure(LastError, sql);
            var values = new Dictionary<string, object?>(count);
            for (var i = 0; i < count; i++)
            {
                values[names[i]] = raw.sqlite3_column_type(statement, i) switch
                {
                    raw.SQLITE_INTEGER => raw.sqlite3_column_int64(statement, i),
                    raw.SQLITE_FLOAT => raw.sqlite3_column_double(statement, i),
                    raw.SQLITE_TEXT => raw.sqlite3_column_text(statement, i).utf8_to_string(),
                    raw.SQLITE_BLOB => raw.sqlite3_column_blob(statement, i).ToArray(),
                    _ => null
                };
            }
            rows.Add(new Row(values));
        }
    }

    /// <summary>Wraps work in a transaction, rolling back if it throws. Not for nesting.</summary>
    public T Transaction<T>(Func<T> work)
    {
        Execute("BEGIN IMMEDIATE;");
        try
        {
            var value = work();
            Execute("COMMIT;");
            return value;
        }
        catch
        {
            try { Execute("ROLLBACK;"); } catch (SqliteFailure) { /* the original failure is the one worth reporting */ }
            throw;
        }
    }

    public void Transaction(Action work) => Transaction(() => { work(); return true; });

    public int UserVersion
    {
        get => (int)(Query("PRAGMA user_version;").FirstOrDefault()?.LongOrNull("user_version") ?? 0);
        set => Execute($"PRAGMA user_version = {value};");
    }

    private sqlite3_stmt Prepare(string sql, object?[] parameters)
    {
        if (raw.sqlite3_prepare_v2(_handle, sql, out var statement) != raw.SQLITE_OK) throw new SqliteFailure(LastError, sql);
        for (var i = 0; i < parameters.Length; i++)
        {
            var index = i + 1;
            var result = parameters[i] switch
            {
                null => raw.sqlite3_bind_null(statement, index),
                string s => raw.sqlite3_bind_text(statement, index, s),
                Guid g => raw.sqlite3_bind_text(statement, index, Key(g)),
                bool b => raw.sqlite3_bind_int64(statement, index, b ? 1 : 0),
                int n => raw.sqlite3_bind_int64(statement, index, n),
                long n => raw.sqlite3_bind_int64(statement, index, n),
                double d => raw.sqlite3_bind_double(statement, index, d),
                DateTime d => raw.sqlite3_bind_double(statement, index, d.ToEpoch()),
                var other => throw new SqliteFailure($"Cannot bind a {other.GetType().Name}", sql)
            };
            if (result != raw.SQLITE_OK)
            {
                statement.Dispose();
                throw new SqliteFailure(LastError, sql);
            }
        }
        return statement;
    }

    /// <summary>Upper case, as the Mac app writes them, since lookups compare the strings directly.</summary>
    public static string Key(Guid id) => id.ToString("D").ToUpperInvariant();
}
