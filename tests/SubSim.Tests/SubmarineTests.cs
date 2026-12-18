using System.Numerics;
using SubSim.Core.Submarine;
using Xunit;

namespace SubSim.Tests;

public sealed class SubmarineTests
{
    [Fact]
    public void Periscope_BlockedBelow55Feet_AndDeckGunBlockedWhenSubmerged()
    {
        var sub = new SubmarineState
        {
            DepthFeet = 80f,
            TargetDepthFeet = 80f,
            CurrentStation = ControlStation.Periscope,
            PeriscopeRaised = false,
        };
        var physics = new SubmarinePhysics();

        Assert.False(physics.TrySetPeriscope(sub, raise: true));
        Assert.False(sub.PeriscopeRaised);

        Assert.False(physics.TrySelectStation(sub, ControlStation.DeckGun));
        Assert.NotEqual(ControlStation.DeckGun, sub.CurrentStation);

        // At periscope depth (45 ft), periscope can be raised
        sub.DepthFeet = 45f;
        sub.TargetDepthFeet = 45f;
        Assert.True(physics.TrySetPeriscope(sub, raise: true));
        Assert.True(sub.PeriscopeRaised);

        // Crash dive snaps station to Helm, retracts periscope, targets 150 ft
        physics.TriggerCrashDive(sub);
        Assert.Equal(ControlStation.Helm, sub.CurrentStation);
        Assert.False(sub.PeriscopeRaised);
        Assert.Equal(150f, sub.TargetDepthFeet);

        // On surface, DeckGun is allowed
        sub.DepthFeet = 0f;
        sub.TargetDepthFeet = 0f;
        Assert.True(physics.TrySelectStation(sub, ControlStation.DeckGun));
        Assert.Equal(ControlStation.DeckGun, sub.CurrentStation);
    }

    [Fact]
    public void Submarine_DivesTo150Ft_With10DegRightRudder_AndDrainsBattery()
    {
        var sub = new SubmarineState
        {
            Position = Vector2.Zero,
            HeadingDeg = 0f,
            DepthFeet = 0f,
            TargetDepthFeet = 150f,
            RudderDeg = 10f,
            Telegraph = TelegraphOrder.AheadTwoThirds,
            BatteryPercent = 100f,
            AirPercent = 100f,
        };
        var physics = new SubmarinePhysics();
        const float dt = 1f / 60f;

        // Run 40 seconds submerged dive with 10 deg right rudder
        for (int i = 0; i < 60 * 40; i++)
        {
            physics.Tick(sub, dt);
        }

        Assert.InRange(sub.DepthFeet, 145f, 150f);
        Assert.True(sub.HeadingDeg > 5f && sub.HeadingDeg < 180f, $"Expected clockwise heading turn, got {sub.HeadingDeg}");
        Assert.True(sub.Position.Length() > 50f, $"Expected submarine to move forward, pos={sub.Position}");
        Assert.True(sub.BatteryPercent < 100f, "Expected battery drain while submerged");
        Assert.True(sub.AirPercent < 100f, "Expected air consumption while submerged");

        // Now surface and verify battery and air recharge
        float batteryAfterDive = sub.BatteryPercent;
        float airAfterDive = sub.AirPercent;
        sub.DepthFeet = 0f;
        sub.TargetDepthFeet = 0f;

        for (int i = 0; i < 60 * 10; i++)
        {
            physics.Tick(sub, dt);
        }

        Assert.True(sub.BatteryPercent > batteryAfterDive, "Expected battery recharge on surface");
        Assert.True(sub.AirPercent > airAfterDive, "Expected compressed air recharge on surface");
    }

