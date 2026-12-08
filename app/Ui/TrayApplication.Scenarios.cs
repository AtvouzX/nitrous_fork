using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Hooks;
using Nitrous.Managers;

namespace Nitrous.Ui;

public enum ScenarioFanAction
{
    PresetMode = 0,
    FixedSpeeds = 1,
    Curve = 2,
}

public readonly record struct ScenarioApplyPlan(
    PowerProfile EffectiveMode,
    ScenarioFanAction FanAction,
    FanProfile FanMode,
    int CustomFanSpeedCpu,
    int CustomFanSpeedGpu,
    string FanCurvePreset);

public partial class TrayApplication : ApplicationContext
{
    private string _lastScenarioActiveId = string.Empty;
    private int _lastScenarioApplyRequest;
    private string _lastAppliedScenarioSignature = string.Empty;

    private ToolStripMenuItem? _scenarioMenu;

    private ForegroundAppWatcher? _foregroundWatcher;
    private System.Threading.Timer? _scenarioDebounceTimer;
    private string? _pendingForegroundExe;
    private string? _lastForegroundExe;
    private string? _suppressedForegroundExe;
    private bool _scenarioSessionLocked;

    private string? _appSyncActiveId;
    private bool _appSyncIsCombined;
    private readonly List<(string Exe, string ProfileId)> _syncContributors = [];
    private readonly object _syncStateLock = new(); // hook, debounce/exit timers, settings-sync threads
    private readonly SemaphoreSlim _scenarioApplyGate = new(1, 1);
    private readonly List<Process> _watchedAppProcesses = [];
    private System.Threading.Timer? _appExitTimer;

    /// <summary>Pure apply-plan seam: decides mode + fan action without touching hardware.</summary>
    internal static ScenarioApplyPlan BuildScenarioApplyPlan(
        ScenarioProfile profile,
        bool isAcOnline,
        IReadOnlyList<PowerProfile> supportedProfiles,
        int batteryPercent = 100,
        bool expertMode = false)
    {
        var rawMode = ScenarioResolver.EffectiveMode(profile, isAcOnline, supportedProfiles);
        var effective = HardwareSafetyPolicy.ResolveProfileWrite(rawMode, isAcOnline, batteryPercent, expertMode);
        bool isCurve = !string.Equals(profile.FanCurvePreset, "Auto", StringComparison.OrdinalIgnoreCase);
        var fanAction = isCurve
            ? ScenarioFanAction.Curve
            : profile.FanMode == FanProfile.Medium
                ? ScenarioFanAction.FixedSpeeds
                : ScenarioFanAction.PresetMode;
        var effectiveFanMode = isCurve ? FanProfile.Medium : profile.FanMode;
        return new ScenarioApplyPlan(
            effective, fanAction, effectiveFanMode,
            profile.CustomFanSpeedCpu, profile.CustomFanSpeedGpu, profile.FanCurvePreset);
    }

    internal static ScenarioApplyPlan BuildScenarioApplyPlan(
        ScenarioProfile profile,
        bool isAcOnline,
        bool turboSupported,
        int batteryPercent = 100,
        bool expertMode = false) =>
        BuildScenarioApplyPlan(profile, isAcOnline, turboSupported
            ? [PowerProfile.Quiet, PowerProfile.Balanced, PowerProfile.Performance, PowerProfile.Turbo]
            : [PowerProfile.Quiet, PowerProfile.Balanced, PowerProfile.Performance],
            batteryPercent, expertMode);

    internal void InitializeScenarioSyncBaselines()
    {
        try
        {
            ScenarioStore.EnsureSeeded();
            _lastScenarioActiveId = ScenarioStore.GetActiveId();
            _lastScenarioApplyRequest = ScenarioStore.GetApplyRequest();
        }
        catch (Exception ex)
        {
            LogManager.Warn($"Scenario baseline init failed: {ex.Message}", "Scenario");
        }
    }

    private void RebuildScenarioMenu()
    {
        if (_scenarioMenu == null) return;
        _scenarioMenu.DropDownItems.Clear();

        if (!ScenarioStore.IsEnabled)
        {
            _scenarioMenu.DropDownItems.Add(new ToolStripMenuItem("Scenarios Off (enable in Dashboard)") { Enabled = false });
            return;
        }

        string activeId = ScenarioStore.GetActiveId();
        foreach (var profile in ScenarioStore.LoadProfiles())
        {
            string id = profile.Id;
            string name = profile.Name;
            var item = new ToolStripMenuItem(name, null, async (_, _) =>
            {
                try
                {
                    ScenarioStore.SetSelectedId(id);
                    ScenarioStore.SetActiveId(id);
                    await ApplyScenarioAsync(id, "TrayMenu");
                }
                catch (Exception ex)
                {
                    LogManager.Warn($"Tray scenario apply failed: {ex.Message}", "Scenario");
                }
            })
            {
                Checked = id == activeId,
            };
            _scenarioMenu.DropDownItems.Add(item);
        }
    }

