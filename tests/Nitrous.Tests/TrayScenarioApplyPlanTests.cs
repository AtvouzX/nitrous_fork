using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Nitrous.Enums;
using Nitrous.Managers;
using Nitrous.Ui;
using Xunit;

namespace Nitrous.Tests;

public class TrayScenarioApplyPlanTests
{
    private static ScenarioProfile Profile() => new()
    {
        Name = "Gaming",
        AcMode = PowerProfile.Turbo,
        DcMode = PowerProfile.Quiet,
        FanMode = FanProfile.Auto,
        CustomFanSpeedCpu = 61,
        CustomFanSpeedGpu = 72,
        FanCurvePreset = "Auto",
    };

    [Fact]
    public void Plan_OnAc_UsesAcMode_WithTurboGate()
    {
        var p = Profile();
        var plan = TrayApplication.BuildScenarioApplyPlan(p, isAcOnline: true, turboSupported: false);
        Assert.Equal(PowerProfile.Performance, plan.EffectiveMode);
        Assert.Equal(ScenarioFanAction.PresetMode, plan.FanAction);
    }

    [Fact]
    public void Plan_OnDc_UsesDcMode()
    {
        var plan = TrayApplication.BuildScenarioApplyPlan(Profile(), isAcOnline: false, turboSupported: true);
        Assert.Equal(PowerProfile.Quiet, plan.EffectiveMode);
    }

    [Fact]
    public void Plan_MediumFanWithoutCurvePreset_UsesFixedSpeeds()
    {
        var p = Profile();
        p.FanMode = FanProfile.Medium;
        var plan = TrayApplication.BuildScenarioApplyPlan(p, isAcOnline: true, turboSupported: true);
        Assert.Equal(ScenarioFanAction.FixedSpeeds, plan.FanAction);
        Assert.Equal(61, plan.CustomFanSpeedCpu);
        Assert.Equal(72, plan.CustomFanSpeedGpu);
    }

    [Fact]
    public void Plan_NamedCurvePreset_UsesCurveEngine()
    {
        var p = Profile();
        p.FanMode = FanProfile.Medium;
        p.FanCurvePreset = "Custom 1";
        var plan = TrayApplication.BuildScenarioApplyPlan(p, isAcOnline: true, turboSupported: true);
        Assert.Equal(ScenarioFanAction.Curve, plan.FanAction);
        Assert.Equal("Custom 1", plan.FanCurvePreset);
    }

    [Fact]
    public void Plan_OnDcWithTurboDcMode_ClampsToBalanced()
    {
        var p = Profile();
        p.DcMode = PowerProfile.Turbo;
        var plan = TrayApplication.BuildScenarioApplyPlan(p, isAcOnline: false, turboSupported: true, batteryPercent: 100, expertMode: false);
        Assert.Equal(PowerProfile.Balanced, plan.EffectiveMode);
    }

    [Fact]
    public void Plan_CurvePresetWithAutoFanMode_NormalizesPlanFanModeToMedium()
    {
        var p = Profile();
        p.FanMode = FanProfile.Auto;
        p.FanCurvePreset = "Gaming";
        var plan = TrayApplication.BuildScenarioApplyPlan(p, isAcOnline: true, turboSupported: true);
        Assert.Equal(ScenarioFanAction.Curve, plan.FanAction);
        Assert.Equal(FanProfile.Medium, plan.FanMode);
    }

    [Fact]
    public void SuppressPendingForegroundForManualApply_ClearsPendingAndSuppressesExe()
    {
        Exception? ex = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                using var tray = new TrayApplication();
                tray.SeedPendingForegroundForTesting("game.exe", "notepad.exe");
                tray.SuppressPendingForegroundForManualApply();

                Assert.Null(tray.PendingForegroundExeForTesting);
                Assert.Equal("game.exe", tray.SuppressedForegroundExeForTesting);
            }
            catch (Exception e)
            {
                ex = e;
            }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (ex != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw();
    }

