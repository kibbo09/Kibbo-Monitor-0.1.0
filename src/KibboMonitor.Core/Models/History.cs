namespace KibboMonitor.Core.Models;

public enum HistoryExportFormat { Csv, Json }

public sealed record HistoryMetric(long Id, string Device, DeviceKind Kind, string Sensor, string Type);

public sealed record HistoryCatalog(int RetentionDays, IReadOnlyList<HistoryMetric> Metrics);

public sealed record HistoryStatistics(long Count, double? Minimum, double? Maximum, double? Average);

public sealed record HistoryPoint(DateTimeOffset Timestamp, double Average);

public sealed record HistoryReport(
    HistoryStatistics Current,
    HistoryStatistics Previous,
    IReadOnlyList<HistoryPoint> Trend);
