using Microsoft.Data.Sqlite;

namespace Arr;

/// <summary>
/// Every SQL statement the tool runs. They're all fixed text: values only ever go in parameters ($0, $1 …), and a record's
/// values are one JSON column, so patching fields A and C is the same statement as patching B.
/// </summary>
public static class Sql
{
    public const string Schema = """
        CREATE TABLE brain (name TEXT NOT NULL, description TEXT NOT NULL, created TEXT NOT NULL);
        CREATE TABLE structures (
            id INTEGER PRIMARY KEY AUTOINCREMENT, slug TEXT NOT NULL, name TEXT NOT NULL, description TEXT NOT NULL,
            display_field INTEGER, version INTEGER NOT NULL DEFAULT 1, created TEXT NOT NULL, archived TEXT);
        CREATE UNIQUE INDEX live_structures ON structures (slug) WHERE archived IS NULL;
        CREATE TABLE fields (
            id INTEGER PRIMARY KEY AUTOINCREMENT, structure INTEGER NOT NULL REFERENCES structures, slug TEXT NOT NULL,
            name TEXT NOT NULL, description TEXT NOT NULL, type TEXT NOT NULL, required INTEGER NOT NULL,
            target INTEGER REFERENCES structures, validators TEXT NOT NULL, position INTEGER NOT NULL, archived TEXT);
        CREATE UNIQUE INDEX live_fields ON fields (structure, slug) WHERE archived IS NULL;
        CREATE TABLE records (
            id INTEGER PRIMARY KEY AUTOINCREMENT, structure INTEGER NOT NULL REFERENCES structures, vals TEXT NOT NULL,
            version INTEGER NOT NULL, created TEXT NOT NULL, created_by TEXT, updated TEXT NOT NULL, updated_by TEXT, deleted TEXT);
        CREATE INDEX records_by_structure ON records (structure);
        CREATE TABLE history (
            id INTEGER PRIMARY KEY AUTOINCREMENT, record INTEGER NOT NULL REFERENCES records, version INTEGER NOT NULL,
            kind TEXT NOT NULL, at TEXT NOT NULL, actor TEXT, changes TEXT NOT NULL);
        CREATE INDEX history_by_record ON history (record);
        """;

    /// <summary>Saves go to a log next to the file (-wal), which is several times faster. With FULL, each is on disk before it's confirmed.</summary>
    public const string UseLog = "PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL";

    public const string GetFormat = "PRAGMA user_version";

    public const string InsertBrain = "INSERT INTO brain VALUES ($0, $1, $2)";
    public const string GetBrain = "SELECT name, description, created FROM brain";
    public const string PatchBrain = "UPDATE brain SET name = $0, description = $1";

    public const string ListStructures =
        "SELECT id, slug, name, description, display_field, version FROM structures WHERE archived IS NULL ORDER BY slug";
    public const string InsertStructure = "INSERT INTO structures (slug, name, description, created) VALUES ($0, $1, $2, $3)";
    public const string PatchStructure = "UPDATE structures SET slug = $0, name = $1, description = $2, version = version + 1 WHERE id = $3";
    public const string SetDisplayField = "UPDATE structures SET display_field = $0 WHERE id = $1";
    public const string ArchiveStructure = "UPDATE structures SET archived = $0 WHERE id = $1";

    public const string ListFields =
        "SELECT id, slug, name, description, type, required, target, validators, position FROM fields WHERE structure = $0 AND archived IS NULL ORDER BY position, id";
    public const string InsertField =
        "INSERT INTO fields (structure, slug, name, description, type, required, target, validators, position) VALUES ($0, $1, $2, $3, $4, $5, $6, $7, $8)";
    public const string PatchField = "UPDATE fields SET name = $0, description = $1, required = $2, validators = $3, position = $4 WHERE id = $5";
    public const string ArchiveField = "UPDATE fields SET archived = $0 WHERE id = $1";

