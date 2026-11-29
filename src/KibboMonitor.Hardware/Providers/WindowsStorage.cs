using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using KibboMonitor.Core.Models;
using Microsoft.Win32.SafeHandles;

namespace KibboMonitor.Hardware.Providers;

internal sealed class WindowsStorage : IDisposable
{
    private const double BytesPerGibibyte = 1024d * 1024 * 1024;
    private const uint QueryStorageProperty = 0x002D1400;
    private const uint GetDriveGeometry = 0x000700A0;
    private const uint PredictStorageFailure = 0x002D1100;
    private const string DevicePrefix = "PhysicalDrive";
    private readonly PhysicalDiskCounters counters = new();
    private IReadOnlyDictionary<int, DiskDetails> disks = new Dictionary<int, DiskDetails>();
    private long? lastInventory;

    public IReadOnlyList<DeviceReading> Read(IReadOnlyDictionary<int, DeviceReading> libreDisks,
        CancellationToken cancellationToken)
    {
        var now = Stopwatch.GetTimestamp();
        if (lastInventory is not long last || Stopwatch.GetElapsedTime(last, now) >= TimeSpan.FromSeconds(30))
        {
            disks = Inventory(cancellationToken);
            lastInventory = now;
        }

        var (reads, writes) = counters.Sample();
        var devices = new List<DeviceReading>();
        foreach (var number in disks.Keys.Union(libreDisks.Keys).Order())
        {
            cancellationToken.ThrowIfCancellationRequested();
            disks.TryGetValue(number, out var disk);
            libreDisks.TryGetValue(number, out var libre);
            var id = "physical-disk:" + number.ToString(CultureInfo.InvariantCulture);
            var sensors = libre?.Sensors.ToList() ?? [];
            var read = reads.TryGetValue(number, out var readValue) ? readValue : FindSensor(libre, "Read Rate");
            var write = writes.TryGetValue(number, out var writeValue) ? writeValue : FindSensor(libre, "Write Rate");
            var capacity = disk?.Bytes / BytesPerGibibyte
                ?? sensors.FirstOrDefault(sensor => sensor.Id.EndsWith("/physical-capacity", StringComparison.Ordinal))?.Value;
            sensors.RemoveAll(sensor => (sensor.Type == "Throughput" && sensor.Name is "Read Rate" or "Write Rate")
                || sensor.Id.EndsWith("/physical-capacity", StringComparison.Ordinal));
            sensors.Add(new(id + "/total", "Physical capacity", "GiB", capacity)
                { SpanishName = "Capacidad física" });
            sensors.Add(new(id + "/read", "Read rate", "Throughput", read) { SpanishName = "Lectura" });
            sensors.Add(new(id + "/write", "Write rate", "Throughput", write) { SpanishName = "Escritura" });
            if (!sensors.Any(sensor => sensor.Type == "Temperature" && sensor.Name is "Temperature" or "Composite Temperature"
                && sensor.Value.HasValue))
            {
                sensors.RemoveAll(sensor => sensor.Type == "Temperature" &&
                    sensor.Name is "Temperature" or "Composite Temperature");
                sensors.Add(new(id + "/temperature", "Temperature", "Temperature", disk?.Celsius)
                    { SpanishName = "Temperatura" });
            }

            var type = disk?.Media ?? LibreMedia(libre?.Id);
            var health = disk?.PredictsFailure switch
            {
                true => new DeviceFact("SMART prediction", "Drive reports a failure prediction", "Predicción SMART",
                    "La unidad informa una predicción de falla"),
                false => new DeviceFact("SMART prediction", "No failure predicted by the drive", "Predicción SMART",
                    "La unidad no predice una falla"),
                _ => new DeviceFact("SMART prediction", null, "Predicción SMART")
            };
            var facts = libre?.Facts?.ToList() ?? [];
            if (libre is null)
                facts.Add(new("SMART health", null, "Salud SMART"));
            if (disk?.NvmeHealth is { } nvme)
            {
                facts.Add(nvme.Warnings == 0
                    ? new("NVMe SMART warnings", "None reported", "Alertas SMART NVMe", "Ninguna informada")
                    : new("NVMe SMART warnings", $"0x{nvme.Warnings:X2}", "Alertas SMART NVMe"));
                sensors.Add(new(id + "/spare", "Available spare", "Level", nvme.Spare)
                    { SpanishName = "Reserva disponible" });
                sensors.Add(new(id + "/wear", "Estimated life used", "Level", nvme.Used)
                    { SpanishName = "Vida útil estimada consumida" });
            }
            facts.Add(new("Disk number", number.ToString(CultureInfo.InvariantCulture), "Número de disco"));
            facts.Add(new("Media type", type, "Tipo de unidad"));
            facts.Add(new("Bus", disk?.Bus, "Bus"));
            facts.Add(health);
            devices.Add(new(id, disk?.Model ?? libre?.Name ?? $"PhysicalDrive{number}", DeviceKind.Storage,
                sensors, libre?.Issue ?? disk?.Issue, facts));
        }

        foreach (var drive in DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = "volume:" + drive.Name;
            try
            {
                if (!drive.IsReady)
                    continue;
                var total = drive.TotalSize;
                // TotalFreeSpace describes the volume. AvailableFreeSpace may be reduced by a user's quota.
                var free = drive.TotalFreeSpace;
                var facts = new DeviceFact[]
                {
                    new("Volume label", BlankAsNull(drive.VolumeLabel), "Etiqueta del volumen"),
                    new("File system", drive.DriveFormat, "Sistema de archivos")
                };
                devices.Add(new(id, drive.Name, DeviceKind.Storage,
                [
                    new(id + "/total", "Volume capacity", "GiB", total / BytesPerGibibyte)
                        { SpanishName = "Capacidad del volumen" },
                    new(id + "/free", "Free volume space", "GiB", free / BytesPerGibibyte)
                        { SpanishName = "Espacio libre del volumen" },
                    new(id + "/available", "Available to current user", "GiB", drive.AvailableFreeSpace / BytesPerGibibyte)
                        { SpanishName = "Disponible para el usuario" },
                    new(id + "/used", "Volume usage", "Load", total > 0 && free <= total ? (total - free) * 100d / total : null)
                        { SpanishName = "Uso del volumen" }
                ], Facts: facts));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                devices.Add(new(id, drive.Name, DeviceKind.Storage, [], exception.GetType().Name));
            }
        }
        return devices;
    }

