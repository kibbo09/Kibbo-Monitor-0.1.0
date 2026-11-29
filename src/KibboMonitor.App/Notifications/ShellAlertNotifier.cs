using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using KibboMonitor.Core.Alerts;

namespace KibboMonitor.App.Notifications;

public sealed class ShellAlertNotifier(Window owner) : IDisposable
{
    private const uint Add = 0, Modify = 1, Delete = 2, SetVersion = 4;
    private const uint Icon = 0x02, Tip = 0x04, Info = 0x10, RealTime = 0x40, ShowTip = 0x80;
    private const uint NoSound = 0x10, RespectQuietTime = 0x80;
    private nint registeredWindow;

    public bool TryShow(string title, string detail, AlertSeverity severity)
    {
        var handle = new WindowInteropHelper(owner).Handle;
        if (handle == 0)
            return false;
        if (registeredWindow != handle && !Register(handle))
            return false;

        var data = Data(handle);
        data.Flags = Info | RealTime;
        data.Title = Limit(title, 63);
        data.Info = Limit(detail, 255);
        data.InfoFlags = NoSound | RespectQuietTime | (severity switch
        {
            AlertSeverity.Critical => 3u,
            AlertSeverity.Warning => 2u,
            _ => 1u
        });
        if (Shell_NotifyIconW(Modify, ref data))
            return true;

        // Explorer can restart and discard a previously registered icon.
        registeredWindow = 0;
        return Register(handle) && Shell_NotifyIconW(Modify, ref data);
    }

    public void Dispose()
    {
        if (registeredWindow != 0)
        {
            var data = Data(registeredWindow);
            _ = Shell_NotifyIconW(Delete, ref data);
            registeredWindow = 0;
        }
    }

    private bool Register(nint handle)
    {
        var data = Data(handle);
        data.Flags = Icon | Tip | ShowTip;
        data.Icon = LoadIconW(0, 32512); // IDI_APPLICATION is a shared system icon.
        data.Tip = "Kibbo Monitor";
        if (data.Icon == 0 || !Shell_NotifyIconW(Add, ref data))
            return false;

        registeredWindow = handle;
        data.Version = 4;
        _ = Shell_NotifyIconW(SetVersion, ref data);
        return true;
    }

    private static NotifyIconData Data(nint handle) => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyIconData>(),
        Window = handle,
        Id = 1,
        Tip = "", Info = "", Title = ""
    };

    private static string Limit(string value, int length)
    {
        if (value.Length <= length)
            return value;
        var end = char.IsHighSurrogate(value[length - 1]) ? length - 1 : length;
        return value[..end];
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public nint Window;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint message, ref NotifyIconData data);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint LoadIconW(nint instance, nint icon);
}
