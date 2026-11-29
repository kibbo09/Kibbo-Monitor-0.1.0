using System.Windows;
using System.Windows.Media;
using SkiaSharp;

namespace KibboMonitor.App.Themes;

internal static class ThemePalette
{
    public static void Apply(bool light)
    {
        var palettes = Application.Current.Resources.MergedDictionaries;
        var path = light ? "Light.xaml" : "Dark.xaml";
        var replacement = new ResourceDictionary
        {
            Source = new Uri($"/KibboMonitor.App;component/Themes/{path}", UriKind.Relative)
        };
        palettes[0] = replacement;
    }

    public static SKColor ChartColor(string key)
    {
        var color = ((SolidColorBrush)Application.Current.FindResource(key)).Color;
        return new SKColor(color.R, color.G, color.B, color.A);
    }
}
