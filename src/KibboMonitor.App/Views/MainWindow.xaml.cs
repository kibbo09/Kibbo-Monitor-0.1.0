using System.ComponentModel;
using System.IO;
using System.Windows;
using KibboMonitor.App.Notifications;
using KibboMonitor.App.ViewModels;
using KibboMonitor.Core.Platform;
using KibboMonitor.Diagnostics;
using KibboMonitor.Hardware.Gaming;
using KibboMonitor.Hardware.Monitoring;
using KibboMonitor.Infrastructure.Alerts;
using KibboMonitor.Infrastructure.Gaming;
using KibboMonitor.Infrastructure.History;

namespace KibboMonitor.App.Views;

public partial class MainWindow : Window
{
    private readonly CancellationTokenSource stop = new();
    private readonly Task monitoring;
    private readonly MainViewModel viewModel;
    private bool stopping;
    private bool closing;

    public MainWindow()
    {
        InitializeComponent();
        var dataFolder = AppDataDirectory.Resolve();
        var store = new SqliteHistoryStore(Path.Combine(dataFolder, "history.db"));
        var history = new HistoryViewModel(store, stop.Token);
        var gaming = new GamingViewModel(new GameDetector(),
            new GamingSessionStore(Path.Combine(dataFolder, "gaming-sessions.json")), stop.Token);
        var overlay = new PerformanceOverlayViewModel(Path.Combine(dataFolder, "overlay.json"));
        var diagnostics = new DiagnosticsViewModel(new WindowsDiagnosticsReader(), stop.Token);
        var alerts = new AlertsViewModel(new JsonAlertStore(Path.Combine(dataFolder, "alerts.json")),
            new ShellAlertNotifier(this), stop.Token);
        viewModel = new MainViewModel(new LibreMonitor(), Dispatcher, store, history, gaming, overlay,
            diagnostics, alerts, stop.Token);
        DataContext = viewModel;
        monitoring = viewModel.RunAsync(stop.Token);
        gaming.Start();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void MaximizeRestore_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
            SystemCommands.RestoreWindow(this);
        else
            SystemCommands.MaximizeWindow(this);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (closing)
            return;

        e.Cancel = true;
        if (stopping)
            return;
        stopping = true;
        IsEnabled = false;
        await System.Windows.Threading.Dispatcher.Yield();
        await stop.CancelAsync();
        try { await Task.WhenAll(monitoring, ProcessesPane.StopAsync(), viewModel.StopServicesAsync()); }
        catch (Exception exception) { System.Diagnostics.Trace.TraceError(exception.ToString()); }
        finally
        {
            stop.Dispose();
            closing = true;
            Close();
        }
    }
}
