using System.Numerics;
using SubSim.Core.Acoustics;
using SubSim.Core.Submarine;

namespace SubSim.Core.Ships;

public enum DestroyerAiState
{
    EscortPatrol,
    WakeAlert,
    ActiveSearch,
    AttackRun,
    KillAssessment,
}

public sealed class ShipEntity
{
    private const float DegToRad = MathF.PI / 180f;
    private const float SinkingDurationSeconds = 45f;
    private const float VolatileBurnDamagePerSec = 2.0f;
    private const float MaxAfloatDamageListDeg = 30f;
    private const float MaxSinkingListDeg = 68f;
    private const float ListRateDegPerSec = 3.2f;
    private const float SinkingDecelKnotsPerSec = 1.4f;

    public ShipEntity(int id, ShipClass shipClass, Vector2 position, float headingDeg = 0f)
    {
        ShipSpec spec = ShipCatalog.GetSpec(shipClass);
        Id = id;
        Class = shipClass;
        Position = position;
        HeadingDeg = NormalizeAngle360(headingDeg);
        PatrolHeadingDeg = HeadingDeg;
        SpeedKnots = spec.CruiseSpeedKnots;
        MaxHP = spec.MaxHP;
        HP = spec.MaxHP;
        DepthChargesRemaining = spec.InitialDepthCharges;
    }

    public int Id { get; set; }

    public ShipClass Class { get; }

    public ShipSpec Spec => ShipCatalog.GetSpec(Class);

    public Vector2 Position { get; set; }

    /// <summary>Compass heading in degrees [0, 360), where 0 = North (+Y) and 90 = East (+X).</summary>
    public float HeadingDeg { get; set; }

    public float SpeedKnots { get; set; }

    public float MaxHP { get; set; }

    public float HP { get; set; }

    /// <summary>Current hull roll/list angle in degrees [0..68] from flooding or fire damage.</summary>
    public float ListingDeg { get; set; }

    /// <summary>Normalized sinking progress [0..1], where 1 = completely sunk beneath the waves.</summary>
    public float SinkingProgress { get; set; }

    public bool IsBurning { get; set; }

    public DestroyerAiState EscortAiState { get; set; } = DestroyerAiState.EscortPatrol;

    public float DepthChargeCooldown { get; set; }

    public int DepthChargesRemaining { get; set; }

    public Vector2 LastKnownDatum { get; set; }

    public float AiStateTimer { get; set; }

    public float SonarPingCooldown { get; set; }

    public float PatrolHeadingDeg { get; set; }

    public bool IsSinking => HP <= 0f;

    public bool IsSunk => SinkingProgress >= 1f;

    /// <summary>
    /// Applies weapon damage to the ship. Volatile oil tankers ignite immediately when hit.
    /// </summary>
    public void ApplyDamage(float damage, bool isTorpedoHit = true)
    {
        if (!float.IsFinite(damage) || damage <= 0f || IsSunk)
        {
            return;
        }

        HP = MathF.Max(0f, HP - damage);
        ShipSpec spec = Spec;

        if (spec.IsVolatileFireTarget)
        {
            IsBurning = true;
        }
        else if (isTorpedoHit && HP <= MaxHP * 0.35f)
        {
            IsBurning = true;
        }
    }

    /// <summary>
    /// Advances ship position along its heading, applies volatile fire burn, progressive hull listing,
    /// and smooth sinking progression. Strictly zero-allocation.
    /// </summary>
    public void TickMovementAndSinking(float dt)
    {
        if (!float.IsFinite(dt) || dt <= 0f || IsSunk)
        {
            return;
        }

        ShipSpec spec = Spec;

        if (IsBurning && spec.IsVolatileFireTarget && HP > 0f)
        {
            HP = MathF.Max(0f, HP - VolatileBurnDamagePerSec * dt);
        }

        if (HP <= 0f)
        {
            SpeedKnots = MathF.Max(0f, SpeedKnots - SinkingDecelKnotsPerSec * dt);
            SinkingProgress = Math.Clamp(SinkingProgress + dt / SinkingDurationSeconds, 0f, 1f);
        }

        // Advance surface position
        if (SpeedKnots > 0.01f)
        {
            float headingRad = HeadingDeg * DegToRad;
            float stepMeters = SpeedKnots * SubmarinePhysics.KnotsToMetersPerSecond * dt;
            Position += new Vector2(MathF.Sin(headingRad) * stepMeters, MathF.Cos(headingRad) * stepMeters);
        }

        // Compute target progressive hull list angle
        float targetListDeg = 0f;
        if (HP <= 0f)
        {
            targetListDeg = MaxSinkingListDeg;
        }
        else if (HP < MaxHP || IsBurning)
        {
            float damageRatio = Math.Clamp(1f - (HP / MathF.Max(1f, MaxHP)), 0f, 1f);
            float fireBonus = IsBurning ? 0.25f : 0f;
            targetListDeg = Math.Clamp(damageRatio + fireBonus, 0f, 1f) * MaxAfloatDamageListDeg;
        }

        if (ListingDeg < targetListDeg)
        {
            ListingDeg = MathF.Min(targetListDeg, ListingDeg + ListRateDegPerSec * dt);
        }
    }

    /// <summary>
    /// Converts this ship's current acoustic signature into a zero-allocation <see cref="AcousticSource"/>.
    /// </summary>
    public AcousticSource ToAcousticSource()
    {
        if (IsSunk)
        {
            return new AcousticSource(Id, Position, 0f, 0f);
        }

        ShipSpec spec = Spec;
        float safeSpeed = float.IsFinite(SpeedKnots) ? MathF.Max(0f, SpeedKnots) : 0f;
        float speedRatio = Math.Clamp(safeSpeed / MathF.Max(1f, spec.MaxSpeedKnots), 0f, 1f);

        if (HP <= 0f)
        {
            // Sinking hull groans and buckling bulkheads without active screw beats
            float sinkingDb = spec.AcousticBaseDb * 0.65f * (1f - SinkingProgress * 0.5f);
            return new AcousticSource(Id, Position, sinkingDb, 0f);
        }

        if (safeSpeed <= 0.1f)
        {
            return new AcousticSource(Id, Position, spec.AcousticBaseDb * 0.5f, 0f);
        }

        float noiseDb = spec.AcousticBaseDb - 10f * (1f - speedRatio);
        float bladeRateHz = spec.ScrewBladeRateHz * (0.4f + 0.6f * speedRatio);
        return new AcousticSource(Id, Position, noiseDb, bladeRateHz);
    }

    internal static float NormalizeAngle360(float angleDeg)
    {
        if (!float.IsFinite(angleDeg))
        {
            return 0f;
        }

        float normalized = angleDeg % 360f;
        return normalized < 0f ? normalized + 360f : normalized;
    }
}
