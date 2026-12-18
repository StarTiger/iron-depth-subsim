using SubSim.Core.Submarine;

namespace SubSim.Core.Weapons;

public enum TubeMount
{
    Bow,
    Stern,
}

public enum TubeStatus
{
    Empty,
    Loading,
    LoadedDry,
    Flooding,
    Ready,
}

public sealed class TorpedoTubeBank
{
    public const int TotalTubes = 6;
    public const int BowTubeCount = 4;
    public const float ReloadDurationSeconds = 12f;
    public const float FloodDurationSeconds = 3f;

    private struct TubeSlot
    {
        public TubeMount Mount;
        public TubeStatus Status;
        public TorpedoType LoadedType;
        public float ProgressSeconds;
    }

    private readonly TubeSlot[] _tubes = new TubeSlot[TotalTubes];

    public TorpedoTubeBank(int reserveTorpedoes = 12)
    {
        ReservesRemaining = Math.Max(0, reserveTorpedoes);
        for (int i = 0; i < TotalTubes; i++)
        {
            _tubes[i] = new TubeSlot
            {
                Mount = i < BowTubeCount ? TubeMount.Bow : TubeMount.Stern,
                Status = TubeStatus.Empty,
                LoadedType = TorpedoType.Steam,
                ProgressSeconds = 0f,
            };
        }
    }

    public int TubeCount => TotalTubes;

    public int ReservesRemaining { get; private set; }

    public TubeMount GetTubeMount(int idx)
    {
        ValidateIndex(idx);
        return _tubes[idx].Mount;
    }

    public TubeStatus GetTubeStatus(int idx)
    {
        ValidateIndex(idx);
        return _tubes[idx].Status;
    }

    public TorpedoType? GetLoadedType(int idx)
    {
        ValidateIndex(idx);
        return _tubes[idx].Status == TubeStatus.Empty ? null : _tubes[idx].LoadedType;
    }

    public bool LoadTube(int idx, TorpedoType type)
    {
        if (!IsValidIndex(idx) || _tubes[idx].Status != TubeStatus.Empty || ReservesRemaining <= 0)
        {
            return false;
        }

        ReservesRemaining--;
        _tubes[idx].LoadedType = type;
        _tubes[idx].Status = TubeStatus.Loading;
        _tubes[idx].ProgressSeconds = 0f;
        return true;
    }

    public bool FloodTube(int idx)
    {
        if (!IsValidIndex(idx) || _tubes[idx].Status != TubeStatus.LoadedDry)
        {
            return false;
        }

        _tubes[idx].Status = TubeStatus.Flooding;
        _tubes[idx].ProgressSeconds = 0f;
        return true;
    }

    public bool CanFire(int idx, TdcSolution sol)
    {
        if (!IsValidIndex(idx))
        {
            return false;
        }

        return sol.IsReady && _tubes[idx].Status == TubeStatus.Ready;
    }

    public TorpedoEntity? FireTube(int idx, SubmarineState sub, TdcSolution sol)
    {
        if (sub is null || !CanFire(idx, sol))
        {
            return null;
        }

        TorpedoType type = _tubes[idx].LoadedType;
        float gyro = float.IsFinite(sol.GyroAngleDeg) ? sol.GyroAngleDeg : 0f;
        float fireHeadingDeg = TdcCalculator.NormalizeAngle360(sub.HeadingDeg + gyro);

        _tubes[idx].Status = TubeStatus.Empty;
        _tubes[idx].ProgressSeconds = 0f;

        return new TorpedoEntity
        {
            IsActive = true,
            Type = type,
            Position = sub.Position,
            HeadingDeg = fireHeadingDeg,
            SpeedKnots = TorpedoSpecs.GetSpeedKnots(type),
            LeavesVisibleWake = TorpedoSpecs.LeavesVisibleWake(type),
            DistanceTraveledMeters = 0f,
            MaxRangeMeters = TorpedoSpecs.GetMaxRangeMeters(type),
            LockedAcousticSourceId = -1,
        };
    }

    public void Tick(float dt)
    {
        if (dt <= 0f || !float.IsFinite(dt))
        {
            return;
        }

        for (int i = 0; i < _tubes.Length; i++)
        {
            ref TubeSlot tube = ref _tubes[i];
            if (tube.Status == TubeStatus.Loading)
            {
                tube.ProgressSeconds += dt;
                if (tube.ProgressSeconds >= ReloadDurationSeconds)
                {
                    tube.Status = TubeStatus.LoadedDry;
                    tube.ProgressSeconds = 0f;
                }
            }
            else if (tube.Status == TubeStatus.Flooding)
            {
                tube.ProgressSeconds += dt;
                if (tube.ProgressSeconds >= FloodDurationSeconds)
                {
                    tube.Status = TubeStatus.Ready;
                    tube.ProgressSeconds = 0f;
                }
            }
        }
    }

    private static bool IsValidIndex(int idx) => (uint)idx < TotalTubes;

    private static void ValidateIndex(int idx)
    {
        if (!IsValidIndex(idx))
        {
            throw new ArgumentOutOfRangeException(nameof(idx), idx, $"Tube index must be in [0..{TotalTubes - 1}].");
        }
    }
}
