using System.Numerics;
using SubSim.Core.Ships;
using SubSim.Core.Submarine;
using SubSim.Core.World;

namespace SubSim.Core.Missions;

public static class FreePlayGenerator
{
    private const float DegToRad = MathF.PI / 180f;

    private static readonly string[] SectorNames =
    [
        "North Atlantic",
        "Denmark Strait",
        "Bay of Biscay",
        "Norwegian Sea",
        "Greenland Gap",
        "Western Approaches",
        "Azores Corridor",
        "Celtic Sea",
    ];

    public static MissionDefinition Generate(int seed, TimeOfDay? preferredTime, int difficulty)
    {
        int clampedDifficulty = Math.Clamp(difficulty, 1, 5);
        var rng = new Random(seed);

        TimeOfDay timeOfDay = preferredTime ?? (TimeOfDay)rng.Next(4);
        (float baseSeaState, float baseVisibility, float baseNoise, float thermocline) = timeOfDay switch
        {
            TimeOfDay.TwilightDawn => (0.22f, 3800f, 49f, 65f),
            TimeOfDay.OvercastDay => (0.40f, 4500f, 54f, 60f),
            TimeOfDay.MoonlitNight => (0.45f, 2600f, 57f, 58f),
            TimeOfDay.StormySea => (0.80f, 1850f, 67f, 50f),
            _ => (0.35f, 4000f, 54f, 60f),
        };

        float seaState = Math.Clamp(baseSeaState + ((rng.NextSingle() - 0.5f) * 0.16f), 0.1f, 0.95f);
        float visibility = MathF.Max(1200f, baseVisibility + ((rng.NextSingle() - 0.5f) * 400f));
        float ambientNoise = baseNoise + ((rng.NextSingle() - 0.5f) * 4f);

        float convoyRangeMeters = 2100f + rng.NextSingle() * 1400f;
        float convoyBearingDeg = rng.NextSingle() * 360f;
        float bearingRad = convoyBearingDeg * DegToRad;
        var convoyOrigin = new Vector2(
            MathF.Sin(bearingRad) * convoyRangeMeters,
            MathF.Cos(bearingRad) * convoyRangeMeters);

        // Convoy crosses roughly perpendicular to the submarine's initial bearing for a tactical intercept
        float crossingOffset = (rng.Next(2) == 0 ? 75f : -75f) + ((rng.NextSingle() - 0.5f) * 40f);
        float convoyHeadingDeg = NormalizeHeading(convoyBearingDeg + crossingOffset);

        int merchantCount = 2 + clampedDifficulty; // 3..7 merchants
        int escortCount = clampedDifficulty;       // 1..5 escorts
        int columns = merchantCount <= 3 ? 2 : 3;

        var ships = new List<ShipSpawnSpec>(merchantCount + escortCount);
        float totalMerchantTonnage = 0f;

        for (int i = 0; i < merchantCount; i++)
        {
            int col = i % columns;
            int row = i / columns;
            ShipClass merchantClass = PickMerchantClass(rng, clampedDifficulty);
            Vector2 offset = ShipCatalog.ComputeConvoySlotOffset(convoyHeadingDeg, col, columns, row, 460f, 360f);
            ships.Add(new ShipSpawnSpec(merchantClass, convoyOrigin + offset, convoyHeadingDeg));
            totalMerchantTonnage += ShipCatalog.GetSpec(merchantClass).Tonnage;
        }

        for (int e = 0; e < escortCount; e++)
        {
            float relativeBearing = ComputeEscortBearing(e, escortCount);
            float screenRadius = 950f + rng.NextSingle() * 300f;
            ShipClass escortClass = PickEscortClass(rng, clampedDifficulty);
            Vector2 offset = ShipCatalog.ComputeEscortScreenOffset(convoyHeadingDeg, relativeBearing, screenRadius);
            ships.Add(new ShipSpawnSpec(escortClass, convoyOrigin + offset, convoyHeadingDeg));
        }

        float targetRatio = 0.40f + (clampedDifficulty * 0.05f);
        float rawTarget = totalMerchantTonnage * targetRatio;
        float targetTonnage = Math.Clamp(MathF.Round(rawTarget / 100f) * 100f, 5000f, totalMerchantTonnage);
        float escapeRadius = 3200f + (clampedDifficulty * 350f);

        string sector = SectorNames[rng.Next(SectorNames.Length)];
        string title = $"Patrol: {sector} (Diff {clampedDifficulty})";
        string briefing = $"Free-play patrol in the {sector} sector. Sink at least {targetTonnage:N0} tons of merchant shipping from a {merchantCount}-ship convoy guarded by {escortCount} escort(s), then escape past {escapeRadius:N0} m.";

        float startDepth = timeOfDay == TimeOfDay.StormySea ? 90f : 42f;
        bool periscopeRaised = startDepth <= SubmarinePhysics.PeriscopeMaxDepthFeet;

        return new MissionDefinition(
            Id: 0,
            Title: title,
            TimeOfDay: timeOfDay,
            SeaState: seaState,
            TargetTonnageRequired: targetTonnage,
            EscapeRadiusMeters: escapeRadius,
            Briefing: briefing,
            ConvoyOrigin: convoyOrigin,
            VisibilityMeters: visibility,
            AmbientNoiseDb: ambientNoise,
            ThermoclineDepthMeters: thermocline,
            SubmarineStart: new SubmarineStartSpec(
                Position: Vector2.Zero,
                HeadingDeg: convoyBearingDeg,
                DepthFeet: startDepth,
                Telegraph: TelegraphOrder.AheadOneThird,
                PeriscopeRaised: periscopeRaised),
            Ships: ships,
            IsFreePlay: true,
            Seed: seed,
            Difficulty: clampedDifficulty);
    }

    private static ShipClass PickMerchantClass(Random rng, int difficulty)
    {
        float roll = rng.NextSingle();
        float transportChance = difficulty >= 3 ? 0.20f + (difficulty - 3) * 0.10f : 0.08f;
        float tankerChance = 0.30f;

        if (roll < transportChance)
        {
            return ShipClass.TroopTransport;
        }

        if (roll < transportChance + tankerChance)
        {
            return ShipClass.OilTanker;
        }

        return ShipClass.MerchantFreighter;
    }

    private static ShipClass PickEscortClass(Random rng, int difficulty)
    {
        float destroyerChance = Math.Clamp(0.25f + (difficulty * 0.15f), 0.3f, 0.9f);
        return rng.NextSingle() < destroyerChance ? ShipClass.NavalDestroyer : ShipClass.Corvette;
    }

    private static float ComputeEscortBearing(int index, int total)
    {
        if (total <= 1)
        {
            return 0f;
        }

        float step = 360f / total;
        return NormalizeHeading((index * step) - 45f);
    }

    private static float NormalizeHeading(float deg)
    {
        float wrapped = deg % 360f;
        return wrapped < 0f ? wrapped + 360f : wrapped;
    }
}
