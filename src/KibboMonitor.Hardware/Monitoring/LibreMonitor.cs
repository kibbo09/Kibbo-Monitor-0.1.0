using KibboMonitor.Core.Interfaces;
using KibboMonitor.Core.Models;
using KibboMonitor.Hardware.Providers;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Storage;

namespace KibboMonitor.Hardware.Monitoring;

public sealed class LibreMonitor : IHardwareMonitor
{
    private readonly Computer computer = new()
    {
        IsCpuEnabled = true,
        IsGpuEnabled = true,
        IsMemoryEnabled = true,
        IsStorageEnabled = true
    };
    private readonly WindowsNetwork network = new();
    private readonly WindowsStorage storage = new();
    private bool opened;

    public Snapshot Read(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!opened)
        {
            try
            {
                computer.Open();
                opened = true;
            }
            catch
            {
                computer.Close();
                throw;
            }
        }

        var devices = new List<DeviceReading>();
        var libreDisks = new Dictionary<int, DeviceReading>();
        foreach (var hardware in computer.Hardware)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var kind = hardware.HardwareType switch
            {
                HardwareType.Cpu => DeviceKind.Cpu,
                HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => DeviceKind.Gpu,
                HardwareType.Memory => DeviceKind.Memory,
                HardwareType.Storage => DeviceKind.Storage,
                _ => (DeviceKind?)null
            };

            if (kind is not { } supportedKind)
                continue;

            var sensors = new List<SensorReading>();
            string? issue = null;
            ReadHardware(hardware, sensors, ref issue, cancellationToken);
            var device = new DeviceReading(hardware.Identifier.ToString(), hardware.Name, supportedKind, sensors, issue);
            if (hardware is StorageDevice disk && disk.Storage.DriveNumber >= 0)
            {
                var smart = disk.Storage.Smart;
                // This LibreHardwareMonitor version exposes zero for several nullable readings.
                for (var index = 0; index < sensors.Count; index++)
                {
                    var sensor = sensors[index];
                    if (sensor.Type == "Temperature")
                    {
                        sensors[index] = sensor.Name switch
                        {
                            "Temperature" or "Composite Temperature" => sensor with { Value = smart?.Temperature },
                            "Warning Temperature" => sensor with { Value = smart?.TemperatureWarning },
                            "Critical Temperature" => sensor with { Value = smart?.TemperatureCritical },
                            _ => sensor
                        };
                    }
                }

                if (disk.Storage.TotalSize > 0)
                    sensors.Add(new(device.Id + "/physical-capacity", "Physical capacity", "GiB",
                        disk.Storage.TotalSize / (1024d * 1024 * 1024)) { SpanishName = "Capacidad física" });

                var health = smart?.DiskStatus switch
                {
                    DiskInfoToolkit.Enums.Interop.DiskStatus.Good => new DeviceFact("SMART health", "Good", "Salud SMART", "Buena"),
                    DiskInfoToolkit.Enums.Interop.DiskStatus.Caution => new DeviceFact("SMART health", "Caution", "Salud SMART", "Precaución"),
                    DiskInfoToolkit.Enums.Interop.DiskStatus.Bad => new DeviceFact("SMART health", "Bad", "Salud SMART", "Mala"),
                    _ => new DeviceFact("SMART health", null, "Salud SMART")
                };
                libreDisks.TryAdd(disk.Storage.DriveNumber, device with { Facts = [health] });
                continue;
            }

            devices.Add(device);
        }

        devices.AddRange(storage.Read(libreDisks, cancellationToken));
        devices.AddRange(network.Read(cancellationToken));
        return new(DateTimeOffset.Now, devices);
    }

    private static void ReadHardware(IHardware hardware, List<SensorReading> sensors,
        ref string? issue, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            hardware.Update();
            foreach (var sensor in hardware.Sensors)
            {
                var value = sensor.Value;
                sensors.Add(new(sensor.Identifier.ToString(), sensor.Name, sensor.SensorType.ToString(),
                    value is float number && float.IsFinite(number) ? number : null));
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            issue ??= exception.GetType().Name;
        }

        foreach (var child in hardware.SubHardware)
            ReadHardware(child, sensors, ref issue, cancellationToken);
    }

    public void Dispose()
    {
        try
        {
            if (opened)
                computer.Close();
        }
        finally
        {
            storage.Dispose();
        }
    }
}
