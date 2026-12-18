using System.Numerics;
using SubSim.Core.Submarine;
using SubSim.Core.Weapons;

namespace SubSim.Core.Ships;

public readonly record struct DestroyerAction(
    DestroyerAiState NewState,
    bool PingedActiveSonar,
    bool DroppedDepthCharges,
    int DepthChargeCount,
    Vector2 DropPosition,
    bool AlertTriggered,
    bool FooledByDecoy);

public sealed class DestroyerAiController
{
    public const float WakeVisualRangeMeters = 2500f;
    public const float SurfacedVisualRangeMeters = 2000f;
    public const float PeriscopeVisualRangeMeters = 900f;
    public const float WakeDatumArrivalRadiusMeters = 220f;
    public const float AsdicLockRangeMeters = 1800f;
    public const float AsdicMaxDepthFeet = 460f;
    public const float DepthChargeDropRadiusMeters = 90f;
    public const float DepthChargeReloadSeconds = 12f;
    public const float ActiveSearchSonarIntervalSeconds = 4f;
    public const float AttackRunSonarIntervalSeconds = 2.5f;
    public const float ActiveSearchTimeoutSeconds = 60f;
    public const float KillAssessmentMinDurationSeconds = 3f;
    public const float KillAssessmentTimeoutSeconds = 15f;
    public const float DecoyAssessmentRadiusMeters = 450f;
    public const float PassiveAlertFloorDb = 55f;
    public const float KillAssessmentNoiseThresholdDb = 58f;
    public const float KillAssessmentSilentSpeedMaxKnots = 3.5f;
    public const float AsdicBlindZoneMeters = 110f;

    private const float DegToRad = MathF.PI / 180f;
    private const float RadToDeg = 180f / MathF.PI;
    private const float AccelerationKnotsPerSec = 2.2f;