    [Fact]
    public void CloseDepthCharge_TriggersBurstPipe_AndSparkingConduit_AndRepairSealsThem()
    {
        var sub = new SubmarineState
        {
            DepthFeet = 150f,
            TargetDepthFeet = 150f,
            HullIntegrity = 100f,
        };
        var damage = new DamageSystem();
        var rng = new Random(42);

        // Distant blast at 120m: dull shockwave, zero cabin damage
        DamageEvent farBlast = damage.ApplyBlast(sub, distanceMeters: 120f, yieldKg: 135f, rng);
        Assert.InRange(farBlast.ShockwaveIntensity, 0.05f, 0.25f);
        Assert.Equal(0, farBlast.NewBurstPipes);
        Assert.Equal(0, farBlast.NewSparkingConduits);
        Assert.Equal(0, sub.ActiveBurstPipes);
        Assert.Equal(0, sub.ActiveSparkingConduits);
        Assert.Equal(0f, sub.FloodingRate);

        // Close blast at 18m: high shockwave, triggers burst pipe + sparking conduit + hull damage
        DamageEvent closeBlast = damage.ApplyBlast(sub, distanceMeters: 18f, yieldKg: 135f, rng);
        Assert.True(closeBlast.ShockwaveIntensity > 0.8f, $"Expected high shockwave, got {closeBlast.ShockwaveIntensity}");
        Assert.True(closeBlast.NewBurstPipes >= 1);
        Assert.True(closeBlast.NewSparkingConduits >= 1);
        Assert.True(sub.ActiveBurstPipes >= 1);
        Assert.True(sub.ActiveSparkingConduits >= 1);
        Assert.True(sub.FloodingRate > 0f);
        Assert.True(sub.HullIntegrity < 100f);

        // Ticking repairs seals burst pipes and sparking conduits
        const float dt = 1f / 60f;
        for (int i = 0; i < 60 * 30; i++)
        {
            damage.TickRepairs(sub, dt);
        }

        Assert.Equal(0, sub.ActiveBurstPipes);
        Assert.Equal(0, sub.ActiveSparkingConduits);
        Assert.Equal(0f, sub.FloodingRate);
    }

    [Fact]
    public void BlowDecoy_CreatesDebrisOilAirSlick_AndConsumesCharge()
    {
        var sub = new SubmarineState
        {
            Position = new Vector2(120f, -45f),
            DepthFeet = 180f,
            DecoyChargesRemaining = 2,
            AirPercent = 50f,
        };
        var decoys = new DecoySystem();

        DecoySlick? slick = decoys.TryBlowDecoy(sub, simTime: 300f);

        Assert.NotNull(slick);
        Assert.Equal(sub.Position, slick.Value.Position);
        Assert.Equal(180f, slick.Value.DepthFeet);
        Assert.Equal(300f, slick.Value.CreatedAtSimTime);
        Assert.True(slick.Value.HasDebris);
        Assert.True(slick.Value.HasDieselOil);
        Assert.True(slick.Value.HasAirBubbles);
        Assert.Equal(1, sub.DecoyChargesRemaining);
        Assert.Equal(45f, sub.AirPercent, precision: 3);

        // Exhaust remaining charge and verify subsequent call returns null
        Assert.NotNull(decoys.TryBlowDecoy(sub, simTime: 310f));
        Assert.Equal(0, sub.DecoyChargesRemaining);
        Assert.Null(decoys.TryBlowDecoy(sub, simTime: 320f));
    }

    [Fact]
    public void CrushDepth_Above480Feet_DamagesHullIntegrity()
    {
        var sub = new SubmarineState
        {
            DepthFeet = 520f,
            TargetDepthFeet = 520f,
            HullIntegrity = 100f,
        };
        var physics = new SubmarinePhysics();
        const float dt = 1f / 60f;

        for (int i = 0; i < 60 * 5; i++)
        {
            physics.Tick(sub, dt);
        }

        Assert.True(sub.HullIntegrity < 100f, "Expected crush depth stress above 480 ft");
    }

    [Fact]
    public void BurstPipes_CauseNetSinking_EvenWhenHoldingTargetDepth_UntilRepaired()
    {
        var sub = new SubmarineState
        {
            DepthFeet = 150f,
            TargetDepthFeet = 150f,
            HullIntegrity = 100f,
        };
        var physics = new SubmarinePhysics();
        var damage = new DamageSystem();
        var rng = new Random(42);
        const float dt = 1f / 60f;

        // Close blast creates active burst pipe(s) and FloodingRate > 0
        damage.ApplyBlast(sub, distanceMeters: 18f, yieldKg: 135f, rng);
        Assert.True(sub.ActiveBurstPipes >= 1);
        Assert.True(sub.FloodingRate > 0f);

        // Tick physics for 5 seconds with TargetDepthFeet == initial DepthFeet (150 ft)
        for (int i = 0; i < 60 * 5; i++)
        {
            physics.Tick(sub, dt);
        }

        // Unsealed burst pipes must drag the submarine noticeably deeper
        Assert.True(sub.DepthFeet > 153f, $"Expected net sinking from flooding, got DepthFeet={sub.DepthFeet}");

        // Once repairs seal the pipes, FloodingRate drops to 0 and the sub can climb back to TargetDepthFeet
        for (int i = 0; i < 60 * 25; i++)
        {
            damage.TickRepairs(sub, dt);
            physics.Tick(sub, dt);
        }

        Assert.Equal(0, sub.ActiveBurstPipes);
        Assert.Equal(0f, sub.FloodingRate);
        Assert.InRange(sub.DepthFeet, 149.5f, 150.5f);
    }
}
