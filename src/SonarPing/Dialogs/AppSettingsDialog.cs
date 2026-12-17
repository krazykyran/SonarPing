using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonarPing.Models;

namespace SonarPing.Dialogs;

public static class AppSettingsDialog
{
    public static async Task<bool> ShowAsync(XamlRoot xamlRoot, AppSettings settings)
    {
        var minTray = new ToggleSwitch { Header = "Minimize to tray", IsOn = settings.MinimizeToTray };
        var closeTray = new ToggleSwitch { Header = "Close to tray", IsOn = settings.CloseToTray };
        var notifyOutage = new ToggleSwitch { Header = "Notify on outage", IsOn = settings.NotifyOnOutage };
        var notifyRecovery = new ToggleSwitch { Header = "Notify on recovery", IsOn = settings.NotifyOnRecovery };

        var intervalBox = new NumberBox
        {
            Header = "Default interval (seconds)",
            Minimum = 1,
            Maximum = 3600,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Value = settings.DefaultIntervalSeconds
        };

        var timeoutBox = new NumberBox
        {
            Header = "Default timeout (ms)",
            Minimum = 250,
            Maximum = 30000,
            SmallChange = 250,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Value = settings.DefaultTimeoutMs
        };

        var warnBox = new NumberBox
        {
            Header = "Default warning threshold (ms)",
            Minimum = 1,
            Maximum = 60000,
            SmallChange = 25,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Value = settings.DefaultWarningThresholdMs
        };

        var chartHeightBox = new NumberBox
        {
            Header = "Chart plot height (px)",
            Minimum = 140,
            Maximum = 480,
            SmallChange = 20,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Value = settings.DefaultChartHeight
        };

        var trayGrid = new Grid { ColumnSpacing = 16, RowSpacing = 6 };
        trayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        trayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        trayGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        trayGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(minTray, 0); Grid.SetColumn(minTray, 0);
        Grid.SetRow(closeTray, 0); Grid.SetColumn(closeTray, 1);
        Grid.SetRow(notifyOutage, 1); Grid.SetColumn(notifyOutage, 0);
        Grid.SetRow(notifyRecovery, 1); Grid.SetColumn(notifyRecovery, 1);
        trayGrid.Children.Add(minTray);
        trayGrid.Children.Add(closeTray);
        trayGrid.Children.Add(notifyOutage);
        trayGrid.Children.Add(notifyRecovery);

        var panel = new StackPanel { Spacing = 12, MinWidth = 400 };
        panel.Children.Add(new TextBlock { Text = "System Tray & Alerts", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        panel.Children.Add(trayGrid);
        panel.Children.Add(new TextBlock { Text = "New Host Defaults & Display", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) });
        panel.Children.Add(intervalBox);
        panel.Children.Add(timeoutBox);
        panel.Children.Add(warnBox);
        panel.Children.Add(chartHeightBox);

        var dialog = new ContentDialog
        {
            Title = "App Settings",
            Content = new ScrollViewer { Content = panel, MaxHeight = 520 },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = xamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary)
        {
            return false;
        }

        settings.MinimizeToTray = minTray.IsOn;
        settings.CloseToTray = closeTray.IsOn;
        settings.NotifyOnOutage = notifyOutage.IsOn;
        settings.NotifyOnRecovery = notifyRecovery.IsOn;
        settings.DefaultIntervalSeconds = (int)Math.Clamp(double.IsNaN(intervalBox.Value) ? 5 : intervalBox.Value, 1, 3600);
        settings.DefaultTimeoutMs = (int)Math.Clamp(double.IsNaN(timeoutBox.Value) ? 3000 : timeoutBox.Value, 250, 30000);
        settings.DefaultWarningThresholdMs = (int)Math.Clamp(double.IsNaN(warnBox.Value) ? 200 : warnBox.Value, 1, 60000);
        settings.DefaultChartHeight = Math.Clamp(double.IsNaN(chartHeightBox.Value) ? 220 : chartHeightBox.Value, 140, 480);
        return true;
    }
}
