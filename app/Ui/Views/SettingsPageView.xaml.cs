using System;
using System.Windows;
using System.Windows.Controls;
using Nitrous.Managers;
using UserControl = System.Windows.Controls.UserControl;

namespace Nitrous.Ui.Views;

public partial class SettingsPageView : UserControl
{
    private bool _usbChargingOn;
    private int _usbChargingFloor = 30;
    private bool _usbChargingAvailable;
    private bool _usbChargingLoading = true;
    private bool _expertModeLoading = true;

    public SettingsPageView()
    {
        InitializeComponent();
        SettingsVersionText.Text = $"Nitrous {UpdateManager.CurrentVersion}";
        InitializeExpertMode();
        PopulateUsbChargingFloorOptions();

        if (NvidiaGpuManager.IsTestHost())
        {
            ApplyUsbChargingState(AcerWmiManager.GetUsbCharging());
        }
        else
        {
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var state = AcerWmiManager.GetUsbCharging();
                    if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                    {
                        Dispatcher.InvokeAsync(() => ApplyUsbChargingState(state));
                    }
                }
                catch (Exception ex)
                {
                    LogManager.Debug($"Async USB charging probe failed: {ex.Message}", "SettingsView");
                }
            });
        }
    }

    public TextBlock VersionTextElement => SettingsVersionText;

    private void InitializeExpertMode()
    {
        _expertModeLoading = true;
        try
        {
            TogExpertMode.IsChecked = SettingsManager.Get("ExpertMode", 0) == 1;
        }
        finally
        {
            _expertModeLoading = false;
        }
    }

    private void ExpertMode_Toggled(object sender, RoutedEventArgs e)
    {
        if (_expertModeLoading) return;
        bool on = TogExpertMode.IsChecked == true;
        SettingsManager.Save("ExpertMode", on ? 1 : 0);
        if (DataContext is DashboardViewModel vm)
        {
            vm.SyncSettings();
        }
        LogManager.Info($"Expert mode {(on ? "enabled" : "disabled")}", "SettingsPage");
    }

    private void PopulateUsbChargingFloorOptions()
    {
        UsbChargingFloorBox.Items.Clear();
        foreach (var floor in AcerWmiProtocol.UsbChargingFloors)
        {
            UsbChargingFloorBox.Items.Add($"{floor}%");
        }
    }

    private void InitializeUsbCharging()
    {
        PopulateUsbChargingFloorOptions();
        ApplyUsbChargingState(AcerWmiManager.GetUsbCharging());
    }

    private void ApplyUsbChargingState(AcerWmiManager.UsbChargingState? state)
    {
        _usbChargingLoading = true;
        try
        {
            _usbChargingAvailable = state != null;

            TogUsbCharging.IsEnabled = _usbChargingAvailable;
            UsbChargingFloorBox.IsEnabled = _usbChargingAvailable;

            if (state is { } current)
            {
                _usbChargingOn = current.On;
                TogUsbCharging.IsChecked = current.On;
                _usbChargingFloor = current.Floor ?? 30;
                UsbChargingFloorBox.SelectedIndex = Array.IndexOf(AcerWmiProtocol.UsbChargingFloors, _usbChargingFloor);
            }
            else
            {
                _usbChargingOn = false;
                TogUsbCharging.IsChecked = false;
                UsbChargingFloorBox.SelectedIndex = Array.IndexOf(AcerWmiProtocol.UsbChargingFloors, 30);
                TogUsbCharging.ToolTip = "This laptop firmware does not support power-off USB charging controls via WMI.";
                UsbChargingFloorBox.ToolTip = TogUsbCharging.ToolTip;
            }
        }
        finally
        {
            _usbChargingLoading = false;
        }
    }

    private void UsbCharging_Toggled(object sender, RoutedEventArgs e)
    {
        if (_usbChargingLoading || !_usbChargingAvailable) return;
        ApplyUsbCharging(_usbChargingOn, _usbChargingFloor);
    }

    private void UsbChargingFloor_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_usbChargingLoading || !_usbChargingAvailable) return;
        if (UsbChargingFloorBox.SelectedIndex >= 0)
        {
            int prevFloor = _usbChargingFloor;
            _usbChargingFloor = AcerWmiProtocol.UsbChargingFloors[UsbChargingFloorBox.SelectedIndex];
            ApplyUsbCharging(_usbChargingOn, prevFloor);
        }
    }

    private void ApplyUsbCharging(bool prevOn, int prevFloor)
    {
        bool on = TogUsbCharging.IsChecked == true;
        if (AcerWmiManager.SetUsbCharging(on, _usbChargingFloor))
        {
            _usbChargingOn = on;
        }
        else
        {
            LogManager.Warn("Failed to update USB charging settings", "SettingsPage");
            _usbChargingLoading = true;
            try
            {
                _usbChargingOn = prevOn;
                _usbChargingFloor = prevFloor;
                TogUsbCharging.IsChecked = prevOn;
                UsbChargingFloorBox.SelectedIndex = Array.IndexOf(AcerWmiProtocol.UsbChargingFloors, prevFloor);
            }
            finally
            {
                _usbChargingLoading = false;
            }
        }
    }

    private void OpenAcerServices_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is NitrousDashboard dash)
        {
            dash.OpenAcerServicesManager();
        }
    }
}
