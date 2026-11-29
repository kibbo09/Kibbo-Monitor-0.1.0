using KibboMonitor.Core.Models;

namespace KibboMonitor.Core.Alerts;

internal static class AlertMeasurements
{
    public static double? Value(DeviceReading device, AlertMetric metric) => (metric, device.Kind) switch
    {
        (AlertMetric.CpuTemperature, DeviceKind.Cpu) => CpuTemperature(device),
        (AlertMetric.GpuTemperature, DeviceKind.Gpu) => Temperature(device,
            sensor => sensor.Name is "GPU Core" or "GPU" or "GPU Temperature" or "GPU Edge"),
        (AlertMetric.StorageTemperature, DeviceKind.Storage) => Temperature(device,
            sensor => sensor.Name is "Temperature" or "Composite Temperature"),
        (AlertMetric.CpuLoad, DeviceKind.Cpu) => Load(device.Primary?.Value),
        (AlertMetric.GpuLoad, DeviceKind.Gpu) => Load(device.Primary?.Value),
        (AlertMetric.MemoryLoad, DeviceKind.Memory) when !device.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
            => Load(device.Primary?.Value),
        (AlertMetric.FreeVolumeSpace, DeviceKind.Storage) when device.Id.StartsWith("volume:", StringComparison.Ordinal)
            => FreePercent(device),
        _ => null
    };

    private static double? CpuTemperature(DeviceReading device)
    {
        double? package = Temperature(device, sensor => IsCpuTemperature(sensor) &&
            (sensor.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
             sensor.Name.Contains("Tctl", StringComparison.OrdinalIgnoreCase) ||
             sensor.Name.Contains("Tdie", StringComparison.OrdinalIgnoreCase)));
        return package ?? Temperature(device, IsCpuTemperature);
    }

    private static bool IsCpuTemperature(SensorReading sensor) =>
        !sensor.Name.Contains("Distance", StringComparison.OrdinalIgnoreCase) &&
        !sensor.Name.Contains("TjMax", StringComparison.OrdinalIgnoreCase) &&
        !sensor.Name.Contains("Limit", StringComparison.OrdinalIgnoreCase);

    private static double? Temperature(DeviceReading device, Func<SensorReading, bool> matches) =>
        device.Sensors.Where(sensor => sensor.Type == "Temperature" && matches(sensor) &&
            sensor.Value is >= -100 and <= 250).Select(sensor => sensor.Value).Max();

    private static double? Load(double? reading) => reading is >= 0 and <= 100 ? reading : null;

    private static double? FreePercent(DeviceReading device)
    {
        var total = device.Sensors.FirstOrDefault(sensor => sensor.Type == "GiB" &&
            sensor.Id.EndsWith("/total", StringComparison.Ordinal))?.Value;
        var free = device.Sensors.FirstOrDefault(sensor => sensor.Type == "GiB" &&
            sensor.Id.EndsWith("/free", StringComparison.Ordinal))?.Value;
        return total is double capacity && double.IsFinite(capacity) && capacity > 0 &&
            free is double available && available >= 0 && available <= capacity
            ? available / capacity * 100 : null;
    }
}