    private void TriggerScenarioOsd(ScenarioProfile profile, PowerProfile effectiveMode)
    {
        MarshalToUi(() => EnsureOsd().ShowProfile(profile.Name, OsdThemeHelper.GetAccent(effectiveMode), effectiveMode));
    }

    /// <summary>Settings-sync entry: applies only when active profile or apply nonce changed.</summary>
    internal void ReloadScenariosIfChanged()
    {
        try
        {
            if (!_hardwareBootReady) return;
            if (!ScenarioStore.IsEnabled)
            {
                _ = ClearSyncStateSerializedAsync();
                return;
            }

            string activeId = ScenarioStore.GetActiveId();
            int request = ScenarioStore.GetApplyRequest();
            if (activeId == _lastScenarioActiveId && request == _lastScenarioApplyRequest) return;

            _lastScenarioActiveId = activeId;
            _lastScenarioApplyRequest = request;
            _ = ApplyScenarioAsync(activeId, "Sync");
        }
        catch (Exception ex)
        {
            LogManager.Warn($"Scenario sync failed: {ex.Message}", "Scenario");
        }
    }

    private async Task ClearSyncStateSerializedAsync()
    {
        if (Volatile.Read(ref _cleanedUp) != 0) return;
        bool acquired = false;
        try
        {
            await _scenarioApplyGate.WaitAsync(_engineCts.Token).ConfigureAwait(false);
            acquired = true;
            if (Volatile.Read(ref _cleanedUp) != 0 || ScenarioStore.IsEnabled) return;
            ClearSyncState();
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException ex)
        {
            LogManager.Debug($"Scenario clear sync aborted after dispose: {ex.Message}", "Scenario");
        }
        finally
        {
            if (acquired)
            {
                try { _scenarioApplyGate.Release(); }
                catch (ObjectDisposedException ex)
                {
                    LogManager.Debug($"Scenario apply gate already disposed on release: {ex.Message}", "Scenario");
                }
            }
        }
    }

    /// <summary>Keyboard slice of a Scenario: timeout + RGB effect/zone colors. Tray only.</summary>
    private void ApplyScenarioKeyboard(ScenarioProfile profile, bool previousTimeout)
    {
        try
        {
            bool shouldWriteTimeout = false;
            lock (_backlightLock)
            {
                if (previousTimeout != profile.BacklightTimeout)
                {
                    // Update baseline first so the settings-sync path does not re-apply.
                    _lastSyncedBacklightTimeout = profile.BacklightTimeout;
                    shouldWriteTimeout = true;
                }
            }

            if (shouldWriteTimeout)
            {
                _ = AcerWmiManager.SetBacklightTimeoutAsync(profile.BacklightTimeout);
            }

            if (!AcerKeyboard.IsAvailable()) return;

            var colors = new List<KeyboardColor>(4);
            foreach (string hex in profile.ZoneColors) colors.Add(KeyboardColor.FromHex(hex));

            bool applied = profile.LightingEffect == KeyboardEffect.Static || !AcerKeyboard.SupportsEffects
                ? AcerKeyboard.SetZoneColors(colors, 100)
                : AcerKeyboard.SetEffect(profile.LightingEffect, 100, 4, leftwards: false, colors[0]);

            if (!applied) LogManager.Debug($"Scenario keyboard lighting not applied for {profile.Name}", "Scenario");
        }
        catch (Exception ex)
        {
            LogManager.Warn($"Scenario keyboard apply failed: {ex.Message}", "Scenario");
        }
    }

    /// <summary>
    /// Sole hardware applier for Scenarios. Dashboard saves + signals; this runs in Tray only.
    /// </summary>
    internal async Task ApplyScenarioAsync(string? targetId, string reason)
    {
        if (Volatile.Read(ref _cleanedUp) != 0) return;
        bool acquired = false;
        try
        {
            await _scenarioApplyGate.WaitAsync(_engineCts.Token).ConfigureAwait(false);
            acquired = true;
            if (Volatile.Read(ref _cleanedUp) != 0) return;
            await ApplyScenarioCoreAsync(targetId, reason).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException ex)
        {
            LogManager.Debug($"Scenario apply aborted after dispose: {ex.Message}", "Scenario");
        }
        finally
        {
            if (acquired)
            {
                try { _scenarioApplyGate.Release(); }
                catch (ObjectDisposedException ex)
                {
                    LogManager.Debug($"Scenario apply gate already disposed on release: {ex.Message}", "Scenario");
                }
            }
        }
    }

