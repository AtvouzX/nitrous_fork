using System;
using System.Drawing;
using System.Windows.Forms;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Managers;

namespace Nitrous.Ui;

public partial class TrayApplication : ApplicationContext
{
    private Action<bool>? _syncPowerMenuState;

    internal static bool IsPowerProfileAllowedForPowerSource(PowerProfile profile, bool onAc, bool ecoSupported)
    {
        if (profile == PowerProfile.Eco && onAc) return false;
        if (profile == PowerProfile.Quiet && !onAc && ecoSupported) return false;
        return true;
    }

    internal void RefreshPowerMenuForTesting(bool refreshCapabilities = true) =>
        _syncPowerMenuState?.Invoke(refreshCapabilities);

    private void EnsureContextMenuBuilt()
    {
        if (_contextMenuBuilt) return;
        _contextMenuBuilt = true;

        trayIcon.ContextMenuStrip?.Dispose();
        var menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true, ShowItemToolTips = true };

        var openItem = new ToolStripMenuItem("Open Nitrous", null, (s, e) => ShowDashboard())
        {
            Font = GetBoldMenuFont()
        };
        menu.Items.Add(openItem);
        menu.Items.Add(new ToolStripSeparator());

        // Power Profiles Submenu
        var powerMenu = new ToolStripMenuItem("Power Profile");

        ToolStripMenuItem CreatePowerItem(string name, PowerProfile profile)
        {
            var item = new ToolStripMenuItem(name, null, async (s, e) =>
            {
                try
                {
                    var (clickOnAc, _) = AcerWmiManager.GetPowerState();
                    if (!IsPowerProfileAllowedForPowerSource(profile, clickOnAc, AcerWmiManager.IsEcoModeSupported()))
                    {
                        LogManager.Warn(
                            $"{profile} is unavailable on {(clickOnAc ? "AC" : "battery")}; ignoring Tray click",
                            "Tray");
                        _syncPowerMenuState?.Invoke(false);
                        return;
                    }

                    // Firmware refuses these modes on battery; resolve so the checkmark
                    // and the OSD show the mode that actually landed.
                    var resolved = AcerWmiManager.ResolvePowerProfileRequest(profile);
                    if (resolved != profile)
                    {
                        LogManager.Warn(
                            $"{profile} downgraded to {resolved}: AC power or charge level not met", "Tray");
                    }

                    if (ScenarioStore.IsEnabled && !ScenarioStore.IsSuspended)
                    {
                        ScenarioStore.SetSuspended(true);
                        LogManager.Info("Scenario suspended by manual power change in Tray menu", "Scenario");
                    }
                    SettingsManager.Save("LastPowerMode", (int)resolved);
                    await AcerWmiManager.ApplyPowerProfileAsync(resolved);
                    bool isOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
                    SettingsManager.Save(isOnline ? "LastAcPowerMode" : "LastDcPowerMode", (int)resolved);

                    if (SettingsManager.Get("ManageCpuPower", 0) == 1)
                    {
                        _ = CpuPowerManager.ApplyProfileLimitsAsync(resolved, isOnline);
                    }

                    await EnsureGpuManager().ApplyProfileOcAsync(resolved, isOnline);
                    TriggerProfileOsd(resolved);

                    _syncPowerMenuState?.Invoke(false);
                }
                catch (Exception ex)
                {
                    LogManager.Warn($"Failed to set power mode: {ex.Message}", "Tray");
                }
            })
            {
                Tag = profile
            };
            return item;
        }

        void SyncPowerMenuCapabilities(bool eco, bool turbo)
        {
            var ecoItem = powerMenu.DropDownItems.OfType<ToolStripMenuItem>()
                .FirstOrDefault(mi => mi.Tag is PowerProfile p && p == PowerProfile.Eco);
            if (eco && ecoItem == null)
            {
                powerMenu.DropDownItems.Insert(0, CreatePowerItem("Eco", PowerProfile.Eco));
            }
            else if (!eco && ecoItem != null)
            {
                powerMenu.DropDownItems.Remove(ecoItem);
                ecoItem.Dispose();
            }

            var turboItem = powerMenu.DropDownItems.OfType<ToolStripMenuItem>()
                .FirstOrDefault(mi => mi.Tag is PowerProfile p && p == PowerProfile.Turbo);
            if (turbo && turboItem == null)
            {
                powerMenu.DropDownItems.Add(CreatePowerItem("Turbo", PowerProfile.Turbo));
            }
            else if (!turbo && turboItem != null)
            {
                powerMenu.DropDownItems.Remove(turboItem);
                turboItem.Dispose();
            }
        }

