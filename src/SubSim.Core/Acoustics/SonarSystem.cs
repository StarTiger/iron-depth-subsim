using System.Numerics;
using SubSim.Core.Submarine;

namespace SubSim.Core.Acoustics;

public readonly record struct SonarEcho(
    int SourceId,
    float RangeMeters,
    float BearingDeg,
    float TwoWayDelaySeconds,
    float ReturnStrengthDb);

public readonly record struct ActivePingResult(
    float PingSimTime,
    float BroadcastNoiseDb,
    int EchoCount,
    ReadOnlyMemory<SonarEcho> Echoes);

public sealed class SonarSystem
{
    public const float ActivePingNoiseDb = 115f;
    public const float MaxActiveRangeMeters = 4500f;
    public const float PingTransientDurationSeconds = 5f;
    public const int MaxEchoes = 64;

    private const float ShipTargetStrengthDb = 25f;
    private const float RadToDeg = 180f / MathF.PI;

    private readonly SonarEcho[] _echoBuffer = new SonarEcho[MaxEchoes];

    public float LastPingSimTime { get; private set; } = float.NegativeInfinity;

    /// <summary>
    /// Emits an active ASDIC/sonar ping, returning precise range/bearing echoes in a pre-allocated
    /// buffer (zero per-call heap allocations) and broadcasting a loud 115 dB transient noise spike
    /// onto <paramref name="sub"/>.
    /// </summary>
    public ActivePingResult TriggerActivePing(
        SubmarineState sub,
        ReadOnlySpan<AcousticSource> sources,
        float simTime)
    {
        int count = ExecutePing(sub, sources, simTime, _echoBuffer);
        return new ActivePingResult(
            PingSimTime: simTime,
            BroadcastNoiseDb: ActivePingNoiseDb,
            EchoCount: count,
            Echoes: new ReadOnlyMemory<SonarEcho>(_echoBuffer, 0, count));
    }

    /// <summary>
    /// Zero-allocation span overload that writes sorted active sonar echoes directly into
    /// caller-supplied <paramref name="echoes"/>.
    /// </summary>
    public int TriggerActivePing(
        SubmarineState sub,
        ReadOnlySpan<AcousticSource> sources,
        float simTime,
        Span<SonarEcho> echoes,
        out ActivePingResult result)
    {
        int count = ExecutePing(sub, sources, simTime, echoes);
        result = new ActivePingResult(
            PingSimTime: simTime,
            BroadcastNoiseDb: ActivePingNoiseDb,
            EchoCount: count,
            Echoes: ReadOnlyMemory<SonarEcho>.Empty);
        return count;
    }

    /// <summary>
    /// Decays the submarine's transient noise spike (from active sonar pings) back toward 0 dB.
    /// </summary>
    public void DecayTransientNoise(SubmarineState sub, float dt)
    {
        if (!float.IsFinite(dt) || dt <= 0f || sub.TransientNoiseDb <= 0f)
        {
            return;
        }

        float decayRateDbPerSec = ActivePingNoiseDb / PingTransientDurationSeconds;
        sub.TransientNoiseDb = MathF.Max(0f, sub.TransientNoiseDb - decayRateDbPerSec * dt);
    }

    private int ExecutePing(
        SubmarineState sub,
        ReadOnlySpan<AcousticSource> sources,
        float simTime,
        Span<SonarEcho> output)
    {
        LastPingSimTime = simTime;
        sub.TransientNoiseDb = MathF.Max(
            float.IsFinite(sub.TransientNoiseDb) ? sub.TransientNoiseDb : 0f,
            ActivePingNoiseDb);

        if (sources.IsEmpty || output.IsEmpty)
        {
            return 0;
        }

        float depthMeters = float.IsFinite(sub.DepthFeet)
            ? MathF.Max(0f, sub.DepthFeet) * AcousticEngine.FeetToMeters
            : 0f;

        int count = 0;

        for (int i = 0; i < sources.Length; i++)
        {
            AcousticSource source = sources[i];
            Vector2 delta = source.Position - sub.Position;
            float horizontalDist = delta.Length();
            if (!float.IsFinite(horizontalDist))
            {
                continue;
            }

            float rangeMeters = MathF.Sqrt(horizontalDist * horizontalDist + depthMeters * depthMeters);
            if (rangeMeters > MaxActiveRangeMeters)
            {
                continue;
            }

            float bearingDeg = horizontalDist < 1e-4f
                ? 0f
                : AcousticEngine.NormalizeAngle360(MathF.Atan2(delta.X, delta.Y) * RadToDeg);

            float twoWayDelaySeconds = (2f * rangeMeters) / AcousticEngine.UnderwaterSpeedOfSoundMetersPerSec;
            float effectiveRange = MathF.Max(AcousticEngine.MinSpreadingDistanceMeters, rangeMeters);
            float returnStrengthDb = MathF.Max(
                0f,
                ActivePingNoiseDb - 40f * MathF.Log10(effectiveRange) + ShipTargetStrengthDb);

            var echo = new SonarEcho(
                SourceId: source.SourceId,
                RangeMeters: rangeMeters,
                BearingDeg: bearingDeg,
                TwoWayDelaySeconds: twoWayDelaySeconds,
                ReturnStrengthDb: returnStrengthDb);

            if (count < output.Length)
            {
                output[count++] = echo;
            }
            else
            {
                // Keep closest contacts when output buffer is full (zero allocation)
                int farthestIndex = 0;
                float maxRange = output[0].RangeMeters;
                for (int j = 1; j < count; j++)
                {
                    if (output[j].RangeMeters > maxRange)
                    {
                        maxRange = output[j].RangeMeters;
                        farthestIndex = j;
                    }
                }

                if (echo.RangeMeters < maxRange)
                {
                    output[farthestIndex] = echo;
                }
            }
        }

        // In-place ascending insertion sort by RangeMeters (zero allocation)
        for (int i = 1; i < count; i++)
        {
            SonarEcho key = output[i];
            int j = i - 1;
            while (j >= 0 && output[j].RangeMeters > key.RangeMeters)
            {
                output[j + 1] = output[j];
                j--;
            }

            output[j + 1] = key;
        }

        return count;
    }
}
