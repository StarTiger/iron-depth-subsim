using SubSim.Core.World;
using Xunit;

namespace SubSim.Tests;

public sealed class WorldTests
{
    [Fact]
    public void TimeCompression_AutoDropsTo1x_OnAlertOrDepthCharge()
    {
        var clock = new TimeCompressionController();
        clock.SetScale(8);
        Assert.Equal(8, clock.Scale);
        clock.TriggerAutoDrop(AlertDropReason.DepthChargeDrop);
        Assert.Equal(1, clock.Scale);
    }

    [Fact]
    public void TimeCompression_UsesFixedSubsteps_AndClampsOnResume()
    {
        var clock = new TimeCompressionController();
        clock.SetScale(8);
        Assert.Equal(0, clock.ComputeFixedSubsteps(5.0f, isPaused: true));
        int steps = clock.ComputeFixedSubsteps(1f / 60f, isPaused: false);
        Assert.Equal(8, steps);
        // Huge dt after Android OnResume must be clamped to max 0.1s * scale
        int resumeSteps = clock.ComputeFixedSubsteps(12.0f, isPaused: false);
        Assert.InRange(resumeSteps, 1, 48);
    }
}
