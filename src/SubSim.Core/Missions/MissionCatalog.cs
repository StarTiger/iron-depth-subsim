using System.Numerics;
using SubSim.Core.Ships;
using SubSim.Core.Submarine;
using SubSim.Core.World;

namespace SubSim.Core.Missions;

public readonly record struct ShipSpawnSpec(
    ShipClass Class,
    Vector2 Position,
    float HeadingDeg,
    float? SpeedKnotsOverride = null);

public readonly record struct SubmarineStartSpec(
    Vector2 Position,
    float HeadingDeg,
    float DepthFeet,
    float HullIntegrity = 100f,
    int ActiveBurstPipes = 0,
    int ActiveSparkingConduits = 0,
    TelegraphOrder Telegraph = TelegraphOrder.AheadOneThird,
    bool PeriscopeRaised = false)
{
    public void ApplyTo(SubmarineState sub)
    {
        sub.Position = Position;
        sub.HeadingDeg = HeadingDeg;
        sub.DepthFeet = Math.Clamp(DepthFeet, SubmarineState.MinDepthFeet, SubmarineState.MaxDepthFeet);
        sub.TargetDepthFeet = sub.DepthFeet;
        sub.HullIntegrity = Math.Clamp(HullIntegrity, 0f, 100f);
        sub.ActiveBurstPipes = Math.Max(0, ActiveBurstPipes);
        sub.ActiveSparkingConduits = Math.Max(0, ActiveSparkingConduits);
        sub.FloodingRate = sub.ActiveBurstPipes * DamageSystem.FloodingRatePerPipe;
        sub.Telegraph = Telegraph;
        sub.PeriscopeRaised = PeriscopeRaised && sub.DepthFeet <= SubmarinePhysics.PeriscopeMaxDepthFeet;
        sub.CurrentStation = sub.DepthFeet <= 0f ? ControlStation.Helm : (sub.PeriscopeRaised ? ControlStation.Periscope : ControlStation.Helm);
    }
}

public sealed record MissionDefinition(
    int Id,
    string Title,
    TimeOfDay TimeOfDay,
    float SeaState,
    float TargetTonnageRequired,
    float EscapeRadiusMeters,
    string Briefing,
    Vector2 ConvoyOrigin,
    float VisibilityMeters,
    float AmbientNoiseDb,
    float ThermoclineDepthMeters,
    SubmarineStartSpec SubmarineStart,
    IReadOnlyList<ShipSpawnSpec> Ships,
    bool IsFreePlay = false,
    int Seed = 0,
    int Difficulty = 1)
{
    public EnvironmentState CreateEnvironmentState() => new()
    {
        TimeOfDay = TimeOfDay,
        SeaState = Math.Clamp(SeaState, 0f, 1f),
        VisibilityMeters = MathF.Max(500f, VisibilityMeters),
        AmbientNoiseDb = AmbientNoiseDb,
        ThermoclineDepthMeters = ThermoclineDepthMeters,
    };

    public SubmarineState CreateSubmarineState()
    {
        var sub = new SubmarineState();
        SubmarineStart.ApplyTo(sub);
        return sub;
    }

    public ShipEntity[] SpawnShips()
    {
        var entities = new ShipEntity[Ships.Count];
        for (int i = 0; i < Ships.Count; i++)
        {
            ShipSpawnSpec spec = Ships[i];
            var entity = new ShipEntity(i + 1, spec.Class, spec.Position, spec.HeadingDeg);
            if (spec.SpeedKnotsOverride.HasValue && float.IsFinite(spec.SpeedKnotsOverride.Value))
            {
                entity.SpeedKnots = MathF.Max(0f, spec.SpeedKnotsOverride.Value);
            }

            entities[i] = entity;
        }

        return entities;
    }
}

