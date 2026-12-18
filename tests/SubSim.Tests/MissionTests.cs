using System.Numerics;
using SubSim.Core.Missions;
using SubSim.Core.Ships;
using SubSim.Core.Submarine;
using SubSim.Core.World;
using Xunit;

namespace SubSim.Tests;

public sealed class MissionTests
{
    [Fact]
    public void MissionCatalog_ContainsAllFiveMissions_WithMission1TwilightConvoyAndTwoDestroyers()
    {
        IReadOnlyList<MissionDefinition> missions = MissionCatalog.GetAll();

        Assert.Equal(5, missions.Count);
        Assert.Equal(1, missions[0].Id);
        Assert.Equal("Dawn Convoy Ambush", missions[0].Title);
        Assert.Equal("Lone Tanker", missions[1].Title);
        Assert.Equal("Silent Passage", missions[2].Title);
        Assert.Equal("Night Wolfpack Intercept", missions[3].Title);
        Assert.Equal("The Gauntlet", missions[4].Title);

        // Mission 1: TwilightDawn, calm sea (0.2), 4 merchants + 2 naval destroyers in periscope range
        MissionDefinition m1 = missions[0];
        Assert.Equal(TimeOfDay.TwilightDawn, m1.TimeOfDay);
        Assert.Equal(0.2f, m1.SeaState, 3);
        Assert.True(m1.SubmarineStart.DepthFeet <= SubmarinePhysics.PeriscopeMaxDepthFeet);

        int m1Merchants = m1.Ships.Count(s => s.Class is ShipClass.MerchantFreighter or ShipClass.OilTanker or ShipClass.TroopTransport);
        int m1Destroyers = m1.Ships.Count(s => s.Class == ShipClass.NavalDestroyer);
        Assert.Equal(4, m1Merchants);
        Assert.Equal(2, m1Destroyers);

        float convoyDist = Vector2.Distance(m1.SubmarineStart.Position, m1.ConvoyOrigin);
        Assert.InRange(convoyDist, 500f, m1.VisibilityMeters);

        // Mission 2: Lone Tanker — TwilightDawn, unescorted OilTanker + 1 merchant
        MissionDefinition m2 = missions[1];
        Assert.Equal(TimeOfDay.TwilightDawn, m2.TimeOfDay);
        Assert.Contains(m2.Ships, s => s.Class == ShipClass.OilTanker);
        Assert.Equal(2, m2.Ships.Count(s => s.Class is ShipClass.MerchantFreighter or ShipClass.OilTanker or ShipClass.TroopTransport));
        Assert.DoesNotContain(m2.Ships, s => s.Class is ShipClass.NavalDestroyer or ShipClass.Corvette);

        // Mission 3: Silent Passage — OvercastDay, dense corvette/destroyer picket + cargo convoy
        MissionDefinition m3 = missions[2];
        Assert.Equal(TimeOfDay.OvercastDay, m3.TimeOfDay);
        Assert.Contains(m3.Ships, s => s.Class == ShipClass.Corvette);
        Assert.Contains(m3.Ships, s => s.Class == ShipClass.NavalDestroyer);
        Assert.True(m3.Ships.Count(s => s.Class is ShipClass.MerchantFreighter or ShipClass.OilTanker or ShipClass.TroopTransport) >= 3);

        // Mission 4: Night Wolfpack Intercept — MoonlitNight, fast TroopTransport convoy + destroyers
        MissionDefinition m4 = missions[3];
        Assert.Equal(TimeOfDay.MoonlitNight, m4.TimeOfDay);
        Assert.Contains(m4.Ships, s => s.Class == ShipClass.TroopTransport);
        Assert.True(m4.Ships.Count(s => s.Class == ShipClass.NavalDestroyer) >= 2);

        // Mission 5: The Gauntlet — StormySea, damaged sub start (HullIntegrity = 75, >= 1 burst pipe) + hunter-killer destroyers
        MissionDefinition m5 = missions[4];
        Assert.Equal(TimeOfDay.StormySea, m5.TimeOfDay);
        Assert.Equal(75f, m5.SubmarineStart.HullIntegrity, 2);
        Assert.True(m5.SubmarineStart.ActiveBurstPipes >= 1);
        Assert.True(m5.Ships.Count(s => s.Class == ShipClass.NavalDestroyer) >= 3);

        SubmarineState m5Sub = m5.CreateSubmarineState();
        Assert.Equal(75f, m5Sub.HullIntegrity, 2);
        Assert.Equal(m5.SubmarineStart.ActiveBurstPipes, m5Sub.ActiveBurstPipes);
        Assert.True(m5Sub.FloodingRate > 0f);
    }

