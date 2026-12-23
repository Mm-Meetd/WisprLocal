using Microsoft.Data.Sqlite;
using WisprLocal.Shared.Models;

namespace WisprLocal.Core.Storage;

public sealed class HistoryStore
{
    private readonly string _connectionString;

    public string DatabasePath { get; }

    public HistoryStore(string? databasePath = null)
    {
        DatabasePath = string.IsNullOrWhiteSpace(databasePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WisprLocal",
                "wisprlocal.db")
            : databasePath;

        var dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        const string sql = """
            CREATE TABLE IF NOT EXISTS transcriptions (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                raw_text TEXT NOT NULL,
                cleaned_text TEXT NOT NULL,
                created_at TEXT NOT NULL,
                target_app TEXT NULL,
                duration_ms INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS idx_transcriptions_created_at
                ON transcriptions (created_at DESC);
            """;

        await using var cmd = new SqliteCommand(sql, connection);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<TranscriptionEntry> AddAsync(
        string rawText,
        string cleanedText,
        string? targetApp = null,
        int durationMs = 0,
        CancellationToken cancellationToken = default)
    {
        var createdAt = DateTimeOffset.UtcNow;

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        const string sql = """
            INSERT INTO transcriptions (raw_text, cleaned_text, created_at, target_app, duration_ms)
            VALUES ($raw, $cleaned, $createdAt, $targetApp, $durationMs);
            SELECT last_insert_rowid();
            """;

        await using var cmd = new SqliteCommand(sql, connection);
        cmd.Parameters.AddWithValue("$raw", rawText);
        cmd.Parameters.AddWithValue("$cleaned", cleanedText);
        cmd.Parameters.AddWithValue("$createdAt", createdAt.ToString("O"));
        cmd.Parameters.AddWithValue("$targetApp", (object?)targetApp ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$durationMs", durationMs);

        var idObj = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        var id = Convert.ToInt64(idObj);

        return new TranscriptionEntry(id, rawText, cleanedText, createdAt, targetApp, durationMs);
    }

    public async Task<IReadOnlyList<TranscriptionEntry>> GetRecentAsync(
        string? search = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        var hasSearch = !string.IsNullOrWhiteSpace(search);
        var sql = hasSearch
            ? """
              SELECT id, raw_text, cleaned_text, created_at, target_app, duration_ms
              FROM transcriptions
              WHERE cleaned_text LIKE $search OR raw_text LIKE $search
              ORDER BY id DESC
              LIMIT $limit;
              """
            : """
              SELECT id, raw_text, cleaned_text, created_at, target_app, duration_ms
              FROM transcriptions
              ORDER BY id DESC
              LIMIT $limit;
              """;

        await using var cmd = new SqliteCommand(sql, connection);
        if (hasSearch)
        {
            cmd.Parameters.AddWithValue("$search", $"%{search!.Trim()}%");
        }

        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 1000));

        var results = new List<TranscriptionEntry>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = reader.GetInt64(0);
            var rawText = reader.GetString(1);
            var cleanedText = reader.GetString(2);
            var createdAt = DateTimeOffset.Parse(reader.GetString(3));
            var targetApp = reader.IsDBNull(4) ? null : reader.GetString(4);
            var durationMs = reader.GetInt32(5);

            results.Add(new TranscriptionEntry(id, rawText, cleanedText, createdAt, targetApp, durationMs));
        }

        return results;
    }

    public async Task DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var cmd = new SqliteCommand("DELETE FROM transcriptions WHERE id = $id;", connection);
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
