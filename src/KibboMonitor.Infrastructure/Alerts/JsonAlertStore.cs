using System.Text.Json;
using KibboMonitor.Core.Alerts;

namespace KibboMonitor.Infrastructure.Alerts;

public sealed record AlertFile(AlertSettings Settings, IReadOnlyList<MonitorAlert> History)
{
    public static AlertFile Empty => new(AlertSettings.Defaults, []);
}

public sealed class JsonAlertStore(string path)
{
    public const int HistoryLimit = 250;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string path = Path.GetFullPath(path);

    public async Task<AlertFile> LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
            if (stream.Length > 2 * 1024 * 1024)
                throw new InvalidDataException("The alert file exceeds the expected size.");
            var contents = await JsonSerializer.DeserializeAsync<AlertFile>(stream, Json, cancellationToken)
                .ConfigureAwait(false);
            return new(AlertSettings.Normalize(contents?.Settings), BoundHistory(contents?.History));
        }
        catch (FileNotFoundException) { return AlertFile.Empty; }
        catch (DirectoryNotFoundException) { return AlertFile.Empty; }
    }

    /// <summary>Replaces the complete settings and history through a sibling temporary file.</summary>
    public async Task SaveAsync(AlertFile contents, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, useAsync: true))
            {
                var bounded = contents with { History = BoundHistory(contents.History) };
                await JsonSerializer.SerializeAsync(stream, bounded, Json, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    public static IReadOnlyList<MonitorAlert> BoundHistory(IEnumerable<MonitorAlert>? history) =>
        (history ?? []).Where(item => item is not null && Enum.IsDefined(item.Metric) &&
            Enum.IsDefined(item.Severity) && !string.IsNullOrWhiteSpace(item.DeviceId) &&
            !string.IsNullOrWhiteSpace(item.DeviceName) && double.IsFinite(item.Value) &&
            double.IsFinite(item.Threshold) && item.DurationSeconds is >= 0 and <= 3600)
        .OrderByDescending(item => item.Timestamp).ThenByDescending(item => item.Severity)
        .Take(HistoryLimit).ToArray();
}
