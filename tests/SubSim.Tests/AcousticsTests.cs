using System.Numerics;
using SubSim.Core.Acoustics;
using SubSim.Core.Submarine;
using Xunit;

namespace SubSim.Tests;

public sealed class AcousticsTests
{
    [Fact]
    public void SilentRunning_ReducesNoiseSignature_BelowFlankByAtLeast30Db()
    {
        var engine = new AcousticEngine();

        var silentSub = new SubmarineState
        {
            DepthFeet = 150f,
            Telegraph = TelegraphOrder.Silent,
            SpeedKnots = 2.0f,
        };

        var flankSub = new SubmarineState
        {
            DepthFeet = 150f,
            Telegraph = TelegraphOrder.Flank,
            SpeedKnots = 8.5f,
        };

        float silentDb = engine.ComputeSubmarineNoiseDb(silentSub);
        float flankDb = engine.ComputeSubmarineNoiseDb(flankSub);

        Assert.True(
            flankDb - silentDb >= 30f,
            $"Expected Flank ({flankDb:F1} dB) to exceed Silent ({silentDb:F1} dB) by at least 30 dB.");
    }

    [Fact]
    public void OverheadDestroyer_ProducesPeakPerceivedDb_AndOverheadFactorNearOne()
    {
        var engine = new AcousticEngine();
        var sub = new SubmarineState
        {
            Position = new Vector2(100f, 100f),
            DepthFeet = 150f,
        };

        ReadOnlySpan<AcousticSource> sources =
        [
            new AcousticSource(SourceId: 1, Position: new Vector2(102f, 101f), NoiseDb: 135f, BladeRateHz: 11.5f),
            new AcousticSource(SourceId: 2, Position: new Vector2(100f, 900f), NoiseDb: 135f, BladeRateHz: 8.0f),
        ];

        Span<AcousticReading> readings = stackalloc AcousticReading[4];
        int count = engine.GatherHydrophoneReadings(sub, sources, hydrophoneBearingDeg: 0f, readings);

        Assert.Equal(2, count);

        // Loudest contact should be sorted first (overhead destroyer)
        AcousticReading overhead = readings[0];
        AcousticReading distant = readings[1];

        Assert.Equal(1, overhead.SourceId);
        Assert.True(overhead.OverheadFactor > 0.9f, $"Expected OverheadFactor near 1, got {overhead.OverheadFactor:F3}");
        Assert.Equal(0f, distant.OverheadFactor);
        Assert.True(
            overhead.PerceivedDb > distant.PerceivedDb + 20f,
            $"Expected overhead perceived dB ({overhead.PerceivedDb:F1}) to peak well above distant ({distant.PerceivedDb:F1}).");
        Assert.Equal(11.5f, overhead.BladeRateHz);
    }

