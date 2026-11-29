using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KibboMonitor.App.Themes;
using KibboMonitor.Core.Interfaces;
using KibboMonitor.Core.Models;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.Win32;

namespace KibboMonitor.App.ViewModels;

public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly IHistoryStore store;
    private readonly CancellationToken shutdown;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(15) };
    private CancellationTokenSource? refresh;
    private bool active;
    private bool retentionLoaded;
    private bool changingSelection;
    private bool spanish;
    private bool fahrenheit;
    private string? actionStatus;

    [ObservableProperty] private IReadOnlyList<HistoryMetricChoice> metrics = [];
    [ObservableProperty] private HistoryMetricChoice? selectedMetric;
    [ObservableProperty] private IReadOnlyList<HistoryPeriod> periods = [];
    [ObservableProperty] private HistoryPeriod? selectedPeriod;
    [ObservableProperty] private int selectedRetention = 30;
    [ObservableProperty] private string status = "";
    [ObservableProperty] private IReadOnlyList<HistorySummaryRow> summary = [];
    [ObservableProperty] private ISeries[] series = [];
    [ObservableProperty] private Axis[] xAxes = [];
    [ObservableProperty] private Axis[] yAxes = [];
    [ObservableProperty] private bool hasTrend;
    private HistoryLabels labels = HistoryLabels.English;

    public HistoryViewModel(IHistoryStore store, CancellationToken shutdown)
    {
        this.store = store;
        this.shutdown = shutdown;
        timer.Tick += (_, _) =>
        {
            if (refresh is null)
                _ = LoadAsync();
        };
    }

    public HistoryLabels Labels => labels;
    public int[] RetentionOptions { get; } = [1, 7, 14, 30, 60, 90];

    public void Activate(bool spanish, bool fahrenheit)
    {
        if (shutdown.IsCancellationRequested)
            return;

        this.spanish = spanish;
        this.fahrenheit = fahrenheit;
        active = true;
        labels = spanish ? HistoryLabels.Spanish : HistoryLabels.English;
        OnPropertyChanged(nameof(Labels));
        changingSelection = true;
        var duration = SelectedPeriod?.Duration ?? TimeSpan.FromMinutes(15);
        Periods =
        [
            new(TimeSpan.FromMinutes(15), spanish ? "15 minutos" : "15 minutes"),
            new(TimeSpan.FromHours(1), spanish ? "1 hora" : "1 hour"),
            new(TimeSpan.FromDays(1), spanish ? "1 día" : "1 day"),
            new(TimeSpan.FromDays(7), spanish ? "1 semana" : "1 week"),
            new(TimeSpan.FromDays(30), spanish ? "30 días" : "30 days")
        ];
        SelectedPeriod = Periods.Single(period => period.Duration == duration);
        changingSelection = false;
        _ = LoadAsync();
        timer.Start();
    }

    public void Deactivate()
    {
        active = false;
        timer.Stop();
        refresh?.Cancel();
    }

    partial void OnSelectedMetricChanged(HistoryMetricChoice? value)
    {
        if (!changingSelection && active)
        {
            actionStatus = null;
            _ = LoadAsync();
        }
    }

    partial void OnSelectedPeriodChanged(HistoryPeriod? value)
    {
        if (!changingSelection && active)
        {
            actionStatus = null;
            _ = LoadAsync();
        }
    }

    [RelayCommand]
    private Task RefreshAsync()
    {
        actionStatus = null;
        return LoadAsync();
    }

    [RelayCommand]
    private async Task SaveRetentionAsync()
    {
        try
        {
            await store.SetRetentionAsync(SelectedRetention, shutdown);
            actionStatus = spanish ? "Retención guardada." : "Retention saved.";
            await LoadAsync();
        }
        catch (Exception error) { ShowError(error); }
    }

    [RelayCommand]
    private async Task DeleteHistoryAsync()
    {
        var question = spanish ? "¿Eliminar todas las mediciones guardadas?" : "Delete all recorded measurements?";
        if (MessageBox.Show(question, "Kibbo Monitor", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        try
        {
            await store.ClearAsync(shutdown);
            actionStatus = spanish ? "Historial eliminado." : "History deleted.";
            await LoadAsync();
        }
        catch (Exception error) { ShowError(error); }
    }

    [RelayCommand]
    private Task ExportCsvAsync() => ExportAsync(HistoryExportFormat.Csv);

    [RelayCommand]
    private Task ExportJsonAsync() => ExportAsync(HistoryExportFormat.Json);

    private async Task ExportAsync(HistoryExportFormat format)
    {
        if (SelectedMetric is not { } metric || SelectedPeriod is not { } period)
            return;
        var extension = format.ToString().ToLowerInvariant();
        var dialog = new SaveFileDialog
        {
            FileName = $"kibbo-history-{DateTime.Now:yyyyMMdd}",
            DefaultExt = "." + extension,
            Filter = $"{format} (*.{extension})|*.{extension}",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog() != true)
            return;
        try
        {
            await store.ExportAsync(metric.Id, DateTimeOffset.UtcNow, period.Duration, dialog.FileName, format, shutdown);
            Status = actionStatus = spanish ? "Exportación guardada." : "Export saved.";
        }
        catch (Exception error) { ShowError(error); }
    }

    private async Task LoadAsync()
    {
        if (!active || shutdown.IsCancellationRequested)
            return;

        refresh?.Cancel();
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        refresh = attempt;
        try
        {
            var catalog = await store.GetCatalogAsync(attempt.Token);
            attempt.Token.ThrowIfCancellationRequested();
            if (!retentionLoaded)
            {
                SelectedRetention = catalog.RetentionDays;
                retentionLoaded = true;
            }
            var previousSelection = SelectedMetric?.Id;
            var choices = catalog.Metrics.Select(metric =>
                new HistoryMetricChoice(metric.Id, $"{metric.Device}  ·  {metric.Sensor}", metric.Type)).ToArray();
            if (!Metrics.SequenceEqual(choices))
            {
                changingSelection = true;
                Metrics = choices;
                SelectedMetric = choices.FirstOrDefault(choice => choice.Id == previousSelection)
                    ?? choices.FirstOrDefault();
                changingSelection = false;
            }

            if (SelectedMetric is not { } metric || SelectedPeriod is not { } period)
            {
                SetReport(null, null, TimeSpan.Zero);
                Status = actionStatus ?? labels.Empty;
                return;
            }

            var report = await store.GetReportAsync(metric.Id, DateTimeOffset.UtcNow, period.Duration, attempt.Token);
            attempt.Token.ThrowIfCancellationRequested();
            SetReport(report, metric.Type, period.Duration);
            Status = actionStatus ?? (report.Current.Count == 0
                ? labels.Empty
                : spanish ? "El gráfico muestra promedios por intervalo. La tabla usa las lecturas guardadas."
                : "The chart shows interval averages. The table uses the stored readings.");
        }
        catch (OperationCanceledException) when (attempt.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!attempt.IsCancellationRequested)
            {
                SetReport(null, null, TimeSpan.Zero);
                ShowError(error);
            }
        }
        finally
        {
            if (ReferenceEquals(refresh, attempt))
                refresh = null;
        }
    }

    private void SetReport(HistoryReport? report, string? type, TimeSpan period)
    {
        HasTrend = report is not null && report.Trend.Count > 0;
        if (report is null || type is null)
        {
            Summary = [];
            Series = [];
            return;
        }

        var culture = CultureInfo.GetCultureInfo(spanish ? "es-UY" : "en-US");
        var unit = type switch
        {
            "Load" => "%",
            "Temperature" => fahrenheit ? "°F" : "°C",
            "Throughput" => "KiB/s",
            "Data" => "GB",
            "SmallData" => "MB",
            "Bytes" => "MiB",
            _ => type
        };
        double Convert(double value) => type switch
        {
            "Temperature" when fahrenheit => value * 1.8 + 32,
            "Throughput" => value / 1024,
            "Bytes" => value / (1024 * 1024),
            _ => value
        };
        string Format(double? value) => value is double reading
            ? $"{Convert(reading).ToString("0.##", culture)} {unit}" : "N/A";

        var current = report.Current;
        var previous = report.Previous;
        Summary =
        [
            new(labels.Minimum, Format(current.Minimum), Format(previous.Minimum)),
            new(labels.Average, Format(current.Average), Format(previous.Average)),
            new(labels.Maximum, Format(current.Maximum), Format(previous.Maximum)),
            new(labels.Samples, current.Count.ToString("N0", culture), previous.Count.ToString("N0", culture))
        ];

        var brush = new SolidColorPaint(ThemePalette.ChartColor("Muted"));
        XAxes = [new Axis
        {
            LabelsPaint = brush,
            MinStep = Math.Max(15_000, period.TotalMilliseconds / 8),
            Labeler = milliseconds => DateTimeOffset.FromUnixTimeMilliseconds((long)milliseconds).ToLocalTime()
                .ToString(period.TotalDays >= 1 ? "g" : "HH:mm", culture)
        }];
        YAxes = [new Axis { LabelsPaint = brush, Labeler = value => value.ToString("0.##", culture) }];
        var points = new List<ObservablePoint>();
        var gap = Math.Max(45_000, period.TotalMilliseconds / 150);
        long? last = null;
        foreach (var point in report.Trend)
        {
            var time = point.Timestamp.ToUnixTimeMilliseconds();
            if (last is long previousTime && time - previousTime > gap)
                points.Add(new ObservablePoint((previousTime + time) / 2d, null));
            points.Add(new ObservablePoint(time, Convert(point.Average)));
            last = time;
        }
        Series = [new LineSeries<ObservablePoint>
        {
            Values = points,
            Fill = null,
            GeometrySize = points.Count == 1 ? 7 : 0,
            LineSmoothness = 0,
            Stroke = new SolidColorPaint(ThemePalette.ChartColor("Accent"), 2)
        }];
    }

    public void ApplyPalette()
    {
        var labelPaint = new SolidColorPaint(ThemePalette.ChartColor("Muted"));
        foreach (var axis in XAxes.Concat(YAxes))
            axis.LabelsPaint = labelPaint;
        if (Series.FirstOrDefault() is LineSeries<ObservablePoint> line)
            line.Stroke = new SolidColorPaint(ThemePalette.ChartColor("Accent"), 2);
    }

    private void ShowError(Exception error)
    {
        if (!shutdown.IsCancellationRequested)
            Status = (spanish ? "No se pudo acceder al historial" : "History could not be accessed")
                + $" ({error.GetType().Name}).";
    }
}

public sealed record HistoryMetricChoice(long Id, string Label, string Type);
public sealed record HistoryPeriod(TimeSpan Duration, string Label);
public sealed record HistorySummaryRow(string Name, string Current, string Previous);

public sealed record HistoryLabels(
    string Sensor, string Period, string Refresh, string Statistic, string Current, string Previous,
    string Minimum, string Average, string Maximum, string Samples, string Retention,
    string Save, string Delete, string Empty)
{
    public static HistoryLabels English { get; } = new("Sensor", "Period", "Refresh", "Statistic",
        "Selected period", "Previous period", "Minimum", "Average", "Maximum", "Samples",
        "Keep measurements for (days)", "Save retention", "Delete history", "No measurements in this period.");

    public static HistoryLabels Spanish { get; } = new("Sensor", "Período", "Actualizar", "Estadística",
        "Período seleccionado", "Período anterior", "Mínimo", "Promedio", "Máximo", "Muestras",
        "Conservar mediciones durante (días)", "Guardar retención", "Eliminar historial", "No hay mediciones en este período.");
}
