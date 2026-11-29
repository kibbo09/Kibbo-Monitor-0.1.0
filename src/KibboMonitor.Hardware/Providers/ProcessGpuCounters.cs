using System.Globalization;
using System.Runtime.InteropServices;

namespace KibboMonitor.Hardware.Providers;

/// <summary>Samples WDDM's GPU Engine counters and reports the busiest engine for each PID.</summary>
internal sealed class ProcessGpuCounters : IDisposable
{
    private const uint MoreData = 0x800007D2;
    private const uint FormatDouble = 0x00000200;
    private readonly IntPtr query;
    private readonly IntPtr counter;

    public ProcessGpuCounters()
    {
        if (PdhOpenQuery(null, UIntPtr.Zero, out query) != 0)
            query = IntPtr.Zero;
        else if (PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", UIntPtr.Zero, out counter) != 0)
            counter = IntPtr.Zero;
    }

    public IReadOnlyDictionary<int, double> Read()
    {
        var usage = new Dictionary<int, double>();
        if (query == IntPtr.Zero || counter == IntPtr.Zero || PdhCollectQueryData(query) != 0)
            return usage;

        uint size = 0;
        if (PdhGetFormattedCounterArray(counter, FormatDouble, ref size, out _, IntPtr.Zero) != MoreData
            || size == 0 || size > 16 * 1024 * 1024)
            return usage;

        var buffer = Marshal.AllocHGlobal(checked((int)size));
        try
        {
            if (PdhGetFormattedCounterArray(counter, FormatDouble, ref size, out var count, buffer) != 0)
                return usage;
            int stride = Marshal.SizeOf<CounterItem>();
            if (count > size / stride)
                return usage;

            for (int index = 0; index < count; index++)
            {
                var item = Marshal.PtrToStructure<CounterItem>(IntPtr.Add(buffer, index * stride));
                if (item.Status > 1 || !double.IsFinite(item.Value)
                    || !TryGetPid(Marshal.PtrToStringUni(item.Name), out var pid))
                    continue;

                var percent = Math.Clamp(item.Value, 0, 100);
                if (!usage.TryGetValue(pid, out var previous) || percent > previous)
                    usage[pid] = percent;
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }

        return usage;
    }

    private static bool TryGetPid(string? instance, out int pid)
    {
        pid = 0;
        if (instance is null || !instance.StartsWith("pid_", StringComparison.OrdinalIgnoreCase))
            return false;

        int end = instance.IndexOf('_', 4);
        return end > 4 && int.TryParse(instance.AsSpan(4, end - 4), NumberStyles.None,
            CultureInfo.InvariantCulture, out pid);
    }

    public void Dispose()
    {
        if (query != IntPtr.Zero)
            PdhCloseQuery(query);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public IntPtr Name;
        public uint Status;
        public double Value;
    }

    [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhOpenQuery(string? source, UIntPtr data, out IntPtr query);

    [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhAddEnglishCounter(IntPtr query, string path, UIntPtr data, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW", ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format,
        ref uint size, out uint count, IntPtr buffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}