    [Fact]
    public void ApplyScenario_OnPowerChange_TriggersProfileOsdOnlyWhenModeChanges_AndAvoidsDuplicateAutoFanWrite()
    {
        var origProfiles = SettingsManager.GetString(ScenarioStore.ProfilesKey, string.Empty);
        int origEnabled = SettingsManager.GetInt(ScenarioStore.EnabledKey, 0);
        int origSuspended = SettingsManager.GetInt(ScenarioStore.SuspendedKey, 0);
        string origActiveId = SettingsManager.GetString(ScenarioStore.ActiveIdKey, string.Empty);
        string origSelectedId = SettingsManager.GetString(ScenarioStore.SelectedIdKey, string.Empty);
        int origLastPower = SettingsManager.GetInt("LastPowerMode", (int)PowerProfile.Performance);
        int origAcPower = SettingsManager.GetInt("LastAcPowerMode", (int)PowerProfile.Performance);
        int origDcPower = SettingsManager.GetInt("LastDcPowerMode", (int)PowerProfile.Quiet);
        string origLastFan = SettingsManager.GetString("LastFanMode", "Auto");
        string origAcFan = SettingsManager.GetString("LastAcFanMode", "Auto");
        string origDcFan = SettingsManager.GetString("LastDcFanMode", "Auto");
        int origFanSusp = SettingsManager.GetInt("FanModeSuspended", 0);
        int origFanSuspAc = SettingsManager.GetInt("FanModeSuspendedAc", 0);
        int origFanSuspDc = SettingsManager.GetInt("FanModeSuspendedDc", 0);
        int origManageCpu = SettingsManager.GetInt("ManageCpuPower", 0);
        int origWhisper = SettingsManager.GetInt(NvidiaGpuManager.WhisperStateKey, -1);
        int origCpuFan = SettingsManager.GetInt("CustomFanSpeedCpu", 50);
        int origGpuFan = SettingsManager.GetInt("CustomFanSpeedGpu", 50);
        string origPreset = SettingsManager.GetString("ActiveFanCurvePreset", "Auto");
        int origCurve = SettingsManager.GetInt("IsCurveModeEnabled", 0);
        bool origTimeout = SettingsManager.Get("KeyboardBacklightTimeout", true);
        string origEffect = SettingsManager.GetString("KbEffect", "Static");

        var wmiCalls = new List<(string Class, string Method, ulong Input)>();
        bool onAc = false;
        try
        {
            NvidiaGpuManager.SetGpuAwakeForTesting(false);
            NvidiaGpuManager.SetWhisperDelegateForTesting((ref NvidiaGpuManager.NvToppsJpacControl _) => 0);
            AcerWmiManager.SetSupportedProfilesForTesting([PowerProfile.Quiet, PowerProfile.Balanced, PowerProfile.Performance, PowerProfile.Eco]);
            AcerWmiManager.SetPowerStateReaderForTesting(() => (onAc, 100));
            AcerWmiManager.SetWmiInvokeForTesting((cls, method, input) =>
            {
                lock (wmiCalls) wmiCalls.Add((cls, method, input));
                return true;
            });

            var daily = new ScenarioProfile
            {
                Id = "daily-test",
                Name = "Daily Use",
                AcMode = PowerProfile.Balanced,
                DcMode = PowerProfile.Eco,
                FanMode = FanProfile.Auto,
                FanCurvePreset = "Auto",
            };
            ScenarioStore.SaveProfiles([daily]);
            ScenarioStore.SetEnabled(true);
            ScenarioStore.SetSuspended(false);
            ScenarioStore.SetActiveId(daily.Id);
            ScenarioStore.SetSelectedId(daily.Id);
            SettingsManager.Save("ManageCpuPower", 0);
            SettingsManager.Save("LastPowerMode", (int)PowerProfile.Balanced);
            SettingsManager.Save("LastFanMode", FanProfile.Auto.ToString());

            Exception? ex = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var tray = new TrayApplication();
                    tray.LastOsdProfile = null;
                    wmiCalls.Clear();

                    // Unplugging AC: Balanced -> Eco must trigger Eco OSD and write Auto fan behavior once
                    onAc = false;
                    tray.ApplyScenarioAsync(daily.Id, "PowerChange").GetAwaiter().GetResult();

                    Assert.Equal(PowerProfile.Eco, tray.LastOsdProfile);
                    int autoFanWrites;
                    lock (wmiCalls)
                    {
                        autoFanWrites = wmiCalls.FindAll(c =>
                            c.Method == "SetGamingFanBehavior" && c.Input == AcerWmiManager.FanBehaviorAuto).Count;
                    }
                    Assert.Equal(1, autoFanWrites);

                    // Same DC mode again with a signature-changing property must not show OSD when mode is unchanged
                    tray.LastOsdProfile = null;
                    daily.BacklightTimeout = !daily.BacklightTimeout;
                    ScenarioStore.SaveProfiles([daily]);
                    tray.ApplyScenarioAsync(daily.Id, "PowerChange").GetAwaiter().GetResult();
                    Assert.Null(tray.LastOsdProfile);
                }
                catch (Exception e)
                {
                    ex = e;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            if (ex != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw();
        }
        finally
        {
            AcerWmiManager.SetWmiInvokeForTesting(null);
            AcerWmiManager.SetPowerStateReaderForTesting(null);
            AcerWmiManager.SetSupportedProfilesForTesting(null);
            NvidiaGpuManager.SetWhisperDelegateForTesting(null);
            NvidiaGpuManager.SetGpuAwakeForTesting(null);
            if (string.IsNullOrEmpty(origProfiles)) SettingsManager.Delete(ScenarioStore.ProfilesKey);
            else SettingsManager.Save(ScenarioStore.ProfilesKey, origProfiles);
            SettingsManager.Save(ScenarioStore.EnabledKey, origEnabled);
            SettingsManager.Save(ScenarioStore.SuspendedKey, origSuspended);
            SettingsManager.Save(ScenarioStore.ActiveIdKey, origActiveId);
            SettingsManager.Save(ScenarioStore.SelectedIdKey, origSelectedId);
            SettingsManager.Save("LastPowerMode", origLastPower);
            SettingsManager.Save("LastAcPowerMode", origAcPower);
            SettingsManager.Save("LastDcPowerMode", origDcPower);
            SettingsManager.Save("LastFanMode", origLastFan);
            SettingsManager.Save("LastAcFanMode", origAcFan);
            SettingsManager.Save("LastDcFanMode", origDcFan);
            SettingsManager.Save("FanModeSuspended", origFanSusp);
            SettingsManager.Save("FanModeSuspendedAc", origFanSuspAc);
            SettingsManager.Save("FanModeSuspendedDc", origFanSuspDc);
            SettingsManager.Save("ManageCpuPower", origManageCpu);
            SettingsManager.Save("CustomFanSpeedCpu", origCpuFan);
            SettingsManager.Save("CustomFanSpeedGpu", origGpuFan);
            SettingsManager.Save("ActiveFanCurvePreset", origPreset);
            SettingsManager.Save("IsCurveModeEnabled", origCurve);
            SettingsManager.Save("KeyboardBacklightTimeout", origTimeout);
            SettingsManager.Save("KbEffect", origEffect);
            if (origWhisper < 0) SettingsManager.Delete(NvidiaGpuManager.WhisperStateKey);
            else SettingsManager.Save(NvidiaGpuManager.WhisperStateKey, origWhisper);
        }
    }

    [Fact]
    public void OsdForm_PushFadeSteps_RendersSceneOnceUntilPayloadOrLayoutChanges()
    {
        Exception? ex = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new OsdForm();
                _ = form.Handle;

                form.PushFadeStepForTesting(255);
                form.PushFadeStepForTesting(238);
                form.PushFadeStepForTesting(221);

                Assert.Equal(1, form.SceneRenderCountForTesting);
            }
            catch (Exception e)
            {
                ex = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (ex != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw();
    }
}
