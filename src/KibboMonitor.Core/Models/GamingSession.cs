using System.Diagnostics;

namespace KibboMonitor.Core.Models;

public sealed record GameCandidate(int ProcessId, DateTimeOffset ProcessStartedAt, string Name,
    string ExecutableName, bool IsSteamGame, bool IsForeground);

public sealed record GameScan(bool SteamRunning, IReadOnlyList<GameCandidate> Candidates, bool TrackedProcessRunning);

public sealed record GameHardwareReading(double? CpuUsagePercent, double? GpuUsagePercent,
    double? CpuTemperatureC, double? GpuTemperatureC, double? RamUsedGiB, double? VramUsedGiB, string? GpuName)
{
    public static GameHardwareReading FromSnapshot(Snapshot snapshot)
    {
        var cpus = snapshot.Devices.Where(device => device.Kind == DeviceKind.Cpu);
        var gpu = snapshot.Devices.Where(device => device.Kind == DeviceKind.Gpu)
            .Select(device => (Device: device, Usage: Usage(device)))
            .OrderByDescending(candidate => candidate.Usage)
            .ThenByDescending(candidate => Vram(candidate.Device))
            .FirstOrDefault();
        var memory = snapshot.Devices.Where(device => device.Kind == DeviceKind.Memory &&
            !device.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase));

        return new(cpus.Select(Usage).Max(), gpu.Usage, cpus.Select(CpuTemperature).Max(),
            gpu.Device is { } selected ? GpuTemperature(selected) : null,
            memory.Select(device => MemoryUsed(device, "Memory Used")).Max(),
            gpu.Device is { } video ? Vram(video) : null, gpu.Device?.Name);
    }

    private static double? Usage(DeviceReading device)
    {
        var primary = device.Primary?.Value;
        return primary is >= 0 and <= 100 ? primary : null;
    }

    private static double? CpuTemperature(DeviceReading device)
    {
        var values = device.Sensors.Where(sensor => sensor.Type == "Temperature" && Finite(sensor.Value) &&
            !sensor.Name.Contains("Distance", StringComparison.OrdinalIgnoreCase) &&
            !sensor.Name.Contains("TjMax", StringComparison.OrdinalIgnoreCase));
        var packages = values.Where(sensor => sensor.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
            sensor.Name.Contains("Tctl", StringComparison.OrdinalIgnoreCase) ||
            sensor.Name.Contains("Tdie", StringComparison.OrdinalIgnoreCase));
        return packages.Select(sensor => sensor.Value).Max() ?? values.Select(sensor => sensor.Value).Max();
    }

    private static double? GpuTemperature(DeviceReading device) => device.Sensors
        .Where(sensor => sensor.Type == "Temperature" && Finite(sensor.Value) &&
            (sensor.Name is "GPU Core" or "GPU Temperature" or "GPU"))
        .Select(sensor => sensor.Value).Max();

    private static double? Vram(DeviceReading device) =>
        MemoryUsed(device, "GPU Memory Used") ?? MemoryUsed(device, "D3D Dedicated Memory Used");

    private static double? MemoryUsed(DeviceReading device, string name) => device.Sensors
        .Where(sensor => sensor.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
            sensor.Type is "Data" or "SmallData" && Finite(sensor.Value) && sensor.Value >= 0)
        .Select(sensor => sensor.Type == "SmallData" ? sensor.Value / 1024 : sensor.Value).Max();

    private static bool Finite(double? value) => value is double number && double.IsFinite(number);
}

public sealed record SessionMeasurement(long Samples, double? Average, double? Maximum);

public sealed record GameSessionRecord(
    Guid Id, string GameTitle, int ProcessId, string Source, DateTimeOffset StartedAt, DateTimeOffset EndedAt,
    TimeSpan Duration, SessionMeasurement CpuUsagePercent, SessionMeasurement GpuUsagePercent,
    SessionMeasurement CpuTemperatureC, SessionMeasurement GpuTemperatureC, SessionMeasurement RamUsedGiB,
    SessionMeasurement VramUsedGiB, FrameMetrics? Frames);

public sealed class GameSessionAccumulator(GameCandidate game)
{
    private readonly Guid id = Guid.NewGuid();
    private readonly DateTimeOffset startedAt = DateTimeOffset.UtcNow;
    private readonly long startTick = Stopwatch.GetTimestamp();
    private readonly Measurement cpu = new(), gpu = new(), cpuTemperature = new(), gpuTemperature = new(),
        ram = new(), vram = new();

    public GameCandidate Game { get; } = game;
    public DateTimeOffset StartedAt => startedAt;

    public void Add(GameHardwareReading reading)
    {
        cpu.Add(reading.CpuUsagePercent);
        gpu.Add(reading.GpuUsagePercent);
        cpuTemperature.Add(reading.CpuTemperatureC);
        gpuTemperature.Add(reading.GpuTemperatureC);
        ram.Add(reading.RamUsedGiB);
        vram.Add(reading.VramUsedGiB);
    }

    public GameSessionRecord Report(FrameMetrics? frames) => new(id, Game.Name, Game.ProcessId,
        Game.IsSteamGame ? "Steam" : "Manual", startedAt, DateTimeOffset.UtcNow,
        Stopwatch.GetElapsedTime(startTick), cpu.Summary, gpu.Summary, cpuTemperature.Summary,
        gpuTemperature.Summary, ram.Summary, vram.Summary, frames);

    private sealed class Measurement
    {
        private long count;
        private double average;
        private double maximum = double.NegativeInfinity;

        public SessionMeasurement Summary => count == 0 ? new(0, null, null) : new(count, average, maximum);

        public void Add(double? value)
        {
            if (value is not double number || !double.IsFinite(number))
                return;
            count++;
            average += (number - average) / count;
            maximum = Math.Max(maximum, number);
        }
    }
}