    /// <summary>
    /// Advances the hunter-killer escort AI state machine by <paramref name="dt"/> seconds.
    /// Strictly zero-allocation.
    /// </summary>
    public DestroyerAction Tick(
        ShipEntity destroyer,
        SubmarineState sub,
        ReadOnlySpan<TorpedoEntity> torpedoes,
        ReadOnlySpan<DecoySlick> decoys,
        float subNoiseDb,
        float dt)
    {
        if (!float.IsFinite(dt) || dt <= 0f || destroyer.IsSinking || destroyer.IsSunk)
        {
            return new DestroyerAction(
                NewState: destroyer.EscortAiState,
                PingedActiveSonar: false,
                DroppedDepthCharges: false,
                DepthChargeCount: 0,
                DropPosition: default,
                AlertTriggered: false,
                FooledByDecoy: false);
        }

        ShipSpec spec = destroyer.Spec;
        float safeNoiseDb = float.IsFinite(subNoiseDb) ? MathF.Max(0f, subNoiseDb) : 0f;
        float safeSubSpeed = float.IsFinite(sub.SpeedKnots) ? MathF.Max(0f, sub.SpeedKnots) : 0f;

        destroyer.AiStateTimer += dt;
        if (destroyer.DepthChargeCooldown > 0f)
        {
            destroyer.DepthChargeCooldown = MathF.Max(0f, destroyer.DepthChargeCooldown - dt);
        }

        if (destroyer.SonarPingCooldown > 0f)
        {
            destroyer.SonarPingCooldown = MathF.Max(0f, destroyer.SonarPingCooldown - dt);
        }

        bool pingedActiveSonar = false;
        bool droppedDepthCharges = false;
        int depthChargeCount = 0;
        Vector2 dropPosition = default;
        bool alertTriggered = false;
        bool fooledByDecoy = false;

        float distToSub = Vector2.Distance(destroyer.Position, sub.Position);

        switch (destroyer.EscortAiState)
        {
            case DestroyerAiState.EscortPatrol:
                AdjustSpeed(destroyer, spec.CruiseSpeedKnots, dt);
                SteerTowardHeading(destroyer, destroyer.PatrolHeadingDeg, spec.TurnRateDegPerSec, dt);

                if (TrySpotSteamTorpedoWake(destroyer.Position, torpedoes, out Vector2 launchDatum))
                {
                    destroyer.LastKnownDatum = launchDatum;
                    destroyer.EscortAiState = DestroyerAiState.WakeAlert;
                    destroyer.AiStateTimer = 0f;
                    alertTriggered = true;
                }
                else if (CanDetectSubPassivelyOrVisually(sub, distToSub, safeNoiseDb))
                {
                    destroyer.LastKnownDatum = sub.Position;
                    destroyer.EscortAiState = DestroyerAiState.ActiveSearch;
                    destroyer.AiStateTimer = 0f;
                    alertTriggered = true;
                }

                break;

            case DestroyerAiState.WakeAlert:
                AdjustSpeed(destroyer, spec.MaxSpeedKnots * 0.9f, dt);
                SteerTowardPoint(destroyer, destroyer.LastKnownDatum, spec.TurnRateDegPerSec, dt);

                float distToWakeDatum = Vector2.Distance(destroyer.Position, destroyer.LastKnownDatum);
                if (distToWakeDatum <= WakeDatumArrivalRadiusMeters || CanDetectSubPassivelyOrVisually(sub, distToSub, safeNoiseDb))
                {
                    if (CanDetectSubPassivelyOrVisually(sub, distToSub, safeNoiseDb))
                    {
                        destroyer.LastKnownDatum = sub.Position;
                    }

                    destroyer.EscortAiState = DestroyerAiState.ActiveSearch;
                    destroyer.AiStateTimer = 0f;
                    destroyer.SonarPingCooldown = 0f;
                }

                break;

            case DestroyerAiState.ActiveSearch:
                AdjustSpeed(destroyer, spec.MaxSpeedKnots * 0.65f, dt);
                SteerSearchPattern(destroyer, spec.TurnRateDegPerSec, dt);

                bool acquiredFix = false;

                if (spec.HasActiveSonar && destroyer.SonarPingCooldown <= 0f)
                {
                    pingedActiveSonar = true;
                    destroyer.SonarPingCooldown = ActiveSearchSonarIntervalSeconds;

                    if (distToSub <= AsdicLockRangeMeters && sub.DepthFeet <= AsdicMaxDepthFeet)
                    {
                        acquiredFix = true;
                    }
                }

                if (!acquiredFix && CanDetectSubPassivelyOrVisually(sub, distToSub, safeNoiseDb))
                {
                    acquiredFix = true;
                }

                if (acquiredFix)
                {
                    destroyer.LastKnownDatum = sub.Position;
                    destroyer.AiStateTimer = 0f;

                    if (spec.HasDepthCharges && destroyer.DepthChargesRemaining > 0)
                    {
                        destroyer.EscortAiState = DestroyerAiState.AttackRun;
                        alertTriggered = true;
                    }
                }
                else if (destroyer.AiStateTimer >= ActiveSearchTimeoutSeconds)
                {
                    destroyer.EscortAiState = DestroyerAiState.EscortPatrol;
                    destroyer.AiStateTimer = 0f;
                }

                break;

            case DestroyerAiState.AttackRun:
                if (!spec.HasDepthCharges || destroyer.DepthChargesRemaining <= 0)
                {
                    destroyer.EscortAiState = DestroyerAiState.EscortPatrol;
                    destroyer.AiStateTimer = 0f;
                    break;
                }

                AdjustSpeed(destroyer, spec.MaxSpeedKnots, dt);

                // Track sub with rapid ASDIC pings outside the overhead blind zone
                if (distToSub > AsdicBlindZoneMeters)
                {
                    if (spec.HasActiveSonar && destroyer.SonarPingCooldown <= 0f)
                    {
                        pingedActiveSonar = true;
                        destroyer.SonarPingCooldown = AttackRunSonarIntervalSeconds;

                        if (distToSub <= AsdicLockRangeMeters && sub.DepthFeet <= AsdicMaxDepthFeet)
                        {
                            destroyer.LastKnownDatum = sub.Position;
                        }
                    }
                    else if (CanDetectSubPassivelyOrVisually(sub, distToSub, safeNoiseDb))
                    {
                        destroyer.LastKnownDatum = sub.Position;
                    }
                }

                if (destroyer.DepthChargeCooldown > 0f)
                {
                    // Open distance while racks reload to set up a clean second attack pass
                    SteerAwayFromPoint(destroyer, destroyer.LastKnownDatum, spec.TurnRateDegPerSec, dt);
                }
                else
                {
                    SteerTowardPoint(destroyer, destroyer.LastKnownDatum, spec.TurnRateDegPerSec, dt);

                    float distToAttackDatum = Vector2.Distance(destroyer.Position, destroyer.LastKnownDatum);
                    if (distToAttackDatum <= DepthChargeDropRadiusMeters)
                    {
                        int pattern = Math.Min(spec.DepthChargePatternSize, destroyer.DepthChargesRemaining);
                        destroyer.DepthChargesRemaining -= pattern;
                        destroyer.DepthChargeCooldown = DepthChargeReloadSeconds;

                        droppedDepthCharges = true;
                        depthChargeCount = pattern;
                        dropPosition = destroyer.Position;

                        destroyer.EscortAiState = DestroyerAiState.KillAssessment;
                        destroyer.AiStateTimer = 0f;
                    }
                }

                break;

            case DestroyerAiState.KillAssessment:
                AdjustSpeed(destroyer, spec.MaxSpeedKnots * 0.45f, dt);

                // Immediate re-attack if sub betrays itself with persistent noise or high speed
                bool noisyOrMovingFast =
                    (safeNoiseDb >= KillAssessmentNoiseThresholdDb || safeSubSpeed >= 4.5f)
                    && distToSub <= 2200f;

                if (noisyOrMovingFast || (!sub.IsSubmerged && distToSub <= SurfacedVisualRangeMeters))
                {
                    destroyer.LastKnownDatum = sub.Position;
                    destroyer.AiStateTimer = 0f;

                    if (spec.HasDepthCharges && destroyer.DepthChargesRemaining > 0)
                    {
                        destroyer.EscortAiState = DestroyerAiState.AttackRun;
                        alertTriggered = true;
                    }
                    else
                    {
                        destroyer.EscortAiState = DestroyerAiState.EscortPatrol;
                    }

                    break;
                }

                // Check for debris + diesel oil + air bubble decoy paired with a silent sub
                bool subIsSilent = safeNoiseDb < KillAssessmentNoiseThresholdDb
                    && safeSubSpeed <= KillAssessmentSilentSpeedMaxKnots;

                if (subIsSilent
                    && destroyer.AiStateTimer >= KillAssessmentMinDurationSeconds
                    && HasConvincingDecoyNearDatum(destroyer.LastKnownDatum, destroyer.Position, decoys))
                {
                    fooledByDecoy = true;
                    destroyer.EscortAiState = DestroyerAiState.EscortPatrol;
                    destroyer.AiStateTimer = 0f;
                    break;
                }

                if (destroyer.AiStateTimer >= KillAssessmentTimeoutSeconds)
                {
                    destroyer.EscortAiState = DestroyerAiState.ActiveSearch;
                    destroyer.AiStateTimer = 0f;
                    destroyer.SonarPingCooldown = 0f;
                }

                break;
        }

        return new DestroyerAction(
            NewState: destroyer.EscortAiState,
            PingedActiveSonar: pingedActiveSonar,
            DroppedDepthCharges: droppedDepthCharges,
            DepthChargeCount: depthChargeCount,
            DropPosition: dropPosition,
            AlertTriggered: alertTriggered,
            FooledByDecoy: fooledByDecoy);
    }

