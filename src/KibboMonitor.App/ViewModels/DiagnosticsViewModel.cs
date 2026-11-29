using System.Globalization;
using System.IO;
using System.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KibboMonitor.Core.Alerts;
using KibboMonitor.Core.Models;
using KibboMonitor.Diagnostics;
using Microsoft.Win32;

namespace KibboMonitor.App.ViewModels;

public sealed partial class DiagnosticsViewModel(WindowsDiagnosticsReader reader, CancellationToken lifetime) : ObservableObject
{
    private Snapshot? latest;
    private IReadOnlyList<MonitorAlert> alerts = [];
    private IReadOnlyList<DiagnosticFinding> smartFindings = [];
    private Task scan = Task.CompletedTask;
    private CancellationTokenSource? scanCancellation;
    private bool active;
    private bool spanish;
    private bool fahrenheit;
    private bool loading;
    private bool failure;
    private ExportResult exportResult;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    private DiagnosticScan? currentScan;
    [ObservableProperty] private DiagnosticEventRow? selectedEvent;
    [ObservableProperty] private int selectedDays = 7;
    [ObservableProperty] private IReadOnlyList<DiagnosticFinding> findings = [];
    [ObservableProperty] private IReadOnlyList<DiagnosticEventRow> events = [];
    [ObservableProperty] private IReadOnlyList<DiagnosticDumpRow> dumps = [];

    public int[] DaysOptions { get; } = [1, 7, 30];
    public DiagnosticsLabels Labels => spanish ? DiagnosticsLabels.Es : DiagnosticsLabels.En;
    public string ScanStatus => loading ? Labels.Loading :
        failure ? Labels.Failure : CurrentScan is { } data
            ? $"{Labels.LastScan} · {data.CapturedUtc.ToLocalTime().ToString("g", Culture)}" : "";
    public string EventsStatus => CurrentScan is { } data
        ? Status(data.EventLog.Status, data.EventLog.Events.Count, Labels.EventCount, data.EventLog.Limited) : "";
    public string DumpsStatus => CurrentScan is { } data
        ? Status(data.Minidumps.Status, data.Minidumps.Files.Count, Labels.DumpCount, data.Minidumps.Limited) : "";
    public string FindingsStatus => Findings.Count == 0
        ? latest is null ? Labels.NoSensors : Labels.NoFindings : Labels.ActiveFindings;
    public string ExportStatus => exportResult switch
    {
        ExportResult.Saved => Labels.Saved,
        ExportResult.Error => Labels.ExportFailure,
        _ => ""
    };

    private CultureInfo Culture => CultureInfo.GetCultureInfo(spanish ? "es-UY" : "en-US");

    public void Activate(bool spanish, bool fahrenheit)
    {
        var languageChanged = this.spanish != spanish;
        var unitsChanged = this.fahrenheit != fahrenheit;
        this.spanish = spanish;
        this.fahrenheit = fahrenheit;
        var shouldScan = !active;
        active = true;
        if (languageChanged)
        {
            OnPropertyChanged(nameof(Labels));
            OnPropertyChanged(nameof(ExportStatus));
            PublishScan();
        }
        if (shouldScan || languageChanged || unitsChanged)
        {
            UpdateSmart();
            PublishFindings();
        }
        if (shouldScan)
            _ = QueueScan();
    }

    public void Deactivate()
    {
        active = false;
        scanCancellation?.Cancel();
    }

    public async Task StopAsync()
    {
        Deactivate();
        await scan;
        if (ExportCommand.ExecutionTask is { } writing)
            await writing;
    }

    public void AcceptSnapshot(Snapshot? readings)
    {
        latest = readings;
        UpdateSmart();
        PublishFindings();
    }

    public void AcceptAlerts(IReadOnlyList<MonitorAlert> currentAlerts)
    {
        alerts = currentAlerts;
        PublishFindings();
    }

    partial void OnSelectedEventChanged(DiagnosticEventRow? value)
    {
        OnPropertyChanged(nameof(HasSelectedEvent));
    }

