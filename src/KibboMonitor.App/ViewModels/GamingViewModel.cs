using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KibboMonitor.Core.Models;
using KibboMonitor.Hardware.Gaming;
using KibboMonitor.Infrastructure.Gaming;
using Microsoft.Win32;

namespace KibboMonitor.App.ViewModels;

public sealed partial class GamingViewModel : ObservableObject
{
    private readonly GameDetector detector;
    private readonly GamingSessionStore store;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly CancellationTokenSource stop;
    private readonly Dictionary<(int Pid, DateTimeOffset Started), GameCandidate> ignored = [];
    private GameSessionAccumulator? live;
    private Task? scanTask;
    private Task? finishTask;
    private Task? stopTask;
    private Task<FrameCaptureUpdate>? capture;
    private CancellationTokenSource? cancelCapture;
    private FrameCaptureState? captureState;
    private bool steamRunning;
    private bool scanned;
    private bool scanFailed;
    private bool spanish;
    private bool fahrenheit;
    private DateTimeOffset? lastAcceptedSample;
    private GameAction action;

    public GamingViewModel(GameDetector detector, GamingSessionStore store, CancellationToken shutdown)
    {
        this.detector = detector;
        this.store = store;
        stop = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
    }

    [ObservableProperty] private bool autoTrack = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SelectPresentMonCommand))]
    private bool usePresentMon;

    [ObservableProperty] private string presentMonPath = "";
    [ObservableProperty] private IReadOnlyList<GameChoice> candidates = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartSessionCommand))]
    private GameChoice? selectedGame;

    [ObservableProperty] private GameSessionRecord? current;
    [ObservableProperty] private FrameMetrics? frameTelemetry;
    [ObservableProperty] private IReadOnlyList<SessionChoice> sessions = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportSessionCommand))]
    private SessionChoice? selectedSession;

    [ObservableProperty] private IReadOnlyList<GameStatRow> metrics = [];
    [ObservableProperty] private bool isTracking;
    [ObservableProperty] private bool isFinishing;

    public GamingLabels Labels => spanish ? GamingLabels.Es : GamingLabels.En;
    public bool CanConfigureCapture => !IsTracking && !IsFinishing;
    public bool CanShowLiveSession => IsTracking && SelectedSession is not null;
    public double? CurrentFps => FrameTelemetry?.CurrentFps;
    public double? CurrentFrameTimeMs => FrameTelemetry?.CurrentFrameTimeMs;
    public string? CurrentGameTitle => Current?.GameTitle;
    public string MetricHeading => SelectedSession?.Record.GameTitle ?? CurrentGameTitle ?? Labels.NoSession;
    public string CurrentFpsLabel => Format(CurrentFps, "FPS");
    public string CurrentFrametimeLabel => Format(CurrentFrameTimeMs, "ms");
    public string FrameSummary
    {
        get
        {
            var frames = (SelectedSession?.Record ?? Current)?.Frames;
            var estimated = frames?.PercentilesEstimated == true ? " (est.)" : "";
            return $"{Text("FPS promedio", "Average FPS")}: {Format(frames?.AverageFps, "FPS")} · " +
                $"P95: {Format(frames?.P95FrameTimeMs, "ms")} · P99: {Format(frames?.P99FrameTimeMs, "ms")}{estimated}";
        }
    }
    public string CaptureExecutableLabel => string.IsNullOrWhiteSpace(PresentMonPath)
        ? Text("No se seleccionó un ejecutable", "No executable selected") : PresentMonPath;

    public string SteamStatus => !scanned
        ? Text("Buscando procesos de Steam…", "Checking for Steam processes…")
        : steamRunning ? Text("Cliente de Steam detectado", "Steam client detected")
            : Text("Cliente de Steam no detectado", "Steam client not detected");

    public string DetectionStatus => scanFailed
        ? Text("No se pudo leer la lista de procesos. Reintentando.", "The process list was unavailable. Retrying.")
        : IsFinishing ? Text("Guardando sesión…", "Saving session…")
        : Current is { } session
            ? $"{session.GameTitle} · PID {session.ProcessId} · {DurationText(session.Duration)}"
            : Candidates.Count == 0
                ? Text("No hay aplicaciones de escritorio detectadas.", "No running desktop applications detected.")
                : Text("Seleccioná una aplicación para iniciar una sesión manual.", "Select an application to begin a manual session.");

    public string CaptureStatus => captureState switch
    {
        FrameCaptureState.WaitingForFrames => Text("PresentMon está esperando cuadros.", "PresentMon is waiting for frames."),
        FrameCaptureState.Capturing => Text("PresentMon está midiendo la cadencia de presentación.", "PresentMon is measuring presentation cadence."),
        FrameCaptureState.NoFrames => Text("PresentMon no recibió cuadros de este proceso.", "PresentMon received no frames for this process."),
        FrameCaptureState.Completed => Text("Captura de PresentMon finalizada.", "PresentMon capture ended."),
        FrameCaptureState.MissingExecutable => Text("Seleccioná un ejecutable de PresentMon para habilitar FPS.", "Select a PresentMon executable to enable FPS."),
        FrameCaptureState.TargetUnavailable => Text("El proceso ya no está disponible para capturar.", "The process is no longer available to capture."),
        FrameCaptureState.IncompatibleOutput => Text("La salida de esta versión de PresentMon es incompatible.", "This PresentMon output format is incompatible."),
        FrameCaptureState.AccessDenied => Text("Windows denegó el acceso a la sesión ETW.", "Windows denied access to the ETW session."),
        FrameCaptureState.Failed => Text("No se pudo iniciar o completar la captura de PresentMon.", "PresentMon capture could not start or complete."),
        _ => UsePresentMon
            ? Text("PresentMon se iniciará con la próxima sesión.", "PresentMon will start with the next session.")
            : Text("Captura de FPS desactivada. Los sensores del equipo siguen disponibles.",
                "FPS capture is off. System sensors are still available.")
    };

    public string ActionStatus => action switch
    {
        GameAction.ExportSaved => Text("Estadísticas exportadas.", "Statistics exported."),
        GameAction.ExportFailed => Text("No se pudieron exportar las estadísticas.", "Statistics could not be exported."),
        GameAction.SessionSaved => Text("Sesión guardada.", "Session saved."),
        GameAction.SessionSaveFailed => Text("Falló el guardado. Podés exportar la sesión desde esta vista.",
            "Saving failed. You can export this session from this view."),
        GameAction.HistoryUnavailable => Text("El historial de sesiones no está disponible.", "Session history is unavailable."),
        GameAction.TargetExited => Text("La aplicación seleccionada ya se cerró.", "The selected application has exited."),
        _ => ""
    };

    public void Start() => scanTask ??= ScanAsync();

    public Task StopAsync() => stopTask ??= StopCoreAsync();

    public void SetDisplayPreferences(bool spanish, bool fahrenheit)
    {
        if (this.spanish == spanish && this.fahrenheit == fahrenheit)
            return;
        this.spanish = spanish;
        this.fahrenheit = fahrenheit;
        foreach (var property in new[] { nameof(Labels), nameof(SteamStatus), nameof(DetectionStatus),
            nameof(CaptureStatus), nameof(ActionStatus), nameof(CaptureExecutableLabel), nameof(MetricHeading),
            nameof(CurrentFpsLabel), nameof(CurrentFrametimeLabel) })
            OnPropertyChanged(property);
        RefreshMetrics();
    }

    public void AcceptSnapshot(Snapshot snapshot)
    {
        if (lastAcceptedSample is { } last && snapshot.Timestamp <= last)
            return;

        lastAcceptedSample = snapshot.Timestamp;
        if (live is null || IsFinishing || snapshot.Timestamp < live.StartedAt)
            return;
        live.Add(GameHardwareReading.FromSnapshot(snapshot));
        PublishCurrent();
    }

    private async Task ScanAsync()
    {
        try
        {
            try
            {
                var history = await Task.Run(() => store.LoadAsync(stop.Token), stop.Token);
                UpdateHistory(history);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                SetAction(GameAction.HistoryUnavailable, error);
            }

            while (!stop.IsCancellationRequested)
            {
                var tracked = live?.Game;
                try
                {
                    var scan = await Task.Run(() => detector.Scan(tracked, stop.Token), stop.Token);
                    stop.Token.ThrowIfCancellationRequested();
                    await ApplyScanAsync(scan, tracked);
                    scanFailed = false;
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    System.Diagnostics.Trace.TraceWarning("Game scan failed: {0}", error.GetType().Name);
                    scanFailed = true;
                }

                OnPropertyChanged(nameof(DetectionStatus));
                await Task.Delay(TimeSpan.FromSeconds(3), stop.Token);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private async Task ApplyScanAsync(GameScan scan, GameCandidate? tracked)
    {
        steamRunning = scan.SteamRunning;
        scanned = true;
        OnPropertyChanged(nameof(SteamStatus));
        var choices = scan.Candidates.Select(game => new GameChoice(game)).ToArray();
        if (!Candidates.SequenceEqual(choices))
        {
            var previouslySelected = SelectedGame?.Game;
            Candidates = choices;
            SelectedGame = choices.FirstOrDefault(choice => Same(choice.Game, previouslySelected))
                ?? choices.FirstOrDefault(choice => choice.Game.IsSteamGame) ?? choices.FirstOrDefault();
        }

        if (live is not null && Same(live.Game, tracked) && !scan.TrackedProcessRunning)
            await FinishSessionAsync(ignoreAutoTrack: false);

        foreach (var entry in ignored.Where(entry => !scan.Candidates.Any(game => Same(game, entry.Value))).ToArray())
        {
            if (!GameDetector.IsTrackingTargetAlive(entry.Value))
                ignored.Remove(entry.Key);
        }

        if (live is null && !IsFinishing && AutoTrack &&
            scan.Candidates.FirstOrDefault(game => game.IsSteamGame && game.IsForeground &&
                !ignored.ContainsKey((game.ProcessId, game.ProcessStartedAt))) is { } foreground)
            BeginSession(foreground);
        PublishCurrent();
    }

    private bool CanStart() => !IsTracking && !IsFinishing && SelectedGame is not null && !stop.IsCancellationRequested;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartSessionAsync()
    {
        if (!CanStart() || SelectedGame is not { } choice)
            return;
        var game = choice.Game;
        if (!await Task.Run(() => GameDetector.IsTrackingTargetAlive(game)))
        {
            SetAction(GameAction.TargetExited);
            return;
        }
        if (CanStart())
        {
            ignored.Remove((game.ProcessId, game.ProcessStartedAt));
            BeginSession(game);
        }
    }

    private void BeginSession(GameCandidate game)
    {
        if (stop.IsCancellationRequested)
            return;

        var session = new GameSessionAccumulator(game);
        live = session;
        SelectedSession = null;
        IsTracking = true;
        FrameTelemetry = null;
        captureState = UsePresentMon ? FrameCaptureState.WaitingForFrames : null;
        OnPropertyChanged(nameof(CaptureStatus));
        SetAction(GameAction.None);
        PublishCurrent();

        if (!UsePresentMon || string.IsNullOrWhiteSpace(PresentMonPath))
        {
            if (UsePresentMon)
                ApplyCaptureUpdate(session, new(FrameCaptureState.MissingExecutable));
            return;
        }

        cancelCapture = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        capture = CaptureAsync(session, PresentMonPath, cancelCapture.Token);
    }

    private async Task<FrameCaptureUpdate> CaptureAsync(GameSessionAccumulator session, string path, CancellationToken cancellationToken)
    {
        FrameCaptureUpdate update;
        var captureFinished = false;
        try
        {
            update = await Task.Run(() => PresentMonCapture.CaptureAsync(path, session.Game.ProcessId,
                session.Game.ProcessStartedAt, reading =>
                {
                    if (!dispatcher.HasShutdownStarted)
                        _ = dispatcher.InvokeAsync(() =>
                        {
                            if (!captureFinished)
                                ApplyCaptureUpdate(session, reading);
                        }, DispatcherPriority.Background);
                }, cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            update = new(FrameCaptureState.Completed, FrameTelemetry);
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("PresentMon failed: {0}", error.GetType().Name);
            update = new(FrameCaptureState.Failed);
        }
        if (update.Metrics is { } frames)
            update = update with { Metrics = frames with { CurrentFps = null, CurrentFrameTimeMs = null } };
        captureFinished = true;
        ApplyCaptureUpdate(session, update);
        return update;
    }

    private void ApplyCaptureUpdate(GameSessionAccumulator session, FrameCaptureUpdate update)
    {
        if (!ReferenceEquals(session, live))
            return;
        captureState = update.State;
        FrameTelemetry = update.Metrics;
        OnPropertyChanged(nameof(CaptureStatus));
        PublishCurrent();
    }

    private bool CanEnd() => IsTracking && !IsFinishing;

    [RelayCommand(CanExecute = nameof(CanEnd))]
    private Task EndSessionAsync() => FinishSessionAsync(ignoreAutoTrack: true);

    private Task FinishSessionAsync(bool ignoreAutoTrack)
    {
        if (finishTask is { IsCompleted: false })
            return finishTask;
        return live is { } session
            ? finishTask = FinishCoreAsync(session, ignoreAutoTrack)
            : Task.CompletedTask;
    }

    private async Task FinishCoreAsync(GameSessionAccumulator session, bool ignoreAutoTrack)
    {
        IsFinishing = true;
        OnPropertyChanged(nameof(DetectionStatus));
        var finished = session.Report(FrameTelemetry);
        if (ignoreAutoTrack)
            ignored[(session.Game.ProcessId, session.Game.ProcessStartedAt)] = session.Game;
        try
        {
            if (cancelCapture is not null)
                await cancelCapture.CancelAsync();
            if (capture is not null)
            {
                var outcome = await capture;
                finished = finished with { Frames = outcome.Metrics ?? finished.Frames };
            }
            if (finished.Frames is { } aggregate)
                finished = finished with { Frames = aggregate with { CurrentFps = null, CurrentFrameTimeMs = null } };

            IReadOnlyList<GameSessionRecord> history;
            try
            {
                history = await Task.Run(() => store.SaveAsync(finished, CancellationToken.None));
                SetAction(GameAction.SessionSaved);
            }
            catch (Exception error)
            {
                history = Sessions.Select(item => item.Record).Prepend(finished).ToArray();
                SetAction(GameAction.SessionSaveFailed, error);
            }
            UpdateHistory(history, finished.Id);
        }
        finally
        {
            cancelCapture?.Dispose();
            cancelCapture = null;
            capture = null;
            live = null;
            Current = null;
            IsTracking = false;
            IsFinishing = false;
            FrameTelemetry = null;
            captureState = null;
            OnPropertyChanged(nameof(CaptureStatus));
            OnPropertyChanged(nameof(DetectionStatus));
        }
    }

    private async Task StopCoreAsync()
    {
        await stop.CancelAsync();
        if (scanTask is not null)
            await scanTask;
        await FinishSessionAsync(ignoreAutoTrack: false);
        stop.Dispose();
    }

    private bool CanSelectPresentMon() => CanConfigureCapture && UsePresentMon;

    [RelayCommand(CanExecute = nameof(CanSelectPresentMon))]
    private void SelectPresentMon()
    {
        var dialog = new OpenFileDialog
        {
            Title = Text("Seleccionar PresentMon CLI", "Select PresentMon CLI"),
            CheckFileExists = true,
            Filter = "PresentMon (*.exe)|PresentMon*.exe"
        };
        if (dialog.ShowDialog(System.Windows.Application.Current.MainWindow) == true)
            PresentMonPath = dialog.FileName;
    }

    private bool CanExport() => SelectedSession is not null;

    [RelayCommand(CanExecute = nameof(CanShowLiveSession))]
    private void ShowLiveSession() => SelectedSession = null;

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportSessionAsync()
    {
        if (SelectedSession is not { } selection)
            return;
        var dialog = new SaveFileDialog
        {
            Title = Text("Exportar estadísticas", "Export session statistics"),
            FileName = $"kibbo-session-{selection.Record.StartedAt:yyyyMMdd-HHmm}",
            DefaultExt = ".json",
            Filter = "JSON (*.json)|*.json|CSV (*.csv)|*.csv"
        };
        if (dialog.ShowDialog(System.Windows.Application.Current.MainWindow) != true)
            return;
        try
        {
            await Task.Run(() => store.ExportAsync(selection.Record, dialog.FileName, dialog.FilterIndex == 2, stop.Token));
            SetAction(GameAction.ExportSaved);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error)
        {
            SetAction(GameAction.ExportFailed, error);
        }
    }

    partial void OnUsePresentMonChanged(bool value) => OnPropertyChanged(nameof(CaptureStatus));
    partial void OnPresentMonPathChanged(string value) => OnPropertyChanged(nameof(CaptureExecutableLabel));
    partial void OnCurrentChanged(GameSessionRecord? value)
    {
        OnPropertyChanged(nameof(CurrentGameTitle));
        OnPropertyChanged(nameof(DetectionStatus));
        RefreshMetrics();
    }

    partial void OnFrameTelemetryChanged(FrameMetrics? value)
    {
        OnPropertyChanged(nameof(CurrentFps));
        OnPropertyChanged(nameof(CurrentFrameTimeMs));
        OnPropertyChanged(nameof(CurrentFpsLabel));
        OnPropertyChanged(nameof(CurrentFrametimeLabel));
    }

    partial void OnSelectedSessionChanged(SessionChoice? value)
    {
        OnPropertyChanged(nameof(CanShowLiveSession));
        ShowLiveSessionCommand.NotifyCanExecuteChanged();
        RefreshMetrics();
    }
    partial void OnIsTrackingChanged(bool value) => UpdateSessionCommands();
    partial void OnIsFinishingChanged(bool value) => UpdateSessionCommands();

    private void UpdateSessionCommands()
    {
        OnPropertyChanged(nameof(CanConfigureCapture));
        OnPropertyChanged(nameof(CanShowLiveSession));
        StartSessionCommand.NotifyCanExecuteChanged();
        EndSessionCommand.NotifyCanExecuteChanged();
        SelectPresentMonCommand.NotifyCanExecuteChanged();
        ShowLiveSessionCommand.NotifyCanExecuteChanged();
    }

    private void UpdateHistory(IEnumerable<GameSessionRecord> records, Guid? selected = null)
    {
        var id = selected ?? SelectedSession?.Record.Id;
        Sessions = records.Select(record => new SessionChoice(record)).ToArray();
        SelectedSession = Sessions.FirstOrDefault(item => item.Record.Id == id);
    }

    private void PublishCurrent()
    {
        if (live is not null && !IsFinishing)
            Current = live.Report(FrameTelemetry);
    }

    private void SetAction(GameAction value, Exception? error = null)
    {
        if (error is not null)
            System.Diagnostics.Trace.TraceWarning("Gaming session operation failed: {0}", error.GetType().Name);
        action = value;
        OnPropertyChanged(nameof(ActionStatus));
    }

    private void RefreshMetrics()
    {
        OnPropertyChanged(nameof(MetricHeading));
        OnPropertyChanged(nameof(FrameSummary));
        if ((SelectedSession?.Record ?? Current) is not { } session)
        {
            Metrics = [];
            return;
        }

        var temperatureUnit = fahrenheit ? "°F" : "°C";
        Metrics =
        [
            FromSummary(Text("CPU del sistema", "System CPU"), session.CpuUsagePercent, "%"),
            FromSummary(Text("GPU más activa", "Most active GPU"), session.GpuUsagePercent, "%"),
            FromSummary(Text("Temperatura de CPU", "CPU temperature"), session.CpuTemperatureC, temperatureUnit),
            FromSummary(Text("Temperatura de GPU", "GPU temperature"), session.GpuTemperatureC, temperatureUnit),
            FromSummary(Text("RAM del sistema", "System RAM"), session.RamUsedGiB, "GiB"),
            FromSummary(Text("VRAM de la GPU activa", "Active GPU VRAM"), session.VramUsedGiB, "GiB")
        ];
    }

    private GameStatRow FromSummary(string label, SessionMeasurement summary, string unit) =>
        new(label, Format(summary.Average, unit), Format(summary.Maximum, unit));

    private string Format(double? value, string unit)
    {
        if (value is not { } number)
            return "N/A";
        if (unit == "°F")
            number = number * 1.8 + 32;
        return $"{number.ToString("0.##", CultureInfo.GetCultureInfo(spanish ? "es-UY" : "en-US"))} {unit}";
    }

    private string Text(string spanishText, string englishText) => spanish ? spanishText : englishText;

    private static bool Same(GameCandidate? first, GameCandidate? second) =>
        first is not null && second is not null && first.ProcessId == second.ProcessId && first.ProcessStartedAt == second.ProcessStartedAt;

    internal static string DurationText(TimeSpan duration) =>
        duration.ToString(duration.Days > 0 ? @"d\.hh\:mm\:ss" : @"hh\:mm\:ss", CultureInfo.InvariantCulture);

    private enum GameAction { None, ExportSaved, ExportFailed, SessionSaved, SessionSaveFailed, HistoryUnavailable, TargetExited }
}

public sealed record GameChoice(GameCandidate Game)
{
    public string Label => $"{Game.Name} · {(Game.IsSteamGame ? "Steam · " : "")}PID {Game.ProcessId}";
}

public sealed record SessionChoice(GameSessionRecord Record)
{
    public string Label => $"{Record.GameTitle} · {Record.StartedAt.ToLocalTime():g} · {GamingViewModel.DurationText(Record.Duration)}";
}

public sealed record GameStatRow(string Name, string Average, string Maximum);

public sealed record GamingLabels(string Target, string AutoTrack, string Start, string End, string EnableCapture,
    string SelectPresentMon, string Fps, string Frametime, string NoSession, string Average, string Maximum,
    string RecentSessions, string Export, string ShowLive, string SourceNote)
{
    public static GamingLabels En { get; } = new(
        "Running game or application", "Track recognized Steam games on focus", "Start session", "End session",
        "Capture FPS with PresentMon", "Choose PresentMon CLI…", "Present FPS", "Frametime",
        "Session statistics", "Average", "Maximum", "Recent sessions", "Export session…", "Show active session",
        "Hardware readings cover the system and its most active GPU. FPS and frametime measure Present() calls.");

    public static GamingLabels Es { get; } = new(
        "Juego o aplicación en ejecución", "Iniciar sesión al enfocar un juego de Steam reconocido", "Iniciar sesión", "Terminar sesión",
        "Capturar FPS con PresentMon", "Elegir PresentMon CLI…", "FPS de presentación", "Frametime",
        "Estadísticas de sesión", "Promedio", "Máximo", "Sesiones recientes", "Exportar sesión…", "Mostrar sesión activa",
        "Los sensores corresponden al sistema y a la GPU más activa. Los FPS y el frametime miden llamadas a Present().");
}