    [Fact]
    public void MissionOutcome_RequiresBothTargetTonnage_AndEscapingEscortZone()
    {
        MissionDefinition m1 = MissionCatalog.GetById(1)!;
        SubmarineState sub = m1.CreateSubmarineState();
        ShipEntity[] ships = m1.SpawnShips();

        // Initially in progress
        Assert.Equal(MissionOutcome.InProgress, MissionOutcomeEvaluator.Evaluate(m1, sub, ships));

        // Sink only 1 freighter (7,200t < 14,000t) and move far outside escape radius -> still InProgress
        ShipEntity firstMerchant = ships.First(s => s.Class == ShipClass.MerchantFreighter);
        firstMerchant.HP = 0f;
        firstMerchant.SinkingProgress = 1f;
        sub.Position = m1.ConvoyOrigin + new Vector2(m1.EscapeRadiusMeters + 1000f, 0f);
        Assert.Equal(MissionOutcome.InProgress, MissionOutcomeEvaluator.Evaluate(m1, sub, ships));

        // Sink enough merchants to exceed TargetTonnageRequired, but move sub INSIDE escape radius -> InProgress
        foreach (ShipEntity ship in ships)
        {
            if (ship.Class is ShipClass.MerchantFreighter or ShipClass.OilTanker)
            {
                ship.HP = 0f;
                ship.SinkingProgress = 1f;
            }
        }

        sub.Position = m1.ConvoyOrigin + new Vector2(m1.EscapeRadiusMeters * 0.5f, 0f);
        Assert.Equal(MissionOutcome.InProgress, MissionOutcomeEvaluator.Evaluate(m1, sub, ships));

        // Move sub outside escape radius, but place an active destroyer in AttackRun within 1500m -> InProgress
        sub.Position = m1.ConvoyOrigin + new Vector2(m1.EscapeRadiusMeters + 500f, 0f);
        ShipEntity destroyer = ships.First(s => s.Class == ShipClass.NavalDestroyer);
        destroyer.Position = sub.Position + new Vector2(1000f, 0f);
        destroyer.EscortAiState = DestroyerAiState.AttackRun;
        Assert.Equal(MissionOutcome.InProgress, MissionOutcomeEvaluator.Evaluate(m1, sub, ships));

        // ActiveSearch within 1500m also blocks victory
        destroyer.EscortAiState = DestroyerAiState.ActiveSearch;
        Assert.Equal(MissionOutcome.InProgress, MissionOutcomeEvaluator.Evaluate(m1, sub, ships));

        // Once destroyer is > 1500m away (and target tonnage met & outside escape radius) -> Victory
        destroyer.Position = sub.Position + new Vector2(1600f, 0f);
        Assert.Equal(MissionOutcome.Victory, MissionOutcomeEvaluator.Evaluate(m1, sub, ships));

        // Defeat checks take precedence when HullIntegrity <= 0
        sub.HullIntegrity = 0f;
        sub.DepthFeet = 200f;
        Assert.Equal(MissionOutcome.DefeatSunk, MissionOutcomeEvaluator.Evaluate(m1, sub, ships));

        sub.DepthFeet = SubmarinePhysics.CrushDepthFeet;
        Assert.Equal(MissionOutcome.DefeatHullCrushed, MissionOutcomeEvaluator.Evaluate(m1, sub, ships));
    }

