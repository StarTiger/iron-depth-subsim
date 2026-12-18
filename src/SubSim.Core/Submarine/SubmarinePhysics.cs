using System.Numerics;

namespace SubSim.Core.Submarine;

public sealed class SubmarinePhysics
{
    public const float PeriscopeMaxDepthFeet = 55f;
    public const float CrushDepthFeet = 480f;
    public const float CrashDiveTargetDepthFeet = 150f;
    public const float KnotsToMetersPerSecond = 0.514444f;

    // Realistic WWII Type VII / Gato performance curves
    private const float SurfaceFlankKnots = 17.5f;
    private const float SubmergedFlankKnots = 8.5f;
    private const float AccelerationKnotsPerSec = 0.85f;
    private const float DecelerationKnotsPerSec = 1.15f;
    private const float MaxTurnRateDegPerSec = 2.6f;
    private const float NormalVerticalSpeedFtPerSec = 4.5f;
    private const float CrashDiveVerticalSpeedFtPerSec = 7.5f;

    // Resource curves (% per second)
    private const float SurfaceBatteryRechargePerSec = 0.90f;
    private const float SurfaceAirRechargePerSec = 1.50f;
    private const float SubmergedAirDrainPerSec = 0.03f;
    private const float ConduitBatteryDrainPerSec = 0.15f;

    public bool TrySetPeriscope(SubmarineState sub, bool raise)
    {
        if (!raise)
        {
            sub.PeriscopeRaised = false;
            return true;
        }

        if (sub.DepthFeet > PeriscopeMaxDepthFeet)
        {
            sub.PeriscopeRaised = false;
            return false;
        }

        sub.PeriscopeRaised = true;
        return true;
    }

    public bool TrySelectStation(SubmarineState sub, ControlStation station)
    {
        if (station == ControlStation.DeckGun && sub.DepthFeet > 0f)
        {
            return false;
        }

        sub.CurrentStation = station;
        return true;
    }

    public void TriggerCrashDive(SubmarineState sub)
    {
        sub.CurrentStation = ControlStation.Helm;
        sub.PeriscopeRaised = false;
        sub.TargetDepthFeet = MathF.Max(sub.TargetDepthFeet, CrashDiveTargetDepthFeet);
        sub.IsCrashDiving = true;

        if (sub.Telegraph < TelegraphOrder.AheadFull)
        {
            sub.Telegraph = TelegraphOrder.AheadFull;
        }
    }