    public bool HasSelectedEvent => SelectedEvent is not null;

    partial void OnSelectedDaysChanged(int value)
    {
        if (active)
            _ = QueueScan();
    }

    [RelayCommand]
    private Task RefreshAsync() => QueueScan();

    private Task QueueScan()
    {
        if (!active || lifetime.IsCancellationRequested)
            return Task.CompletedTask;
        scanCancellation?.Cancel();
        var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        scanCancellation = source;
        var days = SelectedDays;
        loading = true;
        failure = false;
        OnPropertyChanged(nameof(ScanStatus));
        return scan = ScanAfterAsync(scan, source, days);
    }

    private async Task ScanAfterAsync(Task pending, CancellationTokenSource source, int days)
    {
        try
        {
            await pending;
            source.Token.ThrowIfCancellationRequested();
            var report = await reader.ScanAsync(days, source.Token);
            source.Token.ThrowIfCancellationRequested();
            CurrentScan = report;
            PublishScan();
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception error)
        {
            TraceFailure("Diagnostics scan", error);
            if (ReferenceEquals(scanCancellation, source))
            {
                failure = true;
                CurrentScan = null;
                PublishScan();
            }
        }
        finally
        {
            if (ReferenceEquals(scanCancellation, source))
            {
                scanCancellation = null;
                loading = false;
                OnPropertyChanged(nameof(ScanStatus));
            }
            source.Dispose();
        }
    }

    private void PublishScan()
    {
        var record = SelectedEvent?.Event.RecordId;
        var newest = CurrentScan?.EventLog.Events ?? [];
        Events = newest.Select(item => new DiagnosticEventRow(
            $"{DiagnosticText.Category(item.Category, spanish)} · ID {item.EventId}",
            $"{FormatDate(item.Timestamp)} · {item.Provider} · {DiagnosticText.Severity(item.Level, spanish)}",
            !string.IsNullOrEmpty(item.BugCheckCode) ? $"{Labels.StopCode} {item.BugCheckCode}" : "",
            item.Description ?? Labels.NoMessage, DiagnosticText.Recommendation(item.Category, spanish), item)).ToArray();
        SelectedEvent = Events.FirstOrDefault(item => record is not null && item.Event.RecordId == record) ?? Events.FirstOrDefault();
        Dumps = (CurrentScan?.Minidumps.Files ?? []).Select(file => new DiagnosticDumpRow(
            file.Name, $"{FormatDate(file.LastWriteUtc)} · {file.Bytes.ToString("N0", Culture)} bytes")).ToArray();
        OnPropertyChanged(nameof(ScanStatus));
        OnPropertyChanged(nameof(EventsStatus));
        OnPropertyChanged(nameof(DumpsStatus));
    }

    private string Status(DiagnosticStatus status, int count, string countLabel, bool limited) =>
        $"{DiagnosticText.Status(status, spanish)} · {count.ToString("N0", Culture)} {countLabel}" +
        (limited ? $" · {Labels.Limited}" : "");

    private string FormatDate(DateTimeOffset? date) => date?.ToLocalTime().ToString("g", Culture) ?? "N/A";

    private void UpdateSmart()
    {
        var items = new List<DiagnosticFinding>();
        foreach (var disk in latest?.Devices.Where(device => device.Kind == DeviceKind.Storage) ?? [])
        {
            if (disk.Facts is not { } facts)
                continue;
            var prediction = facts.FirstOrDefault(fact => fact.Name == "SMART prediction");
            var health = facts.FirstOrDefault(fact => fact.Name == "SMART health");
            var nvme = facts.FirstOrDefault(fact => fact.Name == "NVMe SMART warnings");
            var critical = prediction?.Value == "Drive reports a failure prediction" || health?.Value == "Bad";
            if (!critical && health?.Value != "Caution" && nvme?.Value?.StartsWith("0x", StringComparison.Ordinal) != true)
                continue;
            var factsText = new[] { prediction, health, nvme }.Where(fact => fact?.Value is not null)
                .Select(fact => spanish ? fact!.SpanishValue ?? fact.Value : fact!.Value);
            items.Add(new("SMART", $"{Labels.SmartWarning} · {disk.Name}", string.Join(" · ", factsText),
                Labels.SmartAdvice, critical ? Labels.Critical : Labels.Warning));
        }
        smartFindings = items;
    }