    private const string Record = "SELECT id, vals, version, created, created_by, updated, updated_by FROM records WHERE structure = $0 AND deleted IS NULL";
    public const string ListRecords = Record + " ORDER BY id";
    public const string PageRecords = Record + " ORDER BY id LIMIT $1 OFFSET $2";
    public const string GetRecord = Record + " AND id = $1";

    /// <summary>The IDs are a JSON list, so it's one statement however many there are.</summary>
    public const string ListRecordsById = Record + " AND id IN (SELECT value FROM json_each($1))";
    public const string CountRecords = "SELECT count(*) FROM records WHERE structure = $0 AND deleted IS NULL";
    public const string CountRecordEver = "SELECT count(*) FROM records WHERE id = $0 AND structure = $1";
    public const string InsertRecord =
        "INSERT INTO records (structure, vals, version, created, created_by, updated, updated_by) VALUES ($0, $1, 1, $2, $3, $2, $3) RETURNING id";
    public const string PatchRecord = "UPDATE records SET vals = $0, version = version + 1, updated = $1, updated_by = $2 WHERE id = $3";
    public const string DeleteRecord = "UPDATE records SET deleted = $0, version = version + 1, updated = $0, updated_by = $1 WHERE id = $2";

    public const string InsertHistory = "INSERT INTO history (record, version, kind, at, actor, changes) VALUES ($0, $1, $2, $3, $4, $5)";
    public const string ListHistory = "SELECT version, kind, at, actor, changes FROM history WHERE record = $0 ORDER BY id";
}

/// <summary>
/// Runs statements on one connection, preparing each one once and keeping it. It knows nothing about brains, so it can be
/// tested on its own. Not for use by several threads.
/// </summary>
public sealed class SqlWriter(SqliteConnection db) : IDisposable
{
    private sealed class Statement(SqliteCommand command)
    {
        public SqliteCommand Command { get; } = command;

        /// <summary>Its rows are still being read.</summary>
        public bool Busy { get; set; }
    }

    private readonly Dictionary<string, Statement> kept = [];

    /// <summary>How many times a statement has been prepared.</summary>
    public int Prepared { get; private set; }

    public SqliteTransaction? Transaction { get; set; }

    public void Execute(string sql, params object?[] args) => Use(sql, args, command => command.ExecuteNonQuery());

    public long Scalar(string sql, params object?[] args) => Use(sql, args, command => (long)command.ExecuteScalar()!);

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params object?[] args) => Use(sql, args, command =>
    {
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
            rows.Add(read(reader));
        return rows;
    });

    /// <summary>Runs a script that won't be needed again, so isn't kept.</summary>
    public void ExecuteOnce(string script)
    {
        using var command = db.CreateCommand();
        command.CommandText = script;
        command.Transaction = Transaction;
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        foreach (var statement in kept.Values)
            statement.Command.Dispose();
        kept.Clear();
    }

    private T Use<T>(string sql, object?[] args, Func<SqliteCommand, T> run)
    {
        if (!kept.TryGetValue(sql, out var statement))
            kept[sql] = statement = new Statement(Prepare(sql, args.Length));
        if (statement.Busy)
        {
            // The same statement again, from inside its own reader: that needs a second copy.
            using var copy = Prepare(sql, args.Length);
            return Run(copy, args, run);
        }
        statement.Busy = true;
        try
        {
            return Run(statement.Command, args, run);
        }
        finally
        {
            statement.Busy = false;
        }
    }

    private T Run<T>(SqliteCommand command, object?[] args, Func<SqliteCommand, T> run)
    {
        command.Transaction = Transaction;
        for (var i = 0; i < args.Length; i++)
            command.Parameters[i].Value = args[i] ?? DBNull.Value;
        return run(command);
    }

    private SqliteCommand Prepare(string sql, int parameters)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        command.Transaction = Transaction;
        for (var i = 0; i < parameters; i++)
            command.Parameters.AddWithValue($"${i}", DBNull.Value);
        command.Prepare();
        Prepared++;
        return command;
    }
}
