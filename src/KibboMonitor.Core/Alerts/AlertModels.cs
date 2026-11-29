using System.Text.Json.Serialization;

namespace KibboMonitor.Core.Alerts;

public enum AlertMetric
{
    CpuTemperature, GpuTemperature, StorageTemperature, CpuLoad, GpuLoad, MemoryLoad, FreeVolumeSpace
}

public enum AlertSeverity { Information, Warning, Critical }

public sealed record AlertRule(AlertMetric Metric, bool Enabled, double Threshold, int DurationSeconds,
    int CooldownSeconds, AlertSeverity Severity)
{
    [JsonIgnore]
    public bool IsValid => Enum.IsDefined(Metric) && Enum.IsDefined(Severity) &&
        double.IsFinite(Threshold) && Threshold >= 1 && Threshold <= (Metric.IsTemperature() ? 150 : 100) &&
        (Metric != AlertMetric.FreeVolumeSpace || Threshold < 100) &&
        DurationSeconds is >= 0 and <= 3600 && CooldownSeconds is >= 0 and <= 86400;
}

public sealed record MonitorAlert(DateTimeOffset Timestamp, AlertMetric Metric, AlertSeverity Severity,
    string DeviceId, string DeviceName, double Value, double Threshold, int DurationSeconds);

public sealed record AlertSettings(bool WindowsNotifications, IReadOnlyList<AlertRule> Rules)
{
    public static AlertSettings Defaults => new(false,
    [
        new(AlertMetric.CpuTemperature, true, 90, 10, 300, AlertSeverity.Critical),
        new(AlertMetric.GpuTemperature, true, 90, 10, 300, AlertSeverity.Critical),
        new(AlertMetric.StorageTemperature, true, 65, 30, 600, AlertSeverity.Warning),
        new(AlertMetric.CpuLoad, true, 95, 60, 300, AlertSeverity.Information),
        new(AlertMetric.GpuLoad, true, 98, 60, 300, AlertSeverity.Information),
        new(AlertMetric.MemoryLoad, true, 95, 30, 300, AlertSeverity.Warning),
        new(AlertMetric.FreeVolumeSpace, true, 10, 10, 1800, AlertSeverity.Warning)
    ]);

    public static AlertSettings Normalize(AlertSettings? settings)
    {
        if (settings?.Rules is not { } rules)
            return Defaults;

        var valid = rules.Where(rule => rule is { IsValid: true }).ToLookup(rule => rule.Metric);
        return new(settings.WindowsNotifications, Defaults.Rules.Select(fallback =>
            valid[fallback.Metric].FirstOrDefault() ?? fallback).ToArray());
    }
}

public static class AlertMetricExtensions
{
    public static bool IsTemperature(this AlertMetric metric) =>
        metric is AlertMetric.CpuTemperature or AlertMetric.GpuTemperature or AlertMetric.StorageTemperature;
}

public sealed record AlertEvaluation(IReadOnlyList<MonitorAlert> Active, IReadOnlyList<MonitorAlert> Triggered);
