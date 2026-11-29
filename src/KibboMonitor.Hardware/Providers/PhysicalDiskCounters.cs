using System.Globalization;
using System.Runtime.InteropServices;

namespace KibboMonitor.Hardware.Providers;

internal sealed class PhysicalDiskCounters : IDisposable
{
    private const uint MoreData = 0x800007D2;
    private const uint FormatDouble = 0x00000200;
    private const uint NoScale = 0x00001000;
    private nint query;
    private nint read;
    private nint write;
    private bool initialized;

    public (IReadOnlyDictionary<int, double> Read, IReadOnlyDictionary<int, double> Write) Sample()
    {
        if (!initialized)
        {
            initialized = true;
            if (PdhOpenQuery(null, 0, out query) == 0)
            {
                if (PdhAddEnglishCounter(query, @"\PhysicalDisk(*)\Disk Read Bytes/sec", 0, out read) != 0)
                    read = 0;
                if (PdhAddEnglishCounter(query, @"\PhysicalDisk(*)\Disk Write Bytes/sec", 0, out write) != 0)
                    write = 0;
            }
            else
            {
                query = 0;
            }
        }

        if (query != 0 && PdhCollectQueryData(query) == 0)
            return (ReadValues(read), ReadValues(write));
        return (new Dictionary<int, double>(), new Dictionary<int, double>());
    }

    private static Dictionary<int, double> ReadValues(nint counter)
    {
        var values = new Dictionary<int, double>();
        if (counter == 0)
            return values;

        uint bytes = 0;
        if (PdhGetFormattedCounterArray(counter, FormatDouble | NoScale, ref bytes, out _, 0) != MoreData ||
            bytes is 0 or > 16_777_216)
            return values;

        var buffer = Marshal.AllocHGlobal((int)bytes);
        try
        {
            if (PdhGetFormattedCounterArray(counter, FormatDouble | NoScale, ref bytes, out var count, buffer) != 0)
                return values;

            var size = Marshal.SizeOf<CounterItem>();
            if (count > bytes / size)
                return values;
            for (var index = 0; index < count; index++)
            {
                var item = Marshal.PtrToStructure<CounterItem>(buffer + index * size);
                var name = Marshal.PtrToStringUni(item.Name);
                // Instances start with the Windows physical disk number, followed by any volume names.
                var number = name.AsSpan();
                var separator = number.IndexOf(' ');
                if (separator >= 0)
                    number = number[..separator];
                if (item.Status is 0 or 1 && double.IsFinite(item.Value) && item.Value >= 0 &&
                    int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var disk))
                    values.TryAdd(disk, item.Value);
            }
            return values;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose()
    {
        if (query != 0)
        {
            PdhCloseQuery(query);
            query = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public nint Name;
        public uint Status;
        public double Value;
    }

    [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhOpenQuery(string? source, nuint data, out nint query);

    [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhAddEnglishCounter(nint query, string path, nuint data, out nint counter);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCollectQueryData(nint query);

    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW", ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterArray(nint counter, uint format, ref uint size, out uint count,
        nint buffer);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCloseQuery(nint query);
}
