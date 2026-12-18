using System.Numerics;
using SubSim.Core.Acoustics;
using SubSim.Core.Submarine;
using SubSim.Core.Weapons;
using Xunit;

namespace SubSim.Tests;

public sealed class WeaponsTests
{
    [Fact]
    public void Tdc_ConvergesOverTime_AndNeverProducesNaN_ForZeroSpeedOrDeadAheadTarget()
    {
        var tdc = new TdcCalculator();

        // Crossing target at 2000m bearing 0 deg (North), heading 90 deg (East) at 12 knots
        tdc.LockTarget(shipId: 1, rangeMeters: 2000f, bearingDeg: 0f);
        Assert.False(tdc.CurrentSolution.IsReady);

        // Track for 1.5s: should not be ready yet
        const float dt = 0.1f;
        for (int i = 0; i < 15; i++)
        {
            tdc.UpdateTracking(dt, trueSpeedKnots: 12f, trueHeadingDeg: 90f, subHeadingDeg: 0f, TorpedoType.Steam);
        }

        Assert.False(tdc.CurrentSolution.IsReady);
        Assert.True(tdc.CurrentSolution.ConvergencePercent > 0f && tdc.CurrentSolution.ConvergencePercent < 95f);

        // Continue tracking to ~4.0s total: should converge and be ready with positive starboard lead
        for (int i = 0; i < 26; i++)
        {
            tdc.UpdateTracking(dt, trueSpeedKnots: 12f, trueHeadingDeg: 90f, subHeadingDeg: 0f, TorpedoType.Steam);
        }

        TdcSolution crossing = tdc.CurrentSolution;
        Assert.True(crossing.IsReady, $"Expected IsReady after ~4s, convergence={crossing.ConvergencePercent}");
        Assert.True(float.IsFinite(crossing.GyroAngleDeg));
        Assert.True(crossing.GyroAngleDeg > 5f && crossing.GyroAngleDeg < 30f, $"Expected starboard lead, got {crossing.GyroAngleDeg}");
        Assert.True(float.IsFinite(crossing.InterceptTimeSeconds) && crossing.InterceptTimeSeconds > 0f);

        // Edge case 1: zero speed target
        tdc.UpdateTracking(dt, trueSpeedKnots: 0f, trueHeadingDeg: 90f, subHeadingDeg: 0f, TorpedoType.Steam);
        Assert.True(float.IsFinite(tdc.CurrentSolution.GyroAngleDeg));
        Assert.True(float.IsFinite(tdc.CurrentSolution.InterceptTimeSeconds));
        Assert.InRange(tdc.CurrentSolution.GyroAngleDeg, -0.01f, 0.01f);
        Assert.True(tdc.CurrentSolution.IsReady);

        // Edge case 2: AOB = 0 deg (target heading straight toward sub: bearing 0, target heading 180)
        tdc.UpdateTracking(dt, trueSpeedKnots: 15f, trueHeadingDeg: 180f, subHeadingDeg: 0f, TorpedoType.Steam);
        Assert.True(float.IsFinite(tdc.CurrentSolution.GyroAngleDeg));
        Assert.True(float.IsFinite(tdc.CurrentSolution.InterceptTimeSeconds));
        Assert.InRange(tdc.CurrentSolution.GyroAngleDeg, -0.01f, 0.01f);
        Assert.True(tdc.CurrentSolution.IsReady);

        // Edge case 3: AOB = 180 deg (target heading straight away from sub: bearing 0, target heading 0)
        tdc.UpdateTracking(dt, trueSpeedKnots: 15f, trueHeadingDeg: 0f, subHeadingDeg: 0f, TorpedoType.Steam);
        Assert.True(float.IsFinite(tdc.CurrentSolution.GyroAngleDeg));
        Assert.True(float.IsFinite(tdc.CurrentSolution.InterceptTimeSeconds));
        Assert.InRange(tdc.CurrentSolution.GyroAngleDeg, -0.01f, 0.01f);
        Assert.True(tdc.CurrentSolution.IsReady);

        // Edge case 4: target faster than torpedo crossing (asin clamp prevents NaN)
        tdc.UpdateTracking(dt, trueSpeedKnots: 80f, trueHeadingDeg: 90f, subHeadingDeg: 0f, TorpedoType.AcousticHoming);
        Assert.True(float.IsFinite(tdc.CurrentSolution.GyroAngleDeg));
        Assert.False(tdc.CurrentSolution.IsReady);

        // Edge case 5: out of torpedo max range (e.g. 25,000m) -> IsReady must be false, values still finite
        tdc.LockTarget(shipId: 2, rangeMeters: 25_000f, bearingDeg: 45f);
        for (int i = 0; i < 50; i++)
        {
            tdc.UpdateTracking(dt, trueSpeedKnots: 10f, trueHeadingDeg: 135f, subHeadingDeg: 45f, TorpedoType.Electric);
        }

        Assert.False(tdc.CurrentSolution.IsReady);
        Assert.True(float.IsFinite(tdc.CurrentSolution.GyroAngleDeg));
        Assert.True(float.IsFinite(tdc.CurrentSolution.InterceptTimeSeconds));
    }

