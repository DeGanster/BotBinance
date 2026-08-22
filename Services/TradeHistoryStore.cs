using CryptoArbitrageBotApp.Models;
using Microsoft.Data.Sqlite;

namespace CryptoArbitrageBotApp.Services;

/// <summary>
/// Persiste el historial de operaciones en SQLite (data/trades.db).
/// </summary>
public class TradeHistoryStore
{
    private readonly string _connectionString;

    public TradeHistoryStore(IWebHostEnvironment environment)
    {
        var dataDir = Path.Combine(environment.ContentRootPath, "data");
        Directory.CreateDirectory(dataDir);

        var dbPath = Path.Combine(dataDir, "trades.db");
        _connectionString = new SqliteConnectionStringBuilder { DataSource = dbPath }.ConnectionString;

        Initialize();
    }

    private void Initialize()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS trades (
                id              INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc   TEXT    NOT NULL,
                path            TEXT    NOT NULL,
                start_amount    REAL    NOT NULL,
                end_amount      REAL    NOT NULL,
                was_simulated   INTEGER NOT NULL,
                success         INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_trades_timestamp ON trades(timestamp_utc DESC);
            """;
        cmd.ExecuteNonQuery();

        MigrateColumns(conn);
    }

    private static void MigrateColumns(SqliteConnection conn)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA table_info(trades);";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                existing.Add(reader.GetString(1));
        }

        AddColumnIfMissing(conn, existing, "gross_profit", "REAL NOT NULL DEFAULT 0");
        AddColumnIfMissing(conn, existing, "total_cost", "REAL NOT NULL DEFAULT 0");
        AddColumnIfMissing(conn, existing, "rejection_reason", "TEXT");
    }

    private static void AddColumnIfMissing(SqliteConnection conn, HashSet<string> existing, string name, string definition)
    {
        if (existing.Contains(name))
            return;

        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"ALTER TABLE trades ADD COLUMN {name} {definition};";
        cmd.ExecuteNonQuery();
    }

    public void Save(TradeRecord record)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO trades (timestamp_utc, path, start_amount, end_amount, gross_profit, total_cost, was_simulated, success, rejection_reason)
            VALUES ($ts, $path, $start, $end, $gross, $cost, $sim, $ok, $reason);
            """;
        cmd.Parameters.AddWithValue("$ts", record.TimestampUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$path", record.Path);
        cmd.Parameters.AddWithValue("$start", (double)record.StartAmountUsdt);
        cmd.Parameters.AddWithValue("$end", (double)record.EndAmountUsdt);
        cmd.Parameters.AddWithValue("$gross", (double)record.GrossProfitUsdt);
        cmd.Parameters.AddWithValue("$cost", (double)record.TotalCostUsdt);
        cmd.Parameters.AddWithValue("$sim", record.WasSimulated ? 1 : 0);
        cmd.Parameters.AddWithValue("$ok", record.Success ? 1 : 0);
        cmd.Parameters.AddWithValue("$reason", (object?)record.RejectionReason ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<TradeRecord> GetRecent(int limit = 200)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT timestamp_utc, path, start_amount, end_amount,
                   COALESCE(gross_profit, 0), COALESCE(total_cost, 0),
                   was_simulated, success, rejection_reason
            FROM trades
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);

        var results = new List<TradeRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new TradeRecord
            {
                TimestampUtc = DateTime.Parse(reader.GetString(0), null, System.Globalization.DateTimeStyles.RoundtripKind),
                Path = reader.GetString(1),
                StartAmountUsdt = (decimal)reader.GetDouble(2),
                EndAmountUsdt = (decimal)reader.GetDouble(3),
                GrossProfitUsdt = (decimal)reader.GetDouble(4),
                TotalCostUsdt = (decimal)reader.GetDouble(5),
                WasSimulated = reader.GetInt32(6) == 1,
                Success = reader.GetInt32(7) == 1,
                RejectionReason = reader.IsDBNull(8) ? null : reader.GetString(8)
            });
        }

        return results;
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }
}
