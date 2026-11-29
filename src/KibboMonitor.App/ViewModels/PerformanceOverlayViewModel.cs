using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KibboMonitor.App.Views;

namespace KibboMonitor.App.ViewModels;

public enum OverlayCorner { UpperLeft, UpperRight, LowerLeft, LowerRight }

[Flags]
public enum OverlaySensors
{
    Fps = 1,
    Frametime = 2,
    Cpu = 4,
    Gpu = 8,
    CpuTemperature = 16,
    GpuTemperature = 32,
    Ram = 64,
    Vram = 128,
    Clock = 256,
    All = Fps | Frametime | Cpu | Gpu | CpuTemperature | GpuTemperature | Ram | Vram | Clock
}

public sealed partial class PerformanceOverlayViewModel : ObservableObject
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string settingsPath;
    private readonly Task loading;
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<OverlaySensors, OverlayMetric> activeMetrics = [];
    private OverlayReadout? latest;
    private PerformanceOverlayWindow? window;
    private bool stopped;
    private PreferenceStatus preferenceStatus;
    private bool showError;

    [ObservableProperty] private bool spanish;
    [ObservableProperty] private bool preferencesReady;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShowOverlayCommand), nameof(HideOverlayCommand))]
    [NotifyPropertyChangedFor(nameof(ToggleOverlayLabel))]
    private bool overlayVisible;

    [ObservableProperty] private OverlayCorner position = OverlayCorner.UpperRight;
    [ObservableProperty] private string monitorId = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScaleFactor))]
    private double sizePercent = 100;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpacityFactor))]
    private double opacityPercent = 88;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FpsVisible), nameof(FrametimeVisible), nameof(CpuVisible), nameof(GpuVisible),
        nameof(CpuTemperatureVisible), nameof(GpuTemperatureVisible), nameof(RamVisible), nameof(VramVisible),
        nameof(ClockVisible), nameof(EmptyMetricsVisibility))]
    private OverlaySensors sensors = OverlaySensors.All;

    [ObservableProperty] private IReadOnlyList<OverlayMetric> metrics = [];
    [ObservableProperty] private IReadOnlyList<OverlayOption<OverlayCorner>> cornerOptions = [];
    [ObservableProperty] private IReadOnlyList<OverlayOption<string>> monitorOptions = [];

    public PerformanceOverlayViewModel(string settingsPath)
    {
        this.settingsPath = Path.GetFullPath(settingsPath);
        clock.Tick += (_, _) => RefreshClock();
        BuildOptions();
        RebuildMetrics();
        loading = LoadPreferencesAsync();
    }

    public double ScaleFactor => SizePercent / 100;
    public double OpacityFactor => OpacityPercent / 100;
    public string ToggleOverlayLabel => OverlayVisible ? Labels.Hide : Labels.Show;
    public string EmptyMetricsMessage => Labels.Empty;
    public Visibility EmptyMetricsVisibility => (Sensors & OverlaySensors.All) == 0 ? Visibility.Visible : Visibility.Collapsed;
    public OverlayLabels Labels => Spanish ? OverlayLabels.Es : OverlayLabels.En;
    public string PreferencesStatus => showError ? Labels.ShowError : preferenceStatus switch
    {
        PreferenceStatus.Saved => Labels.Saved,
        PreferenceStatus.LoadError => Labels.LoadError,
        PreferenceStatus.SaveError => Labels.SaveError,
        _ => ""
    };

    public bool FpsVisible { get => Has(OverlaySensors.Fps); set => Set(OverlaySensors.Fps, value); }
    public bool FrametimeVisible { get => Has(OverlaySensors.Frametime); set => Set(OverlaySensors.Frametime, value); }
    public bool CpuVisible { get => Has(OverlaySensors.Cpu); set => Set(OverlaySensors.Cpu, value); }
    public bool GpuVisible { get => Has(OverlaySensors.Gpu); set => Set(OverlaySensors.Gpu, value); }
    public bool CpuTemperatureVisible { get => Has(OverlaySensors.CpuTemperature); set => Set(OverlaySensors.CpuTemperature, value); }
    public bool GpuTemperatureVisible { get => Has(OverlaySensors.GpuTemperature); set => Set(OverlaySensors.GpuTemperature, value); }
    public bool RamVisible { get => Has(OverlaySensors.Ram); set => Set(OverlaySensors.Ram, value); }
    public bool VramVisible { get => Has(OverlaySensors.Vram); set => Set(OverlaySensors.Vram, value); }
    public bool ClockVisible { get => Has(OverlaySensors.Clock); set => Set(OverlaySensors.Clock, value); }

    public void Update(OverlayReadout readout)
    {
        latest = readout;
        if (OverlayVisible)
            RefreshMeasurements();
    }

    public async Task StopAsync()
    {
        stopped = true;
        HideOverlay();
        ToggleOverlayCommand.NotifyCanExecuteChanged();
        ShowOverlayCommand.NotifyCanExecuteChanged();
        HideOverlayCommand.NotifyCanExecuteChanged();
        await loading;
        if (SavePreferencesCommand.ExecutionTask is { } saving)
            await saving;
    }

    public void RefreshDisplays()
    {
        var selected = MonitorId;
        var options = new List<OverlayOption<string>> { new("", Labels.AutomaticMonitor) };
        foreach (var display in OverlayDisplays.Read().OrderByDescending(item => item.Primary).ThenBy(item => item.Id))
        {
            var shortId = display.Id[(display.Id.LastIndexOf('\\') + 1)..];
            options.Add(new(display.Id, $"{shortId} · {display.Bounds.Width} × {display.Bounds.Height}"));
        }

        if (!string.IsNullOrEmpty(selected) && !options.Any(option => option.Value == selected))
            options.Add(new(selected, Labels.UnavailableMonitor));
        if (!MonitorOptions.SequenceEqual(options))
        {
            MonitorOptions = options;
            MonitorId = selected ?? "";
            OnPropertyChanged(nameof(MonitorId));
        }
    }

    partial void OnSpanishChanged(bool value)
    {
        OnPropertyChanged(nameof(Labels));
        OnPropertyChanged(nameof(ToggleOverlayLabel));
        OnPropertyChanged(nameof(EmptyMetricsMessage));
        OnPropertyChanged(nameof(PreferencesStatus));
        BuildOptions();
        RebuildMetrics();
    }

    partial void OnPositionChanged(OverlayCorner value) => window?.RequestPlacement();
    partial void OnMonitorIdChanged(string value) => window?.RequestPlacement();
    partial void OnSizePercentChanged(double value) => window?.RequestPlacement();
    partial void OnSensorsChanged(OverlaySensors value) => RebuildMetrics();

    [RelayCommand(CanExecute = nameof(CanToggle))]
    private void ToggleOverlay()
    {
        if (OverlayVisible)
            HideOverlay();
        else
            ShowOverlay();
    }

    private bool CanToggle() => !stopped;
    private bool CanShow() => !stopped && !OverlayVisible;
    private bool CanHide() => !stopped && OverlayVisible;

    [RelayCommand(CanExecute = nameof(CanShow))]
    private void ShowOverlay()
    {
        if (!CanShow())
            return;
        RefreshDisplays();
        var overlay = new PerformanceOverlayWindow { DataContext = this };
        overlay.Closed += (_, _) =>
        {
            window = null;
            OverlayVisible = false;
            clock.Stop();
        };
        window = overlay;
        RefreshMeasurements();
        RefreshClock();
        overlay.Show();
        showError = !overlay.Ready;
        OnPropertyChanged(nameof(PreferencesStatus));
        if (showError)
        {
            overlay.Close();
            return;
        }

        OverlayVisible = true;
        ConfigureClock();
    }

    [RelayCommand(CanExecute = nameof(CanHide))]
    private void HideOverlay() => window?.Close();

    [RelayCommand]
    private async Task SavePreferencesAsync()
    {
        if (stopped || !PreferencesReady)
            return;

        var preferences = new OverlayPreferences
        {
            Position = Position,
            MonitorId = MonitorId ?? "",
            SizePercent = Math.Clamp(SizePercent, 75, 175),
            OpacityPercent = Math.Clamp(OpacityPercent, 25, 100),
            Sensors = Sensors & OverlaySensors.All
        };
        var temporary = settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await Task.Run(async () =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(preferences, JsonOptions))
                    .ConfigureAwait(false);
                File.Move(temporary, settingsPath, overwrite: true);
            });
            preferenceStatus = PreferenceStatus.Saved;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            preferenceStatus = PreferenceStatus.SaveError;
            try { await Task.Run(() => File.Delete(temporary)); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        OnPropertyChanged(nameof(PreferencesStatus));
    }

    private async Task LoadPreferencesAsync()
    {
        try
        {
            var text = await File.ReadAllTextAsync(settingsPath);
            if (JsonSerializer.Deserialize<OverlayPreferences>(text) is not { } loaded || stopped)
                return;
            Position = Enum.IsDefined(loaded.Position) ? loaded.Position : OverlayCorner.UpperRight;
            MonitorId = loaded.MonitorId ?? "";
            SizePercent = Math.Clamp(loaded.SizePercent, 75, 175);
            OpacityPercent = Math.Clamp(loaded.OpacityPercent, 25, 100);
            Sensors = loaded.Sensors & OverlaySensors.All;
            RefreshDisplays();
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or System.Security.SecurityException)
        {
            preferenceStatus = PreferenceStatus.LoadError;
            OnPropertyChanged(nameof(PreferencesStatus));
        }
        finally { PreferencesReady = true; }
    }

    private void BuildOptions()
    {
        var selected = Position;
        CornerOptions =
        [
            new(OverlayCorner.UpperLeft, Labels.UpperLeft),
            new(OverlayCorner.UpperRight, Labels.UpperRight),
            new(OverlayCorner.LowerLeft, Labels.LowerLeft),
            new(OverlayCorner.LowerRight, Labels.LowerRight)
        ];
        Position = selected;
        OnPropertyChanged(nameof(Position));
        RefreshDisplays();
    }

    private bool Has(OverlaySensors sensor) => (Sensors & sensor) != 0;

    private void Set(OverlaySensors sensor, bool visible)
    {
        Sensors = visible ? Sensors | sensor : Sensors & ~sensor;
    }

    private void RebuildMetrics()
    {
        activeMetrics.Clear();
        var entries = new (OverlaySensors Sensor, string Label)[]
        {
            (OverlaySensors.Fps, "FPS"), (OverlaySensors.Frametime, Labels.Frametime),
            (OverlaySensors.Cpu, "CPU"), (OverlaySensors.Gpu, "GPU"),
            (OverlaySensors.CpuTemperature, Labels.CpuTemperature), (OverlaySensors.GpuTemperature, Labels.GpuTemperature),
            (OverlaySensors.Ram, "RAM"), (OverlaySensors.Vram, "VRAM"), (OverlaySensors.Clock, Labels.Clock)
        };

        foreach (var (sensor, label) in entries)
            if (Has(sensor))
                activeMetrics.Add(sensor, new(label));

        Metrics = activeMetrics.Values.ToArray();
        if (OverlayVisible)
        {
            RefreshMeasurements();
            RefreshClock();
            ConfigureClock();
        }
        window?.RequestPlacement();
    }

    private void RefreshMeasurements()
    {
        var culture = CultureInfo.GetCultureInfo(Spanish ? "es-UY" : "en-US");
        void Read(OverlaySensors sensor, double? value, string unit, bool temperature = false)
        {
            if (!activeMetrics.TryGetValue(sensor, out var metric))
                return;
            if (value is not { } number || !double.IsFinite(number) || (!temperature && number < 0))
            {
                metric.Value = "N/A";
                return;
            }
            metric.Value = number.ToString("0.#", culture) + unit;
        }

        var fahrenheit = latest?.Fahrenheit == true;
        double? ConvertTemperature(double? celsius) => fahrenheit ? celsius * 1.8 + 32 : celsius;
        var degrees = fahrenheit ? " °F" : " °C";
        Read(OverlaySensors.Fps, latest?.Fps, "");
        Read(OverlaySensors.Frametime, latest?.FrametimeMs, " ms");
        Read(OverlaySensors.Cpu, latest?.CpuPercent, " %");
        Read(OverlaySensors.Gpu, latest?.GpuPercent, " %");
        Read(OverlaySensors.CpuTemperature, ConvertTemperature(latest?.CpuTemperatureC), degrees, temperature: true);
        Read(OverlaySensors.GpuTemperature, ConvertTemperature(latest?.GpuTemperatureC), degrees, temperature: true);
        Read(OverlaySensors.Ram, latest?.RamUsedGiB, " GiB");
        Read(OverlaySensors.Vram, latest?.VramUsedGiB, " GiB");
    }

    private void RefreshClock()
    {
        if (activeMetrics.TryGetValue(OverlaySensors.Clock, out var metric))
            metric.Value = DateTimeOffset.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    }

    private void ConfigureClock()
    {
        if (OverlayVisible && ClockVisible)
            clock.Start();
        else
            clock.Stop();
    }

    private enum PreferenceStatus { None, Saved, LoadError, SaveError }

    private sealed record OverlayPreferences
    {
        public OverlayCorner Position { get; init; } = OverlayCorner.UpperRight;
        public string? MonitorId { get; init; }
        public double SizePercent { get; init; } = 100;
        public double OpacityPercent { get; init; } = 88;
        public OverlaySensors Sensors { get; init; } = OverlaySensors.All;
    }
}