    private static double? FindSensor(DeviceReading? disk, string name) => disk?.Sensors
        .FirstOrDefault(sensor => sensor.Type == "Throughput" && sensor.Name == name)?.Value;

    private static string? LibreMedia(string? id) => id?.Split('/', StringSplitOptions.RemoveEmptyEntries)
        .FirstOrDefault() switch
    {
        "nvme" => "NVMe",
        "ssd" => "SSD",
        _ => null // The provider puts unclassified devices in its HDD group.
    };

    private static IReadOnlyDictionary<int, DiskDetails> Inventory(CancellationToken cancellationToken)
    {
        var disks = new Dictionary<int, DiskDetails>();
        for (var size = 32_768; size <= 262_144; size *= 2)
        {
            var buffer = new char[size];
            var length = QueryDosDevice(null, buffer, (uint)buffer.Length);
            if (length == 0)
            {
                if (Marshal.GetLastWin32Error() == 122) // ERROR_INSUFFICIENT_BUFFER
                    continue;
                break;
            }

            foreach (var name in new string(buffer, 0, (int)length).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (name.StartsWith(DevicePrefix, StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(name.AsSpan(DevicePrefix.Length), NumberStyles.None,
                        CultureInfo.InvariantCulture, out var number))
                    disks.TryAdd(number, Inspect(name));
            }
            break;
        }
        return disks;
    }

    private static DiskDetails Inspect(string name)
    {
        // The handle requests metadata access only. No volume, disk, or controller settings are written.
        using var disk = CreateFile(@"\\.\" + name, 0, FileShare.ReadWrite | FileShare.Delete, 0,
            FileMode.Open, 0, 0);
        if (disk.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            return new(null, null, null, null, null, null, null,
                error == 5 ? "Access denied / Acceso denegado" : "Windows error " + error.ToString(CultureInfo.InvariantCulture));
        }

        var descriptor = new byte[4096];
        var standardQuery = new byte[12]; // StorageDeviceProperty = 0, PropertyStandardQuery = 0.
        string? model = null, bus = null;
        if (Control(disk, QueryStorageProperty, standardQuery, (uint)standardQuery.Length,
            descriptor, (uint)descriptor.Length, out var returned, 0) && returned >= 36)
        {
            model = ReadAscii(descriptor, (int)returned, 16);
            bus = BusName(BinaryPrimitives.ReadUInt32LittleEndian(descriptor.AsSpan(28)));
        }

        string? media = bus == "NVMe" ? bus : null;
        // A negative seek-penalty result alone doesn't identify virtual, translated, or remote storage as SSD.
        if (media is null && bus is "ATA" or "SATA" or "SAS" or "SCSI")
        {
            standardQuery[0] = 7; // StorageDeviceSeekPenaltyProperty
            var seekInfo = new byte[12];
            if (Control(disk, QueryStorageProperty, standardQuery, (uint)standardQuery.Length,
                seekInfo, (uint)seekInfo.Length, out returned, 0) && returned >= 9)
                media = seekInfo[8] == 0 ? "SSD" : "HDD";
        }

        long? bytes = null;
        var geometry = new byte[1024];
        if (Control(disk, GetDriveGeometry, null, 0, geometry, (uint)geometry.Length, out returned, 0) &&
            returned >= 32)
        {
            var length = BinaryPrimitives.ReadInt64LittleEndian(geometry.AsSpan(24));
            if (length > 0)
                bytes = length;
        }

        bool? predictsFailure = null;
        var prediction = new byte[516];
        if (Control(disk, PredictStorageFailure, null, 0, prediction, (uint)prediction.Length,
            out returned, 0) && returned == prediction.Length)
            predictsFailure = BinaryPrimitives.ReadUInt32LittleEndian(prediction) != 0;

        var nvme = bus == "NVMe" ? ReadNvmeHealth(disk) : null;
        var celsius = Temperature(disk, standardQuery) ?? nvme?.Celsius;
        return new(model, bus, media, bytes, celsius, predictsFailure, nvme, null);
    }

    private static NvmeHealth? ReadNvmeHealth(SafeFileHandle disk)
    {
        const int descriptorHeader = 8;
        const int protocolSize = 40;
        const int logSize = 512;
        var input = new byte[descriptorHeader + protocolSize + logSize];
        input[0] = 50; // StorageDeviceProtocolSpecificProperty
        input[descriptorHeader] = 3; // ProtocolTypeNvme
        input[descriptorHeader + 4] = 2; // NVMeDataTypeLogPage
        input[descriptorHeader + 8] = 2; // NVME_LOG_PAGE_HEALTH_INFO
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(descriptorHeader + 16), protocolSize);
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(descriptorHeader + 20), logSize);