    [Fact]
    public void FreePlayGenerator_IsDeterministicForSeed_AndSpawnsValidConvoy()
    {
        MissionDefinition runA = FreePlayGenerator.Generate(seed: 1942, preferredTime: TimeOfDay.MoonlitNight, difficulty: 3);
        MissionDefinition runB = FreePlayGenerator.Generate(seed: 1942, preferredTime: TimeOfDay.MoonlitNight, difficulty: 3);
        MissionDefinition otherSeed = FreePlayGenerator.Generate(seed: 9999, preferredTime: null, difficulty: 2);

        Assert.True(runA.IsFreePlay);
        Assert.Equal(TimeOfDay.MoonlitNight, runA.TimeOfDay);
        Assert.Equal(runA.Title, runB.Title);
        Assert.Equal(runA.SeaState, runB.SeaState);
        Assert.Equal(runA.TargetTonnageRequired, runB.TargetTonnageRequired);
        Assert.Equal(runA.EscapeRadiusMeters, runB.EscapeRadiusMeters);
        Assert.Equal(runA.ConvoyOrigin, runB.ConvoyOrigin);
        Assert.Equal(runA.Ships.Count, runB.Ships.Count);

        for (int i = 0; i < runA.Ships.Count; i++)
        {
            Assert.Equal(runA.Ships[i], runB.Ships[i]);
        }

        // Valid convoy composition & target tonnage
        float totalMerchantTonnage = runA.Ships
            .Where(s => s.Class is ShipClass.MerchantFreighter or ShipClass.OilTanker or ShipClass.TroopTransport)
            .Sum(s => ShipCatalog.GetSpec(s.Class).Tonnage);

        int escortCount = runA.Ships.Count(s => s.Class is ShipClass.Corvette or ShipClass.NavalDestroyer);
        Assert.True(totalMerchantTonnage > 0f);
        Assert.InRange(runA.TargetTonnageRequired, 1000f, totalMerchantTonnage);
        Assert.True(escortCount >= 1);
        Assert.True(runA.EscapeRadiusMeters > 0f);

        // Different seed produces distinct convoy origin
        Assert.NotEqual(runA.ConvoyOrigin, otherSeed.ConvoyOrigin);
    }

    [Fact]
    public void ProfileStore_RoundTripsUnlocksAndTonnage_ToTempJsonFile()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"subsim-profile-test-{Guid.NewGuid():N}");
        string filePath = Path.Combine(tempDir, "profile.json");

        try
        {
            var store = new ProfileStore(filePath);

            // Missing file -> sensible defaults
            PlayerProfile defaults = store.Load();
            Assert.Contains(1, defaults.UnlockedMissionIds);
            Assert.Equal(0f, defaults.TotalTonnageSunk);
            Assert.NotNull(defaults.Audio);
            Assert.NotNull(defaults.Graphics);

            // Mutate, record victory, save, and reload
            defaults.RecordMissionVictory(completedMissionId: 1, sunkTonnage: 18200f);
            defaults.Audio.MasterVolume = 0.65f;
            defaults.Audio.HydrophoneVolume = 0.95f;
            defaults.Graphics.TargetFps = 120;
            defaults.Graphics.EnableBloom = false;

            store.Save(defaults);
            Assert.True(File.Exists(filePath));

            PlayerProfile reloaded = store.Load();
            Assert.Contains(1, reloaded.UnlockedMissionIds);
            Assert.Contains(2, reloaded.UnlockedMissionIds);
            Assert.Equal(18200f, reloaded.TotalTonnageSunk, 2);
            Assert.Equal(1, reloaded.MissionsCompleted);
            Assert.Equal(0.65f, reloaded.Audio.MasterVolume, 3);
            Assert.Equal(0.95f, reloaded.Audio.HydrophoneVolume, 3);
            Assert.Equal(120, reloaded.Graphics.TargetFps);
            Assert.False(reloaded.Graphics.EnableBloom);

            // Corrupt JSON -> returns sensible defaults instead of throwing
            File.WriteAllText(filePath, "{ not valid json !!!");
            PlayerProfile recovered = store.Load();
            Assert.Contains(1, recovered.UnlockedMissionIds);
            Assert.Equal(0f, recovered.TotalTonnageSunk);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
