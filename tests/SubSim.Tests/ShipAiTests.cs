using System.Numerics;
using SubSim.Core.Acoustics;
using SubSim.Core.Ships;
using SubSim.Core.Submarine;
using SubSim.Core.Weapons;
using Xunit;

namespace SubSim.Tests;

public sealed class ShipAiTests
{
    [Fact]
    public void Destroyer_SpotsSteamTorpedoWake_AndEntersWakeAlert_TowardLaunchDatum()
    {
        var ai = new DestroyerAiController();
        var destroyer = new ShipEntity(id: 1, ShipClass.NavalDestroyer, new Vector2(0f, 1000f), headingDeg: 90f)
        {
            SpeedKnots = 16f,
        };

        var sub = new SubmarineState
        {
            Position = new Vector2(0f, 0f),
            DepthFeet = 150f,
            Telegraph = TelegraphOrder.Silent,
            SpeedKnots = 2f,
        };

        // Steam torpedo launched from (0, 0) heading North (0 deg), now 600 m along its run
        ReadOnlySpan<TorpedoEntity> torpedoes =
        [
            new TorpedoEntity
            {
                IsActive = true,
                Type = TorpedoType.Steam,
                Position = new Vector2(0f, 600f),
                HeadingDeg = 0f,
                SpeedKnots = 42f,
                LeavesVisibleWake = true,
                DistanceTraveledMeters = 600f,
                MaxRangeMeters = 6000f,
            },
        ];

        DestroyerAction action = ai.Tick(
            destroyer,
            sub,
            torpedoes,
            ReadOnlySpan<DecoySlick>.Empty,
            subNoiseDb: 42f,
            dt: 1f);

        Assert.True(action.AlertTriggered);
        Assert.Equal(DestroyerAiState.WakeAlert, destroyer.EscortAiState);
        Assert.Equal(DestroyerAiState.WakeAlert, action.NewState);

        // Launch datum should be back-projected to ~(0, 0)
        Assert.True(
            Vector2.Distance(destroyer.LastKnownDatum, new Vector2(0f, 0f)) < 5f,
            $"Expected launch datum near (0,0), got {destroyer.LastKnownDatum}");

        // Over a few ticks, destroyer should steer southward toward (0, 0) (heading ~180 deg)
        for (int i = 0; i < 20; i++)
        {
            ai.Tick(destroyer, sub, torpedoes, ReadOnlySpan<DecoySlick>.Empty, subNoiseDb: 42f, dt: 1f);
            destroyer.TickMovementAndSinking(1f);
        }

        Assert.True(destroyer.Position.Y < 950f, $"Expected destroyer to close toward launch datum, Y={destroyer.Position.Y}");
    }

    [Fact]
    public void Destroyer_IgnoresElectricWakelessTorpedo_UntilImpactOrNoise()
    {
        var ai = new DestroyerAiController();
        var destroyer = new ShipEntity(id: 2, ShipClass.NavalDestroyer, new Vector2(0f, 1000f), headingDeg: 90f)
        {
            SpeedKnots = 16f,
        };

        var sub = new SubmarineState
        {
            Position = new Vector2(0f, 0f),
            DepthFeet = 150f,
            Telegraph = TelegraphOrder.Silent,
            SpeedKnots = 2f,
        };

        ReadOnlySpan<TorpedoEntity> electricTorpedoes =
        [
            new TorpedoEntity
            {
                IsActive = true,
                Type = TorpedoType.Electric,
                Position = new Vector2(0f, 650f),
                HeadingDeg = 0f,
                SpeedKnots = 30f,
                LeavesVisibleWake = false,
                DistanceTraveledMeters = 650f,
                MaxRangeMeters = 4500f,
            },
        ];

        DestroyerAction quietAction = ai.Tick(
            destroyer,
            sub,
            electricTorpedoes,
            ReadOnlySpan<DecoySlick>.Empty,
            subNoiseDb: 42f,
            dt: 1f);

        Assert.False(quietAction.AlertTriggered);
        Assert.Equal(DestroyerAiState.EscortPatrol, destroyer.EscortAiState);

        // Once the submarine broadcasts loud noise (e.g., Flank or active sonar ping), destroyer alerts
        DestroyerAction loudAction = ai.Tick(
            destroyer,
            sub,
            electricTorpedoes,
            ReadOnlySpan<DecoySlick>.Empty,
            subNoiseDb: 90f,
            dt: 1f);

        Assert.True(loudAction.AlertTriggered);
        Assert.Equal(DestroyerAiState.ActiveSearch, destroyer.EscortAiState);
    }

