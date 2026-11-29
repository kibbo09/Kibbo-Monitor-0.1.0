using System;
using System.Windows.Controls;
using KibboMonitor.App.ViewModels;

namespace KibboMonitor.App.Views;

public partial class OverlaySettingsView : UserControl
{
    public OverlaySettingsView() => InitializeComponent();

    private void DisplayListOpened(object sender, EventArgs e)
    {
        if (DataContext is PerformanceOverlayViewModel model)
            model.RefreshDisplays();
    }
}
