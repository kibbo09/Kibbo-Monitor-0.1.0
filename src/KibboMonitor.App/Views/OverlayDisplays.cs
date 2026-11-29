using System.Runtime.InteropServices;

namespace KibboMonitor.App.Views;

internal static class OverlayDisplays
{
    internal static IReadOnlyList<OverlayDisplay> Read()
    {
        var displays = new List<OverlayDisplay>();
        EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            var information = new MonitorInformation { Size = Marshal.SizeOf<MonitorInformation>() };
            if (GetMonitorInfo(handle, ref information) && !string.IsNullOrWhiteSpace(information.Device))
            {
                displays.Add(new(information.Device, (information.Flags & 1) != 0,
                    information.WorkArea, information.Bounds));
            }
            return true;
        }, 0);
        return displays;
    }

    private delegate bool MonitorCallback(nint monitor, nint deviceContext, nint bounds, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint deviceContext, nint clip, MonitorCallback callback, nint parameter);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInformation information);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInformation
    {
        public int Size;
        public OverlayBounds Bounds;
        public OverlayBounds WorkArea;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string? Device;
    }
}

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct OverlayBounds(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

internal sealed record OverlayDisplay(string Id, bool Primary, OverlayBounds WorkArea, OverlayBounds Bounds);
