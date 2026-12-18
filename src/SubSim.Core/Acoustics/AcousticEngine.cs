using System.Numerics;
using SubSim.Core.Submarine;

namespace SubSim.Core.Acoustics;

public readonly record struct AcousticReading(
    int SourceId,
    float BearingDeg,
    float PerceivedDb,
    float LowPassCutoffHz,
    float OverheadFactor,
    float BladeRateHz);

public sealed class AcousticEngine
{
    public const float UnderwaterSpeedOfSoundMetersPerSec = 1500f;
    public const float OverheadDistanceMeters = 60f;
    public const float OverheadResonanceBoostDb = 12f;
    public const float FeetToMeters = 0.3048f;
    public const float MinSpreadingDistanceMeters = 1f;
    public const float MaxLowPassCutoffHz = 4200f;
    public const float MinLowPassCutoffHz = 280f;
    public const float HullCreakDepthThresholdFeet = 200f;

    private const float DegToRad = MathF.PI / 180f;
    private const float RadToDeg = 180f / MathF.PI;

    /// <summary>
    /// Computes the submarine's current radiated acoustic signature in dB,
    /// combining propulsion/telegraph noise, speed cavitation, surface diesel exhaust,
    /// hull damage, and any active transient noise spike (such as active sonar).
    /// </summary>
    public float ComputeSubmarineNoiseDb(SubmarineState sub)
    {
        float baseDb = sub.Telegraph switch
        {
            TelegraphOrder.Stop => 34f,
            TelegraphOrder.Silent => 42f,
            TelegraphOrder.AheadOneThird => 58f,
            TelegraphOrder.AheadTwoThirds => 68f,
            TelegraphOrder.AheadFull => 78f,
            TelegraphOrder.Flank => 88f,
            _ => 42f,
        };

        float speed = float.IsFinite(sub.SpeedKnots) ? MathF.Max(0f, sub.SpeedKnots) : 0f;
        float speedBonus = sub.Telegraph == TelegraphOrder.Silent ? speed * 0.5f : speed * 1.1f;

        float surfaceDieselBonus = (!sub.IsSubmerged && sub.Telegraph >= TelegraphOrder.AheadOneThird) ? 10f : 0f;

        float depthFeet = float.IsFinite(sub.DepthFeet) ? MathF.Max(0f, sub.DepthFeet) : 0f;
        float cavitationBonus = (sub.IsSubmerged && depthFeet < 100f && speed > 6f)
            ? (speed - 6f) * 2.5f
            : 0f;

        float crashDiveBonus = sub.IsCrashDiving ? 8f : 0f;
        float damageBonus = Math.Max(0, sub.ActiveBurstPipes) * 4f
            + Math.Max(0, sub.ActiveSparkingConduits) * 2.5f;

        float continuousDb = baseDb + speedBonus + surfaceDieselBonus + cavitationBonus + crashDiveBonus + damageBonus;
        float transientDb = float.IsFinite(sub.TransientNoiseDb) ? MathF.Max(0f, sub.TransientNoiseDb) : 0f;

        return MathF.Max(continuousDb, transientDb);
    }

    /// <summary>
    /// Returns one-way underwater acoustic propagation delay in seconds at 1500 m/s.
    /// </summary>
    public float ComputeSpeedOfSoundDelaySeconds(float distanceMeters)
    {
        if (!float.IsFinite(distanceMeters) || distanceMeters <= 0f)
        {
            return 0f;
        }

        return distanceMeters / UnderwaterSpeedOfSoundMetersPerSec;
    }

