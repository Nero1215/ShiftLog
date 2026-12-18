using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

public record Entry(string Id, string Worker, string Task, DateTimeOffset Start, DateTimeOffset End, long Minutes);
public record TaskTotal(string Task, long Minutes);

public class ShiftStore(string database)
{
    public static bool ValidWorker(string worker) =>
        Regex.IsMatch(worker, "^[a-z0-9_-]{1,40}$", RegexOptions.CultureInvariant);

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database,
            DefaultTimeout = 10
        }.ToString());
        connection.Open();
        return connection;
    }

    public void Initialize()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS entry (
                id TEXT PRIMARY KEY NOT NULL,
                worker TEXT NOT NULL,
                task TEXT NOT NULL,
                start_minute INTEGER NOT NULL,
                end_minute INTEGER NOT NULL,
                CHECK(end_minute > start_minute AND end_minute - start_minute <= 1440)
            );
            CREATE INDEX IF NOT EXISTS entry_worker_start ON entry(worker, start_minute);
            """;
        command.ExecuteNonQuery();
    }

    public Entry? Add(string worker, string task, long start, long end)
    {
        using var connection = Open();
        // The immediate transaction serializes the overlap check and the insert.
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COUNT(*) FROM entry
            WHERE worker = $worker AND start_minute < $end AND end_minute > $start;
            """;
        command.Parameters.AddWithValue("$worker", worker);
        command.Parameters.AddWithValue("$start", start);
        command.Parameters.AddWithValue("$end", end);
        if (Convert.ToInt64(command.ExecuteScalar()) > 0)
        {
            return null;
        }

        string id = Guid.NewGuid().ToString();
        command.CommandText = """
            INSERT INTO entry(id, worker, task, start_minute, end_minute)
            VALUES ($id, $worker, $task, $start, $end);
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$task", task);
        command.ExecuteNonQuery();
        transaction.Commit();
        return new Entry(id, worker, task, DateTimeOffset.FromUnixTimeSeconds(start * 60),
            DateTimeOffset.FromUnixTimeSeconds(end * 60), end - start);
    }

    public List<Entry> List(string worker)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, task, start_minute, end_minute FROM entry
            WHERE worker = $worker ORDER BY start_minute DESC LIMIT 100;
            """;
        command.Parameters.AddWithValue("$worker", worker);
        using var reader = command.ExecuteReader();
        var entries = new List<Entry>();
        while (reader.Read())
        {
            long start = reader.GetInt64(2);
            long end = reader.GetInt64(3);
            entries.Add(new Entry(reader.GetString(0), worker, reader.GetString(1),
                DateTimeOffset.FromUnixTimeSeconds(start * 60),
                DateTimeOffset.FromUnixTimeSeconds(end * 60), end - start));
        }
        return entries;
    }

    public List<TaskTotal> Summary(string worker)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT task, SUM(end_minute - start_minute) FROM entry
            WHERE worker = $worker GROUP BY task ORDER BY task;
            """;
        command.Parameters.AddWithValue("$worker", worker);
        using var reader = command.ExecuteReader();
        var totals = new List<TaskTotal>();
        while (reader.Read())
        {
            totals.Add(new TaskTotal(reader.GetString(0), reader.GetInt64(1)));
        }
        return totals;
    }
}
