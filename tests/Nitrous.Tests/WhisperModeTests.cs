using System;
using System.Collections.Generic;
using Nitrous.Enums;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public class WhisperModeTests : IDisposable
{
    private readonly List<(uint ControlType, int Value)> _calls = new();

    public WhisperModeTests()
    {
        NvidiaGpuManager.SetWhisperDelegateForTesting((ref NvidiaGpuManager.NvToppsJpacControl ctl) =>
        {
            _calls.Add((ctl.ControlType, ctl.Value));
            return 0;
        });
    }

    public void Dispose()
    {
        NvidiaGpuManager.SetGpuAwakeForTesting(null);
        NvidiaGpuManager.SetWhisperDelegateForTesting(null);
    }

    [Theory]
    [InlineData(PowerProfile.Eco, true)]
    [InlineData(PowerProfile.Quiet, true)]
    [InlineData(PowerProfile.Balanced, false)]
    [InlineData(PowerProfile.Performance, false)]
    [InlineData(PowerProfile.Turbo, false)]
    public void IsWhisperProfile_QuietAndEcoActivateWhisper(PowerProfile profile, bool expected)
    {
        Assert.Equal(expected, NvidiaGpuManager.IsWhisperProfile(profile));
    }

    [Fact]
    public void SetWhisperMode_WhenGpuAsleep_StillApplies()
    {
        // Whisper is a driver preference, so it may wake the dGPU instead of deferring.
        NvidiaGpuManager.SetGpuAwakeForTesting(false);
        using var manager = new NvidiaGpuManager();

        bool applied = manager.SetWhisperMode(true);

        Assert.True(applied);
        Assert.Equal(3, _calls.Count);
        Assert.Equal(
            NvidiaGpuManager.WhisperStateOn,
            SettingsManager.GetInt(NvidiaGpuManager.WhisperStateKey, -1));
    }

    [Fact]
    public void SetWhisperMode_WhenGpuAwake_SendsEnableModeAndFpsTarget()
    {
        NvidiaGpuManager.SetGpuAwakeForTesting(true);
        using var manager = new NvidiaGpuManager();

        bool applied = manager.SetWhisperMode(true);

        Assert.True(applied);
        Assert.Equal(3, _calls.Count);
        Assert.Equal((0u, 1), _calls[0]);  // Enable WhisperMode
        Assert.Equal((1u, 1), _calls[1]);  // Mode = Quiet
        Assert.Equal((2u, 45), _calls[2]); // Target FPS = 45
        Assert.Equal(
            NvidiaGpuManager.WhisperStateOn,
            SettingsManager.GetInt(NvidiaGpuManager.WhisperStateKey, -1));
    }

    [Fact]
    public void SetWhisperMode_WhenDriverRejects_RecordsUnavailable()
    {
        NvidiaGpuManager.SetGpuAwakeForTesting(true);
        NvidiaGpuManager.SetWhisperDelegateForTesting((ref NvidiaGpuManager.NvToppsJpacControl _) => -1);
        using var manager = new NvidiaGpuManager();

        bool applied = manager.SetWhisperMode(true);

        Assert.False(applied);
        Assert.Equal(
            NvidiaGpuManager.WhisperStateUnavailable,
            SettingsManager.GetInt(NvidiaGpuManager.WhisperStateKey, -1));
    }

    [Fact]
    public void SetWhisperMode_WhenFpsCapRejected_DoesNotClaimOn()
    {
        NvidiaGpuManager.SetGpuAwakeForTesting(true);
        NvidiaGpuManager.SetWhisperDelegateForTesting(
            (ref NvidiaGpuManager.NvToppsJpacControl ctl) => ctl.ControlType == 2 ? -1 : 0);
        using var manager = new NvidiaGpuManager();

        bool applied = manager.SetWhisperMode(true);

        Assert.False(applied);
        Assert.Equal(
            NvidiaGpuManager.WhisperStateUnavailable,
            SettingsManager.GetInt(NvidiaGpuManager.WhisperStateKey, -1));
    }

    [Fact]
    public void SetWhisperMode_WhenDisabling_SendsDisableCommand()
    {
        NvidiaGpuManager.SetGpuAwakeForTesting(true);
        using var manager = new NvidiaGpuManager();

        bool applied = manager.SetWhisperMode(false);

        Assert.True(applied);
        Assert.Single(_calls);
        Assert.Equal((0u, 0), _calls[0]); // Disable WhisperMode
    }

    [Fact]
    public void SetWhisperMode_Idempotent_SkipsDuplicateInvocation()
    {
        NvidiaGpuManager.SetGpuAwakeForTesting(true);
        using var manager = new NvidiaGpuManager();

        Assert.True(manager.SetWhisperMode(true));
        Assert.Equal(3, _calls.Count);

        // Second call with same state should skip
        Assert.True(manager.SetWhisperMode(true));
        Assert.Equal(3, _calls.Count);
    }

    [Fact]
    public void SetWhisperMode_WhenPartialApplyFails_RollsBackAndAllowsSubsequentDisable()
    {
        int origState = SettingsManager.GetInt(NvidiaGpuManager.WhisperStateKey, -1);
        try
        {
            NvidiaGpuManager.SetGpuAwakeForTesting(true);
            NvidiaGpuManager.SetWhisperDelegateForTesting(
                (ref NvidiaGpuManager.NvToppsJpacControl ctl) =>
                {
                    _calls.Add((ctl.ControlType, ctl.Value));
                    return ctl.ControlType == 2 ? -1 : 0;
                });
            using var manager = new NvidiaGpuManager();

            // Establish prior False state
            Assert.True(manager.SetWhisperMode(false));
            _calls.Clear();

            // Partial failure enabling WhisperMode must roll back (0, 0) and clear _lastAppliedWhisperMode
            Assert.False(manager.SetWhisperMode(true));
            Assert.Contains((0u, 0), _calls);
            Assert.Equal(
                NvidiaGpuManager.WhisperStateUnavailable,
                SettingsManager.GetInt(NvidiaGpuManager.WhisperStateKey, -1));

            // Switching back to non-Whisper must NOT skip disable due to stale _lastAppliedWhisperMode == false
            _calls.Clear();
            Assert.True(manager.SetWhisperMode(false));
            Assert.Single(_calls);
            Assert.Equal((0u, 0), _calls[0]);
        }
        finally
        {
            if (origState < 0) SettingsManager.Delete(NvidiaGpuManager.WhisperStateKey);
            else SettingsManager.Save(NvidiaGpuManager.WhisperStateKey, origState);
        }
    }

    [Fact]
    public async System.Threading.Tasks.Task ApplyProfileOcAsync_BatteryHandleTeardown_PreservesWhisperStateForDisable()
    {
        int origState = SettingsManager.GetInt(NvidiaGpuManager.WhisperStateKey, -1);
        try
        {
            NvidiaGpuManager.SetGpuAwakeForTesting(false);
            using var manager = new NvidiaGpuManager();

            // Simulate a bound NVML/NvAPI handle on battery when Eco enables WhisperMode
            manager.SimulateBoundNvmlHandleForTesting();
            await manager.ApplyProfileOcAsync(PowerProfile.Eco, isAcOnline: false);

            Assert.Equal(NvidiaGpuManager.WhisperStateOn, SettingsManager.GetInt(NvidiaGpuManager.WhisperStateKey, -1));
            _calls.Clear();

            // Switching Eco -> Balanced on battery must still turn WhisperMode OFF
            await manager.ApplyProfileOcAsync(PowerProfile.Balanced, isAcOnline: false);

            Assert.Single(_calls);
            Assert.Equal((0u, 0), _calls[0]);
            Assert.Equal(NvidiaGpuManager.WhisperStateOff, SettingsManager.GetInt(NvidiaGpuManager.WhisperStateKey, -1));
        }
        finally
        {
            if (origState < 0) SettingsManager.Delete(NvidiaGpuManager.WhisperStateKey);
            else SettingsManager.Save(NvidiaGpuManager.WhisperStateKey, origState);
        }
    }

    [Fact]
    public async System.Threading.Tasks.Task ApplyProfileOcAsync_DoesNotBlockSynchronouslyOnWhisperInvoke()
    {
        int origState = SettingsManager.GetInt(NvidiaGpuManager.WhisperStateKey, -1);
        using var delegateEntered = new System.Threading.ManualResetEventSlim(false);
        using var allowDelegateFinish = new System.Threading.ManualResetEventSlim(false);
        try
        {
            NvidiaGpuManager.SetGpuAwakeForTesting(false);
            NvidiaGpuManager.SetWhisperDelegateForTesting((ref NvidiaGpuManager.NvToppsJpacControl ctl) =>
            {
                _calls.Add((ctl.ControlType, ctl.Value));
                delegateEntered.Set();
                allowDelegateFinish.Wait(2000);
                return 0;
            });

            using var manager = new NvidiaGpuManager();
            var task = manager.ApplyProfileOcAsync(PowerProfile.Balanced, isAcOnline: true);

            Assert.False(task.IsCompleted, "ApplyProfileOcAsync must yield asynchronously before invoking NvAPI Whisper.");
            Assert.True(delegateEntered.Wait(2000), "Background Whisper invocation should start promptly.");
            allowDelegateFinish.Set();

            await task;
            Assert.Single(_calls);
            Assert.Equal((0u, 0), _calls[0]);
            Assert.False(manager.IsNvmlInitializedForTesting);
        }
        finally
        {
            allowDelegateFinish.Set();
            if (origState < 0) SettingsManager.Delete(NvidiaGpuManager.WhisperStateKey);
            else SettingsManager.Save(NvidiaGpuManager.WhisperStateKey, origState);
        }
    }

    [Fact]
    public async System.Threading.Tasks.Task ApplyProfileOcAsync_BatteryTeardown_ClearsNvApiEvenWhenInternalGpuNull()
    {
        int origState = SettingsManager.GetInt(NvidiaGpuManager.WhisperStateKey, -1);
        try
        {
            NvidiaGpuManager.SetGpuAwakeForTesting(false);
            using var manager = new NvidiaGpuManager();
            manager.SimulateInitializedNvApiForTesting();
            Assert.True(manager.HasBoundDriverState());

            await manager.ApplyProfileOcAsync(PowerProfile.Balanced, isAcOnline: false);

            Assert.False(manager.HasBoundDriverState());
        }
        finally
        {
            if (origState < 0) SettingsManager.Delete(NvidiaGpuManager.WhisperStateKey);
            else SettingsManager.Save(NvidiaGpuManager.WhisperStateKey, origState);
        }
    }
}
