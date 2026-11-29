namespace KibboMonitor.App.ViewModels;

public sealed record OverlayReadout(
    double? Fps,
    double? FrametimeMs,
    double? CpuPercent,
    double? GpuPercent,
    double? CpuTemperatureC,
    double? GpuTemperatureC,
    double? RamUsedGiB,
    double? VramUsedGiB,
    bool Fahrenheit = false);
