using System.Numerics;

namespace SubSim.Core.Submarine;

public readonly record struct DecoySlick(
    Vector2 Position,
    float DepthFeet,
    float CreatedAtSimTime,
    float DurationSeconds,
    bool HasDebris,
    bool HasDieselOil,
    bool HasAirBubbles)
{
    public bool IsActive(float simTime) =>
        simTime >= CreatedAtSimTime && (simTime - CreatedAtSimTime) <= DurationSeconds;
}

public sealed class DecoySystem
{
    public const float AirCostPercent = 5f;
    public const float DefaultDurationSeconds = 120f;

    public DecoySlick? TryBlowDecoy(SubmarineState sub, float simTime)
    {
        if (sub.DecoyChargesRemaining <= 0 || sub.AirPercent < AirCostPercent)
        {
            return null;
        }

        sub.DecoyChargesRemaining--;
        sub.AirPercent = MathF.Max(0f, sub.AirPercent - AirCostPercent);

        return new DecoySlick(
            Position: sub.Position,
            DepthFeet: sub.DepthFeet,
            CreatedAtSimTime: simTime,
            DurationSeconds: DefaultDurationSeconds,
            HasDebris: true,
            HasDieselOil: true,
            HasAirBubbles: true);
    }
}