    private static bool TrySpotSteamTorpedoWake(
        Vector2 destroyerPos,
        ReadOnlySpan<TorpedoEntity> torpedoes,
        out Vector2 launchDatum)
    {
        for (int i = 0; i < torpedoes.Length; i++)
        {
            TorpedoEntity torp = torpedoes[i];
            if (!torp.IsActive || !torp.LeavesVisibleWake)
            {
                continue;
            }

            float dist = Vector2.Distance(destroyerPos, torp.Position);
            if (dist <= WakeVisualRangeMeters)
            {
                float headingRad = torp.HeadingDeg * DegToRad;
                var forward = new Vector2(MathF.Sin(headingRad), MathF.Cos(headingRad));
                float traceBack = MathF.Max(0f, torp.DistanceTraveledMeters);
                launchDatum = torp.Position - forward * traceBack;
                return true;
            }
        }

        launchDatum = default;
        return false;
    }

    private static bool CanDetectSubPassivelyOrVisually(SubmarineState sub, float distToSub, float subNoiseDb)
    {
        if (!sub.IsSubmerged && distToSub <= SurfacedVisualRangeMeters)
        {
            return true;
        }

        if (sub.PeriscopeRaised && distToSub <= PeriscopeVisualRangeMeters)
        {
            return true;
        }

        if (subNoiseDb >= PassiveAlertFloorDb)
        {
            float passiveRangeMeters = (subNoiseDb - 50f) * 80f;
            if (distToSub <= passiveRangeMeters)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasConvincingDecoyNearDatum(
        Vector2 datum,
        Vector2 destroyerPos,
        ReadOnlySpan<DecoySlick> decoys)
    {
        for (int i = 0; i < decoys.Length; i++)
        {
            DecoySlick decoy = decoys[i];
            if (decoy.DurationSeconds <= 0f)
            {
                continue;
            }

            if (!decoy.HasDebris || !decoy.HasDieselOil || !decoy.HasAirBubbles)
            {
                continue;
            }

            float distToDatum = Vector2.Distance(decoy.Position, datum);
            float distToDestroyer = Vector2.Distance(decoy.Position, destroyerPos);
            if (distToDatum <= DecoyAssessmentRadiusMeters || distToDestroyer <= DecoyAssessmentRadiusMeters)
            {
                return true;
            }
        }

        return false;
    }

    private static void SteerSearchPattern(ShipEntity destroyer, float turnRateDegPerSec, float dt)
    {
        float distToDatum = Vector2.Distance(destroyer.Position, destroyer.LastKnownDatum);
        if (distToDatum > WakeDatumArrivalRadiusMeters)
        {
            SteerTowardPoint(destroyer, destroyer.LastKnownDatum, turnRateDegPerSec, dt);
        }
        else
        {
            // Sweep in a steady search turn around the datum
            destroyer.HeadingDeg = ShipEntity.NormalizeAngle360(destroyer.HeadingDeg + turnRateDegPerSec * 0.5f * dt);
        }
    }

    private static void SteerTowardPoint(ShipEntity destroyer, Vector2 target, float turnRateDegPerSec, float dt)
    {
        Vector2 delta = target - destroyer.Position;
        if (delta.LengthSquared() < 1f)
        {
            return;
        }

        float desiredHeadingDeg = ShipEntity.NormalizeAngle360(MathF.Atan2(delta.X, delta.Y) * RadToDeg);
        SteerTowardHeading(destroyer, desiredHeadingDeg, turnRateDegPerSec, dt);
    }

    private static void SteerAwayFromPoint(ShipEntity destroyer, Vector2 origin, float turnRateDegPerSec, float dt)
    {
        Vector2 delta = destroyer.Position - origin;
        if (delta.LengthSquared() < 1f)
        {
            return;
        }

        float awayHeadingDeg = ShipEntity.NormalizeAngle360(MathF.Atan2(delta.X, delta.Y) * RadToDeg);
        SteerTowardHeading(destroyer, awayHeadingDeg, turnRateDegPerSec, dt);
    }

    private static void SteerTowardHeading(ShipEntity destroyer, float desiredHeadingDeg, float turnRateDegPerSec, float dt)
    {
        float signedDelta = NormalizeSignedAngle180(desiredHeadingDeg - destroyer.HeadingDeg);
        float maxTurn = turnRateDegPerSec * dt;
        float turn = Math.Clamp(signedDelta, -maxTurn, maxTurn);
        destroyer.HeadingDeg = ShipEntity.NormalizeAngle360(destroyer.HeadingDeg + turn);
    }

    private static void AdjustSpeed(ShipEntity destroyer, float targetKnots, float dt)
    {
        float delta = targetKnots - destroyer.SpeedKnots;
        float maxStep = AccelerationKnotsPerSec * dt;
        destroyer.SpeedKnots = MathF.Max(0f, destroyer.SpeedKnots + Math.Clamp(delta, -maxStep, maxStep));
    }

    private static float NormalizeSignedAngle180(float angleDeg)
    {
        if (!float.IsFinite(angleDeg))
        {
            return 0f;
        }

        float normalized = (angleDeg + 180f) % 360f;
        if (normalized < 0f)
        {
            normalized += 360f;
        }

        return normalized - 180f;
    }
}