        var output = new byte[input.Length];
        if (!Control(disk, QueryStorageProperty, input, (uint)input.Length, output, (uint)output.Length,
                out var returned, 0) || returned < input.Length)
            return null;

        var protocol = output.AsSpan(descriptorHeader);
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(protocol[16..]);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(protocol[20..]);
        if (offset < protocolSize || offset > returned - descriptorHeader || length < logSize ||
            length > returned - descriptorHeader - offset)
            return null;

        var log = protocol[(int)offset..];
        var kelvins = BinaryPrimitives.ReadUInt16LittleEndian(log[1..]);
        double? celsius = kelvins is 0 or ushort.MaxValue ? null : kelvins - 273.15;
        return new(log[0], log[3] <= 100 ? log[3] : null, log[5], celsius);
    }

    private static short? Temperature(SafeFileHandle disk, byte[] standardQuery)
    {
        const int descriptorHeader = 24;
        const int infoSize = 16;
        standardQuery[0] = 52; // StorageDeviceTemperatureProperty
        var descriptor = new byte[descriptorHeader + 32 * infoSize];
        if (!Control(disk, QueryStorageProperty, standardQuery, (uint)standardQuery.Length,
                descriptor, (uint)descriptor.Length, out var returned, 0) || returned < descriptorHeader + infoSize)
            return null;

        var count = BinaryPrimitives.ReadUInt16LittleEndian(descriptor.AsSpan(12));
        if (count > (returned - descriptorHeader) / infoSize)
            return null;
        for (var index = 0; index < count; index++)
        {
            var data = descriptor.AsSpan(descriptorHeader + index * infoSize, infoSize);
            if (BinaryPrimitives.ReadUInt16LittleEndian(data) != 0)
                continue;
            var temperature = BinaryPrimitives.ReadInt16LittleEndian(data[2..]);
            return temperature != short.MinValue ? temperature : null;
        }
        return null;
    }

    private static string? ReadAscii(byte[] descriptor, int length, int offsetField)
    {
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(descriptor.AsSpan(offsetField));
        if (offset < 36 || offset >= length)
            return null;
        var data = descriptor.AsSpan((int)offset, length - (int)offset);
        var end = data.IndexOf((byte)0);
        return end <= 0 ? null : BlankAsNull(Encoding.ASCII.GetString(data[..end]));
    }

    private static string? BlankAsNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? BusName(uint bus) => bus switch
    {
        1 => "SCSI", 2 => "ATAPI", 3 => "ATA", 4 => "IEEE 1394", 5 => "SSA", 6 => "Fibre Channel",
        7 => "USB", 8 => "RAID", 9 => "iSCSI", 10 => "SAS", 11 => "SATA", 12 => "SD", 13 => "MMC",
        14 => "Virtual", 15 => "File-backed virtual", 16 => "Storage Spaces", 17 => "NVMe", 18 => "SCM",
        19 => "UFS", _ => null
    };

    public void Dispose() => counters.Dispose();

    private sealed record DiskDetails(string? Model, string? Bus, string? Media, long? Bytes, double? Celsius,
        bool? PredictsFailure, NvmeHealth? NvmeHealth, string? Issue);

    private sealed record NvmeHealth(byte Warnings, byte? Spare, byte Used, double? Celsius);

    [DllImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", CharSet = CharSet.Unicode, ExactSpelling = true,
        SetLastError = true)]
    private static extern uint QueryDosDevice(string? device, [Out] char[] path, uint length);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true,
        SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, nint security,
        FileMode mode, uint attributes, nint template);

    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Control(SafeFileHandle handle, uint controlCode, byte[]? input, uint inputLength,
        [Out] byte[] output, uint outputLength, out uint returned, nint overlapped);
}
