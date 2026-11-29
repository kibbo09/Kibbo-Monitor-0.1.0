using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using KibboMonitor.Core.Models;

namespace KibboMonitor.Hardware.Providers;

internal sealed class WindowsNetwork
{
    private Dictionary<string, CounterSample> previous = [];

    public IReadOnlyList<DeviceReading> Read(CancellationToken cancellationToken)
    {
        NetworkInterface[] adapters;
        try
        {
            adapters = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException)
        {
            previous.Clear();
            return [];
        }

        var devices = new List<DeviceReading>();
        var current = new Dictionary<string, CounterSample>();
        foreach (var adapter in adapters)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            var id = "nic:" + adapter.Id;
            bool active = adapter.OperationalStatus == OperationalStatus.Up;
            var sensors = new List<SensorReading>();
            var status = adapter.OperationalStatus;
            var facts = new List<DeviceFact>
            {
                new("Adapter", adapter.Description, "Adaptador"),
                new("Status", status.ToString(), "Estado", Translate(status)),
                new("IPv4 address", Addresses(adapter, AddressFamily.InterNetwork), "Dirección IPv4"),
                new("IPv6 address", Addresses(adapter, AddressFamily.InterNetworkV6), "Dirección IPv6")
            };

            double? download = null, upload = null;
            long? received = null, sent = null, speed = null;
            string? issue = null;
            try
            {
                var linkSpeed = adapter.Speed;
                if (active && linkSpeed > 0)
                    speed = linkSpeed;

                var stats = adapter.GetIPStatistics();
                var sample = new CounterSample(Stopwatch.GetTimestamp(), stats.BytesReceived, stats.BytesSent);
                if (sample.Received >= 0)
                    received = sample.Received;
                if (sample.Sent >= 0)
                    sent = sample.Sent;
                if (active)
                {
                    current.Add(id, sample);
                    if (previous.TryGetValue(id, out var last))
                    {
                        var seconds = Stopwatch.GetElapsedTime(last.Timestamp, sample.Timestamp).TotalSeconds;
                        download = Rate(last.Received, sample.Received, seconds);
                        upload = Rate(last.Sent, sample.Sent, seconds);
                    }
                }
            }
            catch (NetworkInformationException exception)
            {
                issue = exception.GetType().Name;
            }

            sensors.Add(new(id + "/download", "Download", "Throughput", download) { SpanishName = "Descarga" });
            sensors.Add(new(id + "/upload", "Upload", "Throughput", upload) { SpanishName = "Subida" });
            sensors.Add(new(id + "/received", "Bytes received", "DataBytes", received) { SpanishName = "Bytes recibidos" });
            sensors.Add(new(id + "/sent", "Bytes sent", "DataBytes", sent) { SpanishName = "Bytes enviados" });
            sensors.Add(new(id + "/link-speed", "Link speed", "LinkSpeed", speed) { SpanishName = "Velocidad del enlace" });
            devices.Add(new(id, adapter.Name, DeviceKind.Network, sensors, issue, facts));
        }

        previous = current;
        return devices.OrderByDescending(device => device.Primary?.Value.HasValue ?? false).ToArray();
    }

    private static double? Rate(long previous, long current, double seconds) =>
        previous >= 0 && current >= previous && seconds > 0 ? (current - previous) / seconds : null;

    private static string? Addresses(NetworkInterface adapter, AddressFamily family)
    {
        try
        {
            var addresses = adapter.GetIPProperties().UnicastAddresses
                .Where(entry => entry.Address.AddressFamily == family)
                .Select(entry => entry.Address.ToString())
                .Distinct().ToArray();
            return addresses.Length == 0 ? null : string.Join(", ", addresses);
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }

    private static string Translate(OperationalStatus status) => status switch
    {
        OperationalStatus.Up => "Conectado",
        OperationalStatus.Down => "Desconectado",
        OperationalStatus.Dormant => "En espera",
        OperationalStatus.Testing => "En prueba",
        OperationalStatus.NotPresent => "No presente",
        OperationalStatus.LowerLayerDown => "Capa inferior desconectada",
        _ => "Desconocido"
    };

    private readonly record struct CounterSample(long Timestamp, long Received, long Sent);
}
