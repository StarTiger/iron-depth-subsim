namespace SubSim.Core.World;

public enum AlertDropReason
{
    None,
    EnemyAlert,
    SonarLock,
    TorpedoImpact,
    DepthChargeDrop,
}

public sealed class TimeCompressionController
{
    public const float MaxRawDeltaSeconds = 0.1f;

    private float _accumulator;

    public int Scale { get; private set; } = 1;

    public AlertDropReason LastDropReason { get; private set; } = AlertDropReason.None;

    public void SetScale(int scale)
    {
        Scale = scale switch
        {
            <= 1 => 1,
            < 4 => 2,
            < 8 => 4,
            _ => 8,
        };
    }

    public void TriggerAutoDrop(AlertDropReason reason)
    {
        if (reason == AlertDropReason.None)
        {
            return;
        }

        Scale = 1;
        LastDropReason = reason;
    }

    public int ComputeFixedSubsteps(float rawDeltaSeconds, bool isPaused, float fixedStep = 1f / 60f)
    {
        if (isPaused || fixedStep <= 0f || float.IsNaN(rawDeltaSeconds) || float.IsInfinity(rawDeltaSeconds) || rawDeltaSeconds <= 0f)
        {
            return 0;
        }

        float clampedDelta = Math.Clamp(rawDeltaSeconds, 0f, MaxRawDeltaSeconds);
        float scaledDelta = clampedDelta * Scale;
        _accumulator += scaledDelta;

        int steps = (int)MathF.Floor((_accumulator + 1e-6f) / fixedStep);
        if (steps <= 0)
        {
            return 0;
        }

        int maxSubsteps = Math.Max(1, (int)MathF.Round(MaxRawDeltaSeconds * Scale / fixedStep));
        if (steps >= maxSubsteps)
        {
            _accumulator = 0f;
            return maxSubsteps;
        }

        _accumulator = MathF.Max(0f, _accumulator - (steps * fixedStep));
        return steps;
    }

    public void ResetAccumulator()
    {
        _accumulator = 0f;
    }
}