    [Fact]
    public void TorpedoTypes_HaveDistinctSpeedsAndWakeVisibility()
    {
        var sub = new SubmarineState { Position = Vector2.Zero, HeadingDeg = 0f, DepthFeet = 40f };
        var bank = new TorpedoTubeBank();
        var readySol = new TdcSolution(IsReady: true, GyroAngleDeg: 0f, ConvergencePercent: 100f, InterceptTimeSeconds: 60f);

        Assert.True(bank.LoadTube(0, TorpedoType.Steam));
        Assert.True(bank.LoadTube(1, TorpedoType.Electric));
        Assert.True(bank.LoadTube(2, TorpedoType.AcousticHoming));

        bank.Tick(20f);
        Assert.True(bank.FloodTube(0));
        Assert.True(bank.FloodTube(1));
        Assert.True(bank.FloodTube(2));
        bank.Tick(5f);

        TorpedoEntity steam = bank.FireTube(0, sub, readySol)!.Value;
        TorpedoEntity electric = bank.FireTube(1, sub, readySol)!.Value;
        TorpedoEntity acoustic = bank.FireTube(2, sub, readySol)!.Value;

        Assert.Equal(42f, steam.SpeedKnots);
        Assert.True(steam.LeavesVisibleWake);

        Assert.Equal(30f, electric.SpeedKnots);
        Assert.False(electric.LeavesVisibleWake);

        Assert.Equal(24f, acoustic.SpeedKnots);
        Assert.False(acoustic.LeavesVisibleWake);

        // Verify acoustic homing steers toward loudest high-RPM screw within forward cone
        var sim = new ProjectileSimulation();
        Span<TorpedoEntity> pool = stackalloc TorpedoEntity[1];
        pool[0] = acoustic;

        // Quiet slow merchant to port (-25 deg), loud high-RPM destroyer to starboard (+30 deg),
        // and an even louder ship behind the torpedo (180 deg, outside forward cone)
        ReadOnlySpan<AcousticSource> screws =
        [
            new AcousticSource(SourceId: 10, Position: new Vector2(-420f, 900f), NoiseDb: 82f, BladeRateHz: 8f),
            new AcousticSource(SourceId: 20, Position: new Vector2(500f, 866f), NoiseDb: 118f, BladeRateHz: 26f),
            new AcousticSource(SourceId: 30, Position: new Vector2(0f, -200f), NoiseDb: 140f, BladeRateHz: 30f),
        ];

        for (int i = 0; i < 60; i++)
        {
            sim.TickTorpedoes(pool, screws, 1f / 30f);
        }

        Assert.True(pool[0].HeadingDeg > 10f && pool[0].HeadingDeg < 45f,
            $"Expected acoustic torpedo to steer starboard toward loudest forward screw, got HeadingDeg={pool[0].HeadingDeg}");
        Assert.Equal(20, pool[0].LockedAcousticSourceId);
    }

