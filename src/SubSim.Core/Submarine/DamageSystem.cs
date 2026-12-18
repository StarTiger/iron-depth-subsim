namespace SubSim.Core.Submarine;

public readonly record struct DamageEvent(
    float DistanceMeters,
    float YieldKg,
    float ShockwaveIntensity,
    float HullDamage,
    int NewBurstPipes,
    int NewSparkingConduits)
{
    public bool CausedCabinDamage => NewBurstPipes > 0 || NewSparkingConduits > 0;
}

public sealed class DamageSystem
{
    public const float MaxBlastRadiusMeters = 140f;
    public const float ReferenceYieldKg = 135f;
    public const float FloodingRatePerPipe = 0.8f;
    public const float PipeRepairSeconds = 8.0f;
    public const float ConduitRepairSeconds = 6.0f;

    private float _pipeRepairProgress;
    private float _conduitRepairProgress;

    public DamageEvent ApplyBlast(SubmarineState sub, float distanceMeters, float yieldKg, Random rng)
    {
        float clampedDistance = MathF.Max(0f, distanceMeters);
        float shock = Math.Clamp(1f - (clampedDistance / MaxBlastRadiusMeters), 0f, 1f);
        float yieldFactor = Math.Clamp(yieldKg / ReferenceYieldKg, 0.25f, 2.5f);

        float hullDamage = 0f;
        int newBurstPipes = 0;
        int newSparkingConduits = 0;

        // Distant blasts (< 0.30 shock, i.e. > 98m) produce a dull shockwave with zero cabin or hull damage
        if (shock >= 0.30f)
        {
            hullDamage = shock * shock * yieldFactor * 45f;
            sub.HullIntegrity = Math.Clamp(sub.HullIntegrity - hullDamage, 0f, 100f);
        }

        if (shock >= 0.70f)
        {
            // Very close blast (<= 42m): guaranteed burst pipe + sparking conduit
            newBurstPipes = 1 + (shock >= 0.90f && rng.NextSingle() < 0.5f ? 1 : 0);
            newSparkingConduits = 1 + (shock >= 0.90f && rng.NextSingle() < 0.5f ? 1 : 0);
        }
        else if (shock >= 0.40f)
        {
            // Moderate blast (42m..84m): probabilistic cabin node failures
            float hazardChance = (shock - 0.35f) * yieldFactor;
            if (rng.NextSingle() < hazardChance)
            {
                newBurstPipes = 1;
            }

            if (rng.NextSingle() < hazardChance * 0.85f)
            {
                newSparkingConduits = 1;
            }
        }

        if (newBurstPipes > 0)
        {
            sub.ActiveBurstPipes += newBurstPipes;
            sub.FloodingRate = sub.ActiveBurstPipes * FloodingRatePerPipe;
        }

        if (newSparkingConduits > 0)
        {
            sub.ActiveSparkingConduits += newSparkingConduits;
        }

        return new DamageEvent(
            DistanceMeters: clampedDistance,
            YieldKg: yieldKg,
            ShockwaveIntensity: shock,
            HullDamage: hullDamage,
            NewBurstPipes: newBurstPipes,
            NewSparkingConduits: newSparkingConduits);
    }

    public void TickRepairs(SubmarineState sub, float dt)
    {
        if (dt <= 0f || float.IsNaN(dt) || float.IsInfinity(dt))
        {
            return;
        }

        if (sub.ActiveBurstPipes > 0)
        {
            _pipeRepairProgress += dt;
            while (sub.ActiveBurstPipes > 0 && _pipeRepairProgress >= PipeRepairSeconds)
            {
                _pipeRepairProgress -= PipeRepairSeconds;
                sub.ActiveBurstPipes--;
            }

            sub.FloodingRate = sub.ActiveBurstPipes * FloodingRatePerPipe;
            if (sub.ActiveBurstPipes == 0)
            {
                _pipeRepairProgress = 0f;
            }
        }
        else
        {
            _pipeRepairProgress = 0f;
            if (sub.FloodingRate != 0f)
            {
                sub.FloodingRate = 0f;
            }
        }

        if (sub.ActiveSparkingConduits > 0)
        {
            _conduitRepairProgress += dt;
            while (sub.ActiveSparkingConduits > 0 && _conduitRepairProgress >= ConduitRepairSeconds)
            {
                _conduitRepairProgress -= ConduitRepairSeconds;
                sub.ActiveSparkingConduits--;
            }

            if (sub.ActiveSparkingConduits == 0)
            {
                _conduitRepairProgress = 0f;
            }
        }
        else
        {
            _conduitRepairProgress = 0f;
        }
    }
}
