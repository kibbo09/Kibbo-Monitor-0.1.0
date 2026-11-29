using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KibboMonitor.App.Notifications;
using KibboMonitor.Core.Alerts;
using KibboMonitor.Core.Models;
using KibboMonitor.Infrastructure.Alerts;

namespace KibboMonitor.App.ViewModels;

public sealed partial class AlertsViewModel : ObservableObject
{
    private readonly JsonAlertStore store;
    private readonly ShellAlertNotifier notifier;
    private readonly CancellationToken shutdown;
    private readonly MonitorAlertEngine engine = new();
    private readonly Task loading;
    private Task<bool> writing = Task.FromResult(true);
    private AlertFile file = AlertFile.Empty;
    private long? previousBalloon;
    private bool allowAutomaticSave = true;
    private bool spanish;
    private bool fahrenheit;
    private bool stopped;
    private AlertStatus status;
    private AlertMetric? invalidRule;

    [ObservableProperty] private IReadOnlyList<AlertRuleEditor> rules = [];
    [ObservableProperty] private AlertRuleEditor? selectedRule;
    [ObservableProperty] private bool notifyWindows;
    [ObservableProperty] private IReadOnlyList<MonitorAlert> activeAlerts = [];
    [ObservableProperty] private IReadOnlyList<AlertDisplayRow> activeRows = [];
    [ObservableProperty] private IReadOnlyList<AlertDisplayRow> historyRows = [];
    [ObservableProperty] private bool shellRequestFailed;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool ready;

    public AlertsViewModel(JsonAlertStore store, ShellAlertNotifier notifier, CancellationToken shutdown)
    {
        this.store = store;
        this.notifier = notifier;
        this.shutdown = shutdown;
        loading = LoadAsync();
    }

    public AlertLabels Labels => spanish ? AlertLabels.Spanish : AlertLabels.English;
    public IReadOnlyList<AlertSeverityOption> SeverityOptions => Labels.SeverityOptions;
    public string ThresholdLabel => SelectedRule?.Metric switch
    {
        AlertMetric.FreeVolumeSpace => spanish ? "Espacio libre máximo (%)" : "Maximum free space (%)",
        { } metric when metric.IsTemperature() => spanish ? $"Temperatura mínima ({TemperatureUnit})" : $"Minimum temperature ({TemperatureUnit})",
        _ => spanish ? "Utilización mínima (%)" : "Minimum utilization (%)"
    };
    public string StatusText => status switch
    {
        AlertStatus.Loading => Labels.Loading,
        AlertStatus.LoadFailed => Labels.LoadFailed,
        AlertStatus.Saved => Labels.Saved,
        AlertStatus.SaveFailed => Labels.SaveFailed,
        AlertStatus.Invalid => $"{MetricName(invalidRule!.Value)}. {Labels.Invalid}",
        _ => ""
    };
    public string NotificationStatus => ShellRequestFailed ? Labels.NotificationFailed : "";
    public bool HasActive => ActiveRows.Count > 0;
    public bool HasHistory => HistoryRows.Count > 0;
    private string TemperatureUnit => fahrenheit ? "°F" : "°C";
    private CultureInfo Culture => CultureInfo.GetCultureInfo(spanish ? "es-UY" : "en-US");

    public void AcceptSnapshot(Snapshot? snapshot)
    {
        if (!Ready || stopped)
            return;

        var evaluation = engine.Read(snapshot);
        PublishActive(evaluation.Active);
        if (evaluation.Triggered.Count == 0)
            return;

        file = file with { History = JsonAlertStore.BoundHistory(evaluation.Triggered.Concat(file.History)) };
        RefreshHistory();
        if (allowAutomaticSave)
            _ = QueueWrite();

        if (!file.Settings.WindowsNotifications ||
            previousBalloon is { } previous && Stopwatch.GetElapsedTime(previous) < TimeSpan.FromSeconds(12))
            return;

        previousBalloon = Stopwatch.GetTimestamp();
        var alert = evaluation.Triggered.OrderByDescending(item => item.Severity).First();
        var extra = evaluation.Triggered.Count - 1;
        var suffix = extra == 0 ? "" : spanish ? $" · {extra} más" : $" · {extra} more";
        ShellRequestFailed = !notifier.TryShow($"Kibbo Monitor · {SeverityName(alert.Severity)}",
            $"{alert.DeviceName} · {MetricName(alert.Metric)} · {Format(alert.Metric, alert.Value)}{suffix}", alert.Severity);
    }

