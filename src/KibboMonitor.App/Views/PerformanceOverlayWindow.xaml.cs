using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using KibboMonitor.App.ViewModels;

namespace KibboMonitor.App.Views;

public partial class PerformanceOverlayWindow : Window
{
    private const int ExStyle = -20;
    private const int Transparent = 0x20;
    private const int ToolWindow = 0x80;
    private const int Layered = 0x00080000;
    private const int NoActivate = 0x08000000;
    private const uint NoSize = 0x0001;
    private const uint NoZOrder = 0x0004;
    private const uint NoActivatePosition = 0x0010;
    private const int SettingChange = 0x001A;
    private const int DisplayChange = 0x007E;
    private HwndSource? source;
    private bool placementScheduled;

    public PerformanceOverlayWindow()
    {
        InitializeComponent();
        SizeChanged += (_, _) => RequestPlacement();
        DpiChanged += (_, _) => RequestPlacement();
    }

    internal bool Ready { get; private set; }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        source = (HwndSource?)PresentationSource.FromVisual(this);
        if (source is null)
            return;

        var handle = source.Handle;
        var styles = GetWindowLongPtr(handle, ExStyle);
        const int required = Transparent | NoActivate | ToolWindow;
        // WPF owns the layered window and per-pixel rendering through AllowsTransparency.
        SetWindowLongPtr(handle, ExStyle, styles | required);
        Ready = (GetWindowLongPtr(handle, ExStyle) & (Layered | required)) == (Layered | required);
        source.AddHook(WindowMessage);
        RequestPlacement();
    }

    protected override void OnClosed(EventArgs e)
    {
        source?.RemoveHook(WindowMessage);
        source = null;
        base.OnClosed(e);
    }

    internal void RequestPlacement()
    {
        if (source is null || placementScheduled)
            return;
        placementScheduled = true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Place));
    }

    private nint WindowMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == DisplayChange || (message == SettingChange && wParam == 47)) // SPI_SETWORKAREA
        {
            if (DataContext is PerformanceOverlayViewModel model)
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(model.RefreshDisplays));
            RequestPlacement();
        }
        return 0;
    }

    private void Place()
    {
        placementScheduled = false;
        if (source is null || DataContext is not PerformanceOverlayViewModel model)
            return;
        var handle = source.Handle;
        if (!GetWindowRect(handle, out var window))
            return;

        var displays = OverlayDisplays.Read();
        var display = displays.FirstOrDefault(candidate => candidate.Id == model.MonitorId)
            ?? displays.FirstOrDefault(candidate => candidate.Primary)
            ?? displays.FirstOrDefault();
        if (display is null)
            return;

        var margin = (int)Math.Round(14 * Math.Max(96u, GetDpiForWindow(handle)) / 96d);
        var work = display.WorkArea;
        var right = model.Position is OverlayCorner.UpperRight or OverlayCorner.LowerRight;
        var bottom = model.Position is OverlayCorner.LowerLeft or OverlayCorner.LowerRight;
        var left = Math.Clamp(right ? work.Right - window.Width - margin : work.Left + margin,
            work.Left, Math.Max(work.Left, work.Right - window.Width));
        var top = Math.Clamp(bottom ? work.Bottom - window.Height - margin : work.Top + margin,
            work.Top, Math.Max(work.Top, work.Bottom - window.Height));
        if (left != window.Left || top != window.Top)
            SetWindowPos(handle, 0, left, top, 0, 0, NoSize | NoZOrder | NoActivatePosition);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", ExactSpelling = true)]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", ExactSpelling = true)]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out OverlayBounds bounds);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);
}