    /// <summary>
    /// Evaluates passive hydrophone readings for all acoustic sources using spherical spreading
    /// (20 * log10(dist)), directional cardioid gain (0.35 + 0.65 * max(0, cos(deltaAngle))),
    /// and overhead hull-resonance boost within 60 m horizontal distance.
    /// Strictly zero-allocation; writes loudest readings sorted descending by PerceivedDb.
    /// </summary>
    public int GatherHydrophoneReadings(
        SubmarineState sub,
        ReadOnlySpan<AcousticSource> sources,
        float hydrophoneBearingDeg,
        Span<AcousticReading> output)
    {
        if (sources.IsEmpty || output.IsEmpty)
        {
            return 0;
        }

        float trainedBearing = float.IsFinite(hydrophoneBearingDeg)
            ? NormalizeAngle360(hydrophoneBearingDeg)
            : 0f;

        float depthMeters = float.IsFinite(sub.DepthFeet)
            ? MathF.Max(0f, sub.DepthFeet) * FeetToMeters
            : 0f;

        int count = 0;

        for (int i = 0; i < sources.Length; i++)
        {
            AcousticSource source = sources[i];
            if (!float.IsFinite(source.NoiseDb) || source.NoiseDb <= 0f)
            {
                continue;
            }

            Vector2 delta = source.Position - sub.Position;
            float horizontalDist = delta.Length();
            if (!float.IsFinite(horizontalDist))
            {
                continue;
            }

            float slantDist = MathF.Sqrt(horizontalDist * horizontalDist + depthMeters * depthMeters);
            float effectiveDist = MathF.Max(MinSpreadingDistanceMeters, slantDist);

            float bearingDeg = horizontalDist < 1e-4f
                ? trainedBearing
                : NormalizeAngle360(MathF.Atan2(delta.X, delta.Y) * RadToDeg);

            // Overhead hull-resonance factor when destroyer/ship passes within 60 m horizontally
            float overheadFactor = horizontalDist < OverheadDistanceMeters
                ? Math.Clamp(1f - (horizontalDist / OverheadDistanceMeters), 0f, 1f)
                : 0f;

            // Directional cardioid hydrophone gain, blending toward omnidirectional when directly overhead
            float deltaAngleDeg = NormalizeSignedAngle180(bearingDeg - trainedBearing);
            float cosDelta = MathF.Cos(deltaAngleDeg * DegToRad);
            float rawCardioidGain = 0.35f + 0.65f * MathF.Max(0f, cosDelta);
            float effectiveGain = rawCardioidGain + (1f - rawCardioidGain) * overheadFactor;

            float spreadingLossDb = 20f * MathF.Log10(effectiveDist);
            float directionalGainDb = 20f * MathF.Log10(effectiveGain);
            float overheadBoostDb = overheadFactor * OverheadResonanceBoostDb;

            float perceivedDb = MathF.Max(0f, source.NoiseDb - spreadingLossDb + directionalGainDb + overheadBoostDb);

            // Distance & off-axis low-pass filter cutoff for underwater muffling
            float distNorm = Math.Clamp(effectiveDist / 3000f, 0f, 1f);
            float baseCutoff = MaxLowPassCutoffHz + (MinLowPassCutoffHz - MaxLowPassCutoffHz) * MathF.Sqrt(distNorm);
            float lowPassCutoffHz = Math.Clamp(
                baseCutoff * (0.65f + 0.35f * effectiveGain) + overheadFactor * 400f,
                MinLowPassCutoffHz,
                MaxLowPassCutoffHz);

            var reading = new AcousticReading(
                SourceId: source.SourceId,
                BearingDeg: bearingDeg,
                PerceivedDb: perceivedDb,
                LowPassCutoffHz: lowPassCutoffHz,
                OverheadFactor: overheadFactor,
                BladeRateHz: source.BladeRateHz);

            if (count < output.Length)
            {
                output[count++] = reading;
            }
            else
            {
                // Replace the quietest reading if this source is louder (zero allocation)
                int minIndex = 0;
                float minDb = output[0].PerceivedDb;
                for (int j = 1; j < count; j++)
                {
                    if (output[j].PerceivedDb < minDb)
                    {
                        minDb = output[j].PerceivedDb;
                        minIndex = j;
                    }
                }

                if (reading.PerceivedDb > minDb)
                {
                    output[minIndex] = reading;
                }
            }
        }

        // In-place descending insertion sort by PerceivedDb (zero allocation)
        for (int i = 1; i < count; i++)
        {
            AcousticReading key = output[i];
            int j = i - 1;
            while (j >= 0 && output[j].PerceivedDb < key.PerceivedDb)
            {
                output[j + 1] = output[j];
                j--;
            }

            output[j + 1] = key;
        }

        return count;
    }

    /// <summary>
    /// Computes normalized [0..1] hull creak/groan intensity from deep water pressure (>200 ft),
    /// structural hull damage, and recent depth-charge blast shock for audio synthesis.
    /// </summary>
    public float ComputeHullCreakIntensity(SubmarineState sub, float recentBlastShock)
    {
        float depthFeet = float.IsFinite(sub.DepthFeet) ? MathF.Max(0f, sub.DepthFeet) : 0f;
        float depthRange = SubmarinePhysics.CrushDepthFeet - HullCreakDepthThresholdFeet;

        float depthCreak = 0f;
        if (depthFeet > HullCreakDepthThresholdFeet && depthRange > 0f)
        {
            float depthNorm = Math.Clamp((depthFeet - HullCreakDepthThresholdFeet) / depthRange, 0f, 1f);
            float hullIntegrity = float.IsFinite(sub.HullIntegrity) ? Math.Clamp(sub.HullIntegrity, 0f, 100f) : 100f;
            float damageMultiplier = 1f + 0.5f * ((100f - hullIntegrity) / 100f);
            depthCreak = MathF.Pow(depthNorm, 1.25f) * damageMultiplier;
        }

        float blastShock = float.IsFinite(recentBlastShock) ? Math.Clamp(recentBlastShock, 0f, 1f) : 0f;
        return Math.Clamp(depthCreak + blastShock * 0.85f, 0f, 1f);
    }

    internal static float NormalizeAngle360(float angleDeg)
    {
        float normalized = angleDeg % 360f;
        return normalized < 0f ? normalized + 360f : normalized;
    }

    internal static float NormalizeSignedAngle180(float angleDeg)
    {
        float normalized = (angleDeg + 180f) % 360f;
        if (normalized < 0f)
        {
            normalized += 360f;
        }

        return normalized - 180f;
    }
}