    [Fact]
    public void PassiveHydrophone_AttenuatesOffAxisBearings_WithoutAllocating()
    {
        var engine = new AcousticEngine();
        var sub = new SubmarineState
        {
            Position = Vector2.Zero,
            DepthFeet = 120f,
        };

        // Source directly East (bearing 90 deg) at 500 m
        AcousticSource[] sourceArray =
        [
            new AcousticSource(SourceId: 7, Position: new Vector2(500f, 0f), NoiseDb: 130f, BladeRateHz: 9.2f),
        ];
        ReadOnlySpan<AcousticSource> sources = sourceArray;
        Span<AcousticReading> onAxisOut = stackalloc AcousticReading[2];
        Span<AcousticReading> offAxisOut = stackalloc AcousticReading[2];

        // Warmup JIT before measuring allocations
        _ = engine.GatherHydrophoneReadings(sub, sources, hydrophoneBearingDeg: 90f, onAxisOut);
        _ = engine.GatherHydrophoneReadings(sub, sources, hydrophoneBearingDeg: 270f, offAxisOut);

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        int onCount = engine.GatherHydrophoneReadings(sub, sources, hydrophoneBearingDeg: 90f, onAxisOut);
        int offCount = engine.GatherHydrophoneReadings(sub, sources, hydrophoneBearingDeg: 270f, offAxisOut);
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0L, allocAfter - allocBefore);
        Assert.Equal(1, onCount);
        Assert.Equal(1, offCount);
        Assert.InRange(onAxisOut[0].BearingDeg, 89.9f, 90.1f);
        Assert.True(
            onAxisOut[0].PerceivedDb > offAxisOut[0].PerceivedDb + 5f,
            $"Expected on-axis ({onAxisOut[0].PerceivedDb:F1} dB) to exceed off-axis ({offAxisOut[0].PerceivedDb:F1} dB) by >5 dB.");
    }

    [Fact]
    public void ActiveSonarPing_ReturnsExactRangeAndBearing_AndBroadcastsNoiseSpike()
    {
        var engine = new AcousticEngine();
        var sonar = new SonarSystem();
        var sub = new SubmarineState
        {
            Position = new Vector2(0f, 0f),
            DepthFeet = 0f,
            Telegraph = TelegraphOrder.Silent,
            SpeedKnots = 1.5f,
        };

        float noiseBeforePing = engine.ComputeSubmarineNoiseDb(sub);

        AcousticSource[] sourceArray =
        [
            new AcousticSource(SourceId: 10, Position: new Vector2(0f, 1200f), NoiseDb: 120f, BladeRateHz: 6.5f),
            new AcousticSource(SourceId: 20, Position: new Vector2(600f, 0f), NoiseDb: 125f, BladeRateHz: 10.0f),
        ];

        // Warmup JIT
        _ = sonar.TriggerActivePing(sub, sourceArray, simTime: 10f);
        sub.TransientNoiseDb = 0f;

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        ActivePingResult result = sonar.TriggerActivePing(sub, sourceArray, simTime: 20f);
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0L, allocAfter - allocBefore);
        Assert.Equal(20f, result.PingSimTime);
        Assert.Equal(115f, result.BroadcastNoiseDb);
        Assert.Equal(2, result.EchoCount);
        Assert.Equal(2, result.Echoes.Length);

        // Echoes sorted by range ascending: source 20 at 600m (bearing 90), source 10 at 1200m (bearing 0)
        SonarEcho first = result.Echoes.Span[0];
        SonarEcho second = result.Echoes.Span[1];

        Assert.Equal(20, first.SourceId);
        Assert.InRange(first.RangeMeters, 599.9f, 600.1f);
        Assert.InRange(first.BearingDeg, 89.9f, 90.1f);
        Assert.InRange(first.TwoWayDelaySeconds, 0.799f, 0.801f); // 2 * 600 / 1500 = 0.8s

        Assert.Equal(10, second.SourceId);
        Assert.InRange(second.RangeMeters, 1199.9f, 1200.1f);
        Assert.InRange(second.BearingDeg, 0f, 0.1f);
        Assert.InRange(second.TwoWayDelaySeconds, 1.599f, 1.601f); // 2 * 1200 / 1500 = 1.6s

        // Broadcast noise spike reflected on submarine signature
        float noiseAfterPing = engine.ComputeSubmarineNoiseDb(sub);
        Assert.True(noiseAfterPing >= 115f, $"Expected submarine noise >= 115 dB after active ping, got {noiseAfterPing:F1}");
        Assert.True(noiseAfterPing > noiseBeforePing + 50f);

        // Transient noise decays cleanly
        sonar.DecayTransientNoise(sub, dt: 6f);
        Assert.Equal(0f, sub.TransientNoiseDb);
    }

    [Fact]
    public void DepthChargeAcousticDelay_MatchesUnderwaterSpeedOfSound()
    {
        var engine = new AcousticEngine();

        Assert.InRange(engine.ComputeSpeedOfSoundDelaySeconds(300f), 0.1999f, 0.2001f);
        Assert.InRange(engine.ComputeSpeedOfSoundDelaySeconds(1500f), 0.9999f, 1.0001f);
        Assert.Equal(0f, engine.ComputeSpeedOfSoundDelaySeconds(0f));
        Assert.Equal(0f, engine.ComputeSpeedOfSoundDelaySeconds(-50f));
    }

    [Fact]
    public void HullCreakIntensity_ScalesWithDepthAbove200Feet_AndBlastShock()
    {
        var engine = new AcousticEngine();
        var sub = new SubmarineState
        {
            DepthFeet = 150f,
            HullIntegrity = 100f,
        };

        Assert.Equal(0f, engine.ComputeHullCreakIntensity(sub, recentBlastShock: 0f));

        sub.DepthFeet = 350f;
        float deepCreak = engine.ComputeHullCreakIntensity(sub, recentBlastShock: 0f);
        Assert.InRange(deepCreak, 0.2f, 0.8f);

        sub.DepthFeet = 460f;
        float crushZoneCreak = engine.ComputeHullCreakIntensity(sub, recentBlastShock: 0f);
        Assert.True(crushZoneCreak > deepCreak);

        float shockedCreak = engine.ComputeHullCreakIntensity(sub, recentBlastShock: 0.9f);
        Assert.InRange(shockedCreak, crushZoneCreak, 1.0f);
    }
}
