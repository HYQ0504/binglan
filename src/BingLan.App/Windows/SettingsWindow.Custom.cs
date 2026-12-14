using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{

    private void WeatherForecastDays_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loadingComponentEditor && _selectedComponentEntry?.Kind == DesktopComponentKind.Weather)
        {
            _componentApplyTimer.Stop();
            ApplySelectedComponent(refreshList: false);
        }
    }
}
