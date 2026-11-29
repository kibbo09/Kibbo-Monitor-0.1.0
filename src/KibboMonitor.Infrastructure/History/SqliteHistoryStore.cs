using KibboMonitor.Core.Interfaces;
using KibboMonitor.Core.Models;
using Microsoft.Data.Sqlite;

namespace KibboMonitor.Infrastructure.History;

public sealed partial class SqliteHistoryStore : IHistoryStore, IHistoryRecorder
{
    private const int SampleIntervalSeconds = 15;
    private const int DefaultRetentionDays = 30;
    private static readonly Lazy<bool> Provider = new(() =>
    {
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
        return true;
    });

    private readonly string path;
    private readonly string connectionString;
    private readonly TimeProvider clock;
    private readonly Lock writeLock = new();
    private readonly Lock schemaLock = new();
    private volatile bool initialized;
    private long lastSample = long.MinValue;
    private long discardThrough = long.MinValue;
    private DateTimeOffset nextPrune = DateTimeOffset.MinValue;

    public SqliteHistoryStore(string path, TimeProvider? clock = null)
    {
        this.path = Path.GetFullPath(path);
        this.clock = clock ?? TimeProvider.System;
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = this.path,
            ForeignKeys = true,
            DefaultTimeout = 5
        }.ToString();
    }

    public Task RecordAsync(Snapshot snapshot, CancellationToken cancellationToken)
    {
        var sampledAt = snapshot.Timestamp.ToUnixTimeMilliseconds();
        if (sampledAt <= Interlocked.Read(ref discardThrough) ||
            sampledAt < Interlocked.Read(ref lastSample) + SampleIntervalSeconds * 1000)
            return Task.CompletedTask;

        return Task.Run(() =>
        {
            lock (writeLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (sampledAt <= discardThrough || sampledAt < lastSample + SampleIntervalSeconds * 1000)
                    return;

                using var connection = Open();
                var now = clock.GetUtcNow();
                var retention = ReadRetention(connection);
                if (now >= nextPrune)
                {
                    Prune(connection, now, retention);
                    nextPrune = now.AddHours(1);
                }
                if (sampledAt < now.AddDays(-retention).ToUnixTimeMilliseconds())
                    return;

                using var transaction = connection.BeginTransaction();
                using var register = connection.CreateCommand();
                register.Transaction = transaction;
                register.CommandText = """
                    INSERT INTO metrics (device_key, sensor_key, device, kind, sensor, type)
                    VALUES ($deviceKey, $sensorKey, $device, $kind, $sensor, $type)
                    ON CONFLICT(device_key, sensor_key) DO UPDATE
                    SET device = excluded.device, kind = excluded.kind, sensor = excluded.sensor, type = excluded.type
                    WHERE device != excluded.device OR kind != excluded.kind OR sensor != excluded.sensor OR type != excluded.type;
                    """;
                var deviceKey = register.Parameters.Add("$deviceKey", SqliteType.Text);
                var sensorKey = register.Parameters.Add("$sensorKey", SqliteType.Text);
                var deviceName = register.Parameters.Add("$device", SqliteType.Text);
                var kind = register.Parameters.Add("$kind", SqliteType.Integer);
                var sensorName = register.Parameters.Add("$sensor", SqliteType.Text);
                var type = register.Parameters.Add("$type", SqliteType.Text);

                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT OR IGNORE INTO samples (metric_id, sampled_at, value)
                    SELECT id, $sampledAt, $value FROM metrics
                    WHERE device_key = $deviceKey AND sensor_key = $sensorKey;
                    """;
                insert.Parameters.AddWithValue("$sampledAt", sampledAt);
                var valueParameter = insert.Parameters.Add("$value", SqliteType.Real);
                var insertDevice = insert.Parameters.Add("$deviceKey", SqliteType.Text);
                var insertSensor = insert.Parameters.Add("$sensorKey", SqliteType.Text);
                register.Prepare();
                insert.Prepare();

                foreach (var device in snapshot.Devices)
                {
                    deviceKey.Value = insertDevice.Value = device.Id;
                    deviceName.Value = device.Name;
                    kind.Value = (int)device.Kind;
                    foreach (var sensor in HistorySensors.Read(device))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (sensor.Value is not double value || !double.IsFinite(value))
                            continue;

                        sensorKey.Value = insertSensor.Value = sensor.Id;
                        sensorName.Value = sensor.Name;
                        type.Value = sensor.Type;
                        valueParameter.Value = value;
                        register.ExecuteNonQuery();
                        insert.ExecuteNonQuery();
                    }
                }

                transaction.Commit();
                Interlocked.Exchange(ref lastSample, sampledAt);
            }
        }, cancellationToken);
    }

    public Task<HistoryCatalog> GetCatalogAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        var retention = ReadRetention(connection, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT id, device, kind, sensor, type FROM metrics ORDER BY kind, device, sensor;";
        using var reader = command.ExecuteReader();
        var metrics = new List<HistoryMetric>();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            metrics.Add(new(reader.GetInt64(0), reader.GetString(1), (DeviceKind)reader.GetInt32(2),
                reader.GetString(3), reader.GetString(4)));
        }
        return new HistoryCatalog(retention, metrics);
    }, cancellationToken);

    public Task SetRetentionAsync(int days, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(days, 90);
        return Task.Run(() =>
        {
            lock (writeLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var connection = Open();
                using var transaction = connection.BeginTransaction();
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "UPDATE settings SET retention_days = $days WHERE id = 1;";
                command.Parameters.AddWithValue("$days", days);
                command.ExecuteNonQuery();
                var now = clock.GetUtcNow();
                DeleteExpired(connection, transaction, now, days);
                transaction.Commit();
                Execute(connection, "PRAGMA incremental_vacuum(64);");
                nextPrune = now.AddHours(1);
            }
        }, cancellationToken);
    }

    public Task ClearAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        lock (writeLock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var connection = Open();
            Execute(connection, "DELETE FROM metrics;");
            var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
            Interlocked.Exchange(ref discardThrough, Math.Max(now, lastSample));
            Interlocked.Exchange(ref lastSample, long.MinValue);
            Execute(connection, "PRAGMA incremental_vacuum;");
            Execute(connection, "PRAGMA wal_checkpoint(TRUNCATE);");
        }
    }, cancellationToken);

    private SqliteConnection Open()
    {
        if (!initialized)
        {
            lock (schemaLock)
            {
                if (!initialized)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var schemaConnection = OpenConnection();
                    Execute(schemaConnection, "PRAGMA auto_vacuum = INCREMENTAL;");
                    Execute(schemaConnection, "PRAGMA journal_mode = WAL;");
                    Execute(schemaConnection, """
                        CREATE TABLE IF NOT EXISTS metrics (
                            id INTEGER PRIMARY KEY AUTOINCREMENT, device_key TEXT NOT NULL, sensor_key TEXT NOT NULL,
                            device TEXT NOT NULL, kind INTEGER NOT NULL, sensor TEXT NOT NULL, type TEXT NOT NULL,
                            UNIQUE(device_key, sensor_key)
                        );
                        CREATE TABLE IF NOT EXISTS samples (
                            metric_id INTEGER NOT NULL REFERENCES metrics(id) ON DELETE CASCADE,
                            sampled_at INTEGER NOT NULL, value REAL NOT NULL,
                            PRIMARY KEY(metric_id, sampled_at)
                        ) WITHOUT ROWID;
                        CREATE INDEX IF NOT EXISTS samples_timestamp ON samples(sampled_at);
                        CREATE TABLE IF NOT EXISTS settings (
                            id INTEGER PRIMARY KEY CHECK(id = 1), retention_days INTEGER NOT NULL
                                CHECK(retention_days BETWEEN 1 AND 90)
                        );
                        """);
                    using var command = schemaConnection.CreateCommand();
                    command.CommandText = "INSERT OR IGNORE INTO settings (id, retention_days) VALUES (1, $days);";
                    command.Parameters.AddWithValue("$days", DefaultRetentionDays);
                    command.ExecuteNonQuery();
                    initialized = true;
                }
            }
        }
        return OpenConnection();
    }

    private SqliteConnection OpenConnection()
    {
        _ = Provider.Value;
        var connection = new SqliteConnection(connectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static int ReadRetention(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT retention_days FROM settings WHERE id = 1;";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static void Prune(SqliteConnection connection, DateTimeOffset now, int days)
    {
        using var transaction = connection.BeginTransaction();
        DeleteExpired(connection, transaction, now, days);
        transaction.Commit();
        Execute(connection, "PRAGMA incremental_vacuum(64);");
    }

    private static void DeleteExpired(SqliteConnection connection, SqliteTransaction transaction,
        DateTimeOffset now, int days)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM samples WHERE sampled_at < $cutoff;
            DELETE FROM metrics WHERE NOT EXISTS (SELECT 1 FROM samples WHERE metric_id = metrics.id);
            """;
        command.Parameters.AddWithValue("$cutoff", now.AddDays(-days).ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
