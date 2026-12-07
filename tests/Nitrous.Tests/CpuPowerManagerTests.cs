using System;
using System.Reflection;
using System.Threading.Tasks;
using Nitrous.Enums;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public class CpuPowerManagerTests
{
    [Theory]
    [InlineData(PowerProfile.Quiet, 85, 0, 80, 0)]
    [InlineData(PowerProfile.Balanced, 99, 0, 95, 0)]
    public void BoostSuppressionProfiles_MustNeverExceed99AndBoostMustBeDisabled(
        PowerProfile profile, int expectedAcMax, int expectedAcBoost, int expectedDcMax, int expectedDcBoost)
    {
        var limits = CpuPowerManager.GetProfileLimits(profile);

        Assert.Equal(expectedAcMax, limits.acMax);
        Assert.Equal(expectedAcBoost, limits.acBoost);
        Assert.Equal(expectedDcMax, limits.dcMax);
        Assert.Equal(expectedDcBoost, limits.dcBoost);

        // Core Invariant checks:
        Assert.True(limits.acMax <= 99, "AC Max state on Quiet/Balanced must be <= 99% to suppress thermal surges");
        Assert.True(limits.dcMax <= 95, "DC Max state on Quiet/Balanced must be <= 95% to preserve battery life");
        Assert.Equal(0, limits.acBoost);
        Assert.Equal(0, limits.dcBoost);
    }

    [Theory]
    [InlineData(PowerProfile.Performance, 100, 2, 99, 0)]
    [InlineData(PowerProfile.Turbo, 100, 2, 99, 0)]
    public void HighPerformanceProfiles_EnableFullClocksOnAC(
        PowerProfile profile, int expectedAcMax, int expectedAcBoost, int expectedDcMax, int expectedDcBoost)
    {
        var limits = CpuPowerManager.GetProfileLimits(profile);

        Assert.Equal(expectedAcMax, limits.acMax);
        Assert.Equal(expectedAcBoost, limits.acBoost);
        Assert.Equal(expectedDcMax, limits.dcMax);
        Assert.Equal(expectedDcBoost, limits.dcBoost);

        // On battery (DC), boost is still suppressed to safeguard battery thermals
        Assert.Equal(0, limits.dcBoost);
    }

    [Fact]
    public void GuidDefinitions_MatchWindowsPowerSubsystemStandards()
    {
        Assert.Equal(new Guid("54533251-82be-4824-96c1-47b60b740d00"), CpuPowerManager.GUID_PROCESSOR_SETTINGS_SUBGROUP);
        Assert.Equal(new Guid("893dee8e-2bef-41e0-89c6-b55d0929964c"), CpuPowerManager.GUID_PROCTHROTTLEMIN);
        Assert.Equal(new Guid("bc5038f7-23e0-4960-96da-33abaf5935ec"), CpuPowerManager.GUID_PROCTHROTTLEMAX);
        Assert.Equal(new Guid("be337238-0d82-4146-a110-4a477b471251"), CpuPowerManager.GUID_PERFBOOSTMODE);
    }

    [Fact]
    public async Task ApplyProfileLimitsAsync_CalledTwice_TriggersCacheGuard()
    {
        CpuPowerManager.ResetCacheForTesting();
        CpuPowerManager.SetLimitsApplierForTesting((_, _, _, _, _, _) => true);
        try
        {
            // Apply profile once
            await CpuPowerManager.ApplyProfileLimitsAsync(PowerProfile.Balanced);

            // Assert cache is updated
            var acMinField = typeof(CpuPowerManager).GetField("_lastAcMin", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(acMinField);
            var lastAcMin = (int)(acMinField.GetValue(null) ?? -1);
            Assert.NotEqual(-1, lastAcMin);

            int countAfterFirst = CpuPowerManager.ExecutionCount;
            Assert.True(countAfterFirst > 0, "First call should execute power application");

            // Applying it twice should return immediately due to cache guard without re-executing
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            await CpuPowerManager.ApplyProfileLimitsAsync(PowerProfile.Balanced);
            stopwatch.Stop();

            Assert.Equal(countAfterFirst, CpuPowerManager.ExecutionCount);
            Assert.True(stopwatch.ElapsedMilliseconds < 500, $"Second call took {stopwatch.ElapsedMilliseconds}ms; should return quickly due to cache guard");
        }
        finally
        {
            CpuPowerManager.SetLimitsApplierForTesting(null);
            CpuPowerManager.ResetCacheForTesting();
        }
    }

    [Fact]
    public async Task ApplyProfileLimitsAsync_WhenApplyFails_DoesNotPoisonCache()
    {
        CpuPowerManager.ResetCacheForTesting();
        CpuPowerManager.SetLimitsApplierForTesting((_, _, _, _, _, _) => false);
        try
        {
            await CpuPowerManager.ApplyProfileLimitsAsync(PowerProfile.Balanced);

            var acMinField = typeof(CpuPowerManager).GetField("_lastAcMin", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(acMinField);
            Assert.Equal(-1, (int)(acMinField.GetValue(null) ?? -1));
            Assert.Equal(1, CpuPowerManager.ExecutionCount);

            await CpuPowerManager.ApplyProfileLimitsAsync(PowerProfile.Balanced);
            Assert.Equal(2, CpuPowerManager.ExecutionCount);
        }
        finally
        {
            CpuPowerManager.SetLimitsApplierForTesting(null);
            CpuPowerManager.ResetCacheForTesting();
        }
    }

    [Fact]
    public void CheckAllPowerWritesSucceeded_DetectsNonZeroWin32ErrorCodes()
    {
        Assert.True(CpuPowerManager.CheckAllPowerWritesSucceeded(0, 0, 0, 0, 0, 0, 0));
        Assert.False(CpuPowerManager.CheckAllPowerWritesSucceeded(0, 5, 0, 0, 0, 0, 0));
        Assert.False(CpuPowerManager.CheckAllPowerWritesSucceeded(0, 0, 0, 0, 0, 0, 1));
    }

    [Theory]
    [InlineData(0u, 0u, 0u, 0u, 0u, 0u, 0u, true)]
    [InlineData(0u, 0u, 2u, 0u, 0u, 2u, 0u, true)]
    [InlineData(0u, 0u, 2u, 0u, 0u, 0u, 0u, true)]
    [InlineData(0u, 2u, 0u, 0u, 0u, 0u, 0u, false)]
    [InlineData(2u, 0u, 0u, 0u, 0u, 0u, 0u, false)]
    [InlineData(0u, 0u, 0u, 2u, 0u, 0u, 0u, false)]
    [InlineData(0u, 0u, 0u, 0u, 2u, 0u, 0u, false)]
    [InlineData(0u, 0u, 2u, 0u, 0u, 2u, 2u, false)]
    [InlineData(0u, 0u, 5u, 0u, 0u, 2u, 0u, false)]
    public void EvaluateInProcessWriteResult_AllowsErrorFileNotFoundOnlyOnBoostWrites(
        uint acMinErr, uint acMaxErr, uint acBoostErr,
        uint dcMinErr, uint dcMaxErr, uint dcBoostErr,
        uint setActiveErr, bool expected)
    {
        Assert.Equal(expected, CpuPowerManager.EvaluateInProcessWriteResult(
            acMinErr, acMaxErr, acBoostErr, dcMinErr, dcMaxErr, dcBoostErr, setActiveErr));
    }
}
