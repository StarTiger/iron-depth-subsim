using System.Numerics;
using SubSim.Core.Ships;
using SubSim.Core.Submarine;

namespace SubSim.Core.Missions;

public enum MissionOutcome
{
    InProgress,
    Victory,
    DefeatHullCrushed,
    DefeatSunk,
}

public static class MissionOutcomeEvaluator
{
    public const float ActivePursuitRadiusMeters = 1500f;
    private const float ActivePursuitRadiusSquared = ActivePursuitRadiusMeters * ActivePursuitRadiusMeters;

    /// <summary>
    /// Evaluates mission victory/defeat state with zero heap allocations.
    /// </summary>
    public static MissionOutcome Evaluate(
        MissionDefinition def,
        SubmarineState sub,
        ReadOnlySpan<ShipEntity> ships)
    {
        // 1. Defeat takes precedence if hull integrity is exhausted
        if (sub.HullIntegrity <= 0f)
        {
            return sub.DepthFeet >= SubmarinePhysics.CrushDepthFeet
                ? MissionOutcome.DefeatHullCrushed
                : MissionOutcome.DefeatSunk;
        }

        // 2. Check target tonnage sunk and active escort pursuit in a single zero-allocation pass
        float sunkTargetTonnage = 0f;
        bool underActivePursuit = false;

        for (int i = 0; i < ships.Length; i++)
        {
            ShipEntity ship = ships[i];
            if (IsTargetShip(ship.Class))
            {
                if (ship.IsSunk || ship.IsSinking)
                {
                    sunkTargetTonnage += ship.Spec.Tonnage;
                }
            }
            else if (!ship.IsSunk && !ship.IsSinking)
            {
                if (ship.EscortAiState is DestroyerAiState.AttackRun or DestroyerAiState.ActiveSearch)
                {
                    float distSq = Vector2.DistanceSquared(sub.Position, ship.Position);
                    if (distSq <= ActivePursuitRadiusSquared)
                    {
                        underActivePursuit = true;
                    }
                }
            }
        }

        if (sunkTargetTonnage < def.TargetTonnageRequired)
        {
            return MissionOutcome.InProgress;
        }

        if (underActivePursuit)
        {
            return MissionOutcome.InProgress;
        }

        float escapeRadiusSq = def.EscapeRadiusMeters * def.EscapeRadiusMeters;
        float distFromOriginSq = Vector2.DistanceSquared(sub.Position, def.ConvoyOrigin);
        if (distFromOriginSq < escapeRadiusSq)
        {
            return MissionOutcome.InProgress;
        }

        return MissionOutcome.Victory;
    }

    /// <summary>
    /// Computes total sunk merchant/target tonnage with zero heap allocations.
    /// </summary>
    public static float ComputeSunkTargetTonnage(ReadOnlySpan<ShipEntity> ships)
    {
        float sunk = 0f;
        for (int i = 0; i < ships.Length; i++)
        {
            ShipEntity ship = ships[i];
            if (IsTargetShip(ship.Class) && (ship.IsSunk || ship.IsSinking))
            {
                sunk += ship.Spec.Tonnage;
            }
        }

        return sunk;
    }

    private static bool IsTargetShip(ShipClass shipClass) => shipClass is
        ShipClass.MerchantFreighter or
        ShipClass.OilTanker or
        ShipClass.TroopTransport;
}