public static class MissionCatalog
{
    private static readonly MissionDefinition[] CuratedMissions =
    [
        CreateMission1DawnConvoyAmbush(),
        CreateMission2LoneTanker(),
        CreateMission3SilentPassage(),
        CreateMission4NightWolfpackIntercept(),
        CreateMission5TheGauntlet(),
    ];

    public static IReadOnlyList<MissionDefinition> GetAll() => CuratedMissions;

    public static MissionDefinition? GetById(int id)
    {
        for (int i = 0; i < CuratedMissions.Length; i++)
        {
            if (CuratedMissions[i].Id == id)
            {
                return CuratedMissions[i];
            }
        }

        return null;
    }

    private static MissionDefinition CreateMission1DawnConvoyAmbush()
    {
        var convoyOrigin = new Vector2(0f, 2200f);
        const float convoyHeading = 90f;

        ShipSpawnSpec[] ships =
        [
            new(ShipClass.MerchantFreighter, convoyOrigin + ShipCatalog.ComputeConvoySlotOffset(convoyHeading, 0, 2, 0), convoyHeading),
            new(ShipClass.OilTanker, convoyOrigin + ShipCatalog.ComputeConvoySlotOffset(convoyHeading, 1, 2, 0), convoyHeading),
            new(ShipClass.MerchantFreighter, convoyOrigin + ShipCatalog.ComputeConvoySlotOffset(convoyHeading, 0, 2, 1), convoyHeading),
            new(ShipClass.MerchantFreighter, convoyOrigin + ShipCatalog.ComputeConvoySlotOffset(convoyHeading, 1, 2, 1), convoyHeading),
            new(ShipClass.NavalDestroyer, convoyOrigin + ShipCatalog.ComputeEscortScreenOffset(convoyHeading, -45f, 1050f), convoyHeading),
            new(ShipClass.NavalDestroyer, convoyOrigin + ShipCatalog.ComputeEscortScreenOffset(convoyHeading, 55f, 1150f), convoyHeading),
        ];

        return new MissionDefinition(
            Id: 1,
            Title: "Dawn Convoy Ambush",
            TimeOfDay: TimeOfDay.TwilightDawn,
            SeaState: 0.2f,
            TargetTonnageRequired: 14000f,
            EscapeRadiusMeters: 3500f,
            Briefing: "Intercept a calm-sea dawn merchant convoy screened by two naval destroyers. Strike from periscope depth and slip away before the escorts pin you down.",
            ConvoyOrigin: convoyOrigin,
            VisibilityMeters: 3800f,
            AmbientNoiseDb: 48f,
            ThermoclineDepthMeters: 65f,
            SubmarineStart: new SubmarineStartSpec(
                Position: Vector2.Zero,
                HeadingDeg: 0f,
                DepthFeet: 42f,
                Telegraph: TelegraphOrder.AheadOneThird,
                PeriscopeRaised: true),
            Ships: ships,
            Difficulty: 1);
    }

    private static MissionDefinition CreateMission2LoneTanker()
    {
        var convoyOrigin = new Vector2(200f, 2000f);
        const float convoyHeading = 75f;

        ShipSpawnSpec[] ships =
        [
            new(ShipClass.OilTanker, convoyOrigin + ShipCatalog.ComputeConvoySlotOffset(convoyHeading, 0, 2, 0, 400f, 350f), convoyHeading),
            new(ShipClass.MerchantFreighter, convoyOrigin + ShipCatalog.ComputeConvoySlotOffset(convoyHeading, 1, 2, 0, 400f, 350f), convoyHeading),
        ];

        return new MissionDefinition(
            Id: 2,
            Title: "Lone Tanker",
            TimeOfDay: TimeOfDay.TwilightDawn,
            SeaState: 0.25f,
            TargetTonnageRequired: 10500f,
            EscapeRadiusMeters: 2800f,
            Briefing: "An unescorted volatile oil tanker and its trailing freighter have fallen behind their convoy. Conserve torpedoes—surface and finish them with the deck gun.",
            ConvoyOrigin: convoyOrigin,
            VisibilityMeters: 4000f,
            AmbientNoiseDb: 50f,
            ThermoclineDepthMeters: 60f,
            SubmarineStart: new SubmarineStartSpec(
                Position: Vector2.Zero,
                HeadingDeg: 10f,
                DepthFeet: 0f,
                Telegraph: TelegraphOrder.AheadTwoThirds,
                PeriscopeRaised: false),
            Ships: ships,
            Difficulty: 1);
    }