    private void PublishFindings()
    {
        var combined = smartFindings.Concat(alerts.Select(CreateAlertFinding)).ToArray();
        if (!Findings.SequenceEqual(combined))
            Findings = combined;
        OnPropertyChanged(nameof(FindingsStatus));
    }

    private DiagnosticFinding CreateAlertFinding(MonitorAlert alert)
    {
        var isTemperature = alert.Metric is AlertMetric.CpuTemperature or AlertMetric.GpuTemperature or AlertMetric.StorageTemperature;
        var isLoad = alert.Metric is AlertMetric.CpuLoad or AlertMetric.GpuLoad;
        var title = alert.Metric switch
        {
            AlertMetric.CpuTemperature => Labels.CpuTemperature,
            AlertMetric.GpuTemperature => Labels.GpuTemperature,
            AlertMetric.StorageTemperature => Labels.StorageTemperature,
            AlertMetric.CpuLoad => Labels.CpuLoad,
            AlertMetric.GpuLoad => Labels.GpuLoad,
            AlertMetric.MemoryLoad => Labels.MemoryLoad,
            _ => Labels.Volume
        };
        var advice = isLoad ? Labels.LoadAdvice
            : isTemperature ? Labels.TemperatureAdvice
            : alert.Metric == AlertMetric.MemoryLoad ? Labels.MemoryAdvice : Labels.SpaceAdvice;
        var severity = alert.Severity switch
        {
            AlertSeverity.Critical => Labels.Critical,
            AlertSeverity.Warning => Labels.Warning,
            _ => Labels.Information
        };
        var current = FormatMeasurement(alert.Value, isTemperature);
        var threshold = FormatMeasurement(alert.Threshold, isTemperature);
        var detail = $"{current} · {Labels.Threshold} {threshold} · {alert.DurationSeconds} s · {FormatDate(alert.Timestamp)}";
        return new("Sensor", $"{title} · {alert.DeviceName}", detail, advice, severity);
    }

    private string FormatMeasurement(double value, bool isTemperature)
    {
        var number = isTemperature && fahrenheit ? value * 1.8 + 32 : value;
        var unit = isTemperature ? (fahrenheit ? "°F" : "°C") : "%";
        return $"{number.ToString("0.##", Culture)} {unit}";
    }

    private bool CanExport() => CurrentScan is not null && !lifetime.IsCancellationRequested;

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        if (CurrentScan is not { } current)
            return;
        var dialog = new SaveFileDialog
        {
            Title = Labels.Export,
            FileName = $"kibbo-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}",
            Filter = "TXT (*.txt)|*.txt|JSON (*.json)|*.json|HTML (*.html)|*.html",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(System.Windows.Application.Current.MainWindow) != true)
            return;

        var format = dialog.FilterIndex switch
        {
            2 => DiagnosticReportFormat.Json,
            3 => DiagnosticReportFormat.Html,
            _ => DiagnosticReportFormat.Text
        };
        try
        {
            await DiagnosticReportExporter.ExportAsync(current, Findings, spanish, format, dialog.FileName, lifetime);
            exportResult = ExportResult.Saved;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            TraceFailure("Diagnostics export", error);
            exportResult = ExportResult.Error;
        }
        OnPropertyChanged(nameof(ExportStatus));
    }

    private static void TraceFailure(string operation, Exception error) =>
        System.Diagnostics.Trace.TraceWarning("{0} failed: {1}", operation, error.GetType().Name);

    private enum ExportResult { None, Saved, Error }
}

