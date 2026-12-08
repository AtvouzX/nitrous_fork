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
}