    private static MissionDefinition CreateMission3SilentPassage()
    {
        var convoyOrigin = new Vector2(-150f, 2600f);
        const float convoyHeading = 105f;

        ShipSpawnSpec[] ships =
        [
            new(ShipClass.MerchantFreighter, convoyOrigin + ShipCatalog.ComputeConvoySlotOffset(convoyHeading, 0, 2, 0), convoyHeading),
            new(ShipClass.OilTanker, convoyOrigin + ShipCatalog.ComputeConvoySlotOffset(convoyHeading, 1, 2, 0), convoyHeading),
            new(ShipClass.MerchantFreighter, convoyOrigin + ShipCatalog.ComputeConvoySlotOffset(convoyHeading, 0, 2, 1), convoyHeading),
            new(ShipClass.MerchantFreighter, convoyOrigin + ShipCatalog.ComputeConvoySlotOffset(convoyHeading, 1, 2, 1), convoyHeading),
            new(ShipClass.Corvette, convoyOrigin + ShipCatalog.ComputeEscortScreenOffset(convoyHeading, -35f, 950f), convoyHeading),
            new(ShipClass.Corvette, convoyOrigin + ShipCatalog.ComputeEscortScreenOffset(convoyHeading, 35f, 950f), convoyHeading),
            new(ShipClass.NavalDestroyer, convoyOrigin + ShipCatalog.ComputeEscortScreenOffset(convoyHeading, -110f, 1200f), convoyHeading),
            new(ShipClass.NavalDestroyer, convoyOrigin + ShipCatalog.ComputeEscortScreenOffset(convoyHeading, 110f, 1200f), convoyHeading),
        ];

        return new MissionDefinition(
            Id: 3,
            Title: "Silent Passage",
            TimeOfDay: TimeOfDay.OvercastDay,
            SeaState: 0.4f,
            TargetTonnageRequired: 15000f,
            EscapeRadiusMeters: 4000f,
            Briefing: "A heavy cargo convoy is guarded by a dense corvette and destroyer picket line under overcast skies. Run silent beneath the thermocline and favor wakeless electric torpedoes.",
            ConvoyOrigin: convoyOrigin,
            VisibilityMeters: 4500f,
            AmbientNoiseDb: 54f,
            ThermoclineDepthMeters: 55f,
            SubmarineStart: new SubmarineStartSpec(
                Position: Vector2.Zero,
                HeadingDeg: 355f,
                DepthFeet: 95f,
                Telegraph: TelegraphOrder.Silent,
                PeriscopeRaised: false),
            Ships: ships,
            Difficulty: 2);
    }