    [Fact]
    public void Destroyer_EntersAttackRun_OnAsdicLock_AndDropsDepthChargePatternOverhead()
    {
        var ai = new DestroyerAiController();
        var destroyer = new ShipEntity(id: 3, ShipClass.NavalDestroyer, new Vector2(0f, 450f), headingDeg: 180f)
        {
            SpeedKnots = 20f,
            EscortAiState = DestroyerAiState.ActiveSearch,
            LastKnownDatum = new Vector2(0f, 0f),
            SonarPingCooldown = 0f,
        };

        var sub = new SubmarineState
        {
            Position = new Vector2(0f, 0f),
            DepthFeet = 180f,
            Telegraph = TelegraphOrder.Silent,
            SpeedKnots = 1.5f,
        };

        // First tick in ActiveSearch triggers ASDIC ping and locks onto sub -> AttackRun
        DestroyerAction lockAction = ai.Tick(
            destroyer,
            sub,
            ReadOnlySpan<TorpedoEntity>.Empty,
            ReadOnlySpan<DecoySlick>.Empty,
            subNoiseDb: 44f,
            dt: 1f);

        Assert.True(lockAction.PingedActiveSonar);
        Assert.Equal(DestroyerAiState.AttackRun, destroyer.EscortAiState);

        // Advance simulation until destroyer passes overhead and drops depth charges
        bool dropped = false;
        DestroyerAction dropAction = default;
        for (int i = 0; i < 60; i++)
        {
            DestroyerAction step = ai.Tick(
                destroyer,
                sub,
                ReadOnlySpan<TorpedoEntity>.Empty,
                ReadOnlySpan<DecoySlick>.Empty,
                subNoiseDb: 44f,
                dt: 1f);
            destroyer.TickMovementAndSinking(1f);

            if (step.DroppedDepthCharges)
            {
                dropped = true;
                dropAction = step;
                break;
            }
        }

        Assert.True(dropped, "Expected destroyer to drop depth charges when passing overhead.");
        Assert.True(dropAction.DepthChargeCount >= 3, $"Expected pattern of >=3 depth charges, got {dropAction.DepthChargeCount}");
        Assert.True(
            Vector2.Distance(dropAction.DropPosition, sub.Position) <= DestroyerAiController.DepthChargeDropRadiusMeters + 25f,
            $"Expected drop position near sub, distance was {Vector2.Distance(dropAction.DropPosition, sub.Position):F1} m");
        Assert.Equal(DestroyerAiState.KillAssessment, destroyer.EscortAiState);
    }

    [Fact]
    public void DebrisOilAirDecoy_PlusSilentSub_FoolsDestroyerInKillAssessment_BackToEscortPatrol()
    {
        var ai = new DestroyerAiController();
        var destroyer = new ShipEntity(id: 4, ShipClass.NavalDestroyer, new Vector2(0f, 120f), headingDeg: 0f)
        {
            SpeedKnots = 14f,
            EscortAiState = DestroyerAiState.KillAssessment,
            LastKnownDatum = new Vector2(0f, 0f),
            AiStateTimer = 0f,
        };

        var sub = new SubmarineState
        {
            Position = new Vector2(180f, -60f),
            DepthFeet = 280f,
            Telegraph = TelegraphOrder.Silent,
            SpeedKnots = 1.2f,
        };

        ReadOnlySpan<DecoySlick> decoys =
        [
            new DecoySlick(
                Position: new Vector2(10f, -5f),
                DepthFeet: 250f,
                CreatedAtSimTime: 100f,
                DurationSeconds: 120f,
                HasDebris: true,
                HasDieselOil: true,
                HasAirBubbles: true),
        ];

        bool fooled = false;
        for (int i = 0; i < 10; i++)
        {
            DestroyerAction action = ai.Tick(
                destroyer,
                sub,
                ReadOnlySpan<TorpedoEntity>.Empty,
                decoys,
                subNoiseDb: 42f,
                dt: 1f);
            if (action.FooledByDecoy)
            {
                fooled = true;
                break;
            }
        }

        Assert.True(fooled, "Expected debris/oil/air decoy + silent sub to fool destroyer.");
        Assert.Equal(DestroyerAiState.EscortPatrol, destroyer.EscortAiState);
    }

