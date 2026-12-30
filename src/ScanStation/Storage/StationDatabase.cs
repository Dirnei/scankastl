using Microsoft.Data.Sqlite;

namespace ScanStation.Storage;

/// <summary>
/// Documents, pages and the few settings changed at runtime. All calls are synchronous, because SQLite has no real
/// asynchronous access, and each one takes well under a millisecond.
/// </summary>
public sealed class StationDatabase
{
    private const int SchemaVersion = 1;
    private readonly string _connectionString;

    public StationDatabase(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = file, ForeignKeys = true, DefaultTimeout = 10 }.ToString();
        CreateSchema();
    }

    /// <summary>Adds both sides of a sheet, and creates the document if this is its first sheet.</summary>
    public (Page Front, Page Back) AddSheet(Guid documentId, string nameIfNew, DateTimeOffset now, Guid frontId, Guid backId)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, """
            INSERT INTO documents (id, name, created_at, state) VALUES ($id, $name, $now, 'Open') ON CONFLICT (id) DO NOTHING
            """, ("$id", documentId), ("$name", nameIfNew), ("$now", now));
        var state = Scalar<string>(connection, "SELECT state FROM documents WHERE id = $id", ("$id", documentId));
        if (state != nameof(DocumentState.Open)) throw new InvalidOperationException($"Document {documentId} is no longer open.");

        var sheet = (int)Scalar<long>(connection,
            "SELECT COALESCE(MAX(sheet), 0) + 1 FROM pages WHERE document_id = $id", ("$id", documentId));
        var front = new Page(frontId, documentId, sheet, true, PageState.Pending);
        var back = new Page(backId, documentId, sheet, false, PageState.Pending);
        foreach (var page in new[] { front, back })
            Execute(connection, """
                INSERT INTO pages (id, document_id, sheet, front, state) VALUES ($id, $document, $sheet, $front, 'Pending')
                """, ("$id", page.Id), ("$document", documentId), ("$sheet", sheet), ("$front", page.Front));
        transaction.Commit();
        return (front, back);
    }

    public Document? GetDocument(Guid id) => ReadDocuments("WHERE d.id = $id", ("$id", id)).SingleOrDefault();

    /// <summary>All documents, newest first.</summary>
    public IReadOnlyList<Document> GetDocuments() => ReadDocuments("");

    public bool CloseDocument(Guid id, DateTimeOffset closedAt, DateTimeOffset? removeAt) => Change("""
        UPDATE documents SET state = 'Processing', closed_at = $closed, remove_at = $remove WHERE id = $id AND state = 'Open'
        """, ("$id", id), ("$closed", closedAt), ("$remove", removeAt));

    public bool FinishDocument(Guid id, bool partlyProcessed) => Change("""
        UPDATE documents SET state = 'Ready', partly_processed = $partly WHERE id = $id AND state = 'Processing'
        """, ("$id", id), ("$partly", partlyProcessed));

    public bool FailDocument(Guid id) =>
        Change("UPDATE documents SET state = 'Failed' WHERE id = $id AND state = 'Processing'", ("$id", id));

    /// <summary>Starts a failed document over, with every page to be processed again.</summary>
    public bool RetryDocument(Guid id)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        if (Execute(connection, "UPDATE documents SET state = 'Processing' WHERE id = $id AND state = 'Failed'", ("$id", id)) == 0)
            return false;
        Execute(connection, "UPDATE pages SET state = 'Pending' WHERE document_id = $id", ("$id", id));
        transaction.Commit();
        return true;
    }

    public bool RenameDocument(Guid id, string name) =>
        Change("UPDATE documents SET name = $name WHERE id = $id AND state <> 'Deleting'", ("$id", id), ("$name", name));

    public bool SetKeep(Guid id, bool keep, DateTimeOffset? removeAt) => Change("""
        UPDATE documents SET keep = $keep, remove_at = $remove WHERE id = $id AND state <> 'Deleting'
        """, ("$id", id), ("$keep", keep), ("$remove", removeAt));

    public bool MarkDeleting(Guid id) => Change("UPDATE documents SET state = 'Deleting' WHERE id = $id", ("$id", id));

    /// <summary>Removes the document and its pages. The files must be gone already.</summary>
    public bool DeleteDocument(Guid id) => Change("DELETE FROM documents WHERE id = $id", ("$id", id));

    public bool SetPageState(Guid pageId, PageState state) =>
        Change("UPDATE pages SET state = $state WHERE id = $id", ("$id", pageId), ("$state", state.ToString()));

    public string? GetSetting(string key)
    {
        using var connection = Open();
        return Scalar<string>(connection, "SELECT value FROM settings WHERE key = $key", ("$key", key));
    }

    public void SetSetting(string key, string value) => Change("""
        INSERT INTO settings (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value
        """, ("$key", key), ("$value", value));

    private List<Document> ReadDocuments(string where, params (string, object?)[] parameters)
    {
        using var connection = Open();
        using var command = Command(connection, $"""
            SELECT d.id, d.name, d.created_at, d.closed_at, d.state, d.partly_processed, d.keep, d.remove_at,
                   p.id, p.sheet, p.front, p.state
            FROM documents d LEFT JOIN pages p ON p.document_id = d.id
            {where}
            ORDER BY d.created_at DESC, d.id, p.sheet, p.front DESC
            """, parameters);
        using var reader = command.ExecuteReader();
        var documents = new List<Document>();
        var pages = new List<Page>();
        while (reader.Read())
        {
            var id = reader.GetGuid(0);
            if (documents.Count == 0 || documents[^1].Id != id)
            {
                pages = [];
                documents.Add(new Document(id, reader.GetString(1), Time(reader, 2)!.Value, Time(reader, 3),
                    Enum.Parse<DocumentState>(reader.GetString(4)), reader.GetBoolean(5), reader.GetBoolean(6), Time(reader, 7), pages));
            }
            if (!reader.IsDBNull(8))
                pages.Add(new Page(reader.GetGuid(8), id, reader.GetInt32(9), reader.GetBoolean(10), Enum.Parse<PageState>(reader.GetString(11))));
        }
        return documents;
    }

    private void CreateSchema()
    {
        using var connection = Open();
        var version = Scalar<long>(connection, "PRAGMA user_version");
        if (version == SchemaVersion) return;
        if (version != 0)
            throw new InvalidOperationException($"The database has version {version}, but this station needs version {SchemaVersion}.");

        // Write-ahead logging lets the web UI read while a scan is being stored.
        Execute(connection, "PRAGMA journal_mode = WAL");
        using var transaction = connection.BeginTransaction();
        Execute(connection, $"""
            CREATE TABLE documents (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                created_at INTEGER NOT NULL,
                closed_at INTEGER,
                state TEXT NOT NULL,
                partly_processed INTEGER NOT NULL DEFAULT 0,
                keep INTEGER NOT NULL DEFAULT 0,
                remove_at INTEGER
            ) STRICT;
            CREATE TABLE pages (
                id TEXT PRIMARY KEY,
                document_id TEXT NOT NULL REFERENCES documents (id) ON DELETE CASCADE,
                sheet INTEGER NOT NULL,
                front INTEGER NOT NULL,
                state TEXT NOT NULL,
                UNIQUE (document_id, sheet, front)
            ) STRICT;
            CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL) STRICT;
            PRAGMA user_version = {SchemaVersion};
            """);
        transaction.Commit();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private bool Change(string sql, params (string, object?)[] parameters)
    {
        using var connection = Open();
        return Execute(connection, sql, parameters) > 0;
    }

    private static int Execute(SqliteConnection connection, string sql, params (string, object?)[] parameters)
    {
        using var command = Command(connection, sql, parameters);
        return command.ExecuteNonQuery();
    }

    private static T? Scalar<T>(SqliteConnection connection, string sql, params (string, object?)[] parameters)
    {
        using var command = Command(connection, sql, parameters);
        return command.ExecuteScalar() is T value ? value : default;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value switch
            {
                null => DBNull.Value,
                DateTimeOffset time => time.ToUnixTimeMilliseconds(),
                _ => value
            });
        return command;
    }

    private static DateTimeOffset? Time(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(column));
}