        void SyncPowerMenuState(bool refreshCapabilities)
        {
            if (refreshCapabilities)
            {
                SyncPowerMenuCapabilities(AcerWmiManager.IsEcoModeSupported(), AcerWmiManager.IsTurboModeSupported());
            }

            bool ecoSupported = refreshCapabilities || AcerWmiManager.HasTestingProfileOverride
                ? AcerWmiManager.IsEcoModeSupported()
                : SettingsManager.GetInt("IsEcoSupported", 0) == 1;
            var (onAc, _) = AcerWmiManager.GetPowerState();
            bool overclockOk = AcerWmiManager.IsOverclockModeAvailable();
            bool ecoSlotActive = !onAc && ecoSupported;
            var currentPower = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);

            foreach (ToolStripItem entry in powerMenu.DropDownItems)
            {
                if (entry is not ToolStripMenuItem mi || mi.Tag is not PowerProfile p) continue;
                if (HardwareSafetyPolicy.RequiresBatteryGate(p))
                {
                    mi.Available = ecoSlotActive;
                    mi.Enabled = ecoSlotActive;
                    mi.ToolTipText = ecoSlotActive
                        ? string.Empty
                        : "Eco mode is only available on battery.";
                    mi.Checked = ecoSlotActive && (currentPower == PowerProfile.Eco || currentPower == PowerProfile.Quiet);
                }
                else if (p == PowerProfile.Quiet)
                {
                    mi.Available = !ecoSlotActive;
                    mi.Enabled = !ecoSlotActive;
                    mi.ToolTipText = string.Empty;
                    mi.Checked = !ecoSlotActive && (currentPower == PowerProfile.Quiet || currentPower == PowerProfile.Eco);
                }
                else if (HardwareSafetyPolicy.RequiresAcGate(p))
                {
                    mi.Available = true;
                    mi.Enabled = overclockOk;
                    mi.ToolTipText = overclockOk
                        ? string.Empty
                        : $"Needs AC power. On AC, {HardwareSafetyPolicy.MinimumBatteryPercentForOverclock}% charge unless Expert Mode is on.";
                    mi.Checked = (p == currentPower);
                }
                else
                {
                    mi.Available = true;
                    mi.Enabled = true;
                    mi.ToolTipText = string.Empty;
                    mi.Checked = (p == currentPower);
                }
            }
        }

        _syncPowerMenuState = SyncPowerMenuState;

        // Performance and Turbo are refused by the firmware on battery (and below the
        // charge floor), while Eco and Quiet swap the battery-saver slot when Eco exists.
        powerMenu.DropDownOpening += (_, _) => SyncPowerMenuState(refreshCapabilities: true);

        bool initialEco = AcerWmiManager.HasTestingProfileOverride
            ? AcerWmiManager.IsEcoModeSupported()
            : SettingsManager.GetInt("IsEcoSupported", 0) == 1;
        bool initialTurbo = AcerWmiManager.HasTestingProfileOverride
            ? AcerWmiManager.IsTurboModeSupported()
            : SettingsManager.GetInt("IsTurboSupported", 0) == 1;

        if (initialEco)
        {
            powerMenu.DropDownItems.Add(CreatePowerItem("Eco", PowerProfile.Eco));
        }
        powerMenu.DropDownItems.Add(CreatePowerItem("Quiet", PowerProfile.Quiet));
        powerMenu.DropDownItems.Add(CreatePowerItem("Balanced", PowerProfile.Balanced));
        powerMenu.DropDownItems.Add(CreatePowerItem("Performance", PowerProfile.Performance));
        if (initialTurbo)
        {
            powerMenu.DropDownItems.Add(CreatePowerItem("Turbo", PowerProfile.Turbo));
        }

        menu.Items.Add(powerMenu);

        // Scenarios Submenu (rebuilt on open; Tray is sole applier)
        var scenarioMenu = new ToolStripMenuItem("Scenario");
        _scenarioMenu = scenarioMenu;
        menu.Opening += (_, _) => RebuildScenarioMenu();
        menu.Items.Add(scenarioMenu);

        // Fan Profiles Submenu
        var fanMenu = new ToolStripMenuItem("Fan Profile");

        // The active power mode owns the fan table in Quiet and Turbo: show that in the
        // menu itself instead of letting clicks silently do nothing.
        void UpdateFanMenuStatus()
        {
            bool allowed = AcerWmiManager.IsFanControlAllowed();
            fanMenu.Text = allowed ? "Fan Profile" : "Fan Profile (locked)";
            fanMenu.ToolTipText = allowed
                ? string.Empty
                : "The active power mode runs the firmware fan table. Enable Expert Mode in Settings to force manual speeds.";
            foreach (ToolStripItem item in fanMenu.DropDownItems)
            {
                item.Enabled = allowed;
            }
        }

        fanMenu.DropDownOpening += (_, _) => UpdateFanMenuStatus();

        void AddFanItem(string name, FanProfile profile)
        {
            var item = new ToolStripMenuItem(name, null, async (s, e) =>
            {
                try
                {
                    if (!AcerWmiManager.IsFanControlAllowed())
                    {
                        LogManager.Warn("Fan control is disabled by the active power mode", "Tray");
                        return;
                    }

                    if (ScenarioStore.IsEnabled && !ScenarioStore.IsSuspended)
                    {
                        ScenarioStore.SetSuspended(true);
                        LogManager.Info("Scenario suspended by manual fan change in Tray menu", "Scenario");
                    }
                    _lastAppliedCpuSpeed = -1;
                    _lastAppliedGpuSpeed = -1;
                    _cpuRamp.Reset();
                    _gpuRamp.Reset();

                    if (profile == FanProfile.Medium)
                    {
                        bool isCurveEnabled = SettingsManager.Get("IsCurveModeEnabled", 0) == 1;
                        if (isCurveEnabled)
                        {
                            var activeMode = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
                            string pName = SettingsManager.Get("ActiveFanCurvePreset", "Auto");
                            if (pName == "Auto") pName = activeMode.ToString();
                            
                            var cpuCurve = FanCurvePoints.LoadCurveFromRegistry($"CpuCurve_{pName}", FanCurvePoints.GetDefaultCpuCurve(activeMode));
                            var gpuCurve = FanCurvePoints.LoadCurveFromRegistry($"GpuCurve_{pName}", FanCurvePoints.GetDefaultGpuCurve(activeMode));
                            var telem = AcerWmiManager.GetSystemTelemetry();
                            int cpuSpd = FanCurvePoints.GetClampedSpeed(cpuCurve, telem.CpuTemp > 0 ? telem.CpuTemp : 50);
                            int gpuTemp = telem.GpuTemp > 0 ? telem.GpuTemp : telem.CpuTemp;
                            int gpuSpd = FanCurvePoints.GetClampedSpeed(gpuCurve, gpuTemp > 0 ? gpuTemp : 50);

                            if (await AcerWmiManager.SetFansAsync(FanProfile.Medium, cpuSpd, gpuSpd))
                            {
                                _lastAppliedCpuSpeed = cpuSpd;
                                _lastAppliedGpuSpeed = gpuSpd;
                            }
                        }
                        else
                        {
                            await AcerWmiManager.SetFansAsync(FanProfile.Medium, 
                                SettingsManager.Get("CustomFanSpeedCpu", 50),
                                SettingsManager.Get("CustomFanSpeedGpu", 50));
                        }
                    }
                    else
                    {
                        await AcerWmiManager.SetFansAsync(profile);
                    }
                    AcerWmiManager.SaveTrackedFanMode(
                        profile, SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online);

                    foreach (ToolStripItem sibling in fanMenu.DropDownItems)
                    {
                        if (sibling is ToolStripMenuItem mi)
                            mi.Checked = (mi.Tag is FanProfile fp && fp == profile);
                    }
                }
                catch (Exception ex)
                {
                    LogManager.Warn($"Failed to set fan mode: {ex.Message}", "Tray");
                }
            })
            {
                Tag = profile
            };
            fanMenu.DropDownItems.Add(item);
        }

        AddFanItem("Auto", FanProfile.Auto);
        AddFanItem("Max", FanProfile.Max);
        AddFanItem("Custom", FanProfile.Medium);
        menu.Items.Add(fanMenu);

        void SyncMenuCheckedStates()
        {
            SyncPowerMenuState(refreshCapabilities: false);

            string fanModeStr = SettingsManager.Get("LastFanMode", "Auto");
            var currentFan = Enum.TryParse(fanModeStr, out FanProfile f) ? f : FanProfile.Auto;
            foreach (ToolStripItem item in fanMenu.DropDownItems)
            {
                if (item is ToolStripMenuItem mi && mi.Tag is FanProfile fp)
                {
                    mi.Checked = (fp == currentFan);
                }
            }
        }

        // Synchronize checkmarks immediately and whenever the menu or submenus open
        SyncMenuCheckedStates();
        UpdateFanMenuStatus();
        RebuildScenarioMenu();
        menu.Opening += (s, e) => { SyncMenuCheckedStates(); UpdateFanMenuStatus(); };
        fanMenu.DropDownOpening += (s, e) => SyncMenuCheckedStates();

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Check for Updates...", null, async (s, e) =>
        {
            try
            {
                await UpdateManager.CheckForUpdatesAsync(false, () => Exit(null, EventArgs.Empty));
            }
            catch (Exception ex)
            {
                LogManager.Warn($"Failed to check for updates: {ex.Message}", "Tray");
            }
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Restart", null, Restart);
        menu.Items.Add("Exit", null, Exit);

        trayIcon.ContextMenuStrip = menu;
    }
}
