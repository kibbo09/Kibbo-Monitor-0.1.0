using System.Windows;
using LiveChartsCore.SkiaSharpView.WPF;

namespace KibboMonitor.App.Controls;

public sealed class ThemedCartesianChart : CartesianChart
{
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == BackgroundProperty && IsLoaded)
            CoreChart.Update();
    }
}