    [Fact]
    public void TubeBank_RequiresFlooding_AndSupportsReserveReloads()
    {
        var sub = new SubmarineState { Position = Vector2.Zero, HeadingDeg = 0f, DepthFeet = 40f };
        var bank = new TorpedoTubeBank(reserveTorpedoes: 8);
        var readySol = new TdcSolution(IsReady: true, GyroAngleDeg: 5f, ConvergencePercent: 100f, InterceptTimeSeconds: 45f);
        var unreadySol = new TdcSolution(IsReady: false, GyroAngleDeg: 5f, ConvergencePercent: 40f, InterceptTimeSeconds: 45f);

        Assert.Equal(6, bank.TubeCount);
        Assert.Equal(TubeMount.Bow, bank.GetTubeMount(0));
        Assert.Equal(TubeMount.Bow, bank.GetTubeMount(3));
        Assert.Equal(TubeMount.Stern, bank.GetTubeMount(4));
        Assert.Equal(TubeMount.Stern, bank.GetTubeMount(5));

        // Empty tube cannot fire
        Assert.False(bank.CanFire(0, readySol));
        Assert.Null(bank.FireTube(0, sub, readySol));

        // Load tube 0 from reserves
        Assert.True(bank.LoadTube(0, TorpedoType.Steam));
        Assert.Equal(7, bank.ReservesRemaining);
        Assert.False(bank.CanFire(0, readySol)); // still loading

        // Finish loading -> dry loaded, still cannot fire without flooding
        bank.Tick(20f);
        Assert.Equal(TubeStatus.LoadedDry, bank.GetTubeStatus(0));
        Assert.False(bank.CanFire(0, readySol));
        Assert.Null(bank.FireTube(0, sub, readySol));

        // Flood tube 0 -> ready after flooding completes
        Assert.True(bank.FloodTube(0));
        Assert.False(bank.CanFire(0, readySol)); // still flooding
        bank.Tick(5f);
        Assert.Equal(TubeStatus.Ready, bank.GetTubeStatus(0));

        // Cannot fire if TDC solution is not ready
        Assert.False(bank.CanFire(0, unreadySol));
        Assert.Null(bank.FireTube(0, sub, unreadySol));

        // Fire with ready TDC solution
        Assert.True(bank.CanFire(0, readySol));
        TorpedoEntity? fired = bank.FireTube(0, sub, readySol);
        Assert.NotNull(fired);
        Assert.Equal(TubeStatus.Empty, bank.GetTubeStatus(0));
        Assert.Equal(5f, fired.Value.HeadingDeg, precision: 2);

        // Reload same tube from reserves with a different torpedo type
        Assert.True(bank.LoadTube(0, TorpedoType.Electric));
        Assert.Equal(6, bank.ReservesRemaining);
        bank.Tick(20f);
        Assert.True(bank.FloodTube(0));
        bank.Tick(5f);
        TorpedoEntity? reloadedShot = bank.FireTube(0, sub, readySol);
        Assert.NotNull(reloadedShot);
        Assert.Equal(TorpedoType.Electric, reloadedShot.Value.Type);
    }

    [Fact]
    public void DeckGun_BallisticArc_ComputesSplashRange_AndBlockedWhenSubmerged()
    {
        var sim = new ProjectileSimulation();

        // Direct ballistic calculation: higher elevation (up to 45 deg) yields longer splash range
        DeckGunShell lowArc = sim.FireDeckGun(Vector2.Zero, bearingDeg: 90f, elevationDeg: 10f);
        DeckGunShell midArc = sim.FireDeckGun(Vector2.Zero, bearingDeg: 90f, elevationDeg: 25f);

        Assert.True(lowArc.IsFired);
        Assert.True(lowArc.SplashRangeMeters > 500f);
        Assert.True(midArc.SplashRangeMeters > lowArc.SplashRangeMeters);
        Assert.True(lowArc.FlightTimeSeconds > 0f);
        Assert.InRange(lowArc.SplashPosition.X, lowArc.SplashRangeMeters - 1f, lowArc.SplashRangeMeters + 1f);
        Assert.InRange(lowArc.SplashPosition.Y, -1f, 1f);

        // Submerged submarine cannot fire deck gun
        var submergedSub = new SubmarineState
        {
            Position = new Vector2(100f, 200f),
            DepthFeet = 40f,
        };
        Assert.Null(sim.TryFireDeckGun(submergedSub, bearingDeg: 0f, elevationDeg: 15f));

        // Surfaced submarine can fire deck gun
        var surfacedSub = new SubmarineState
        {
            Position = new Vector2(100f, 200f),
            DepthFeet = 0f,
        };
        DeckGunShell? surfacedShot = sim.TryFireDeckGun(surfacedSub, bearingDeg: 0f, elevationDeg: 15f);
        Assert.NotNull(surfacedShot);
        Assert.True(surfacedShot.Value.SplashRangeMeters > 500f);
        Assert.True(surfacedShot.Value.SplashPosition.Y > surfacedSub.Position.Y + 500f);
    }
}
