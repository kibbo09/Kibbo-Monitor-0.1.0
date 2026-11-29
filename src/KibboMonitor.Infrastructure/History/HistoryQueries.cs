using System.Globalization;
using System.Text;
using System.Text.Json;
using KibboMonitor.Core.Models;
using Microsoft.Data.Sqlite;

namespace KibboMonitor.Infrastructure.History;

public sealed partial class SqliteHistoryStore
{
    public Task<HistoryReport> GetReportAsync(long metricId, DateTimeOffset end, TimeSpan period,
        CancellationToken cancellationToken) => Task.Run(() =>
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        var start = end - period;
        var current = ReadStatistics(connection, transaction, metricId, start, end);
        var previous = ReadStatistics(connection, transaction, metricId, start - period, start);

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT MIN(sampled_at), AVG(value) FROM samples
            WHERE metric_id = $metric AND sampled_at >= $start AND sampled_at < $end
            GROUP BY (sampled_at - $start) / $bucket
            ORDER BY MIN(sampled_at);
            """;
        AddRange(command, metricId, start, end);
        command.Parameters.AddWithValue("$bucket", Math.Max(1000L, (long)Math.Ceiling(period.TotalMilliseconds / 300)));

        using var reader = command.ExecuteReader();
        var points = new List<HistoryPoint>();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            points.Add(new(DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0)), reader.GetDouble(1)));
        }
        return new HistoryReport(current, previous, points);
    }, cancellationToken);

    public Task ExportAsync(long metricId, DateTimeOffset end, TimeSpan period, string path,
        HistoryExportFormat format, CancellationToken cancellationToken) => Task.Run(() =>
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        using var details = connection.CreateCommand();
        details.Transaction = transaction;
        details.CommandText = "SELECT device, sensor, type FROM metrics WHERE id = $metric;";
        details.Parameters.AddWithValue("$metric", metricId);
        string device;
        string sensor;
        string type;
        using (var detailReader = details.ExecuteReader())
        {
            if (!detailReader.Read())
                throw new InvalidOperationException("The metric no longer exists.");
            device = detailReader.GetString(0);
            sensor = detailReader.GetString(1);
            type = detailReader.GetString(2);
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT sampled_at, value FROM samples
            WHERE metric_id = $metric AND sampled_at >= $start AND sampled_at < $end
            ORDER BY sampled_at;
            """;
        AddRange(command, metricId, end - period, end);

        var fullPath = Path.GetFullPath(path);
        if (new[] { this.path, this.path + "-wal", this.path + "-shm", this.path + "-journal" }
            .Contains(fullPath, StringComparer.OrdinalIgnoreCase))
            throw new IOException("The export destination is the history database.");
        var temporaryPath = Path.Combine(Path.GetDirectoryName(fullPath)!, $".kibbo-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var reader = command.ExecuteReader())
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (format == HistoryExportFormat.Csv)
                    WriteCsv(stream, reader, device, sensor, type, cancellationToken);
                else
                    WriteJson(stream, reader, device, sensor, type, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }, cancellationToken);

    private static HistoryStatistics ReadStatistics(SqliteConnection connection, SqliteTransaction transaction,
        long metricId, DateTimeOffset start, DateTimeOffset end)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COUNT(*), MIN(value), MAX(value), AVG(value) FROM samples
            WHERE metric_id = $metric AND sampled_at >= $start AND sampled_at < $end;
            """;
        AddRange(command, metricId, start, end);
        using var reader = command.ExecuteReader();
        reader.Read();
        var count = reader.GetInt64(0);
        return count == 0
            ? new(0, null, null, null)
            : new(count, reader.GetDouble(1), reader.GetDouble(2), reader.GetDouble(3));
    }

    private static void AddRange(SqliteCommand command, long metricId, DateTimeOffset start, DateTimeOffset end)
    {
        command.Parameters.AddWithValue("$metric", metricId);
        command.Parameters.AddWithValue("$start", start.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$end", end.ToUnixTimeMilliseconds());
    }

    private static void WriteCsv(Stream stream, SqliteDataReader reader, string device, string sensor, string type,
        CancellationToken cancellationToken)
    {
        using var writer = new StreamWriter(stream, new UTF8Encoding(true));
        writer.WriteLine("timestamp_utc,device,sensor,type,value");
        var metadata = $",{CsvText(device)},{CsvText(sensor)},{CsvText(type)},";
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var timestamp = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0));
            writer.Write(timestamp.ToString("O", CultureInfo.InvariantCulture));
            writer.Write(metadata);
            writer.WriteLine(reader.GetDouble(1).ToString("R", CultureInfo.InvariantCulture));
        }
    }

    private static string CsvText(string value)
    {
        var trimmed = value.TrimStart();
        if (value.StartsWith('\t') || value.StartsWith('\r') || value.StartsWith('\n') ||
            trimmed.Length > 0 && "=+-@".Contains(trimmed[0]))
            value = "'" + value;
        return $"\"{value.Replace("\"", "\"\"")}\"";
    }

    private static void WriteJson(Stream stream, SqliteDataReader reader, string device, string sensor, string type,
        CancellationToken cancellationToken)
    {
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartObject();
        writer.WriteString("device", device);
        writer.WriteString("sensor", sensor);
        writer.WriteString("type", type);
        writer.WriteStartArray("samples");
        var count = 0;
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            writer.WriteStartObject();
            writer.WriteString("timestampUtc", DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0)));
            writer.WriteNumber("value", reader.GetDouble(1));
            writer.WriteEndObject();
            if (++count % 512 == 0)
                writer.Flush();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}
