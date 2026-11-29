namespace KibboMonitor.Core.Models;

public enum DeviceKind { Cpu, Gpu, Memory, Storage, Network }

public sealed record SensorReading(string Id, string Name, string Type, double? Value)
{
    public string? SpanishName { get; init; }
}

public sealed record DeviceFact(string Name, string? Value, string? SpanishName = null, string? SpanishValue = null);

public sealed record DeviceReading(
    string Id, string Name, DeviceKind Kind, IReadOnlyList<SensorReading> Sensors, string? Issue = null,
    IReadOnlyList<DeviceFact>? Facts = null)
{
    public SensorReading? Primary => Kind switch
    {
        DeviceKind.Cpu => Sensors.FirstOrDefault(s => s.Type == "Load" && s.Name == "CPU Total"),
        DeviceKind.Gpu => GpuPrimary(),
        DeviceKind.Memory => Sensors.FirstOrDefault(s => s.Type == "Load" && s.Name == "Memory"),
        DeviceKind.Storage => Sensors.FirstOrDefault(s => s.Type == "Load" && s.Name == "Total Activity")
            ?? Sensors.FirstOrDefault(s => s.Type == "Throughput" && s.Id.EndsWith("/read", StringComparison.Ordinal))
            ?? Sensors.FirstOrDefault(s => s.Id.EndsWith("/free", StringComparison.Ordinal)),
        DeviceKind.Network => Sensors.FirstOrDefault(s => s.Type == "Throughput" &&
            s.Name.Contains("Download", StringComparison.OrdinalIgnoreCase)),
        _ => null
    };

    private SensorReading? GpuPrimary()
    {
        var core = Sensors.FirstOrDefault(sensor => sensor.Type == "Load" && sensor.Name == "GPU Core");
        if (core?.Value is >= 0 and <= 100)
            return core;

        return Sensors.Where(sensor => sensor.Type == "Load" &&
                sensor.Name is ("GPU Total" or "GPU D3D 3D" or "D3D 3D" or "GPU Global Activity" or "GPU Render Compute") &&
                sensor.Value is >= 0 and <= 100)
            .MaxBy(sensor => sensor.Value) ?? core;
    }
}

public sealed record Snapshot(DateTimeOffset Timestamp, IReadOnlyList<DeviceReading> Devices);
