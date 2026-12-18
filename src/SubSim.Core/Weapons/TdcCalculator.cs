using SubSim.Core.Submarine;

namespace SubSim.Core.Weapons;

public enum TorpedoType
{
    Steam,
    Electric,
    AcousticHoming,
}

public static class TorpedoSpecs
{
    public const float SteamSpeedKnots = 42f;
    public const float ElectricSpeedKnots = 30f;
    public const float AcousticHomingSpeedKnots = 24f;

    public const float SteamMaxRangeMeters = 6000f;
    public const float ElectricMaxRangeMeters = 4500f;
    public const float AcousticHomingMaxRangeMeters = 5000f;

    public static float GetSpeedKnots(TorpedoType type) => type switch
    {
        TorpedoType.Steam => SteamSpeedKnots,
        TorpedoType.Electric => ElectricSpeedKnots,
        TorpedoType.AcousticHoming => AcousticHomingSpeedKnots,
        _ => SteamSpeedKnots,
    };

    public static float GetMaxRangeMeters(TorpedoType type) => type switch
    {
        TorpedoType.Steam => SteamMaxRangeMeters,
        TorpedoType.Electric => ElectricMaxRangeMeters,
        TorpedoType.AcousticHoming => AcousticHomingMaxRangeMeters,
        _ => SteamMaxRangeMeters,
    };

    public static bool LeavesVisibleWake(TorpedoType type) => type == TorpedoType.Steam;
}

public readonly record struct TdcSolution(
    bool IsReady,
    float GyroAngleDeg,
    float ConvergencePercent,
    float InterceptTimeSeconds);

public sealed class TdcCalculator
{
    private const float DegToRad = MathF.PI / 180f;
    private const float RadToDeg = 180f / MathF.PI;
    private const float ConvergenceRatePerSec = 25f; // ~4.0 seconds to reach 100%
    private const float ReadyConvergenceThreshold = 99f;

    private bool _hasTarget;
    private int _lockedShipId;
    private float _targetRangeMeters;
    private float _targetBearingDeg;
    private float _convergencePercent;

    public int? LockedShipId => _hasTarget ? _lockedShipId : null;

    public TdcSolution CurrentSolution { get; private set; }

    public void LockTarget(int shipId, float rangeMeters, float bearingDeg)
    {
        bool isNewTarget = !_hasTarget || _lockedShipId != shipId;
        _hasTarget = true;
        _lockedShipId = shipId;
        _targetRangeMeters = float.IsFinite(rangeMeters) ? MathF.Max(0f, rangeMeters) : 0f;
        _targetBearingDeg = float.IsFinite(bearingDeg) ? NormalizeAngle360(bearingDeg) : 0f;

        if (isNewTarget)
        {
            _convergencePercent = 0f;
            CurrentSolution = new TdcSolution(
                IsReady: false,
                GyroAngleDeg: 0f,
                ConvergencePercent: 0f,
                InterceptTimeSeconds: 0f);
        }
    }

    public void ClearLock()
    {
        _hasTarget = false;
        _lockedShipId = 0;
        _targetRangeMeters = 0f;
        _targetBearingDeg = 0f;
        _convergencePercent = 0f;
        CurrentSolution = default;
    }

    public void UpdateTracking(
        float dt,
        float trueSpeedKnots,
        float trueHeadingDeg,
        float subHeadingDeg,
        TorpedoType type,
        float manualSpeedOffset = 0f,
        float manualAobOffset = 0f)
    {
        if (!_hasTarget || dt <= 0f || !float.IsFinite(dt))
        {
            return;
        }

        float safeTrueSpeed = float.IsFinite(trueSpeedKnots) ? trueSpeedKnots : 0f;
        float safeSpeedOffset = float.IsFinite(manualSpeedOffset) ? manualSpeedOffset : 0f;
        float safeTargetHeading = float.IsFinite(trueHeadingDeg) ? NormalizeAngle360(trueHeadingDeg) : 0f;
        float safeSubHeading = float.IsFinite(subHeadingDeg) ? NormalizeAngle360(subHeadingDeg) : 0f;
        float safeAobOffset = float.IsFinite(manualAobOffset) ? manualAobOffset : 0f;

        float targetSpeedKnots = MathF.Max(0f, safeTrueSpeed + safeSpeedOffset);
        float torpSpeedKnots = TorpedoSpecs.GetSpeedKnots(type);
        float maxRangeMeters = TorpedoSpecs.GetMaxRangeMeters(type);

        // Angle on the Bow (AOB): angle from target's bow to the line-of-sight toward the submarine.
        float reverseBearingDeg = NormalizeAngle360(_targetBearingDeg + 180f);
        float aobDeg = NormalizeSignedAngle180(reverseBearingDeg - safeTargetHeading + safeAobOffset);
        float aobRad = aobDeg * DegToRad;

        // Exact intercept triangle via Law of Sines: sin(lead) = (Vt / Vp) * sin(AOB), clamped to [-0.999, 0.999]
        float sinLeadRaw = (targetSpeedKnots / torpSpeedKnots) * MathF.Sin(aobRad);
        float sinLeadClamped = Math.Clamp(sinLeadRaw, -0.999f, 0.999f);
        float leadRad = MathF.Asin(sinLeadClamped);
        float leadDeg = leadRad * RadToDeg;

        float torpSpeedMps = torpSpeedKnots * SubmarinePhysics.KnotsToMetersPerSecond;
        float targetSpeedMps = targetSpeedKnots * SubmarinePhysics.KnotsToMetersPerSecond;
        float closingSpeedMps = (torpSpeedMps * MathF.Cos(leadRad)) + (targetSpeedMps * MathF.Cos(aobRad));

        bool geometryValid = _targetRangeMeters > 0f
            && closingSpeedMps > 0.01f
            && MathF.Abs(sinLeadRaw) < 0.999f;

        float interceptTimeSec = geometryValid ? (_targetRangeMeters / closingSpeedMps) : 0f;
        if (!float.IsFinite(interceptTimeSec) || interceptTimeSec < 0f)
        {
            interceptTimeSec = 0f;
            geometryValid = false;
        }

        float torpedoRunMeters = torpSpeedMps * interceptTimeSec;
        bool inRange = geometryValid && torpedoRunMeters <= maxRangeMeters;

        _convergencePercent = Math.Clamp(_convergencePercent + (ConvergenceRatePerSec * dt), 0f, 100f);

        float fireBearingDeg = NormalizeAngle360(_targetBearingDeg + leadDeg);
        float gyroAngleDeg = NormalizeSignedAngle180(fireBearingDeg - safeSubHeading);
        if (!float.IsFinite(gyroAngleDeg))
        {
            gyroAngleDeg = 0f;
        }

        bool isReady = _convergencePercent >= ReadyConvergenceThreshold && inRange;

        CurrentSolution = new TdcSolution(
            IsReady: isReady,
            GyroAngleDeg: gyroAngleDeg,
            ConvergencePercent: _convergencePercent,
            InterceptTimeSeconds: interceptTimeSec);
    }

    internal static float NormalizeAngle360(float angleDeg)
    {
        float wrapped = angleDeg % 360f;
        return wrapped < 0f ? wrapped + 360f : wrapped;
    }

    internal static float NormalizeSignedAngle180(float angleDeg)
    {
        float wrapped = (angleDeg + 180f) % 360f;
        if (wrapped < 0f)
        {
            wrapped += 360f;
        }

        return wrapped - 180f;
    }
}
