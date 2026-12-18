namespace SubSim.Core.World;

public enum TimeOfDay
{
    TwilightDawn,
    OvercastDay,
    MoonlitNight,
    StormySea,
}

public sealed class EnvironmentState
{
    public TimeOfDay TimeOfDay { get; set; } = TimeOfDay.OvercastDay;

    /// <summary>Normalized sea state in [0, 1] (0 = calm, 1 = heavy storm).</summary>
    public float SeaState { get; set; } = 0.35f;

    /// <summary>Visual detection range at surface/periscope depth in meters.</summary>
    public float VisibilityMeters { get; set; } = 4500f;

    /// <summary>Ambient ocean noise floor in decibels.</summary>
    public float AmbientNoiseDb { get; set; } = 55f;

    /// <summary>Depth of the acoustic thermocline layer in meters.</summary>
    public float ThermoclineDepthMeters { get; set; } = 60f;
}