    public void SetDisplayPreferences(bool spanish, bool fahrenheit)
    {
        if (this.spanish == spanish && this.fahrenheit == fahrenheit)
            return;

        var previousCulture = Culture;
        var previousFahrenheit = this.fahrenheit;
        this.spanish = spanish;
        this.fahrenheit = fahrenheit;
        foreach (var rule in Rules)
        {
            rule.Label = MetricName(rule.Metric);
            if (!double.TryParse(rule.Threshold, NumberStyles.Float, previousCulture, out var threshold) ||
                !double.IsFinite(threshold))
                continue;
            if (rule.Metric.IsTemperature() && previousFahrenheit)
                threshold = (threshold - 32) * 5 / 9;
            rule.Threshold = ValueForDisplay(rule.Metric, threshold).ToString("0.###", Culture);
        }

        OnPropertyChanged(nameof(Labels));
        OnPropertyChanged(nameof(SeverityOptions));
        OnPropertyChanged(nameof(ThresholdLabel));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(NotificationStatus));
        RefreshActive();
        RefreshHistory();
    }

    public async Task StopAsync()
    {
        stopped = true;
        notifier.Dispose();
        SaveCommand.NotifyCanExecuteChanged();
        await loading;
        await writing;
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        var rules = new List<AlertRule>(Rules.Count);
        foreach (var editor in Rules)
        {
            if (Parse(editor) is not { IsValid: true } parsed)
            {
                invalidRule = editor.Metric;
                SelectedRule = editor;
                SetStatus(AlertStatus.Invalid);
                return;
            }
            rules.Add(parsed);
        }

        var settings = new AlertSettings(NotifyWindows, rules);
        file = file with { Settings = settings };
        engine.Configure(settings);
        PublishActive(engine.Active);
        if (!NotifyWindows)
        {
            notifier.Dispose();
            ShellRequestFailed = false;
            previousBalloon = null;
        }

        allowAutomaticSave = true;
        if (await QueueWrite())
            SetStatus(AlertStatus.Saved);
    }

    private bool CanSave() => Ready && !stopped;

    private async Task LoadAsync()
    {
        try
        {
            file = await Task.Run(() => store.LoadAsync(shutdown), shutdown);
            SetStatus(AlertStatus.None);
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { return; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            allowAutomaticSave = false;
            Trace.TraceWarning("Alert settings could not be read: {0}.", error.GetType().Name);
            SetStatus(AlertStatus.LoadFailed);
        }

        if (stopped || shutdown.IsCancellationRequested)
            return;
        engine.Configure(file.Settings);
        engine.RestoreCooldown(file.History);
        NotifyWindows = file.Settings.WindowsNotifications;
        Rules = file.Settings.Rules.Select(rule => new AlertRuleEditor(rule.Metric)
        {
            Label = MetricName(rule.Metric), Enabled = rule.Enabled, Severity = rule.Severity,
            Threshold = ValueForDisplay(rule.Metric, rule.Threshold).ToString("0.###", Culture),
            Duration = rule.DurationSeconds.ToString(Culture), Cooldown = rule.CooldownSeconds.ToString(Culture)
        }).ToArray();
        SelectedRule = Rules.FirstOrDefault();
        RefreshHistory();
        Ready = true;
    }

    private Task<bool> QueueWrite() => writing = WriteAfterAsync(writing, file);

    private async Task<bool> WriteAfterAsync(Task<bool> pending, AlertFile data)
    {
        await pending;
        try
        {
            await Task.Run(() => store.SaveAsync(data, CancellationToken.None));
            if (status == AlertStatus.SaveFailed)
                SetStatus(AlertStatus.None);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning("Alert data could not be saved: {0}.", error.GetType().Name);
            SetStatus(AlertStatus.SaveFailed);
            return false;
        }
    }

    private AlertRule? Parse(AlertRuleEditor editor)
    {
        if (!double.TryParse(editor.Threshold, NumberStyles.Float, Culture, out var threshold) ||
            !int.TryParse(editor.Duration, NumberStyles.Integer, Culture, out var duration) ||
            !int.TryParse(editor.Cooldown, NumberStyles.Integer, Culture, out var cooldown))
            return null;

        if (editor.Metric.IsTemperature() && fahrenheit)
            threshold = Math.Round((threshold - 32) * 5 / 9, 4);
        return new(editor.Metric, editor.Enabled, threshold, duration, cooldown, editor.Severity);
    }

    private void PublishActive(IReadOnlyList<MonitorAlert> active)
    {
        if (ActiveAlerts.SequenceEqual(active))
            return;
        ActiveAlerts = active;
        RefreshActive();
    }

    private void RefreshActive()
    {
        ActiveRows = ActiveAlerts.Select(Display).ToArray();
        OnPropertyChanged(nameof(HasActive));
    }

    private void RefreshHistory()
    {
        HistoryRows = file.History.Select(Display).ToArray();
        OnPropertyChanged(nameof(HasHistory));
    }

    private AlertDisplayRow Display(MonitorAlert alert) =>
        new(alert.Timestamp.ToLocalTime().ToString("g", Culture), alert.DeviceName,
            MetricName(alert.Metric), SeverityName(alert.Severity), alert.Severity,
            $"{Labels.TriggeredReading} · {Format(alert.Metric, alert.Value)}",
            $"{Labels.TriggerThreshold} · {Format(alert.Metric, alert.Threshold)}");

    private string Format(AlertMetric metric, double value) =>
        $"{ValueForDisplay(metric, value).ToString("0.#", Culture)} {(metric.IsTemperature() ? TemperatureUnit : "%")}";

    private double ValueForDisplay(AlertMetric metric, double celsiusOrPercent) =>
        metric.IsTemperature() && fahrenheit ? celsiusOrPercent * 9 / 5 + 32 : celsiusOrPercent;

    private string MetricName(AlertMetric metric) => Labels.MetricNames[(int)metric];
    private string SeverityName(AlertSeverity severity) => SeverityOptions[(int)severity].Label;
    private void SetStatus(AlertStatus value)
    {
        status = value;
        OnPropertyChanged(nameof(StatusText));
    }

    partial void OnSelectedRuleChanged(AlertRuleEditor? value) => OnPropertyChanged(nameof(ThresholdLabel));
    partial void OnShellRequestFailedChanged(bool value) => OnPropertyChanged(nameof(NotificationStatus));

    private enum AlertStatus { Loading, None, LoadFailed, Saved, SaveFailed, Invalid }
}

public sealed partial class AlertRuleEditor(AlertMetric metric) : ObservableObject
{
    public AlertMetric Metric { get; } = metric;
    [ObservableProperty] private string label = "";
    [ObservableProperty] private bool enabled;
    [ObservableProperty] private string threshold = "";
    [ObservableProperty] private string duration = "";
    [ObservableProperty] private string cooldown = "";
    [ObservableProperty] private AlertSeverity severity;
}

public sealed record AlertSeverityOption(AlertSeverity Value, string Label);

public sealed record AlertDisplayRow(string Time, string Device, string Metric, string Severity, AlertSeverity Level,
    string Reading, string Threshold);
