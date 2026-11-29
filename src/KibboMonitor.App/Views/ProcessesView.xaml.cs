using System.Windows;
using System.Windows.Controls;
using KibboMonitor.App.ViewModels;
using KibboMonitor.Hardware.Providers;

namespace KibboMonitor.App.Views;

public partial class ProcessesView : UserControl
{
    public static readonly DependencyProperty SpanishProperty = DependencyProperty.Register(nameof(Spanish),
        typeof(bool), typeof(ProcessesView), new PropertyMetadata(false, ApplyLanguage));

    private readonly ProcessesViewModel viewModel;
    private CancellationTokenSource? cancellation;
    private Task polling = Task.CompletedTask;
    private bool stopped;

    public ProcessesView()
    {
        InitializeComponent();
        viewModel = new ProcessesViewModel(ConfirmEnd);
        Surface.DataContext = viewModel;
        Loaded += (_, _) => Track(IsVisible);
        Unloaded += (_, _) => Track(false);
        IsVisibleChanged += (_, _) => Track(IsLoaded && IsVisible);
        SetHeaders();
    }

    public bool Spanish
    {
        get => (bool)GetValue(SpanishProperty);
        set => SetValue(SpanishProperty, value);
    }

    public Task StopAsync()
    {
        stopped = true;
        Track(false);
        return polling;
    }

    private static void ApplyLanguage(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is ProcessesView { IsInitialized: true } view && view.viewModel is not null)
            view.SetHeaders();
    }

    private void SetHeaders()
    {
        viewModel.Spanish = Spanish;
        NameColumn.Header = Spanish ? "Proceso" : "Process";
        RuntimeColumn.Header = Spanish ? "Tiempo activo" : "Uptime";
        OwnerColumn.Header = Spanish ? "Usuario" : "Owner";
        PathColumn.Header = Spanish ? "Ruta del ejecutable" : "Executable path";
    }

    private bool ConfirmEnd(ProcessReading process)
    {
        var message = Spanish
            ? $"¿Finalizar {process.Name} (PID {process.Id})? El trabajo sin guardar podría perderse."
            : $"End {process.Name} (PID {process.Id})? Unsaved work may be lost.";
        return MessageBox.Show(Window.GetWindow(this), message, Spanish ? "Finalizar proceso" : "End process",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private void Track(bool active)
    {
        if (active && !stopped)
        {
            if (cancellation is not null)
                return;
            cancellation = new();
            polling = RunAfterAsync(polling, cancellation.Token);
        }
        else if (cancellation is { } source)
        {
            cancellation = null;
            source.Cancel();
            _ = DisposeAfterAsync(polling, source);
        }
    }

    private async Task RunAfterAsync(Task pending, CancellationToken token)
    {
        await pending;
        if (!token.IsCancellationRequested)
            await viewModel.RunAsync(token);
    }

    private static async Task DisposeAfterAsync(Task pending, CancellationTokenSource source)
    {
        try { await pending; }
        finally { source.Dispose(); }
    }
}
