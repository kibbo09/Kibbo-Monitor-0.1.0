using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using KibboMonitor.App.Themes;
using KibboMonitor.Core.Models;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;

namespace KibboMonitor.App.ViewModels;

public sealed partial class DeviceCard : ObservableObject
{
    private static readonly string[] ByteUnits = ["B", "KiB", "MiB", "GiB", "TiB"];
    private readonly ObservableCollection<ObservablePoint> trend = [];
    private readonly ObservableCollection<ObservablePoint> secondaryTrend = [];
    private readonly DateTimeOffset started;
    private DateTimeOffset? lastSample;

    [ObservableProperty] private string name = "";
    [ObservableProperty] private string summary = "";
    [ObservableProperty] private string issue = "";
    [ObservableProperty] private bool hasTrend;
    [ObservableProperty] private IReadOnlyList<SensorRow> rows = [];
    [ObservableProperty] private IReadOnlyList<SensorRow> facts = [];
    [ObservableProperty] private string sensorLabel = "";
    [ObservableProperty] private string chartNote = "";

    public DeviceCard(DeviceReading device, DateTimeOffset timestamp)
    {
        Id = device.Id;
        Kind = device.Kind;
        started = timestamp;
        Series = Kind is DeviceKind.Network or DeviceKind.Storage
            ? [CreateLine(trend), CreateLine(secondaryTrend)]
            : [CreateLine(trend)];
        ApplyPalette();
    }

    public string Id { get; }
    public DeviceKind Kind { get; }
    public ISeries[] Series { get; }
    public Axis[] XAxes { get; } = [new Axis { IsVisible = false }];
    public Axis[] YAxes { get; } = [new Axis { IsVisible = false, MinLimit = 0 }];

    public void ApplyPalette()
    {
        ((LineSeries<ObservablePoint>)Series[0]).Stroke = new SolidColorPaint(ThemePalette.ChartColor("Accent"), 2);
        if (Series.Length == 2)
            ((LineSeries<ObservablePoint>)Series[1]).Stroke = new SolidColorPaint(ThemePalette.ChartColor("ChartSecondary"), 2);
    }

    public void Update(DeviceReading device, DateTimeOffset timestamp, bool fahrenheit, bool spanish)
    {
        Name = device.Name;
        Issue = device.Issue is null ? "" :
            (spanish ? "Lectura parcial" : "Partial reading") + $" ({device.Issue})";
        Summary = device.Primary is { } primary ? Format(primary, fahrenheit, spanish) : "N/A";
        SensorLabel = spanish ? "Sensores" : "Sensors";
        var storageRead = Kind == DeviceKind.Storage ? FindThroughput(device, "/read") : null;
        var first = storageRead ?? device.Primary;
        var second = Kind switch
        {
            DeviceKind.Network => FindThroughput(device, "/upload"),
            DeviceKind.Storage when storageRead is not null => FindThroughput(device, "/write"),
            _ => null
        };
        ChartNote = Kind switch
        {
            DeviceKind.Network when second is not null =>
                spanish ? "Descarga (rojo) · Subida (gris)" : "Download (red) · Upload (gray)",
            DeviceKind.Storage when second is not null =>
                spanish ? "Lectura (rojo) · Escritura (gris)" : "Read (red) · Write (gray)",
            _ => ""
        };
        HasTrend |= first?.Value is not null || second?.Value is not null;
        if (lastSample != timestamp)
        {
            if (HasTrend)
            {
                var elapsed = (timestamp - started).TotalSeconds;
                AppendPoint(trend, elapsed, first?.Value);
                if (secondaryTrend.Count > 0 || second?.Value is not null)
                    AppendPoint(secondaryTrend, elapsed, second?.Value);
            }
            lastSample = timestamp;
        }
        Rows = device.Sensors
            .Select(sensor => new SensorRow(spanish ? sensor.SpanishName ?? sensor.Name : sensor.Name,
                Format(sensor, fahrenheit, spanish))).ToArray();
        Facts = device.Facts?.Select(fact => new SensorRow(
            spanish ? fact.SpanishName ?? fact.Name : fact.Name,
            (spanish ? fact.SpanishValue ?? fact.Value : fact.Value) ?? "N/A")).ToArray() ?? [];
    }

    private static SensorReading? FindThroughput(DeviceReading device, string suffix) =>
        device.Sensors.FirstOrDefault(sensor =>
            sensor.Type == "Throughput" && sensor.Id.EndsWith(suffix, StringComparison.Ordinal));

    private static void AppendPoint(ObservableCollection<ObservablePoint> points, double elapsed, double? value)
    {
        points.Add(new ObservablePoint(elapsed, value));
        while (points.Count > 1 && points[0].X < elapsed - 180)
            points.RemoveAt(0);
    }

    private static LineSeries<ObservablePoint> CreateLine(ObservableCollection<ObservablePoint> points) =>
        new()
        {
            Values = points,
            Fill = null,
            GeometrySize = 0,
            LineSmoothness = 0
        };

    private static string Format(SensorReading sensor, bool fahrenheit, bool spanish)
    {
        if (sensor.Value is not { } value)
            return "N/A";

        var unit = sensor.Type switch
        {
            "Temperature" => fahrenheit ? "°F" : "°C",
            "Load" or "Control" or "Level" => "%",
            "Clock" => "MHz",
            "Frequency" => "Hz",
            "Power" => "W",
            "Fan" => "RPM",
            "Voltage" => "V",
            "Current" => "A",
            "Data" => "GB",
            "GiB" => "GiB",
            "SmallData" => "MB",
            "Throughput" => "B/s",
            "DataBytes" => "B",
            "LinkSpeed" => "bit/s",
            "Factor" => "×",
            _ => ""
        };
        if (sensor.Type == "Temperature" && fahrenheit)
            value = value * 1.8 + 32;
        if (sensor.Type is "Throughput" or "DataBytes")
        {
            var suffix = sensor.Type == "Throughput" ? "/s" : "";
            var scale = 0;
            while (value >= 1024 && scale < ByteUnits.Length - 1)
            {
                value /= 1024;
                scale++;
            }
            unit = ByteUnits[scale] + suffix;
        }
        if (sensor.Type == "LinkSpeed" && value >= 1_000_000)
            (value, unit) = value >= 1_000_000_000 ? (value / 1_000_000_000, "Gbit/s") : (value / 1_000_000, "Mbit/s");
        var culture = CultureInfo.GetCultureInfo(spanish ? "es-UY" : "en-US");
        return $"{value.ToString("0.##", culture)} {unit}".TrimEnd();
    }
}

public sealed record SensorRow(string Name, string Value);
