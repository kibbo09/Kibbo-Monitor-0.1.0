using System.Globalization;
using System.Text;
using System.Text.Json;
using KibboMonitor.Core.Models;

namespace KibboMonitor.Infrastructure.Gaming;

public sealed class GamingSessionStore(string path)
{
    private const int HistoryLimit = 250;
    private static readonly JsonSerializerOptions Serialization = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string path = Path.GetFullPath(path);
    private readonly SemaphoreSlim writer = new(1);

    public async Task<IReadOnlyList<GameSessionRecord>> LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
            return await JsonSerializer.DeserializeAsync<GameSessionRecord[]>(stream, Serialization, cancellationToken) ?? [];
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    public async Task<IReadOnlyList<GameSessionRecord>> SaveAsync(GameSessionRecord session,
        CancellationToken cancellationToken)
    {
        await writer.WaitAsync(cancellationToken);
        try
        {
            var existing = await LoadAsync(cancellationToken).ConfigureAwait(false);
            var sessions = existing.Where(item => item.Id != session.Id).Append(session)
                .OrderByDescending(item => item.StartedAt).Take(HistoryLimit).ToArray();
            await WriteAsync(path, (stream, token) => JsonSerializer.SerializeAsync(stream, sessions, Serialization, token),
                cancellationToken).ConfigureAwait(false);
            return sessions;
        }
        finally { writer.Release(); }
    }

    public async Task ExportAsync(GameSessionRecord session, string target, bool csv, CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(target);
        if (IsApplicationDataPath(fullPath))
            throw new IOException("The export path would overwrite Kibbo Monitor history.");

        await WriteAsync(fullPath, async (stream, token) =>
        {
            if (csv)
            {
                await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
                var content = ToCsv(session);
                await writer.WriteAsync(content.AsMemory(), token).ConfigureAwait(false);
                await writer.FlushAsync(token).ConfigureAwait(false);
            }
            else
            {
                await JsonSerializer.SerializeAsync(stream, session, Serialization, token).ConfigureAwait(false);
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private bool IsApplicationDataPath(string target)
    {
        if (!string.Equals(Path.GetDirectoryName(path), Path.GetDirectoryName(target), StringComparison.OrdinalIgnoreCase))
            return false;

        var name = Path.GetFileName(target).TrimEnd(' ', '.');
        return new[] { Path.GetFileName(path), "history.db", "history.db-wal", "history.db-shm", "history.db-journal" }
            .Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    private static async Task WriteAsync(string target, Func<Stream, CancellationToken, Task> write,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var folder = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, ".kibbo-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await write(stream, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string ToCsv(GameSessionRecord session)
    {
        var csv = new StringBuilder("name,value,samples,average,maximum,unit\r\n");
        Add("game", session.GameTitle);
        Add("source", session.Source);
        Add("pid", session.ProcessId.ToString(CultureInfo.InvariantCulture));
        Add("started_at", session.StartedAt.ToString("O", CultureInfo.InvariantCulture));
        Add("ended_at", session.EndedAt.ToString("O", CultureInfo.InvariantCulture));
        Add("duration", Number(session.Duration.TotalSeconds), unit: "s");
        Metric("cpu_usage", session.CpuUsagePercent, "%");
        Metric("gpu_usage", session.GpuUsagePercent, "%");
        Metric("cpu_temperature", session.CpuTemperatureC, "C");
        Metric("gpu_temperature", session.GpuTemperatureC, "C");
        Metric("ram_used", session.RamUsedGiB, "GiB");
        Metric("vram_used", session.VramUsedGiB, "GiB");
        if (session.Frames is { } frame)
        {
            Add("present_intervals", frame.FrameCount.ToString(CultureInfo.InvariantCulture));
            Add("average_fps", Number(frame.AverageFps), unit: "FPS");
            Add("frametime_p95", Number(frame.P95FrameTimeMs), unit: "ms");
            Add("frametime_p99", Number(frame.P99FrameTimeMs), unit: "ms");
            Add("percentiles_estimated", frame.PercentilesEstimated ? "true" : "false");
        }
        return csv.ToString();

        void Metric(string name, SessionMeasurement metric, string unit) =>
            Add(name, "", metric.Samples.ToString(CultureInfo.InvariantCulture), Number(metric.Average),
                Number(metric.Maximum), unit);

        void Add(string name, string value, string samples = "", string average = "", string maximum = "", string unit = "")
        {
            if (name == "game" && value.TrimStart() is { Length: > 0 } trimmed && "=+-@\t\r\n".Contains(trimmed[0]))
                value = "'" + value;
            csv.Append(name).Append(",\"").Append(value.Replace("\"", "\"\"", StringComparison.Ordinal))
                .Append("\",").Append(samples).Append(',').Append(average).Append(',')
                .Append(maximum).Append(',').Append(unit).Append("\r\n");
        }
    }

    private static string Number(double? value) => value?.ToString("R", CultureInfo.InvariantCulture) ?? "";
}
