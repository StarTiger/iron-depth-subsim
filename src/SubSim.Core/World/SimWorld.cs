namespace SubSim.Core.World;

public sealed class SimWorld
{
    public const float DefaultFixedStepSeconds = 1f / 60f;

    public EnvironmentState Environment { get; }

    public TimeCompressionController Clock { get; }

    public float FixedStepSeconds { get; }

    public float ElapsedSeconds { get; private set; }

    public int LastSubstepCount { get; private set; }

    public SimWorld(
        EnvironmentState? environment = null,
        TimeCompressionController? clock = null,
        float fixedStepSeconds = DefaultFixedStepSeconds)
    {
        Environment = environment ?? new EnvironmentState();
        Clock = clock ?? new TimeCompressionController();
        FixedStepSeconds = fixedStepSeconds > 0f ? fixedStepSeconds : DefaultFixedStepSeconds;
    }

    public void Step(float rawDeltaSeconds, bool isPaused)
    {
        int substeps = Clock.ComputeFixedSubsteps(rawDeltaSeconds, isPaused, FixedStepSeconds);
        LastSubstepCount = substeps;

        for (int i = 0; i < substeps; i++)
        {
            ElapsedSeconds += FixedStepSeconds;
        }
    }
}
