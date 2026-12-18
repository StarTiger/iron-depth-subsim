using System.Numerics;

namespace SubSim.Core.Submarine;

public enum TelegraphOrder
{
    Stop,
    Silent,
    AheadOneThird,
    AheadTwoThirds,
    AheadFull,
    Flank,
}

public enum ControlStation
{
    Helm,
    Periscope,
    Hydrophone,
    DeckGun,
}

public sealed class SubmarineState
{
    public const float MinDepthFeet = 0f;
    public const float MaxDepthFeet = 600f;
    public const float MinRudderDeg = -30f;
    public const float MaxRudderDeg = 30f;

    public Vector2 Position { get; set; }

    /// <summary>Compass heading in degrees [0, 360), where 0 = North (+Y) and 90 = East (+X).</summary>
    public float HeadingDeg { get; set; }

    public float SpeedKnots { get; set; }

    /// <summary>Current keel depth in feet [0..600].</summary>
    public float DepthFeet { get; set; }

    /// <summary>Ordered depth in feet [0..600].</summary>
    public float TargetDepthFeet { get; set; }

    /// <summary>Rudder deflection in degrees [-30..30] (positive = starboard/right).</summary>
    public float RudderDeg { get; set; }

    public TelegraphOrder Telegraph { get; set; } = TelegraphOrder.Stop;

    public bool PeriscopeRaised { get; set; }

    public float BatteryPercent { get; set; } = 100f;

    public float AirPercent { get; set; } = 100f;

    public float HullIntegrity { get; set; } = 100f;

    /// <summary>Downward sink rate (ft/s) caused by active hull/pipe flooding.</summary>
    public float FloodingRate { get; set; }

    public int ActiveBurstPipes { get; set; }

    public int ActiveSparkingConduits { get; set; }

    public float PipeRepairProgress { get; set; }

    public float ConduitRepairProgress { get; set; }

    public int DecoyChargesRemaining { get; set; } = 4;

    public ControlStation CurrentStation { get; set; } = ControlStation.Helm;

    public bool IsCrashDiving { get; set; }

    /// <summary>Transient noise spike in dB (e.g. active sonar ping or launch transient); decays over time.</summary>
    public float TransientNoiseDb { get; set; }

    public bool IsSubmerged => DepthFeet > 0f;

    public bool IsDestroyed => HullIntegrity <= 0f;
}
