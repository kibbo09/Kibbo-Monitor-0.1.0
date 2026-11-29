using KibboMonitor.Core.Models;

namespace KibboMonitor.Core.Interfaces;

public interface IHistoryRecorder
{
    Task RecordAsync(Snapshot snapshot, CancellationToken cancellationToken);
}

public interface IHistoryStore
{
    Task<HistoryCatalog> GetCatalogAsync(CancellationToken cancellationToken);
    Task<HistoryReport> GetReportAsync(long metricId, DateTimeOffset end, TimeSpan period, CancellationToken cancellationToken);
    Task ExportAsync(long metricId, DateTimeOffset end, TimeSpan period, string path,
        HistoryExportFormat format, CancellationToken cancellationToken);
    Task SetRetentionAsync(int days, CancellationToken cancellationToken);
    Task ClearAsync(CancellationToken cancellationToken);
}