    public void Tick(SubmarineState sub, float dt)
    {
        if (dt <= 0f || float.IsNaN(dt) || float.IsInfinity(dt))
        {
            return;
        }

        // Clamp ordered inputs
        sub.TargetDepthFeet = Math.Clamp(sub.TargetDepthFeet, SubmarineState.MinDepthFeet, SubmarineState.MaxDepthFeet);
        sub.RudderDeg = Math.Clamp(sub.RudderDeg, SubmarineState.MinRudderDeg, SubmarineState.MaxRudderDeg);
        sub.DepthFeet = Math.Clamp(sub.DepthFeet, SubmarineState.MinDepthFeet, SubmarineState.MaxDepthFeet);

        // 1. Speed & propulsion (surface diesels vs submerged electric motors)
        bool submerged = sub.DepthFeet > 0f;
        float targetSpeedKnots = ComputeTargetSpeedKnots(sub.Telegraph, submerged, sub.BatteryPercent);

        float speedDelta = targetSpeedKnots - sub.SpeedKnots;
        float maxSpeedChange = (speedDelta >= 0f ? AccelerationKnotsPerSec : DecelerationKnotsPerSec) * dt;
        if (MathF.Abs(speedDelta) <= maxSpeedChange)
        {
            sub.SpeedKnots = targetSpeedKnots;
        }
        else
        {
            sub.SpeedKnots += MathF.Sign(speedDelta) * maxSpeedChange;
        }

        // 2. Rudder turn rate & 2D kinematics
        if (sub.SpeedKnots > 0.05f && MathF.Abs(sub.RudderDeg) > 0.01f)
        {
            float rudderFraction = sub.RudderDeg / SubmarineState.MaxRudderDeg;
            float speedAuthority = Math.Clamp(sub.SpeedKnots / 6.0f, 0.25f, 1.25f);
            float turnDeg = rudderFraction * MaxTurnRateDegPerSec * speedAuthority * dt;
            sub.HeadingDeg = NormalizeHeading(sub.HeadingDeg + turnDeg);
        }

        float headingRad = sub.HeadingDeg * (MathF.PI / 180f);
        float distanceMeters = sub.SpeedKnots * KnotsToMetersPerSecond * dt;
        sub.Position += new Vector2(MathF.Sin(headingRad) * distanceMeters, MathF.Cos(headingRad) * distanceMeters);

        // 3. Ballast, dive planes, and flooding sink
        float verticalRate = sub.IsCrashDiving ? CrashDiveVerticalSpeedFtPerSec : NormalVerticalSpeedFtPerSec;
        float speedPlaneBonus = Math.Clamp(sub.SpeedKnots / 10f, 0f, 1f) * 1.5f;
        float maxDepthStep = (verticalRate + speedPlaneBonus) * dt;

        float depthError = sub.TargetDepthFeet - sub.DepthFeet;
        if (sub.FloodingRate > 0f)
        {
            // Active flooding creates uncompensated negative buoyancy: trim cannot hold or climb
            // until burst pipes are sealed, while diving orders still add downward travel.
            if (depthError > 0f)
            {
                sub.DepthFeet += MathF.Min(depthError, maxDepthStep);
                if (sub.IsCrashDiving && sub.DepthFeet >= sub.TargetDepthFeet)
                {
                    sub.IsCrashDiving = false;
                }
            }

            sub.DepthFeet += sub.FloodingRate * dt;
        }
        else if (MathF.Abs(depthError) <= maxDepthStep)
        {
            sub.DepthFeet = sub.TargetDepthFeet;
            if (sub.IsCrashDiving)
            {
                sub.IsCrashDiving = false;
            }
        }
        else
        {
            sub.DepthFeet += MathF.Sign(depthError) * maxDepthStep;
        }

        sub.DepthFeet = Math.Clamp(sub.DepthFeet, SubmarineState.MinDepthFeet, SubmarineState.MaxDepthFeet);

        // Enforce depth-dependent station & periscope interlocks
        if (sub.DepthFeet > PeriscopeMaxDepthFeet && sub.PeriscopeRaised)
        {
            sub.PeriscopeRaised = false;
        }

        if (sub.DepthFeet > 0f && sub.CurrentStation == ControlStation.DeckGun)
        {
            sub.CurrentStation = ControlStation.Helm;
        }

        // 4. Battery & compressed air
        bool isNowSubmerged = sub.DepthFeet > 0f;
        if (isNowSubmerged)
        {
            float motorDrain = ComputeBatteryDrainPerSec(sub.Telegraph);
            float conduitDrain = sub.ActiveSparkingConduits * ConduitBatteryDrainPerSec;
            sub.BatteryPercent = Math.Clamp(sub.BatteryPercent - ((motorDrain + conduitDrain) * dt), 0f, 100f);
            sub.AirPercent = Math.Clamp(sub.AirPercent - (SubmergedAirDrainPerSec * dt), 0f, 100f);
        }
        else
        {
            float conduitDrain = sub.ActiveSparkingConduits * ConduitBatteryDrainPerSec;
            float netCharge = SurfaceBatteryRechargePerSec - conduitDrain;
            sub.BatteryPercent = Math.Clamp(sub.BatteryPercent + (netCharge * dt), 0f, 100f);
            sub.AirPercent = Math.Clamp(sub.AirPercent + (SurfaceAirRechargePerSec * dt), 0f, 100f);
        }

        // 5. Crush depth hull stress above 480 ft
        if (sub.DepthFeet > CrushDepthFeet)
        {
            float excessFeet = sub.DepthFeet - CrushDepthFeet;
            float stressPerSec = 0.08f * excessFeet * (1f + (excessFeet / 60f));
            sub.HullIntegrity = Math.Clamp(sub.HullIntegrity - (stressPerSec * dt), 0f, 100f);
        }
    }

    private static float ComputeTargetSpeedKnots(TelegraphOrder telegraph, bool submerged, float batteryPercent)
    {
        if (submerged && batteryPercent <= 0f)
        {
            return 0f;
        }

        float maxKnots = submerged ? SubmergedFlankKnots : SurfaceFlankKnots;
        return telegraph switch
        {
            TelegraphOrder.Stop => 0f,
            TelegraphOrder.Silent => submerged ? 2.5f : 3.0f,
            TelegraphOrder.AheadOneThird => maxKnots * 0.35f,
            TelegraphOrder.AheadTwoThirds => maxKnots * 0.65f,
            TelegraphOrder.AheadFull => maxKnots * 0.88f,
            TelegraphOrder.Flank => maxKnots,
            _ => 0f,
        };
    }

    private static float ComputeBatteryDrainPerSec(TelegraphOrder telegraph)
    {
        return telegraph switch
        {
            TelegraphOrder.Stop => 0.01f,
            TelegraphOrder.Silent => 0.03f,
            TelegraphOrder.AheadOneThird => 0.06f,
            TelegraphOrder.AheadTwoThirds => 0.12f,
            TelegraphOrder.AheadFull => 0.24f,
            TelegraphOrder.Flank => 0.42f,
            _ => 0.01f,
        };
    }

    private static float NormalizeHeading(float headingDeg)
    {
        float wrapped = headingDeg % 360f;
        return wrapped < 0f ? wrapped + 360f : wrapped;
    }
}