public sealed record DiagnosticEventRow(string Title, string Details, string Code, string Message, string Advice, WindowsDiagnosticEvent Event);
public sealed record DiagnosticDumpRow(string Name, string Details);

public sealed record DiagnosticsLabels(
    string Days, string Reload, string Export, string EventHeading, string DumpHeading, string FindingsHeading,
    string Loading, string Failure, string LastScan, string Saved, string ExportFailure, string ExportPrivacy,
    string EventCount, string DumpCount, string Limited, string StopCode, string NoMessage, string Advice,
    string NoSensors, string NoFindings, string ActiveFindings, string SmartWarning, string SmartAdvice,
    string Threshold, string Critical, string Warning, string Information,
    string CpuTemperature, string GpuTemperature, string StorageTemperature,
    string CpuLoad, string GpuLoad, string MemoryLoad, string Volume,
    string LoadAdvice, string TemperatureAdvice, string MemoryAdvice, string SpaceAdvice)
{
    public static DiagnosticsLabels En { get; } = new(
        "Days to inspect", "Refresh", "Export report…", "Windows System events", "Minidump inventory", "System observations",
        "Reading Windows diagnostics…", "The diagnostics scan could not finish.", "Last scan", "Report saved.",
        "The report could not be saved. Check the location and selected format.",
        "Windows event text can contain local paths or identifiers. Review the report before sharing.",
        "events", "files", "limit reached", "Stop code", "The provider message is unavailable.", "Suggested check",
        "Live hardware readings are unavailable.", "The available readings show no active alerts or SMART warnings.",
        "Active sensor alerts and available SMART warnings.", "SMART warning",
        "Back up important data and verify the health reading with the storage vendor’s diagnostics.",
        "threshold", "Critical", "Warning", "Information", "CPU temperature", "GPU temperature",
        "Storage temperature", "Sustained CPU load", "Sustained GPU load", "System RAM usage", "Volume free space",
        "Compare the reading with current applications and recent activity. A demanding workload can explain sustained use.",
        "Check the sustained reading against the component’s specifications and inspect cooling if this recurs.",
        "Review the memory usage of active processes and verify whether it coincides with slowdowns.",
        "Review what is using space and make sure important data is backed up before clearing files.");

    public static DiagnosticsLabels Es { get; } = new(
        "Días a consultar", "Actualizar", "Exportar informe…", "Eventos de Sistema de Windows", "Inventario de minidumps", "Observaciones del equipo",
        "Consultando diagnósticos de Windows…", "No se pudo completar el diagnóstico.", "Última consulta", "Informe guardado.",
        "No se pudo guardar el informe. Revisá la ubicación y el formato seleccionado.",
        "Los eventos de Windows pueden contener rutas o identificadores locales. Revisá el informe antes de compartirlo.",
        "eventos", "archivos", "límite alcanzado", "Código de detención", "El mensaje del proveedor no está disponible.", "Qué revisar",
        "Las lecturas de hardware en vivo no están disponibles.", "Las lecturas disponibles no muestran alertas activas ni advertencias SMART.",
        "Alertas de sensores activas y advertencias SMART disponibles.", "Advertencia SMART",
        "Respaldá los datos importantes y verificá la lectura con las herramientas de diagnóstico del fabricante.",
        "umbral", "Crítica", "Advertencia", "Informativa", "Temperatura de CPU", "Temperatura de GPU",
        "Temperatura de almacenamiento", "Carga sostenida de CPU", "Carga sostenida de GPU", "Uso de RAM", "Espacio libre del volumen",
        "Compará la lectura con las aplicaciones y la actividad reciente. Una carga de trabajo exigente puede explicar el uso sostenido.",
        "Compará la lectura sostenida con las especificaciones del componente y revisá la refrigeración si vuelve a ocurrir.",
        "Revisá el uso de memoria de los procesos activos y verificá si coincide con la lentitud.",
        "Revisá qué ocupa espacio y respaldá los datos importantes antes de borrar archivos.");
}
