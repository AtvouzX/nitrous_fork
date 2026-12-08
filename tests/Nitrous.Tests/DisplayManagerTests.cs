using System;
using System.Collections.Generic;
using Nitrous.Enums;
using Nitrous.Interop;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public class DisplayManagerTests
{
    [Fact]
    public void GetPrimaryMaxRefreshRate_ReturnsAtLeast60Hz()
    {
        int maxHz = DisplayManager.GetPrimaryMaxRefreshRate();
        Assert.True(maxHz >= 60, $"Expected primary max refresh rate to be at least 60Hz, but was {maxHz}");
    }

    [Fact]
    public void IsRefreshSupported_InvalidDimensions_ReturnsFalse()
    {
        bool supported = DisplayManager.IsRefreshSupported(-1, -1, 9999);
        Assert.False(supported);
    }

    [Fact]
    public void TryFindMode_InvalidDimensions_ReturnsFalse()
    {
        bool found = DisplayManager.TryFindMode(-1, -1, 9999, out _);
        Assert.False(found);
    }

    [Theory]
    [InlineData(RefreshProfile.Auto, true, 144, 144)]
    [InlineData(RefreshProfile.Auto, false, 144, 60)]
    [InlineData(RefreshProfile.Hz60, true, 144, 60)]
    [InlineData(RefreshProfile.Hz60, false, 144, 60)]
    [InlineData(RefreshProfile.MaxHz, true, 144, 144)]
    [InlineData(RefreshProfile.MaxHz, false, 144, 144)]
    public void ResolveTargetRefreshRate_ComputesExpectedFrequency(RefreshProfile profile, bool isAcPower, int maxHz, int expectedHz)
    {
        int targetHz = DisplayManager.ResolveTargetRefreshRate(profile, isAcPower, maxHz);
        Assert.Equal(expectedHz, targetHz);
    }

    [Fact]
    public void GetSupportedRefreshRates_ReturnsNonNullList()
    {
        var rates = DisplayManager.GetSupportedRefreshRates();
        Assert.NotNull(rates);
    }

    [Fact]
    public void LegacyDefaultOffsetsMigration_ResetsKnownPresetsToStock()
    {
        // Setup legacy presets
        SettingsManager.Save("GpuCore_Balanced", 50);
        SettingsManager.Save("GpuMemory_Balanced", 100);
        SettingsManager.Save("GpuCore_Quiet", -100);
        SettingsManager.Save("GpuMemory_Quiet", -200);
        SettingsManager.Save("GpuCore_Turbo", 150);
        SettingsManager.Save("GpuMemory_Turbo", 300);
        SettingsManager.Save("GpuOffsetsMigratedToStock_v1", 0);

        // Run migration
        new NvidiaGpuManager(); // ctor runs private legacy migration once

        // Verify stock offsets (0/0)
        Assert.Equal(0, SettingsManager.Get("GpuCore_Balanced", -1));
        Assert.Equal(0, SettingsManager.Get("GpuMemory_Balanced", -1));
        Assert.Equal(0, SettingsManager.Get("GpuCore_Quiet", -1));
        Assert.Equal(0, SettingsManager.Get("GpuMemory_Quiet", -1));
        Assert.Equal(0, SettingsManager.Get("GpuCore_Turbo", -1));
        Assert.Equal(0, SettingsManager.Get("GpuMemory_Turbo", -1));
        Assert.Equal(1, SettingsManager.Get("GpuOffsetsMigratedToStock_v1", 0));
    }

    [Fact]
    public void InvalidateRefreshRateCache_AllowsRequeryCleanly()
    {
        int first = DisplayManager.GetPrimaryMaxRefreshRate();
        DisplayManager.InvalidateRefreshRateCache();
        int second = DisplayManager.GetPrimaryMaxRefreshRate();
        Assert.True(first >= 60);
        Assert.True(second >= 60);
    }

    [Fact]
    public void ApplyRefreshToPrimaryCcdPath_MutatesOnlyPrimaryPath_LeavesExternalMonitorUntouched()
    {
        var paths = new User32.DISPLAYCONFIG_PATH_INFO[2];
        var modes = new User32.DISPLAYCONFIG_MODE_INFO[4];

        // Path 0: external monitor at (1920, 0), 60 Hz
        paths[0].sourceInfo.modeInfoIdx = 0;
        paths[0].targetInfo.modeInfoIdx = 1;
        paths[0].targetInfo.refreshRate = new User32.DISPLAYCONFIG_RATIONAL { Numerator = 60, Denominator = 1 };
        modes[0].infoType = 1;
        modes[0].info.sourceMode.position = new User32.POINTL { x = 1920, y = 0 };
        modes[1].infoType = 2;
        modes[1].info.targetMode.targetVideoSignalInfo.vSyncFreq = new User32.DISPLAYCONFIG_RATIONAL { Numerator = 60, Denominator = 1 };

        // Path 1: primary laptop panel at (0, 0), 60 Hz -> target 144 Hz
        paths[1].sourceInfo.modeInfoIdx = 2;
        paths[1].targetInfo.modeInfoIdx = 3;
        paths[1].targetInfo.refreshRate = new User32.DISPLAYCONFIG_RATIONAL { Numerator = 60, Denominator = 1 };
        modes[2].infoType = 1;
        modes[2].info.sourceMode.position = new User32.POINTL { x = 0, y = 0 };
        modes[3].infoType = 2;
        modes[3].info.targetMode.targetVideoSignalInfo.vSyncFreq = new User32.DISPLAYCONFIG_RATIONAL { Numerator = 60, Denominator = 1 };

        bool applied = DisplayManager.ApplyRefreshToPrimaryCcdPath(paths, 2, modes, 4, 144);

        Assert.True(applied);
        Assert.Equal(60u, paths[0].targetInfo.refreshRate.Numerator);
        Assert.Equal(60u, modes[1].info.targetMode.targetVideoSignalInfo.vSyncFreq.Numerator);
        Assert.Equal(144u, paths[1].targetInfo.refreshRate.Numerator);
        Assert.Equal(144u, modes[3].info.targetMode.targetVideoSignalInfo.vSyncFreq.Numerator);
    }

    [Fact]
    public void ApplyRefreshToPrimaryCcdPath_MultiDisplayWithoutOrigin_ReturnsFalse()
    {
        var paths = new User32.DISPLAYCONFIG_PATH_INFO[2];
        var modes = new User32.DISPLAYCONFIG_MODE_INFO[2];
        paths[0].sourceInfo.modeInfoIdx = 0;
        paths[1].sourceInfo.modeInfoIdx = 1;
        modes[0].infoType = 1;
        modes[0].info.sourceMode.position = new User32.POINTL { x = 1920, y = 0 };
        modes[1].infoType = 1;
        modes[1].info.sourceMode.position = new User32.POINTL { x = 3840, y = 0 };

        Assert.False(DisplayManager.ApplyRefreshToPrimaryCcdPath(paths, 2, modes, 2, 144));
    }
}
