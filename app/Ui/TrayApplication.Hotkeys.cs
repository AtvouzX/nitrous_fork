using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Managers;

namespace Nitrous.Ui;

public partial class TrayApplication
{
    internal void ReloadHotkeys()
    {
        _lastCyclePowerHotkey = SettingsManager.Get("Hotkey_CyclePower", "");
        _lastDashboardHotkey = SettingsManager.Get("Hotkey_Dashboard", "");

        _hotkeys.UnregisterAll(HK_CYCLE_POWER, HK_DASHBOARD);

        RegisterSavedHotkey("Hotkey_CyclePower", HK_CYCLE_POWER);
        RegisterSavedHotkey("Hotkey_Dashboard", HK_DASHBOARD);
    }

    internal bool ReloadHotkeysIfChanged()
    {
        string cyclePower = SettingsManager.Get("Hotkey_CyclePower", "");
        string dashboard = SettingsManager.Get("Hotkey_Dashboard", "");

        if (cyclePower == _lastCyclePowerHotkey && dashboard == _lastDashboardHotkey)
        {
            return false;
        }

        if (!_uiMarshal.IsDisposed && _uiMarshal.IsHandleCreated && _uiMarshal.InvokeRequired)
        {
            try
            {
                _uiMarshal.BeginInvoke(new Action(ReloadHotkeys));
                return true;
            }
            catch (Exception ex)
            {
                LogManager.Debug($"Failed to marshal ReloadHotkeys to UI thread: {ex.Message}", "Tray");
            }
        }

        ReloadHotkeys();
        return true;
    }

    internal void SyncBacklightSettingsIfChanged()
    {
        if (!_hardwareBootReady) return;
        var level = AcerWmiManager.GetBacklightLevel() ?? KeyboardBacklightLevel.Level2;
        bool timeout = AcerWmiManager.GetBacklightTimeout();
        bool levelChanged = false;
        bool timeoutChanged = false;
        lock (_backlightLock)
        {
            if (_lastSyncedBacklightLevel != level)
            {
                _lastSyncedBacklightLevel = level;
                levelChanged = true;
            }

            if (_lastSyncedBacklightTimeout != timeout)
            {
                _lastSyncedBacklightTimeout = timeout;
                timeoutChanged = true;
            }
        }

        if (levelChanged)
        {
            _ = AcerWmiManager.ApplyPhysicalBacklightLevelAsync(level);
        }

        if (timeoutChanged)
        {
            _ = AcerWmiManager.SetBacklightTimeoutAsync(timeout);
        }
    }

    /// <summary>
    /// A hardware Fn+F11 press was observed via APGeEvent. The EC already stepped the
    /// hardware, so advance Nitrous' tracked level, reset the watchdog, and resync baselines
    /// so the settings-sync path does not re-apply a stale level over the new EC state.
    /// Runs on the WMI event thread; all callees are thread-safe.
    /// </summary>
    internal void OnHardwareBacklightHotkey()
    {
        try
        {
            lock (_backlightLock)
            {
                AcerWmiManager.OnHardwareBacklightHotkey();
                _backlightWatchdog.Reset();
                _lastSyncedBacklightLevel = AcerWmiManager.GetBacklightLevel();
                _lastSyncedBacklightTimeout = AcerWmiManager.GetBacklightTimeout();
            }
        }
        catch (Exception ex)
        {
            LogManager.Debug($"Hardware backlight hotkey handling failed: {ex.Message}", "Tray");
        }
    }

    private void RegisterSavedHotkey(string settingKey, int id)
    {
        string saved = SettingsManager.Get(settingKey, "");
        if (string.IsNullOrEmpty(saved)) return;

        if (HotkeyFormatter.TryParse(saved, out uint mods, out uint key))
        {
            _hotkeys.Register(id, mods, key);
        }
        else
        {
            LogManager.Debug($"Failed registering hotkey ID {id} ('{saved}'): Invalid format", "Tray");
        }
    }

    private void OnCustomHotkeyPressed(int id)
    {
        switch (id)
        {
            case HK_CYCLE_POWER:
                CyclePowerMode();
                break;
            case HK_DASHBOARD:
                ShowDashboard();
                break;
        }
    }

    private void CyclePowerMode()
    {
        bool isOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
        string acDcKey = isOnline ? "LastAcPowerMode" : "LastDcPowerMode";

        // Get the current mode
        var currentProfile = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
        bool overclockOk = AcerWmiManager.IsOverclockModeAvailable();
        var supported = AcerWmiManager.GetSupportedProfiles();

        PowerProfile nextProfile = HardwareSafetyPolicy.GetNextCycleProfile(currentProfile, supported, overclockOk, isOnline);

        var resolved = AcerWmiManager.ResolvePowerProfileRequest(nextProfile);
        if (resolved != nextProfile)
        {
            LogManager.Warn($"{nextProfile} downgraded to {resolved}: AC power or charge level not met", "Tray");
        }

        // Apply the new mode
        if (ScenarioStore.IsEnabled && !ScenarioStore.IsSuspended)
        {
            ScenarioStore.SetSuspended(true);
            LogManager.Info("Scenario suspended by manual power cycle hotkey", "Scenario");
        }
        SettingsManager.Save("LastPowerMode", (int)resolved);
        _ = AcerWmiManager.ApplyPowerProfileAsync(resolved);
        SettingsManager.Save(acDcKey, (int)resolved);

        if (SettingsManager.Get("ManageCpuPower", 0) == 1)
        {
            _ = CpuPowerManager.ApplyProfileLimitsAsync(resolved, isOnline);
        }

        _ = EnsureGpuManager().ApplyProfileOcAsync(resolved, isOnline);
        TriggerProfileOsd(resolved);
    }

    public void TriggerProfileOsd(PowerProfile profile)
    {
        LastOsdProfile = profile;
        Color osdColor = OsdThemeHelper.GetAccent(profile);

        MarshalToUi(() => EnsureOsd().ShowProfile($"{profile} MODE", osdColor, profile));
    }

    internal void SyncLockKeyOsdSetting()
    {
        if (_nitroHook == null) return;
        _nitroHook.LockKeyTrackingEnabled = SettingsManager.Get("LockKeyOsdEnabled", 0) == 1;
    }

    public void TriggerLockKeyOsd(LockKeyKind key, bool isOn)
    {
        LastOsdLockKey = (key, isOn);
        MarshalToUi(() => EnsureOsd().ShowLockKey(key, isOn));
    }
}
