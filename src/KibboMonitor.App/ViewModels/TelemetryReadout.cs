using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace KibboMonitor.App.ViewModels;

public sealed partial class TelemetryReadout : ObservableObject
{
    [ObservableProperty] private string name = "";
    [ObservableProperty] private string detail = "N/A";
    [ObservableProperty] private string valueLabel = "N/A";
    [ObservableProperty] private double value;
    [ObservableProperty] private bool available;

    public void Update(string name, double? reading, string detail, CultureInfo culture)
    {
        Name = name;
        Detail = detail;
        Available = reading is >= 0 and <= 100;
        Value = Available ? reading!.Value : 0;
        ValueLabel = Available ? $"{Value.ToString("0.#", culture)} %" : "N/A";
    }
}