    [Fact]
    public void NoisySub_DuringKillAssessment_TriggersImmediateReAttack()
    {
        var ai = new DestroyerAiController();
        var destroyer = new ShipEntity(id: 5, ShipClass.NavalDestroyer, new Vector2(120f, -40f), headingDeg: 0f)
        {
            SpeedKnots = 14f,
            EscortAiState = DestroyerAiState.KillAssessment,
            LastKnownDatum = new Vector2(0f, 0f),
            AiStateTimer = 2f,
            DepthChargeCooldown = DestroyerAiController.DepthChargeReloadSeconds,
        };

        int initialCharges = destroyer.DepthChargesRemaining;

        var sub = new SubmarineState
        {
            Position = new Vector2(120f, -80f),
            DepthFeet = 220f,
            Telegraph = TelegraphOrder.Flank,
            SpeedKnots = 8.5f,
        };

        // Even with a decoy present, a noisy sub betrays itself immediately
        ReadOnlySpan<DecoySlick> decoys =
        [
            new DecoySlick(
                Position: new Vector2(5f, 5f),
                DepthFeet: 220f,
                CreatedAtSimTime: 100f,
                DurationSeconds: 120f,
                HasDebris: true,
                HasDieselOil: true,
                HasAirBubbles: true),
        ];

        DestroyerAction action = ai.Tick(
            destroyer,
            sub,
            ReadOnlySpan<TorpedoEntity>.Empty,
            decoys,
            subNoiseDb: 86f,
            dt: 1f);

        Assert.False(action.FooledByDecoy);
        Assert.True(action.AlertTriggered);
        Assert.Equal(DestroyerAiState.AttackRun, destroyer.EscortAiState);
        Assert.Equal(sub.Position, destroyer.LastKnownDatum);

        // Simulate forward through cooldown: must NOT ping-pong AttackRun <-> KillAssessment,
        // and must execute a real second depth-charge drop once cooldown clears.
        int prematureKillAssessments = 0;
        bool secondDropOccurred = false;
        DestroyerAction secondDropAction = default;

        for (int i = 0; i < 120; i++)
        {
            DestroyerAction step = ai.Tick(
                destroyer,
                sub,
                ReadOnlySpan<TorpedoEntity>.Empty,
                decoys,
                subNoiseDb: 86f,
                dt: 1f);
            destroyer.TickMovementAndSinking(1f);

            if (step.DroppedDepthCharges)
            {
                secondDropOccurred = true;
                secondDropAction = step;
                break;
            }

            if (destroyer.EscortAiState == DestroyerAiState.KillAssessment)
            {
                prematureKillAssessments++;
            }
        }

        Assert.Equal(0, prematureKillAssessments);
        Assert.True(secondDropOccurred, "Expected a real second depth-charge drop once cooldown cleared.");
        Assert.True(secondDropAction.DepthChargeCount >= 3);
        Assert.Equal(initialCharges - secondDropAction.DepthChargeCount, destroyer.DepthChargesRemaining);
        Assert.Equal(DestroyerAiState.KillAssessment, destroyer.EscortAiState);
    }

    [Fact]
    public void Destroyer_OutOfDepthCharges_BreaksOffToEscortPatrol_WithoutPingPong()
    {
        var ai = new DestroyerAiController();
        var destroyer = new ShipEntity(id: 7, ShipClass.NavalDestroyer, new Vector2(0f, 30f), headingDeg: 180f)
        {
            EscortAiState = DestroyerAiState.AttackRun,
            LastKnownDatum = new Vector2(0f, 0f),
            DepthChargesRemaining = 0,
            DepthChargeCooldown = 0f,
        };

        var sub = new SubmarineState
        {
            Position = new Vector2(0f, 0f),
            DepthFeet = 180f,
            Telegraph = TelegraphOrder.Flank,
            SpeedKnots = 8.5f,
        };

        DestroyerAction action = ai.Tick(
            destroyer,
            sub,
            ReadOnlySpan<TorpedoEntity>.Empty,
            ReadOnlySpan<DecoySlick>.Empty,
            subNoiseDb: 88f,
            dt: 1f);

        Assert.False(action.DroppedDepthCharges);
        Assert.Equal(DestroyerAiState.EscortPatrol, destroyer.EscortAiState);
    }