    private static MissionDefinition CreateMission4NightWolfpackIntercept()
    {
        var convoyOrigin = new Vector2(300f, 2400f);
        const float convoyHeading = 60f;

        ShipSpawnSpec[] ships =
        [
            new(ShipClass.TroopTransport, convoyOrigin + ShipCatalog.ComputeConvoySlotOffset(convoyHeading, 0, 2, 0, 500f, 400f), convoyHeading),
            new(ShipClass.TroopTransport, convoyOrigin + ShipCatalog.ComputeConvoySlotOffset(convoyHeading, 1, 2, 0, 500f, 400f), convoyHeading),
            new(ShipClass.MerchantFreighter, convoyOrigin + ShipCatalog.ComputeConvoySlotOffset(convoyHeading, 0, 1, 1, 500f, 400f), convoyHeading),
            new(ShipClass.NavalDestroyer, convoyOrigin + ShipCatalog.ComputeEscortScreenOffset(convoyHeading, -30f, 1100f), convoyHeading),
            new(ShipClass.NavalDestroyer, convoyOrigin + ShipCatalog.ComputeEscortScreenOffset(convoyHeading, 45f, 1100f), convoyHeading),
            new(ShipClass.Corvette, convoyOrigin + ShipCatalog.ComputeEscortScreenOffset(convoyHeading, 165f, 1000f), convoyHeading),
        ];

        return new MissionDefinition(
            Id: 4,
            Title: "Night Wolfpack Intercept",
            TimeOfDay: TimeOfDay.MoonlitNight,
            SeaState: 0.5f,
            TargetTonnageRequired: 22000f,
            EscapeRadiusMeters: 4200f,
            Briefing: "High-speed troop transports are racing across moonlit waters with aggressive destroyer escorts. Lead your shots carefully and break contact into the dark.",
            ConvoyOrigin: convoyOrigin,
            VisibilityMeters: 2600f,
            AmbientNoiseDb: 58f,
            ThermoclineDepthMeters: 60f,
            SubmarineStart: new SubmarineStartSpec(
                Position: Vector2.Zero,
                HeadingDeg: 15f,
                DepthFeet: 45f,
                Telegraph: TelegraphOrder.AheadTwoThirds,
                PeriscopeRaised: true),
            Ships: ships,
            Difficulty: 3);
    }

    private static MissionDefinition CreateMission5TheGauntlet()
    {
        var convoyOrigin = new Vector2(0f, 2500f);
        const float convoyHeading = 120f;

        ShipSpawnSpec[] ships =
        [
            new(ShipClass.TroopTransport, convoyOrigin + ShipCatalog.ComputeConvoySlotOffset(convoyHeading, 0, 2, 0), convoyHeading),
            new(ShipClass.OilTanker, convoyOrigin + ShipCatalog.ComputeConvoySlotOffset(convoyHeading, 1, 2, 0), convoyHeading),
            new(ShipClass.NavalDestroyer, convoyOrigin + ShipCatalog.ComputeEscortScreenOffset(convoyHeading, -40f, 1000f), convoyHeading),
            new(ShipClass.NavalDestroyer, convoyOrigin + ShipCatalog.ComputeEscortScreenOffset(convoyHeading, 40f, 1000f), convoyHeading),
            new(ShipClass.NavalDestroyer, convoyOrigin + ShipCatalog.ComputeEscortScreenOffset(convoyHeading, 180f, 1150f), convoyHeading),
            new(ShipClass.Corvette, convoyOrigin + ShipCatalog.ComputeEscortScreenOffset(convoyHeading, -135f, 1050f), convoyHeading),
        ];

        return new MissionDefinition(
            Id: 5,
            Title: "The Gauntlet",
            TimeOfDay: TimeOfDay.StormySea,
            SeaState: 0.85f,
            TargetTonnageRequired: 14800f,
            EscapeRadiusMeters: 4800f,
            Briefing: "Already battered by an earlier depth-charge run with a burst pipe flooding the boat, you must stabilize the hull, sink a high-value target, and survive a hunter-killer destroyer pack in heavy storm seas.",
            ConvoyOrigin: convoyOrigin,
            VisibilityMeters: 1800f,
            AmbientNoiseDb: 68f,
            ThermoclineDepthMeters: 50f,
            SubmarineStart: new SubmarineStartSpec(
                Position: Vector2.Zero,
                HeadingDeg: 0f,
                DepthFeet: 120f,
                HullIntegrity: 75f,
                ActiveBurstPipes: 1,
                ActiveSparkingConduits: 0,
                Telegraph: TelegraphOrder.Silent,
                PeriscopeRaised: false),
            Ships: ships,
            Difficulty: 4);
    }
}
