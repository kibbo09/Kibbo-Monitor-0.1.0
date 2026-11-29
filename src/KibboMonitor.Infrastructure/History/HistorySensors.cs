using KibboMonitor.Core.Models;

namespace KibboMonitor.Infrastructure.History;

internal static class HistorySensors
{
    public static IEnumerable<SensorReading> Read(DeviceReading device)
    {
        var primary = device.Primary;
        if (primary is not null)
            yield return primary;

        var temperatures = device.Sensors.Where(sensor => sensor.Type == "Temperature" && sensor.Value is not null);
        var temperature = device.Kind switch
        {
            DeviceKind.Cpu => temperatures.FirstOrDefault(sensor => Has(sensor, "Package") || Has(sensor, "Tctl"))
                ?? temperatures.FirstOrDefault(sensor => Has(sensor, "Max") || Has(sensor, "Die"))
                ?? temperatures.FirstOrDefault(),
            DeviceKind.Gpu => temperatures.FirstOrDefault(sensor => !Has(sensor, "Hot") && !Has(sensor, "Memory")),
            DeviceKind.Storage => temperatures.FirstOrDefault(),
            _ => null
        };
        if (temperature is not null)
            yield return temperature;

        if (device.Kind == DeviceKind.Gpu &&
            temperatures.FirstOrDefault(sensor => Has(sensor, "Hot")) is { } hotSpot)
            yield return hotSpot;

        foreach (var sensor in device.Sensors)
        {
            var include = device.Kind switch
            {
                DeviceKind.Memory => sensor.Type == "Data" && Has(sensor, "Used"),
                DeviceKind.Storage => sensor.Type == "Throughput" ||
                    sensor.Type == "Load" && sensor.Id.EndsWith("/used", StringComparison.Ordinal),
                DeviceKind.Network => sensor.Type == "Throughput",
                _ => false
            };
            if (include && sensor.Id != primary?.Id)
                yield return sensor;
        }
    }

    private static bool Has(SensorReading sensor, string text) =>
        sensor.Name.Contains(text, StringComparison.OrdinalIgnoreCase);
}