    [Fact]
    public void OilTanker_IgnitesAndListsProgressively_WhenTorpedoed()
    {
        var tanker = new ShipEntity(id: 10, ShipClass.OilTanker, new Vector2(500f, 500f), headingDeg: 90f);

        Assert.False(tanker.IsBurning);
        Assert.Equal(0f, tanker.ListingDeg);
        Assert.Equal(0f, tanker.SinkingProgress);

        // Single torpedo hit ignites volatile oil tanker and fatally damages it
        tanker.ApplyDamage(150f, isTorpedoHit: true);

        Assert.True(tanker.IsBurning);
        Assert.True(tanker.HP <= 0f);

        tanker.TickMovementAndSinking(5f);
        float listAt5s = tanker.ListingDeg;
        float sinkAt5s = tanker.SinkingProgress;

        tanker.TickMovementAndSinking(10f);
        float listAt15s = tanker.ListingDeg;
        float sinkAt15s = tanker.SinkingProgress;

        Assert.True(listAt5s > 0f, $"Expected progressive list after 5s, got {listAt5s}");
        Assert.True(listAt15s > listAt5s, $"Expected list to increase ({listAt15s} > {listAt5s})");
        Assert.True(sinkAt5s > 0f && sinkAt5s < 1f, $"Expected partial sinking at 5s, got {sinkAt5s}");
        Assert.True(sinkAt15s > sinkAt5s, $"Expected sinking progress to increase ({sinkAt15s} > {sinkAt5s})");
    }

    [Fact]
    public void ShipCatalog_ProvidesAuthenticSpecs_AndAcousticSourceConversion()
    {
        ShipSpec freighter = ShipCatalog.GetSpec(ShipClass.MerchantFreighter);
        ShipSpec tanker = ShipCatalog.GetSpec(ShipClass.OilTanker);
        ShipSpec transport = ShipCatalog.GetSpec(ShipClass.TroopTransport);
        ShipSpec corvette = ShipCatalog.GetSpec(ShipClass.Corvette);
        ShipSpec destroyer = ShipCatalog.GetSpec(ShipClass.NavalDestroyer);

        Assert.True(tanker.IsVolatileFireTarget);
        Assert.False(freighter.IsVolatileFireTarget);

        Assert.True(corvette.HasActiveSonar && corvette.HasDepthCharges);
        Assert.True(destroyer.HasActiveSonar && destroyer.HasDepthCharges);
        Assert.False(freighter.HasActiveSonar || freighter.HasDepthCharges);

        Assert.True(destroyer.MaxSpeedKnots >= 28f && destroyer.MaxSpeedKnots <= 34f);
        Assert.True(destroyer.ScrewBladeRateHz > freighter.ScrewBladeRateHz);
        Assert.True(transport.MaxHP > freighter.MaxHP);

        var ddEntity = new ShipEntity(id: 42, ShipClass.NavalDestroyer, new Vector2(100f, 200f), headingDeg: 0f)
        {
            SpeedKnots = destroyer.MaxSpeedKnots,
        };
        AcousticSource source = ddEntity.ToAcousticSource();
        Assert.Equal(42, source.SourceId);
        Assert.Equal(ddEntity.Position, source.Position);
        Assert.True(source.NoiseDb >= 120f);
        Assert.True(source.BladeRateHz >= 10f);
    }

    [Fact]
    public void ActiveSearch_ReturnsToEscortPatrol_WhenSearchTimerExpiresWithNoContact()
    {
        var ai = new DestroyerAiController();
        var destroyer = new ShipEntity(id: 6, ShipClass.Corvette, new Vector2(0f, 0f), headingDeg: 0f)
        {
            EscortAiState = DestroyerAiState.ActiveSearch,
            LastKnownDatum = new Vector2(0f, 0f),
            AiStateTimer = 0f,
        };

        // Submarine has slipped far outside ASDIC and passive range
        var farSilentSub = new SubmarineState
        {
            Position = new Vector2(3500f, 3500f),
            DepthFeet = 250f,
            Telegraph = TelegraphOrder.Silent,
            SpeedKnots = 1.5f,
        };

        for (int i = 0; i < 65; i++)
        {
            ai.Tick(
                destroyer,
                farSilentSub,
                ReadOnlySpan<TorpedoEntity>.Empty,
                ReadOnlySpan<DecoySlick>.Empty,
                subNoiseDb: 42f,
                dt: 1f);
            destroyer.TickMovementAndSinking(1f);
        }

        Assert.Equal(DestroyerAiState.EscortPatrol, destroyer.EscortAiState);
    }
}