    private async Task ApplyScenarioCoreAsync(string? targetId, string reason)
    {
        var profiles = ScenarioStore.LoadProfiles();
        if (profiles.Count == 0) return;

        var profile = ScenarioResolver.FindProfile(profiles, targetId)
                      ?? ScenarioResolver.FindProfile(profiles, ScenarioStore.GetActiveId())
                      ?? profiles[0];
        await ApplyScenarioProfileCoreAsync(profile, reason).ConfigureAwait(false);
    }

    private async Task ApplyScenarioProfileCoreAsync(ScenarioProfile profileToApply, string reason)
    {
        try
        {
            if (!ScenarioStore.IsEnabled) return;

            if (ScenarioStore.IsSuspended)
            {
                // User overrode profile manually in Dashboard/Tray: their choice
                // wins until the next explicit Scenario apply.
                if (reason == "PowerChange") return;
                ScenarioStore.SetSuspended(false);
                LogManager.Info("Scenario suspension cleared by explicit apply", "Scenario");
            }

            var profile = profileToApply;

            if (reason == "Sync" || reason == "TrayMenu")
            {
                // Manual apply wins over App Sync; stop holding the sync profile.
                ClearSyncState();
                SuppressPendingForegroundForManualApply();
            }

            var (onAc, batteryPercent) = AcerWmiManager.GetPowerState();
            bool expertMode = SettingsManager.GetInt("ExpertMode", 0) == 1;
            var plan = BuildScenarioApplyPlan(profile, onAc, AcerWmiManager.GetSupportedProfiles(), batteryPercent, expertMode);

            string signature = $"{profile.Id}|{plan.EffectiveMode}|{plan.FanAction}|{plan.FanMode}|{plan.CustomFanSpeedCpu}|{plan.CustomFanSpeedGpu}|{plan.FanCurvePreset}|{onAc}|{profile.BacklightTimeout}|{profile.LightingEffect}|{string.Join(",", profile.ZoneColors)}";
            bool changed = signature != _lastAppliedScenarioSignature;
            _lastAppliedScenarioSignature = signature;

            ScenarioStore.SetActiveId(profile.Id);
            _lastScenarioActiveId = profile.Id;
            var previousMode = (PowerProfile)SettingsManager.GetInt("LastPowerMode", (int)PowerProfile.Performance);
            // Capture before write-through overwrites the saved timeout value.
            bool previousTimeout = AcerWmiManager.GetBacklightTimeout();
            ScenarioStore.WriteThroughLegacy(profile, plan.EffectiveMode, onAc);

            await AcerWmiManager.ApplyPowerProfileAsync(plan.EffectiveMode).ConfigureAwait(false);

            if (AcerWmiManager.IsFanControlAllowed())
            {
                switch (plan.FanAction)
                {
                    case ScenarioFanAction.FixedSpeeds:
                        await AcerWmiManager.SetFansAsync(FanProfile.Medium, plan.CustomFanSpeedCpu, plan.CustomFanSpeedGpu).ConfigureAwait(false);
                        break;
                    case ScenarioFanAction.PresetMode:
                        await AcerWmiManager.SetFansAsync(plan.FanMode).ConfigureAwait(false);
                        break;
                    case ScenarioFanAction.Curve:
                        // ThermalEngine owns curve fans per tick via LastFanMode/ActiveFanCurvePreset keys.
                        break;
                }
            }

            if (SettingsManager.Get("ManageCpuPower", 0) == 1)
            {
                _ = CpuPowerManager.ApplyProfileLimitsAsync(plan.EffectiveMode, onAc);
            }

            // GPU offsets stay keyed by PowerProfile; existing AC/awake gating inside.
            _ = EnsureGpuManager().ApplyProfileOcAsync(plan.EffectiveMode, onAc);

            ApplyScenarioKeyboard(profile, previousTimeout);

            if (changed)
            {
                LogManager.Info($"Scenario applied: {profile.Name} ({reason}), mode {plan.EffectiveMode}", "Scenario");
                if (reason == "PowerChange")
                {
                    if (plan.EffectiveMode != previousMode)
                    {
                        TriggerProfileOsd(plan.EffectiveMode);
                    }
                }
                else if (reason != "Boot")
                {
                    TriggerScenarioOsd(profile, plan.EffectiveMode);
                }
            }
            else
            {
                LogManager.Debug($"Scenario re-applied without change: {profile.Name} ({reason})", "Scenario");
            }
        }
        catch (Exception ex)
        {
            LogManager.Warn($"ApplyScenario failed: {ex.Message}", "Scenario");
        }
    }
}
