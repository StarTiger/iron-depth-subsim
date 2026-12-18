using System.Numerics;
using SubSim.Core.Acoustics;
using SubSim.Core.Submarine;

namespace SubSim.Core.Weapons;

public struct TorpedoEntity
{
    public bool IsActive;
    public TorpedoType Type;
    public Vector2 Position;
    public float HeadingDeg;
    public float SpeedKnots;
    public bool LeavesVisibleWake;
    public float DistanceTraveledMeters;
    public float MaxRangeMeters;
    public int LockedAcousticSourceId;
}

public readonly record struct DeckGunShell(
    bool IsFired,
    Vector2 Origin,
    float BearingDeg,
    float ElevationDeg,
    float SplashRangeMeters,
    Vector2 SplashPosition,
    float FlightTimeSeconds);

public sealed class ProjectileSimulation
{
    private const float DegToRad = MathF.PI / 180f;
    private const float RadToDeg = 180f / MathF.PI;
    private const float GravityMps2 = 9.81f;

    /// <summary>Effective drag-adjusted muzzle velocity for WWII 88mm / 4-inch deck gun (~10.4 km max range at 45 deg).</summary>
    public const float DeckGunEffectiveVelocityMps = 320f;

    public const float AcousticForwardConeHalfAngleDeg = 60f;
    public const float AcousticTurnRateDegPerSec = 18f;
    public const float MinHomingBladeRateHz = 5f;

    public void TickTorpedoes(Span<TorpedoEntity> pool, ReadOnlySpan<AcousticSource> shipScrews, float dt)
    {
        if (dt <= 0f || !float.IsFinite(dt))
        {
            return;
        }

        for (int i = 0; i < pool.Length; i++)
        {
            ref TorpedoEntity torp = ref pool[i];
            if (!torp.IsActive)
            {
                continue;
            }

            if (torp.Type == TorpedoType.AcousticHoming && shipScrews.Length > 0)
            {
                SteerAcousticHoming(ref torp, shipScrews, dt);
            }

            float stepMeters = torp.SpeedKnots * SubmarinePhysics.KnotsToMetersPerSecond * dt;
            float headingRad = torp.HeadingDeg * DegToRad;
            torp.Position += new Vector2(MathF.Sin(headingRad) * stepMeters, MathF.Cos(headingRad) * stepMeters);
            torp.DistanceTraveledMeters += stepMeters;

            if (torp.DistanceTraveledMeters >= torp.MaxRangeMeters)
            {
                torp.IsActive = false;
            }
        }
    }

    public DeckGunShell FireDeckGun(Vector2 origin, float bearingDeg, float elevationDeg)
    {
        float safeBearing = float.IsFinite(bearingDeg) ? TdcCalculator.NormalizeAngle360(bearingDeg) : 0f;
        float safeElevation = float.IsFinite(elevationDeg) ? Math.Clamp(elevationDeg, 0f, 85f) : 0f;
        float elevRad = safeElevation * DegToRad;

        float flightTime = (2f * DeckGunEffectiveVelocityMps * MathF.Sin(elevRad)) / GravityMps2;
        float splashRange = (DeckGunEffectiveVelocityMps * DeckGunEffectiveVelocityMps * MathF.Sin(2f * elevRad)) / GravityMps2;

        float bearingRad = safeBearing * DegToRad;
        Vector2 splashPos = origin + new Vector2(MathF.Sin(bearingRad) * splashRange, MathF.Cos(bearingRad) * splashRange);

        return new DeckGunShell(
            IsFired: true,
            Origin: origin,
            BearingDeg: safeBearing,
            ElevationDeg: safeElevation,
            SplashRangeMeters: splashRange,
            SplashPosition: splashPos,
            FlightTimeSeconds: flightTime);
    }

    public DeckGunShell? TryFireDeckGun(SubmarineState sub, float bearingDeg, float elevationDeg)
    {
        if (sub is null || sub.IsSubmerged)
        {
            return null;
        }

        return FireDeckGun(sub.Position, bearingDeg, elevationDeg);
    }

    private static void SteerAcousticHoming(ref TorpedoEntity torp, ReadOnlySpan<AcousticSource> shipScrews, float dt)
    {
        int bestSourceId = -1;
        float bestScore = float.NegativeInfinity;
        float bestRelBearingDeg = 0f;

        for (int s = 0; s < shipScrews.Length; s++)
        {
            AcousticSource screw = shipScrews[s];
            if (screw.BladeRateHz < MinHomingBladeRateHz)
            {
                continue;
            }

            Vector2 delta = screw.Position - torp.Position;
            float distSq = delta.LengthSquared();
            if (distSq < 1f)
            {
                continue;
            }

            float bearingToScrewDeg = TdcCalculator.NormalizeAngle360(MathF.Atan2(delta.X, delta.Y) * RadToDeg);
            float relBearingDeg = TdcCalculator.NormalizeSignedAngle180(bearingToScrewDeg - torp.HeadingDeg);

            if (MathF.Abs(relBearingDeg) > AcousticForwardConeHalfAngleDeg)
            {
                continue;
            }

            float distanceMeters = MathF.Max(10f, MathF.Sqrt(distSq));
            float receivedDb = screw.NoiseDb - (20f * MathF.Log10(distanceMeters / 100f));
            float score = receivedDb + (screw.BladeRateHz * 0.25f);

            if (score > bestScore)
            {
                bestScore = score;
                bestSourceId = screw.SourceId;
                bestRelBearingDeg = relBearingDeg;
            }
        }

        torp.LockedAcousticSourceId = bestSourceId;
        if (bestSourceId < 0)
        {
            return;
        }

        float maxTurn = AcousticTurnRateDegPerSec * dt;
        float turnDeg = Math.Clamp(bestRelBearingDeg, -maxTurn, maxTurn);
        torp.HeadingDeg = TdcCalculator.NormalizeAngle360(torp.HeadingDeg + turnDeg);
    }
}
