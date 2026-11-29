using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KibboMonitor.App.Themes;
using KibboMonitor.Core.Interfaces;
using KibboMonitor.Core.Models;
using KibboMonitor.Hardware.Providers;

namespace KibboMonitor.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IHardwareMonitor monitor;
    private readonly Dispatcher dispatcher;
    private readonly IHistoryRecorder recorder;
    private readonly CancellationToken lifetime;
    private readonly Dictionary<string, DeviceCard> cards = [];
    private Snapshot? latest;
    private string? failure;
    private int delay = 2;
    private LatencyResult? latency;
    private string? measuredDestination;
    private GameHardwareReading? overlayHardware;

    [ObservableProperty] private Section? selectedSection;
    [ObservableProperty] private bool spanish;
    [ObservableProperty] private bool light;
    [ObservableProperty] private bool fahrenheit;
    [ObservableProperty] private string status = "";
    [ObservableProperty] private bool historyRecordingFailed;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MeasureLatencyCommand))]
    private string pingDestination = "";
    [ObservableProperty] private bool latencyPending;

    public MainViewModel(IHardwareMonitor monitor, Dispatcher dispatcher, IHistoryRecorder recorder,
        HistoryViewModel history, GamingViewModel gaming, PerformanceOverlayViewModel overlay,
        DiagnosticsViewModel diagnostics, AlertsViewModel alerts, CancellationToken lifetime)
    {
        this.monitor = monitor;
        this.dispatcher = dispatcher;
        this.recorder = recorder;
        this.lifetime = lifetime;
        History = history;
        Gaming = gaming;
        Overlay = overlay;
        Diagnostics = diagnostics;
        Alerts = alerts;
        Gaming.PropertyChanged += OnGamingChanged;
        Alerts.PropertyChanged += OnAlertsChanged;
        Diagnostics.AcceptAlerts(Alerts.ActiveAlerts);
        RebuildSections();
        ShowLatest();
        UpdateSystemReadouts();
    }

    public ObservableCollection<Section> Sections { get; } = [];
    public ObservableCollection<DeviceCard> Devices { get; } = [];
    public IReadOnlyList<TelemetryReadout> SystemReadouts { get; } =
        [new TelemetryReadout(), new TelemetryReadout(), new TelemetryReadout()];
    public HistoryViewModel History { get; }
    public GamingViewModel Gaming { get; }
    public PerformanceOverlayViewModel Overlay { get; }
    public DiagnosticsViewModel Diagnostics { get; }
    public AlertsViewModel Alerts { get; }
    public int[] Intervals { get; } = [1, 2, 5, 10];
    public int Interval { get => Volatile.Read(ref delay); set => Volatile.Write(ref delay, value); }

    public string Title => SelectedSection?.Name ?? "";
    public string Subtitle => SelectedSection?.Key switch
    {
        "overview" => Spanish ? "Actividad del equipo en tiempo real" : "Live activity across your system",
        "settings" => Spanish ? "Preferencias de monitoreo y presentación" : "Monitoring and display preferences",
        "about" => Spanish ? "Monitoreo local para Windows" : "Local hardware monitoring for Windows",
        "processes" => Spanish ? "Procesos activos de Windows" : "Running Windows processes",
        "history" => Spanish ? "Lecturas guardadas en este equipo" : "Readings stored on this computer",
        "gaming" => Spanish ? "Juegos detectados y rendimiento de la sesión" : "Detected games and session performance",
        "diagnostics" => Spanish ? "Eventos de Windows e indicios del sistema" : "Windows events and system findings",
        "alerts" => Spanish ? "Reglas de monitoreo e historial de avisos" : "Monitoring rules and alert history",
        _ => Spanish ? "Lecturas disponibles por dispositivo" : "Available readings by device"
    };
    public bool IsSettings => SelectedSection?.Key == "settings";
    public bool IsAbout => SelectedSection?.Key == "about";
    public bool IsHistory => SelectedSection?.Key == "history";
    public bool IsProcesses => SelectedSection?.Key == "processes";
    public bool IsNetwork => SelectedSection?.Key == "network";
    public bool IsGaming => SelectedSection?.Key == "gaming";
    public bool IsOverview => SelectedSection?.Key == "overview";
    public bool IsDiagnostics => SelectedSection?.Key == "diagnostics";
    public bool IsAlerts => SelectedSection?.Key == "alerts";
    public bool IsStandardPage => HasDevices || IsSettings || IsAbout;
    public bool HasDevices => SelectedSection?.Key is "overview" or "cpu" or "gpu" or "memory" or "storage" or "network";

    public string RecordingWarning => HistoryRecordingFailed
        ? (Spanish ? "El historial no pudo guardar lecturas. Se volverá a intentar." : "History could not save readings. Retrying.")
        : "";
    public string LatencyTitle => Spanish ? "Latencia ICMP" : "ICMP latency";
    public string DestinationLabel => Spanish ? "Destino (IP o nombre de host)" : "Destination (IP or hostname)";
    public string PingButtonLabel => Spanish ? "Medir latencia" : "Measure latency";
    public string LatencyStatusText
    {
        get
        {
            if (LatencyPending)
                return Spanish ? "Midiendo…" : "Measuring…";
            if (latency is not { } result)
                return "";

            var message = result.Status switch
            {
                LatencyStatus.Success => $"{result.Milliseconds:0.##} ms",
                LatencyStatus.InvalidDestination => Spanish ? "Destino inválido" : "Invalid destination",
                LatencyStatus.TimedOut => Spanish ? "Tiempo de espera agotado" : "Request timed out",
                LatencyStatus.Unreachable => Spanish ? "Destino inaccesible" : "Destination unreachable",
                _ => Spanish ? "Latencia no disponible" : "Latency unavailable"
            };
            return $"{measuredDestination} · {message}";
        }
    }

    public string LanguageLabel => Spanish ? "Cambiar a inglés" : "Switch to Spanish";
    public string MinimizeLabel => Spanish ? "Minimizar" : "Minimize";
    public string ResizeLabel => Spanish ? "Maximizar o restaurar" : "Maximize or restore";
    public string CloseLabel => Spanish ? "Cerrar ventana" : "Close window";
    public string ThemeLabel => Spanish ? "Cambiar tema" : "Switch theme";
    public string UnitLabel => Fahrenheit ? "°F → °C" : "°C → °F";
    public string IntervalLabel => Spanish ? "Intervalo de muestreo (s)" : "Sampling interval (s)";
    public string OverlayTitle => Spanish ? "Overlay de rendimiento" : "Performance overlay";
    public string AboutText => Spanish
        ? "Versión 0.1.0 · Kibbo · Licencia MIT\nLecturas de hardware mediante LibreHardwareMonitor."
        : "Version 0.1.0 · Kibbo · MIT License\nHardware readings powered by LibreHardwareMonitor.";

    public Task RunAsync(CancellationToken stop) => Task.Run(async () =>
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                Snapshot? sample = null;
                string? issue = null;
                try { sample = monitor.Read(stop); }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    issue = e.GetType().Name;
                }

                await dispatcher.InvokeAsync(() =>
                {
                    latest = sample;
                    failure = issue;
                    ShowLatest();
                    if (sample is not null)
                        Gaming.AcceptSnapshot(sample);
                    Diagnostics.AcceptSnapshot(sample);
                    Alerts.AcceptSnapshot(sample);
                    overlayHardware = sample is null ? null : GameHardwareReading.FromSnapshot(sample);
                    UpdateSystemReadouts();
                    RefreshOverlay();
                }, DispatcherPriority.Background, stop);

                if (sample is not null)
                {
                    var recordingFailed = false;
                    try { await recorder.RecordAsync(sample, stop); }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        System.Diagnostics.Trace.TraceWarning("History recording failed: {0}", e.GetType().Name);
                        recordingFailed = true;
                    }
                    await dispatcher.InvokeAsync(() => HistoryRecordingFailed = recordingFailed,
                        DispatcherPriority.Background, stop);
                }

                var remaining = TimeSpan.FromSeconds(Interval)
                    - System.Diagnostics.Stopwatch.GetElapsedTime(started);
                if (remaining > TimeSpan.Zero)
                    await Task.Delay(remaining, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { monitor.Dispose(); }
    });

    partial void OnSelectedSectionChanged(Section? value)
    {
        foreach (var property in new[] { nameof(Title), nameof(Subtitle), nameof(IsSettings),
            nameof(IsAbout), nameof(HasDevices), nameof(IsHistory), nameof(IsProcesses),
            nameof(IsNetwork), nameof(IsGaming), nameof(IsOverview), nameof(IsDiagnostics), nameof(IsAlerts), nameof(IsStandardPage) })
            OnPropertyChanged(property);
        if (IsHistory)
            History.Activate(Spanish, Fahrenheit);
        else
            History.Deactivate();
        if (IsDiagnostics)
            Diagnostics.Activate(Spanish, Fahrenheit);
        else
            Diagnostics.Deactivate();
        ShowLatest();
    }

    partial void OnHistoryRecordingFailedChanged(bool value) => OnPropertyChanged(nameof(RecordingWarning));
    partial void OnLatencyPendingChanged(bool value) => OnPropertyChanged(nameof(LatencyStatusText));

    public Task StopServicesAsync()
    {
        Gaming.PropertyChanged -= OnGamingChanged;
        Alerts.PropertyChanged -= OnAlertsChanged;
        return Task.WhenAll(Gaming.StopAsync(), Overlay.StopAsync(), Diagnostics.StopAsync(), Alerts.StopAsync());
    }

    private void OnGamingChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(GamingViewModel.FrameTelemetry))
            RefreshOverlay();
    }

    private void OnAlertsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(AlertsViewModel.ActiveAlerts))
            Diagnostics.AcceptAlerts(Alerts.ActiveAlerts);
    }

    private void RefreshOverlay() => Overlay.Update(new(
        Gaming.CurrentFps, Gaming.CurrentFrameTimeMs, overlayHardware?.CpuUsagePercent,
        overlayHardware?.GpuUsagePercent, overlayHardware?.CpuTemperatureC, overlayHardware?.GpuTemperatureC,
        overlayHardware?.RamUsedGiB, overlayHardware?.VramUsedGiB, Fahrenheit));

    private void UpdateSystemReadouts()
    {
        var culture = CultureInfo.GetCultureInfo(Spanish ? "es-UY" : "en-US");
        string Temperature(double? value) => value is double degrees
            ? Fahrenheit ? $"{(degrees * 1.8 + 32).ToString("0", culture)} °F" : $"{degrees.ToString("0", culture)} °C"
            : "N/A";

        var memory = latest?.Devices.FirstOrDefault(device =>
            device.Kind == DeviceKind.Memory && !device.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase));
        var usedMemory = overlayHardware?.RamUsedGiB is double used
            ? $"{used.ToString("0.#", culture)} GiB" : "N/A";
        SystemReadouts[0].Update(Spanish ? "Procesador" : "Processor", overlayHardware?.CpuUsagePercent,
            Temperature(overlayHardware?.CpuTemperatureC), culture);
        SystemReadouts[1].Update(Spanish ? "Gráficos" : "Graphics", overlayHardware?.GpuUsagePercent,
            Temperature(overlayHardware?.GpuTemperatureC), culture);
        SystemReadouts[2].Update(Spanish ? "Memoria" : "Memory", memory?.Primary?.Value, usedMemory, culture);
    }

    private bool CanMeasureLatency() => !string.IsNullOrWhiteSpace(PingDestination);

    [RelayCommand(CanExecute = nameof(CanMeasureLatency))]
    private async Task MeasureLatencyAsync()
    {
        var destination = PingDestination.Trim();
        LatencyPending = true;
        try
        {
            latency = await NetworkLatency.MeasureAsync(destination, lifetime);
            measuredDestination = destination;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally { LatencyPending = false; }
    }

    [RelayCommand]
    private void ToggleLanguage()
    {
        Spanish = !Spanish;
        Gaming.SetDisplayPreferences(Spanish, Fahrenheit);
        Alerts.SetDisplayPreferences(Spanish, Fahrenheit);
        Overlay.Spanish = Spanish;
        UpdateSystemReadouts();
        RebuildSections();
        OnPropertyChanged(nameof(LanguageLabel));
        OnPropertyChanged(nameof(MinimizeLabel));
        OnPropertyChanged(nameof(ResizeLabel));
        OnPropertyChanged(nameof(CloseLabel));
        OnPropertyChanged(nameof(IntervalLabel));
        OnPropertyChanged(nameof(OverlayTitle));
        OnPropertyChanged(nameof(ThemeLabel));
        OnPropertyChanged(nameof(AboutText));
        OnPropertyChanged(nameof(RecordingWarning));
        OnPropertyChanged(nameof(LatencyTitle));
        OnPropertyChanged(nameof(DestinationLabel));
        OnPropertyChanged(nameof(PingButtonLabel));
        OnPropertyChanged(nameof(LatencyStatusText));
    }

    [RelayCommand]
    private void ToggleUnit()
    {
        Fahrenheit = !Fahrenheit;
        Gaming.SetDisplayPreferences(Spanish, Fahrenheit);
        Alerts.SetDisplayPreferences(Spanish, Fahrenheit);
        UpdateSystemReadouts();
        RefreshOverlay();
        OnPropertyChanged(nameof(UnitLabel));
        ShowLatest();
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        Light = !Light;
        ThemePalette.Apply(Light);
        foreach (var card in cards.Values)
            card.ApplyPalette();
        History.ApplyPalette();
    }

    private void RebuildSections()
    {
        var key = SelectedSection?.Key ?? "overview";
        Sections.Clear();
        Sections.Add(new("overview", Spanish ? "Resumen" : "Overview", "M1,1 H7 V7 H1 Z M9,1 H15 V7 H9 Z M1,9 H7 V15 H1 Z M9,9 H15 V15 H9 Z"));
        Sections.Add(new("cpu", "CPU", "M3,3 H13 V13 H3 Z M6,6 H10 V10 H6 Z M6,0 V3 M10,0 V3 M6,13 V16 M10,13 V16"));
        Sections.Add(new("gpu", "GPU", "M1,3 H15 V12 H1 Z M5,12 V15 M8,6 A2,2 0 1 1 8,10 A2,2 0 1 1 8,6"));
        Sections.Add(new("memory", Spanish ? "Memoria" : "Memory", "M1,4 H15 V11 H1 Z M4,7 H6 M8,7 H10 M12,7 H13 M4,11 V14 M12,11 V14"));
        Sections.Add(new("storage", Spanish ? "Discos" : "Storage", "M2,2 H14 V14 H2 Z M2,10 H14 M5,12 H7"));
        Sections.Add(new("network", Spanish ? "Red" : "Network", "M1,11 L5,7 8,10 15,3 M10,3 H15 V8"));
        Sections.Add(new("processes", Spanish ? "Procesos" : "Processes", "M1,2 H15 V14 H1 Z M4,6 H6 M8,6 H12 M4,10 H6 M8,10 H12"));
        Sections.Add(new("gaming", Spanish ? "Juegos" : "Gaming", "M5,4 H11 Q14,4 15,8 L16,11 Q16,14 13,13 L10,11 H6 L3,13 Q0,14 0,11 L1,8 Q2,4 5,4 Z M5,6 V10 M3,8 H7 M11,7 H12 M13,9 H14"));
        Sections.Add(new("history", Spanish ? "Historial" : "History", "M8,1 A7,7 0 1 1 8,15 A7,7 0 1 1 8,1 M8,4 V8 L11,10"));
        Sections.Add(new("diagnostics", Spanish ? "Diagnósticos" : "Diagnostics", "M7,1 A6,6 0 1 1 7,13 A6,6 0 1 1 7,1 M11,11 L16,16 M3,7 H5 L6,5 8,9 9,7 H11"));
        Sections.Add(new("alerts", Spanish ? "Alertas" : "Alerts", "M5,13 H11 M7,15 H9 M2,11 H14 L12,9 V6 A4,4 0 0 0 4,6 V9 Z M8,1 V2"));
        Sections.Add(new("settings", Spanish ? "Configuración" : "Settings", "M1,4 H15 M1,8 H15 M1,12 H15 M5,2 V6 M11,6 V10 M7,10 V14"));
        Sections.Add(new("about", Spanish ? "Acerca de" : "About", "M8,1 A7,7 0 1 1 8,15 A7,7 0 1 1 8,1 M8,7 V12 M8,4 V5"));
        SelectedSection = Sections.First(section => section.Key == key);
    }

    private void ShowLatest()
    {
        if (latest is not { } sample)
        {
            Devices.Clear();
            Status = failure is null
                ? (Spanish ? "Detectando dispositivos…" : "Detecting hardware…")
                : (Spanish ? "Error de lectura. Reintentando" : "Read failed. Retrying") + $" ({failure})";
            return;
        }

        var present = sample.Devices.Select(device => device.Id).ToHashSet();
        foreach (var id in cards.Keys.Where(id => !present.Contains(id)).ToArray())
            cards.Remove(id);
        foreach (var device in sample.Devices)
        {
            if (!cards.TryGetValue(device.Id, out var card))
                cards.Add(device.Id, card = new DeviceCard(device, sample.Timestamp));
            card.Update(device, sample.Timestamp, Fahrenheit, Spanish);
        }

        var previewNetworkId = sample.Devices.FirstOrDefault(device => device.Kind == DeviceKind.Network)?.Id;
        var visible = cards.Values.Where(card => SelectedSection?.Key switch
        {
            "overview" => card.Kind != DeviceKind.Network || card.Id == previewNetworkId,
            "cpu" => card.Kind == DeviceKind.Cpu,
            "gpu" => card.Kind == DeviceKind.Gpu,
            "memory" => card.Kind == DeviceKind.Memory,
            "storage" => card.Kind == DeviceKind.Storage,
            "network" => card.Kind == DeviceKind.Network,
            _ => false
        }).OrderBy(card => card.Kind)
          .ThenBy(card => IsOverview && card.Kind == DeviceKind.Memory &&
              card.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase))
          .ToArray();

        if (!Devices.SequenceEqual(visible))
        {
            Devices.Clear();
            foreach (var card in visible)
                Devices.Add(card);
        }
        Status = visible.Length == 0 && HasDevices
            ? (Spanish ? "No hay dispositivos disponibles" : "No devices available")
            : (Spanish ? "Última lectura" : "Last sample") + $" · {sample.Timestamp:HH:mm:ss}";
    }
}

public sealed record Section(string Key, string Name, string Icon);