public sealed record OverlayOption<T>(T Value, string Label);

public sealed partial class OverlayMetric(string label) : ObservableObject
{
    [ObservableProperty] private string value = "N/A";
    public string Label { get; } = label;
}

public sealed record OverlayLabels(
    string Description, string Display, string Corner, string Size, string Opacity, string VisibleReadings,
    string UpperLeft, string UpperRight, string LowerLeft, string LowerRight, string AutomaticMonitor,
    string UnavailableMonitor, string Frametime, string CpuTemperature, string GpuTemperature, string Clock,
    string Show, string Hide, string Save, string Saved, string LoadError, string SaveError, string ShowError,
    string Empty)
{
    public static OverlayLabels En { get; } = new(
        "Works with windowed and borderless games. Visibility in exclusive fullscreen depends on the game.",
        "Display", "Position", "Size", "Background opacity", "Visible readings",
        "Top left", "Top right", "Bottom left", "Bottom right", "Primary display",
        "Display unavailable (using primary)", "Frame time", "CPU temp.", "GPU temp.", "Clock",
        "Show overlay", "Hide overlay", "Save overlay settings", "Overlay settings saved.",
        "Overlay settings could not be loaded. Defaults are active.",
        "Overlay settings could not be saved.", "Windows could not create a click-through overlay.",
        "Choose readings in Settings.");

    public static OverlayLabels Es { get; } = new(
        "Funciona en modo ventana y sin bordes. La visibilidad en pantalla completa exclusiva depende del juego.",
        "Pantalla", "Posición", "Tamaño", "Opacidad del fondo", "Lecturas visibles",
        "Arriba a la izquierda", "Arriba a la derecha", "Abajo a la izquierda", "Abajo a la derecha", "Pantalla principal",
        "Pantalla no disponible (se usa la principal)", "Tiempo por cuadro", "Temp. CPU", "Temp. GPU", "Hora",
        "Mostrar overlay", "Ocultar overlay", "Guardar ajustes del overlay", "Ajustes del overlay guardados.",
        "No se pudieron cargar los ajustes del overlay. Se usan los valores predeterminados.",
        "No se pudieron guardar los ajustes del overlay.", "Windows no pudo mostrar el overlay sin capturar clics.",
        "Elegí las lecturas en Configuración.");
}
