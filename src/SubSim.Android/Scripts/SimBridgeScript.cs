using System.Numerics;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Input;
using Stride.Rendering;
using SubSim.Android.Audio;
using SubSim.Android.Rendering;
using SubSim.Core.Acoustics;
using SubSim.Core.Missions;
using SubSim.Core.Ships;
using SubSim.Core.Submarine;
using SubSim.Core.Weapons;
using SubSim.Core.World;
using NumVec2 = System.Numerics.Vector2;
using StrideVec3 = Stride.Core.Mathematics.Vector3;
using StrideQuat = Stride.Core.Mathematics.Quaternion;

namespace SubSim.Android.Scripts;

/// <summary>
/// Thread-safe, zero-allocation value-type snapshot of live submarine, weapons, acoustics,
/// and mission telemetry consumed by the Android HUD overlay.
/// </summary>
public struct HudSnapshot
{
    public int MissionId;
    public bool IsFreePlay;
    public string MissionTitle;
    public float TargetTonnageRequired;
    public float SunkTargetTonnage;
    public float EscapeRadiusMeters;
    public NumVec2 ConvoyOrigin;
    public MissionOutcome Outcome;
    public TimeOfDay TimeOfDay;

    public NumVec2 SubPosition;
    public float SubHeadingDeg;
    public float SubSpeedKnots;
    public float DepthFeet;
    public float TargetDepthFeet;
    public float RudderDeg;
    public TelegraphOrder Telegraph;
    public ControlStation CurrentStation;
    public bool PeriscopeRaised;
    public bool IsCrashDiving;
    public float BatteryPercent;
    public float AirPercent;
    public float HullIntegrity;
    public int ActiveBurstPipes;
    public int ActiveSparkingConduits;
    public int DecoyChargesRemaining;
    public bool EmergencyRepairActive;

    public float PeriscopeBearingDeg;
    public float PeriscopeZoomLevel;
    public float HydrophoneBearingDeg;
    public float DeckGunBearingDeg;
    public float DeckGunElevationDeg;
    public float DeckGunEstimatedRangeMeters;

    public bool HasTdcLock;
    public int LockedShipId;
    public ShipClass LockedShipClass;
    public float LockedShipRangeMeters;
    public TdcSolution TdcSolution;
    public TorpedoType SelectedTorpedoType;
    public int TorpedoReserves;
    public TubeStatus Tube0Status;
    public TubeStatus Tube1Status;
    public TubeStatus Tube2Status;
    public TubeStatus Tube3Status;
    public TorpedoType Tube0Type;
    public TorpedoType Tube1Type;
    public TorpedoType Tube2Type;
    public TorpedoType Tube3Type;

    public int TimeCompressionScale;
    public AlertDropReason LastAlertDropReason;
    public float AlertBannerTimer;

    public float LoudestBearingDeg;
    public float LoudestPerceivedDb;
    public float LoudestBladeRateHz;
    public bool HasLoudestContact;
    public bool AnyDestroyerHunting;
    public float ElapsedSeconds;
    public bool IsPaused;
    public int UnlockedMissionMask;
    public float CareerTonnageSunk;
    public int MissionsCompleted;
}

/// <summary>
/// Value-type tactical plot contact entry (zero-allocation copy).
/// </summary>
public struct TacticalContact
{
    public int Id;
    public ShipClass Class;
    public NumVec2 Position;
    public float HeadingDeg;
    public float SpeedKnots;
    public bool IsSinking;
    public bool IsSunk;
    public bool IsBurning;
    public DestroyerAiState AiState;
    public bool VisuallySpotted;
    public float BearingDeg;
    public float PerceivedDb;
    public float UncertaintyHalfAngleDeg;
    public int TrackPointCount;
    public NumVec2 Track0;
    public NumVec2 Track1;
    public NumVec2 Track2;
    public NumVec2 Track3;
}

/// <summary>
/// Value-type tactical plot torpedo entry.
/// </summary>
public struct TacticalTorpedo
{
    public TorpedoType Type;
    public NumVec2 Position;
    public float HeadingDeg;
    public bool LeavesVisibleWake;
}

/// <summary>
/// Value-type tactical plot decoy entry.
/// </summary>
public struct TacticalDecoy
{
    public NumVec2 Position;
    public float RemainingFraction;
}

/// <summary>
/// Value-type tactical plot active sonar echo entry.
/// </summary>
public struct TacticalSonarEcho
{
    public NumVec2 Position;
    public float RangeMeters;
    public float AgeSeconds;
}

/// <summary>
/// Zero-allocation Stride 4.4 <see cref="SyncScript"/> bridging <see cref="SimWorld"/>,
/// submarine physics, weapons, acoustics, destroyer AI, missions, 3D control room,
/// ship visuals, damage VFX, and spatial naval audio.
/// </summary>
public sealed class SimBridgeScript : SyncScript
{
    public const int MaxShips = 16;
    public const int MaxTorpedoes = 16;
    public const int MaxDecoys = 8;
    public const int MaxAcousticSources = 32;
    public const int MaxAcousticReadings = 32;
    public const int MaxDepthCharges = 16;
    public const int MaxDeckGunShells = 8;
    public const int MaxSonarEchoes = 32;

    private const int CommandQueueCapacity = 64;
    private const int TrackSamplesPerShip = 4;
    private const float TrackSampleIntervalSeconds = 6.0f;
    private const float DegToRad = MathF.PI / 180f;
    private const float RadToDeg = 180f / MathF.PI;
    private const float TorpedoHitRadiusMeters = 58f;
    private const float TorpedoDamage = 125f;
    private const float DeckGunSplashRadiusMeters = 68f;
    private const float DeckGunDamage = 48f;
    private const float DepthChargeYieldKg = 135f;

    private enum CommandKind : byte
    {
        SelectStation,
        SetTargetDepth,
        SetRudder,
        SetTelegraph,
        TogglePeriscope,
        TogglePeriscopeZoom,
        PanPeriscope,
        LockPeriscopeTarget,
        SelectTorpedoType,
        TubeAction,
        FireSalvo,
        BlowDecoy,
        TriggerEmergencyRepair,
        SetHydrophoneBearing,
        TriggerActivePing,
        PanDeckGun,
        AdjustDeckGunElevation,
        FireDeckGun,
        TriggerCrashDive,
        CycleTimeCompression,
        SetTimeCompression,
        LoadCuratedMission,
        StartFreePlay,
        RestartMission,
    }

    private struct SimCommand
    {
        public CommandKind Kind;
        public int IntArg;
        public int IntArg2;
        public float FloatArg;
    }

    private struct PendingDepthCharge
    {
        public bool Active;
        public NumVec2 Position;
        public float DetonateTimer;
        public float YieldKg;
        public float TargetDepthFeet;
    }

    private struct ActiveDeckGunShell
    {
        public bool Active;
        public DeckGunShell Shell;
        public float RemainingFlightSeconds;
    }

    // Core simulation systems (instantiated once; never allocated in Update)
    private readonly SimWorld _world = new();
    private readonly SubmarineState _submarine = new();
    private readonly SubmarinePhysics _subPhysics = new();
    private readonly DamageSystem _damageSystem = new();
    private readonly DecoySystem _decoySystem = new();
    private readonly TdcCalculator _tdc = new();
    private readonly ProjectileSimulation _projectiles = new();
    private readonly AcousticEngine _acousticEngine = new();
    private readonly SonarSystem _sonarSystem = new();
    private readonly DestroyerAiController _destroyerAi = new();
    private readonly Random _rng = new(19420501);

    private TorpedoTubeBank _tubeBank = new(16);

    // Pre-allocated simulation & visual pools (zero per-frame heap allocations)
    private readonly ShipEntity?[] _ships = new ShipEntity?[MaxShips];
    private readonly Entity?[] _shipVisuals = new Entity?[MaxShips];
    private readonly TorpedoEntity[] _torpedoes = new TorpedoEntity[MaxTorpedoes];
    private readonly DecoySlick[] _decoys = new DecoySlick[MaxDecoys];
    private readonly AcousticSource[] _acousticSources = new AcousticSource[MaxAcousticSources];
    private readonly AcousticReading[] _acousticReadings = new AcousticReading[MaxAcousticReadings];
    private readonly SonarEcho[] _sonarEchoes = new SonarEcho[MaxSonarEchoes];
    private readonly PendingDepthCharge[] _pendingDepthCharges = new PendingDepthCharge[MaxDepthCharges];
    private readonly ActiveDeckGunShell[] _activeDeckGunShells = new ActiveDeckGunShell[MaxDeckGunShells];
    private readonly NumVec2[] _shipTrackHistory = new NumVec2[MaxShips * TrackSamplesPerShip];
    private readonly int[] _shipTrackCounts = new int[MaxShips];

    // Thread-safe command ring buffer (Android UI thread -> Stride game thread)
    private readonly object _commandLock = new();
    private readonly SimCommand[] _commandQueue = new SimCommand[CommandQueueCapacity];
    private int _cmdHead;
    private int _cmdTail;
    private int _cmdCount;

    // Thread-safe snapshot & tactical copy buffers (Stride game thread -> Android UI thread)
    private readonly object _snapshotLock = new();
    private HudSnapshot _hudSnapshot;
    private readonly TacticalContact[] _tacticalContacts = new TacticalContact[MaxShips];
    private int _tacticalContactCount;
    private readonly TacticalTorpedo[] _tacticalTorpedoes = new TacticalTorpedo[MaxTorpedoes];
    private int _tacticalTorpedoCount;
    private readonly TacticalDecoy[] _tacticalDecoys = new TacticalDecoy[MaxDecoys];
    private int _tacticalDecoyCount;
    private readonly TacticalSonarEcho[] _tacticalEchoes = new TacticalSonarEcho[MaxSonarEchoes];
    private int _tacticalEchoCount;

    // Cached Stride scene/rendering/audio references (populated once via Configure before Start)
    private IronDepthGame _game = null!;
    private Scene _rootScene = null!;
    private ControlRoomRig _controlRoom = null!;
    private StationCameraRig _cameraRig = null!;
    private IShipMeshProvider _shipMeshProvider = null!;
    private CabinDamageVfxPool _vfxPool = null!;
    private TorpedoWakeVisualPool? _torpedoWakePool;
    private NavalAudioMixer _audioMixer = null!;
    private PeriscopeOpticsEffect? _periscopeEffect;
    private UnderwaterFogEffect? _underwaterFogEffect;
    private Action<bool, bool>? _postProcessFlagsCallback;
    private ParameterCollection? _oceanParameters;
    private ProfileStore? _profileStore;
    private TransformComponent _controlRoomTransform = null!;
    private TransformComponent _cameraTransform = null!;
    private bool _configured;

    private PlayerProfile _profile;
    private MissionDefinition _currentMission;
    private MissionOutcome _missionOutcome = MissionOutcome.InProgress;
    private bool _outcomeRecorded;
    private OceanLightingParams _oceanLighting;

    private int _shipCount;
    private int _decoyCount;
    private int _acousticSourceCount;
    private int _acousticReadingCount;
    private int _sonarEchoCount;
    private float _lastPingSimTime = -999f;

    private float _periscopeBearingDeg;
    private bool _periscopeHighZoom;
    private float _hydrophoneBearingDeg;
    private float _deckGunBearingDeg;
    private float _deckGunElevationDeg = 8f;
    private TorpedoType _selectedTorpedoType = TorpedoType.Steam;
    private float _emergencyRepairTimer;
    private float _alertBannerTimer;
    private float _trackSampleTimer;
    private float _missionElapsedSeconds;
    private int _freePlaySeedCounter = 1001;

    private volatile bool _isPaused;
    private volatile bool _pauseAudioRequested;
    private volatile bool _resumeResetRequested;
    private bool _pointerDragging;
    private float _pointerDragAccum;

    public SimBridgeScript()
    {
        _profile = PlayerProfile.CreateDefault();
        _currentMission = MissionCatalog.GetById(1) ?? MissionCatalog.GetAll()[0];
    }

    public void Configure(
        IronDepthGame game,
        Scene rootScene,
        ControlRoomRig controlRoom,
        StationCameraRig cameraRig,
        IShipMeshProvider shipMeshProvider,
        CabinDamageVfxPool vfxPool,
        TorpedoWakeVisualPool? torpedoWakePool,
        NavalAudioMixer audioMixer,
        CameraComponent mainCamera,
        PeriscopeOpticsEffect? periscopeEffect,
        UnderwaterFogEffect? underwaterFogEffect,
        Action<bool, bool>? postProcessFlagsCallback,
        ParameterCollection? oceanParameters,
        ProfileStore? profileStore)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(rootScene);
        ArgumentNullException.ThrowIfNull(controlRoom);
        ArgumentNullException.ThrowIfNull(cameraRig);
        ArgumentNullException.ThrowIfNull(shipMeshProvider);
        ArgumentNullException.ThrowIfNull(vfxPool);
        ArgumentNullException.ThrowIfNull(audioMixer);
        ArgumentNullException.ThrowIfNull(mainCamera);

        _game = game;
        _rootScene = rootScene;
        _controlRoom = controlRoom;
        _cameraRig = cameraRig;
        _shipMeshProvider = shipMeshProvider;
        _vfxPool = vfxPool;
        _torpedoWakePool = torpedoWakePool;
        _audioMixer = audioMixer;
        _periscopeEffect = periscopeEffect;
        _underwaterFogEffect = underwaterFogEffect;
        _postProcessFlagsCallback = postProcessFlagsCallback;
        _oceanParameters = oceanParameters;
        _profileStore = profileStore;
        _controlRoomTransform = controlRoom.Root.Transform;
        _cameraTransform = mainCamera.Entity.Transform;

        _profile = profileStore?.Load() ?? PlayerProfile.CreateDefault();
        _currentMission = MissionCatalog.GetById(1) ?? MissionCatalog.GetAll()[0];
        _configured = true;
    }

    public bool IsPaused => _isPaused;

    /// <summary>
    /// Hooked from <c>MainActivity.OnPause</c> / <c>OnResume</c> to freeze simulation time cleanly
    /// and prevent any delta-time spike upon resume.
    /// </summary>
    public void SetPaused(bool paused)
    {
        _isPaused = paused;
        if (paused)
        {
            _pauseAudioRequested = true;
        }
        else
        {
            _resumeResetRequested = true;
        }
    }

    public override void Start()
    {
        if (!_configured)
        {
            return;
        }

        LoadMissionInternal(_currentMission);
        PublishSnapshots();
    }

    public override void Cancel()
    {
        if (_configured)
        {
            _audioMixer.StopAll();
        }

        base.Cancel();
    }

    /// <summary>
    /// Strictly zero-allocation per-frame simulation, input, VFX, lighting, and audio bridge.
    /// </summary>
    public override void Update()
    {
        if (!_configured)
        {
            return;
        }

        if (_pauseAudioRequested)
        {
            _pauseAudioRequested = false;
            _world.Clock.ResetAccumulator();
            _audioMixer.StopAll();
        }

        if (_resumeResetRequested)
        {
            _resumeResetRequested = false;
            _world.Clock.ResetAccumulator();
        }

        DrainCommands();

        float rawDt = (float)Game.UpdateTime.Elapsed.TotalSeconds;
        if (!float.IsFinite(rawDt) || rawDt < 0f)
        {
            rawDt = 0f;
        }

        HandleViewportPointerEvents();

        if (!_isPaused && _missionOutcome == MissionOutcome.InProgress)
        {
            _world.Step(rawDt, isPaused: false);
            int substeps = _world.LastSubstepCount;
            float stepDt = _world.FixedStepSeconds;

            for (int s = 0; s < substeps; s++)
            {
                StepSimulationFixed(stepDt);
                if (_missionOutcome != MissionOutcome.InProgress)
                {
                    break;
                }
            }
        }
        else
        {
            _world.Step(rawDt, isPaused: true);
        }

        if (_alertBannerTimer > 0f)
        {
            _alertBannerTimer = MathF.Max(0f, _alertBannerTimer - MathF.Min(rawDt, 0.1f));
        }

        SyncVisualsAndAudio(rawDt);
        PublishSnapshots();
    }

    // -------------------------------------------------------------------------
    // Thread-safe UI Command Enqueue API (called from Android UI thread)
    // -------------------------------------------------------------------------

    public void EnqueueSelectStation(ControlStation station) =>
        Enqueue(new SimCommand { Kind = CommandKind.SelectStation, IntArg = (int)station });

    public void EnqueueSetTargetDepth(float depthFeet) =>
        Enqueue(new SimCommand { Kind = CommandKind.SetTargetDepth, FloatArg = depthFeet });

    public void EnqueueSetRudder(float rudderDeg) =>
        Enqueue(new SimCommand { Kind = CommandKind.SetRudder, FloatArg = rudderDeg });

    public void EnqueueSetTelegraph(TelegraphOrder order) =>
        Enqueue(new SimCommand { Kind = CommandKind.SetTelegraph, IntArg = (int)order });

    public void EnqueueTogglePeriscope() =>
        Enqueue(new SimCommand { Kind = CommandKind.TogglePeriscope });

    public void EnqueueTogglePeriscopeZoom() =>
        Enqueue(new SimCommand { Kind = CommandKind.TogglePeriscopeZoom });

    public void EnqueuePanPeriscope(float deltaDeg) =>
        Enqueue(new SimCommand { Kind = CommandKind.PanPeriscope, FloatArg = deltaDeg });

    public void EnqueueLockPeriscopeTarget() =>
        Enqueue(new SimCommand { Kind = CommandKind.LockPeriscopeTarget });

    public void EnqueueSelectTorpedoType(TorpedoType type) =>
        Enqueue(new SimCommand { Kind = CommandKind.SelectTorpedoType, IntArg = (int)type });

    public void EnqueueTubeAction(int tubeIndex) =>
        Enqueue(new SimCommand { Kind = CommandKind.TubeAction, IntArg = tubeIndex });

    public void EnqueueFireSalvo() =>
        Enqueue(new SimCommand { Kind = CommandKind.FireSalvo });

    public void EnqueueBlowDecoy() =>
        Enqueue(new SimCommand { Kind = CommandKind.BlowDecoy });

    public void EnqueueEmergencyRepair() =>
        Enqueue(new SimCommand { Kind = CommandKind.TriggerEmergencyRepair });

    public void EnqueueSetHydrophoneBearing(float bearingDeg) =>
        Enqueue(new SimCommand { Kind = CommandKind.SetHydrophoneBearing, FloatArg = bearingDeg });

    public void EnqueueActiveSonarPing() =>
        Enqueue(new SimCommand { Kind = CommandKind.TriggerActivePing });

    public void EnqueuePanDeckGun(float deltaDeg) =>
        Enqueue(new SimCommand { Kind = CommandKind.PanDeckGun, FloatArg = deltaDeg });

    public void EnqueueAdjustDeckGunElevation(float deltaDeg) =>
        Enqueue(new SimCommand { Kind = CommandKind.AdjustDeckGunElevation, FloatArg = deltaDeg });

    public void EnqueueFireDeckGun() =>
        Enqueue(new SimCommand { Kind = CommandKind.FireDeckGun });

    public void EnqueueCrashDive() =>
        Enqueue(new SimCommand { Kind = CommandKind.TriggerCrashDive });

    public void EnqueueCycleTimeCompression() =>
        Enqueue(new SimCommand { Kind = CommandKind.CycleTimeCompression });

    public void EnqueueSetTimeCompression(int scale) =>
        Enqueue(new SimCommand { Kind = CommandKind.SetTimeCompression, IntArg = scale });

    public void EnqueueLoadCuratedMission(int missionId) =>
        Enqueue(new SimCommand { Kind = CommandKind.LoadCuratedMission, IntArg = missionId });

    public void EnqueueStartFreePlay(int difficulty, int timeOfDayIndex) =>
        Enqueue(new SimCommand { Kind = CommandKind.StartFreePlay, IntArg = difficulty, IntArg2 = timeOfDayIndex });

    public void EnqueueRestartMission() =>
        Enqueue(new SimCommand { Kind = CommandKind.RestartMission });

    /// <summary>
    /// Copies the latest HUD telemetry snapshot into caller-provided storage with zero heap allocations.
    /// </summary>
    public void CopyHudSnapshot(out HudSnapshot snapshot)
    {
        lock (_snapshotLock)
        {
            snapshot = _hudSnapshot;
        }
    }

    /// <summary>
    /// Copies the latest tactical plot data into caller-provided pre-allocated spans with zero heap allocations.
    /// </summary>
    public void CopyTacticalData(
        Span<TacticalContact> contactsOut,
        out int contactCount,
        Span<TacticalTorpedo> torpedoesOut,
        out int torpedoCount,
        Span<TacticalDecoy> decoysOut,
        out int decoyCount,
        Span<TacticalSonarEcho> echoesOut,
        out int echoCount)
    {
        lock (_snapshotLock)
        {
            contactCount = Math.Min(_tacticalContactCount, contactsOut.Length);
            for (int i = 0; i < contactCount; i++)
            {
                contactsOut[i] = _tacticalContacts[i];
            }

            torpedoCount = Math.Min(_tacticalTorpedoCount, torpedoesOut.Length);
            for (int i = 0; i < torpedoCount; i++)
            {
                torpedoesOut[i] = _tacticalTorpedoes[i];
            }

            decoyCount = Math.Min(_tacticalDecoyCount, decoysOut.Length);
            for (int i = 0; i < decoyCount; i++)
            {
                decoysOut[i] = _tacticalDecoys[i];
            }

            echoCount = Math.Min(_tacticalEchoCount, echoesOut.Length);
            for (int i = 0; i < echoCount; i++)
            {
                echoesOut[i] = _tacticalEchoes[i];
            }
        }
    }

    // -------------------------------------------------------------------------
    // Command Queue Execution
    // -------------------------------------------------------------------------

    private void Enqueue(SimCommand cmd)
    {
        lock (_commandLock)
        {
            if (_cmdCount >= CommandQueueCapacity)
            {
                // Overwrite oldest queued command rather than allocating.
                _cmdHead = (_cmdHead + 1) % CommandQueueCapacity;
                _cmdCount--;
            }

            _commandQueue[_cmdTail] = cmd;
            _cmdTail = (_cmdTail + 1) % CommandQueueCapacity;
            _cmdCount++;
        }
    }

    private void DrainCommands()
    {
        while (true)
        {
            SimCommand cmd;
            lock (_commandLock)
            {
                if (_cmdCount == 0)
                {
                    break;
                }

                cmd = _commandQueue[_cmdHead];
                _cmdHead = (_cmdHead + 1) % CommandQueueCapacity;
                _cmdCount--;
            }

            ExecuteCommand(in cmd);
        }
    }

    private void ExecuteCommand(in SimCommand cmd)
    {
        switch (cmd.Kind)
        {
            case CommandKind.SelectStation:
                _subPhysics.TrySelectStation(_submarine, (ControlStation)cmd.IntArg);
                break;

            case CommandKind.SetTargetDepth:
                _submarine.TargetDepthFeet = Math.Clamp(cmd.FloatArg, SubmarineState.MinDepthFeet, SubmarineState.MaxDepthFeet);
                break;

            case CommandKind.SetRudder:
                _submarine.RudderDeg = Math.Clamp(cmd.FloatArg, SubmarineState.MinRudderDeg, SubmarineState.MaxRudderDeg);
                break;

            case CommandKind.SetTelegraph:
                _submarine.Telegraph = (TelegraphOrder)Math.Clamp(cmd.IntArg, 0, (int)TelegraphOrder.Flank);
                break;

            case CommandKind.TogglePeriscope:
                _subPhysics.TrySetPeriscope(_submarine, !_submarine.PeriscopeRaised);
                break;

            case CommandKind.TogglePeriscopeZoom:
                _periscopeHighZoom = !_periscopeHighZoom;
                _cameraRig.SetPeriscopeZoom(_periscopeHighZoom);
                break;

            case CommandKind.PanPeriscope:
                _periscopeBearingDeg = NormalizeAngle360(_periscopeBearingDeg + cmd.FloatArg);
                break;

            case CommandKind.LockPeriscopeTarget:
                TryLockShipUnderPeriscope();
                break;

            case CommandKind.SelectTorpedoType:
                _selectedTorpedoType = (TorpedoType)Math.Clamp(cmd.IntArg, 0, (int)TorpedoType.AcousticHoming);
                break;

            case CommandKind.TubeAction:
                ExecuteTubeAction(cmd.IntArg);
                break;

            case CommandKind.FireSalvo:
                ExecuteFireSalvo();
                break;

            case CommandKind.BlowDecoy:
                ExecuteBlowDecoy();
                break;

            case CommandKind.TriggerEmergencyRepair:
                if (_submarine.ActiveBurstPipes > 0 || _submarine.ActiveSparkingConduits > 0)
                {
                    _emergencyRepairTimer = 8.0f;
                }

                break;

            case CommandKind.SetHydrophoneBearing:
                _hydrophoneBearingDeg = NormalizeAngle360(cmd.FloatArg);
                break;

            case CommandKind.TriggerActivePing:
                ExecuteActivePing();
                break;

            case CommandKind.PanDeckGun:
                _deckGunBearingDeg = NormalizeAngle360(_deckGunBearingDeg + cmd.FloatArg);
                break;

            case CommandKind.AdjustDeckGunElevation:
                _deckGunElevationDeg = Math.Clamp(_deckGunElevationDeg + cmd.FloatArg, 2f, 35f);
                break;

            case CommandKind.FireDeckGun:
                ExecuteFireDeckGun();
                break;

            case CommandKind.TriggerCrashDive:
                _subPhysics.TriggerCrashDive(_submarine);
                break;

            case CommandKind.CycleTimeCompression:
                int nextScale = _world.Clock.Scale switch
                {
                    1 => 2,
                    2 => 4,
                    4 => 8,
                    _ => 1,
                };
                _world.Clock.SetScale(nextScale);
                break;

            case CommandKind.SetTimeCompression:
                _world.Clock.SetScale(cmd.IntArg);
                break;

            case CommandKind.LoadCuratedMission:
                MissionDefinition? curated = MissionCatalog.GetById(cmd.IntArg);
                if (curated is not null)
                {
                    LoadMissionInternal(curated);
                }

                break;

            case CommandKind.StartFreePlay:
                TimeOfDay? preferredTime = cmd.IntArg2 is >= 0 and <= 3 ? (TimeOfDay)cmd.IntArg2 : null;
                MissionDefinition freePlay = FreePlayGenerator.Generate(_freePlaySeedCounter++, preferredTime, cmd.IntArg);
                LoadMissionInternal(freePlay);
                break;

            case CommandKind.RestartMission:
                LoadMissionInternal(_currentMission);
                break;
        }
    }

    // -------------------------------------------------------------------------
    // Stride Viewport Pointer Input (Zero Allocations)
    // -------------------------------------------------------------------------

    private void HandleViewportPointerEvents()
    {
        if (Input is null)
        {
            return;
        }

        var events = Input.PointerEvents;
        int count = events.Count;
        for (int i = 0; i < count; i++)
        {
            PointerEvent pe = events[i];
            if (pe.EventType == PointerEventType.Pressed)
            {
                _pointerDragging = true;
                _pointerDragAccum = 0f;
            }
            else if (pe.EventType == PointerEventType.Moved && _pointerDragging)
            {
                float dx = pe.DeltaPosition.X;
                float dy = pe.DeltaPosition.Y;
                _pointerDragAccum += MathF.Abs(dx) + MathF.Abs(dy);

                if (_submarine.CurrentStation == ControlStation.Periscope)
                {
                    float sensitivity = _periscopeHighZoom ? 32f : 95f;
                    _periscopeBearingDeg = NormalizeAngle360(_periscopeBearingDeg + dx * sensitivity);
                }
                else if (_submarine.CurrentStation == ControlStation.DeckGun)
                {
                    _deckGunBearingDeg = NormalizeAngle360(_deckGunBearingDeg + dx * 110f);
                    _deckGunElevationDeg = Math.Clamp(_deckGunElevationDeg - dy * 35f, 2f, 35f);
                }
                else if (_submarine.CurrentStation == ControlStation.Hydrophone)
                {
                    _hydrophoneBearingDeg = NormalizeAngle360(_hydrophoneBearingDeg + dx * 180f);
                }
            }
            else if (pe.EventType == PointerEventType.Released)
            {
                if (_pointerDragging && _pointerDragAccum < 0.025f && _submarine.CurrentStation == ControlStation.Periscope)
                {
                    TryLockShipUnderPeriscope();
                }

                _pointerDragging = false;
            }
        }
    }

    // -------------------------------------------------------------------------
    // Fixed-Step Simulation (1/60s, Strictly Zero Allocations)
    // -------------------------------------------------------------------------

    private void StepSimulationFixed(float dt)
    {
        _missionElapsedSeconds += dt;

        // 1. Submarine kinematics, ballast, battery, air, crush depth
        _subPhysics.Tick(_submarine, dt);

        // 2. Cabin damage repairs (boosted during Emergency Repair)
        float repairDt = dt;
        if (_emergencyRepairTimer > 0f)
        {
            _emergencyRepairTimer = MathF.Max(0f, _emergencyRepairTimer - dt);
            repairDt = dt * 2.2f;
        }

        _damageSystem.TickRepairs(_submarine, repairDt);

        // 3. Decay active sonar transient noise & advance torpedo tube loading/flooding
        _sonarSystem.DecayTransientNoise(_submarine, dt);
        _tubeBank.Tick(dt);

        // 4. Advance surface ships & build active acoustic sources span
        _acousticSourceCount = 0;
        for (int i = 0; i < _shipCount; i++)
        {
            ShipEntity? ship = _ships[i];
            if (ship is null)
            {
                continue;
            }

            ship.TickMovementAndSinking(dt);
            if (!ship.IsSunk && _acousticSourceCount < MaxAcousticSources)
            {
                _acousticSources[_acousticSourceCount++] = ship.ToAcousticSource();
            }
        }

        ReadOnlySpan<AcousticSource> activeSources = _acousticSources.AsSpan(0, _acousticSourceCount);

        // 5. Sample convoy track history periodically for the 2D tactical plot
        _trackSampleTimer += dt;
        if (_trackSampleTimer >= TrackSampleIntervalSeconds)
        {
            _trackSampleTimer = 0f;
            RecordShipTrackSamples();
        }

        // 6. Advance active torpedoes & check ship impacts
        _projectiles.TickTorpedoes(_torpedoes, activeSources, dt);
        CheckTorpedoImpacts();

        // 7. Advance surfaced deck-gun shells
        TickDeckGunShells(dt);

        // 8. Prune expired decoy slicks
        PruneExpiredDecoys();
        ReadOnlySpan<DecoySlick> activeDecoys = _decoys.AsSpan(0, _decoyCount);

        // 9. Tick destroyer & corvette hunter-killer AI
        float subNoiseDb = _acousticEngine.ComputeSubmarineNoiseDb(_submarine);
        for (int i = 0; i < _shipCount; i++)
        {
            ShipEntity? ship = _ships[i];
            if (ship is null || ship.IsSunk || ship.IsSinking)
            {
                continue;
            }

            ShipSpec spec = ship.Spec;
            if (!spec.HasActiveSonar && !spec.HasDepthCharges)
            {
                continue;
            }

            DestroyerAction action = _destroyerAi.Tick(ship, _submarine, _torpedoes, activeDecoys, subNoiseDb, dt);

            if (action.AlertTriggered)
            {
                TriggerTimeDrop(AlertDropReason.EnemyAlert);
            }

            if (action.PingedActiveSonar)
            {
                float dist = NumVec2.Distance(ship.Position, _submarine.Position);
                float pingVol = Math.Clamp(1.0f - (dist / 2600f), 0.12f, 0.90f);
                float pingPan = ComputeStereoPan(ship.Position);
                _audioMixer.PlayOneShot(NavalSfx.AsdicPing, pingVol, pingPan);

                if (action.NewState == DestroyerAiState.AttackRun && dist <= DestroyerAiController.AsdicLockRangeMeters)
                {
                    TriggerTimeDrop(AlertDropReason.SonarLock);
                }
            }

            if (action.DroppedDepthCharges && action.DepthChargeCount > 0)
            {
                TriggerTimeDrop(AlertDropReason.DepthChargeDrop);
                SpawnDepthChargePattern(action.DropPosition, action.DepthChargeCount);
            }
        }

        // 10. Advance sinking depth charges & apply underwater blast damage
        TickPendingDepthCharges(dt);

        // 11. Update TDC tracking if a ship is locked
        UpdateTdcTracking(dt);

        // 12. Evaluate mission victory/defeat
        EvaluateMissionOutcome();
    }

    private void CheckTorpedoImpacts()
    {
        for (int t = 0; t < MaxTorpedoes; t++)
        {
            ref TorpedoEntity torp = ref _torpedoes[t];
            if (!torp.IsActive)
            {
                continue;
            }

            for (int s = 0; s < _shipCount; s++)
            {
                ShipEntity? ship = _ships[s];
                if (ship is null || ship.IsSunk)
                {
                    continue;
                }

                float distSq = NumVec2.DistanceSquared(torp.Position, ship.Position);
                if (distSq <= TorpedoHitRadiusMeters * TorpedoHitRadiusMeters)
                {
                    torp.IsActive = false;
                    ship.ApplyDamage(TorpedoDamage, isTorpedoHit: true);
                    TriggerTimeDrop(AlertDropReason.TorpedoImpact);

                    var worldPlumePos = new StrideVec3(ship.Position.X, 0f, -ship.Position.Y);
                    _vfxPool.SpawnSurfacePlume(worldPlumePos, scale: 2.4f);

                    float distToSub = NumVec2.Distance(ship.Position, _submarine.Position);
                    float vol = Math.Clamp(1f - (distToSub / 3500f), 0.25f, 1f);
                    _audioMixer.PlayOneShot(
                        distToSub <= 900f ? NavalSfx.DcBlastClose : NavalSfx.DcBlastDistant,
                        vol,
                        ComputeStereoPan(ship.Position));
                    break;
                }
            }
        }
    }

    private void TickDeckGunShells(float dt)
    {
        for (int i = 0; i < MaxDeckGunShells; i++)
        {
            ref ActiveDeckGunShell slot = ref _activeDeckGunShells[i];
            if (!slot.Active)
            {
                continue;
            }

            slot.RemainingFlightSeconds -= dt;
            if (slot.RemainingFlightSeconds > 0f)
            {
                continue;
            }

            slot.Active = false;
            NumVec2 splash = slot.Shell.SplashPosition;
            _vfxPool.SpawnSurfacePlume(new StrideVec3(splash.X, 0f, -splash.Y), scale: 1.15f);

            for (int s = 0; s < _shipCount; s++)
            {
                ShipEntity? ship = _ships[s];
                if (ship is null || ship.IsSunk)
                {
                    continue;
                }

                if (NumVec2.DistanceSquared(splash, ship.Position) <= DeckGunSplashRadiusMeters * DeckGunSplashRadiusMeters)
                {
                    ship.ApplyDamage(DeckGunDamage, isTorpedoHit: false);
                    _vfxPool.SpawnSurfacePlume(new StrideVec3(ship.Position.X, 0f, -ship.Position.Y), scale: 1.5f);
                    break;
                }
            }
        }
    }

    private void SpawnDepthChargePattern(NumVec2 dropOrigin, int count)
    {
        int clamped = Math.Clamp(count, 1, 5);
        float baseSinkDelay = Math.Clamp(_submarine.DepthFeet / 12f, 2.5f, 13.0f);

        for (int n = 0; n < clamped; n++)
        {
            float spreadX = (n - (clamped - 1) * 0.5f) * 24f;
            float spreadY = ((n & 1) == 0 ? 1f : -1f) * 14f;
            var pos = new NumVec2(dropOrigin.X + spreadX, dropOrigin.Y + spreadY);
            float sinkDelay = baseSinkDelay + n * 0.45f;

            // Surface splash plume immediately on drop
            _vfxPool.SpawnSurfacePlume(new StrideVec3(pos.X, 0f, -pos.Y), scale: 0.75f);

            float horizDist = NumVec2.Distance(pos, _submarine.Position);
            _audioMixer.ScheduleDepthChargeSound(horizDist, sinkDelay);

            // Insert into fixed pending depth-charge ring buffer
            for (int slotIdx = 0; slotIdx < MaxDepthCharges; slotIdx++)
            {
                if (!_pendingDepthCharges[slotIdx].Active)
                {
                    _pendingDepthCharges[slotIdx] = new PendingDepthCharge
                    {
                        Active = true,
                        Position = pos,
                        DetonateTimer = sinkDelay,
                        YieldKg = DepthChargeYieldKg,
                        TargetDepthFeet = Math.Clamp(_submarine.DepthFeet + (n - 2) * 20f, 50f, 450f),
                    };
                    break;
                }
            }
        }
    }

    private void TickPendingDepthCharges(float dt)
    {
        for (int i = 0; i < MaxDepthCharges; i++)
        {
            ref PendingDepthCharge dc = ref _pendingDepthCharges[i];
            if (!dc.Active)
            {
                continue;
            }

            dc.DetonateTimer -= dt;
            if (dc.DetonateTimer > 0f)
            {
                continue;
            }

            dc.Active = false;

            float horizDist = NumVec2.Distance(dc.Position, _submarine.Position);
            float vertDistMeters = MathF.Abs(dc.TargetDepthFeet - _submarine.DepthFeet) * AcousticEngine.FeetToMeters;
            float dist3D = MathF.Sqrt(horizDist * horizDist + vertDistMeters * vertDistMeters);

            DamageEvent dmg = _damageSystem.ApplyBlast(_submarine, dist3D, dc.YieldKg, _rng);
            if (dmg.ShockwaveIntensity > 0.05f)
            {
                _cameraRig.AddShockwave(dmg.ShockwaveIntensity);
            }

            _vfxPool.TriggerDamageEvent(in dmg);
            _audioMixer.OnDamageEvent(in dmg);
            _vfxPool.SpawnSurfacePlume(new StrideVec3(dc.Position.X, 0f, -dc.Position.Y), scale: 1.85f);
        }
    }

    private void UpdateTdcTracking(float dt)
    {
        if (!_submarine.PeriscopeRaised && _submarine.IsSubmerged)
        {
            return;
        }

        int? lockedId = _tdc.LockedShipId;
        if (!lockedId.HasValue)
        {
            return;
        }

        ShipEntity? target = FindShipById(lockedId.Value);
        if (target is null || target.IsSunk)
        {
            _tdc.ClearLock();
            return;
        }

        NumVec2 delta = target.Position - _submarine.Position;
        float range = delta.Length();
        float bearing = range > 1e-3f ? NormalizeAngle360(MathF.Atan2(delta.X, delta.Y) * RadToDeg) : 0f;

        _tdc.LockTarget(target.Id, range, bearing);
        _tdc.UpdateTracking(
            dt: dt,
            trueSpeedKnots: target.SpeedKnots,
            trueHeadingDeg: target.HeadingDeg,
            subHeadingDeg: _submarine.HeadingDeg,
            type: _selectedTorpedoType);
    }

    private void EvaluateMissionOutcome()
    {
        if (_shipCount <= 0)
        {
            return;
        }

        // Compact non-null span via fixed array slice (all indices 0.._shipCount-1 are populated)
        MissionOutcome outcome = MissionOutcomeEvaluator.Evaluate(_currentMission, _submarine, _ships.AsSpan(0, _shipCount)!);
        _missionOutcome = outcome;

        if (outcome == MissionOutcome.Victory && !_outcomeRecorded)
        {
            _outcomeRecorded = true;
            float sunk = MissionOutcomeEvaluator.ComputeSunkTargetTonnage(_ships.AsSpan(0, _shipCount)!);
            _profile.RecordMissionVictory(_currentMission.Id, sunk);
            _profileStore?.Save(_profile);
        }
    }

    // -------------------------------------------------------------------------
    // Weapons, Decoy & Sensor Actions
    // -------------------------------------------------------------------------

    private void TryLockShipUnderPeriscope()
    {
        if (!_submarine.PeriscopeRaised && _submarine.IsSubmerged)
        {
            return;
        }

        float maxAngleDeg = _periscopeHighZoom ? 14f : 28f;
        float maxRange = MathF.Max(_world.Environment.VisibilityMeters, 4500f);

        ShipEntity? bestShip = null;
        float bestAngle = float.MaxValue;
        float bestRange = 0f;
        float bestBearing = 0f;

        for (int i = 0; i < _shipCount; i++)
        {
            ShipEntity? ship = _ships[i];
            if (ship is null || ship.IsSunk)
            {
                continue;
            }

            NumVec2 delta = ship.Position - _submarine.Position;
            float dist = delta.Length();
            if (dist > maxRange || dist < 1f)
            {
                continue;
            }

            float bearing = NormalizeAngle360(MathF.Atan2(delta.X, delta.Y) * RadToDeg);
            float diff = MathF.Abs(NormalizeSignedAngle180(bearing - _periscopeBearingDeg));
            if (diff <= maxAngleDeg && diff < bestAngle)
            {
                bestAngle = diff;
                bestShip = ship;
                bestRange = dist;
                bestBearing = bearing;
            }
        }

        if (bestShip is not null)
        {
            _tdc.LockTarget(bestShip.Id, bestRange, bestBearing);
            _periscopeBearingDeg = bestBearing;
        }
    }

    private void ExecuteTubeAction(int tubeIdx)
    {
        if (tubeIdx < 0 || tubeIdx >= _tubeBank.TubeCount)
        {
            return;
        }

        TubeStatus status = _tubeBank.GetTubeStatus(tubeIdx);
        switch (status)
        {
            case TubeStatus.Empty:
                _tubeBank.LoadTube(tubeIdx, _selectedTorpedoType);
                break;

            case TubeStatus.LoadedDry:
                if (_tubeBank.FloodTube(tubeIdx))
                {
                    _audioMixer.PlayOneShot(NavalSfx.TorpedoFlood, 0.85f, 0f);
                }

                break;

            case TubeStatus.Ready:
                FireSingleTube(tubeIdx, gyroSpreadDeg: 0f);
                break;
        }
    }

    private void ExecuteFireSalvo()
    {
        int firedCount = 0;
        for (int i = 0; i < TorpedoTubeBank.BowTubeCount; i++)
        {
            if (_tubeBank.GetTubeStatus(i) == TubeStatus.Ready)
            {
                float spread = firedCount switch
                {
                    0 => 0f,
                    1 => -1.5f,
                    2 => 1.5f,
                    _ => -3.0f,
                };
                if (FireSingleTube(i, spread))
                {
                    firedCount++;
                }
            }
        }
    }

    private bool FireSingleTube(int tubeIdx, float gyroSpreadDeg)
    {
        int freeSlot = -1;
        for (int i = 0; i < MaxTorpedoes; i++)
        {
            if (!_torpedoes[i].IsActive)
            {
                freeSlot = i;
                break;
            }
        }

        if (freeSlot < 0)
        {
            return false;
        }

        TdcSolution sol = _tdc.CurrentSolution;
        if (!sol.IsReady)
        {
            // Allow manual straight-ahead / periscope-bearing snapshot launch if no TDC lock
            float manualGyro = NormalizeSignedAngle180(_periscopeBearingDeg - _submarine.HeadingDeg + gyroSpreadDeg);
            sol = new TdcSolution(IsReady: true, GyroAngleDeg: manualGyro, ConvergencePercent: 100f, InterceptTimeSeconds: 0f);
        }
        else if (MathF.Abs(gyroSpreadDeg) > 0.01f)
        {
            sol = sol with { GyroAngleDeg = sol.GyroAngleDeg + gyroSpreadDeg };
        }

        TorpedoEntity? launched = _tubeBank.FireTube(tubeIdx, _submarine, sol);
        if (!launched.HasValue)
        {
            return false;
        }

        _torpedoes[freeSlot] = launched.Value;
        _audioMixer.PlayOneShot(NavalSfx.TorpedoLaunch, 0.95f, 0f);
        return true;
    }

    private void ExecuteBlowDecoy()
    {
        DecoySlick? slick = _decoySystem.TryBlowDecoy(_submarine, _missionElapsedSeconds);
        if (!slick.HasValue)
        {
            return;
        }

        if (_decoyCount < MaxDecoys)
        {
            _decoys[_decoyCount++] = slick.Value;
        }
        else
        {
            for (int i = 1; i < MaxDecoys; i++)
            {
                _decoys[i - 1] = _decoys[i];
            }

            _decoys[MaxDecoys - 1] = slick.Value;
        }

        _audioMixer.PlayOneShot(NavalSfx.DecoyBlow, 0.90f, 0f);
    }

    private void ExecuteActivePing()
    {
        ReadOnlySpan<AcousticSource> activeSources = _acousticSources.AsSpan(0, _acousticSourceCount);
        _sonarEchoCount = _sonarSystem.TriggerActivePing(
            _submarine,
            activeSources,
            _missionElapsedSeconds,
            _sonarEchoes,
            out _);
        _lastPingSimTime = _missionElapsedSeconds;
        _audioMixer.PlayOneShot(NavalSfx.AsdicPing, 0.95f, 0f);
    }

    private void ExecuteFireDeckGun()
    {
        DeckGunShell? shell = _projectiles.TryFireDeckGun(_submarine, _deckGunBearingDeg, _deckGunElevationDeg);
        if (!shell.HasValue)
        {
            return;
        }

        _audioMixer.PlayOneShot(NavalSfx.DeckGun, 1.0f, 0f);
        _cameraRig.AddShockwave(0.28f);

        for (int i = 0; i < MaxDeckGunShells; i++)
        {
            if (!_activeDeckGunShells[i].Active)
            {
                _activeDeckGunShells[i] = new ActiveDeckGunShell
                {
                    Active = true,
                    Shell = shell.Value,
                    RemainingFlightSeconds = MathF.Max(0.25f, shell.Value.FlightTimeSeconds),
                };
                break;
            }
        }
    }

    // -------------------------------------------------------------------------
    // Visual, Camera, Post-Process & Audio Sync (Zero Allocations)
    // -------------------------------------------------------------------------

    private void SyncVisualsAndAudio(float rawDt)
    {
        // 1. Move control room with submarine world position & compass heading
        float subDepthMeters = _submarine.DepthFeet * AcousticEngine.FeetToMeters;
        _controlRoomTransform.Position = new StrideVec3(_submarine.Position.X, -subDepthMeters, -_submarine.Position.Y);
        _controlRoomTransform.Rotation = StrideQuat.RotationY(-_submarine.HeadingDeg * DegToRad);

        // Keep raised periscope mast-head lens cleanly 3.2 m above the waterline
        if (_submarine.PeriscopeRaised)
        {
            _controlRoom.PeriscopeMastAnchor.Position = new StrideVec3(0f, subDepthMeters + 3.2f, -0.35f);
        }

        // 2. Gather passive hydrophone readings & drive spatial naval audio mixer
        ReadOnlySpan<AcousticSource> activeSources = _acousticSources.AsSpan(0, _acousticSourceCount);
        _acousticReadingCount = _acousticEngine.GatherHydrophoneReadings(
            _submarine,
            activeSources,
            _hydrophoneBearingDeg,
            _acousticReadings);

        if (!_isPaused)
        {
            _audioMixer.UpdateAcoustics(_submarine, _acousticReadings.AsSpan(0, _acousticReadingCount), rawDt);
        }

        // 3. Update 4-station camera rig
        _cameraRig.SyncFromState(_submarine);
        float yawOffset = 0f;
        float pitchOffset = 0f;
        if (_submarine.CurrentStation == ControlStation.Periscope && _submarine.PeriscopeRaised)
        {
            yawOffset = -NormalizeSignedAngle180(_periscopeBearingDeg - _submarine.HeadingDeg) * DegToRad;
        }
        else if (_submarine.CurrentStation == ControlStation.DeckGun)
        {
            yawOffset = -NormalizeSignedAngle180(_deckGunBearingDeg - _submarine.HeadingDeg) * DegToRad;
            pitchOffset = Math.Clamp((_deckGunElevationDeg - 6f) * 0.5f * DegToRad, -0.15f, 0.45f);
        }

        _cameraRig.Update(rawDt, yawOffset, pitchOffset);

        // 4. Update control room brass gauges, crimson battle lighting & damage VFX pool
        _controlRoom.UpdateTelemetryAndLighting(_submarine, _world.ElapsedSeconds, _cameraRig.ShockwaveIntensity);
        _vfxPool.Update(rawDt, _submarine, _cameraTransform.Position);

        // 5. Update 3D surface ship visuals (listing, sinking, fire glow)
        for (int i = 0; i < _shipCount; i++)
        {
            Entity? visual = _shipVisuals[i];
            ShipEntity? ship = _ships[i];
            if (visual is not null && ship is not null)
            {
                _shipMeshProvider.UpdateShipVisual(visual, ship, _world.ElapsedSeconds);
            }
        }

        // 6. Update pooled 3D Steam torpedo wake ribbons on the ocean surface (zero allocations)
        if (_torpedoWakePool is not null)
        {
            TransformComponent[] wakeTransforms = _torpedoWakePool.Transforms;
            ModelComponent[] wakeModels = _torpedoWakePool.Models;
            int wakeCap = Math.Min(MaxTorpedoes, Math.Min(wakeTransforms.Length, wakeModels.Length));
            bool anyWakeActive = false;

            for (int i = 0; i < wakeCap; i++)
            {
                ref readonly TorpedoEntity torp = ref _torpedoes[i];
                if (torp.IsActive && torp.LeavesVisibleWake)
                {
                    float wakeLength = Math.Clamp(torp.DistanceTraveledMeters, 6f, 260f);
                    float headingRad = torp.HeadingDeg * DegToRad;
                    float sinH = MathF.Sin(headingRad);
                    float cosH = MathF.Cos(headingRad);

                    // Center ribbon half-length behind the torpedo nose along its travel vector
                    float centerX = torp.Position.X - sinH * (wakeLength * 0.5f);
                    float centerY = torp.Position.Y - cosH * (wakeLength * 0.5f);

                    wakeTransforms[i].Position = new StrideVec3(centerX, 0.08f, -centerY);
                    wakeTransforms[i].Rotation = StrideQuat.RotationY(-headingRad);
                    wakeTransforms[i].Scale = new StrideVec3(3.4f, 1f, wakeLength);
                    wakeModels[i].Enabled = true;
                    anyWakeActive = true;
                }
                else if (wakeModels[i].Enabled)
                {
                    wakeModels[i].Enabled = false;
                }
            }

            if (anyWakeActive && _torpedoWakePool.WakeParameters is not null)
            {
                OceanLightingPalette.ApplyWakeParameters(_torpedoWakePool.WakeParameters, _missionElapsedSeconds, wakeAge: 0.15f);
            }
        }

        // 7. Update post-processing effects & ocean shader parameters
        bool periscopeOpticsActive = _submarine.CurrentStation == ControlStation.Periscope && _submarine.PeriscopeRaised;
        bool underwaterFogActive = !_cameraRig.IsAboveWaterView &&
                                   (_submarine.DepthFeet > 0.1f || _cameraRig.ShockwaveIntensity > 0.01f ||
                                    _submarine.ActiveBurstPipes > 0 || _submarine.ActiveSparkingConduits > 0);
        _postProcessFlagsCallback?.Invoke(periscopeOpticsActive, underwaterFogActive);

        if (_periscopeEffect is not null)
        {
            _periscopeEffect.ZoomLevel = _cameraRig.PeriscopeZoomLevel;
            _periscopeEffect.UpdateFromState(_submarine, _world.Environment, _missionElapsedSeconds, _periscopeBearingDeg);
        }

        if (_underwaterFogEffect is not null)
        {
            bool battleStations = _submarine.DepthFeet > 0f && (_submarine.ActiveBurstPipes > 0 || _submarine.ActiveSparkingConduits > 0 || _cameraRig.ShockwaveIntensity > 0.1f);
            if (_cameraRig.IsAboveWaterView)
            {
                _underwaterFogEffect.DepthFeet = 0f;
                _underwaterFogEffect.ShockwaveIntensity = _cameraRig.ShockwaveIntensity;
                _underwaterFogEffect.RedBattleTint = 0f;
                _underwaterFogEffect.Time = _missionElapsedSeconds;
            }
            else
            {
                _underwaterFogEffect.UpdateFromState(_submarine, _missionElapsedSeconds, _cameraRig.ShockwaveIntensity, battleStations);
            }
        }

        if (_oceanParameters is not null)
        {
            OceanLightingPalette.ApplyOceanParameters(_oceanParameters, in _oceanLighting, _missionElapsedSeconds);
        }
    }

    // -------------------------------------------------------------------------
    // Mission Loading (Called only on Start / Mission Switch, never in Update)
    // -------------------------------------------------------------------------

    private void LoadMissionInternal(MissionDefinition def)
    {
        // Release previous 3D ship entities
        for (int i = 0; i < _shipCount; i++)
        {
            if (_shipVisuals[i] is not null)
            {
                _shipMeshProvider.ReleaseShipEntity(_shipVisuals[i]!);
                _shipVisuals[i] = null;
            }

            _ships[i] = null;
            _shipTrackCounts[i] = 0;
        }

        _shipCount = 0;
        _decoyCount = 0;
        _acousticSourceCount = 0;
        _acousticReadingCount = 0;
        _sonarEchoCount = 0;
        _lastPingSimTime = -999f;
        _emergencyRepairTimer = 0f;
        _alertBannerTimer = 0f;
        _trackSampleTimer = 0f;
        _missionElapsedSeconds = 0f;
        _missionOutcome = MissionOutcome.InProgress;
        _outcomeRecorded = false;

        if (_torpedoWakePool is not null)
        {
            for (int i = 0; i < _torpedoWakePool.Models.Length; i++)
            {
                _torpedoWakePool.Models[i].Enabled = false;
            }
        }

        for (int i = 0; i < MaxTorpedoes; i++)
        {
            _torpedoes[i] = default;
        }

        for (int i = 0; i < MaxDepthCharges; i++)
        {
            _pendingDepthCharges[i] = default;
        }

        for (int i = 0; i < MaxDeckGunShells; i++)
        {
            _activeDeckGunShells[i] = default;
        }

        _currentMission = def;

        // Copy environment state into SimWorld.Environment
        EnvironmentState env = def.CreateEnvironmentState();
        _world.Environment.TimeOfDay = env.TimeOfDay;
        _world.Environment.SeaState = env.SeaState;
        _world.Environment.VisibilityMeters = env.VisibilityMeters;
        _world.Environment.AmbientNoiseDb = env.AmbientNoiseDb;
        _world.Environment.ThermoclineDepthMeters = env.ThermoclineDepthMeters;
        _world.Clock.SetScale(1);
        _world.Clock.ResetAccumulator();

        _oceanLighting = OceanLightingPalette.FromEnvironment(_world.Environment);
        _audioMixer.SetEnvironment(_world.Environment);
        _audioMixer.StopAll();

        // Reset submarine state from mission start spec
        _submarine.SpeedKnots = 0f;
        _submarine.RudderDeg = 0f;
        _submarine.BatteryPercent = 100f;
        _submarine.AirPercent = 100f;
        _submarine.PipeRepairProgress = 0f;
        _submarine.ConduitRepairProgress = 0f;
        _submarine.DecoyChargesRemaining = 4;
        _submarine.IsCrashDiving = false;
        _submarine.TransientNoiseDb = 0f;
        def.SubmarineStart.ApplyTo(_submarine);

        // Preload 4 bow tubes as LoadedDry (2 Steam, 2 Electric) so player can flood & launch immediately
        _tubeBank = new TorpedoTubeBank(16);
        _tubeBank.LoadTube(0, TorpedoType.Steam);
        _tubeBank.LoadTube(1, TorpedoType.Steam);
        _tubeBank.LoadTube(2, TorpedoType.Electric);
        _tubeBank.LoadTube(3, TorpedoType.Electric);
        _tubeBank.Tick(TorpedoTubeBank.ReloadDurationSeconds);

        _tdc.ClearLock();
        _periscopeBearingDeg = _submarine.HeadingDeg;
        _hydrophoneBearingDeg = _submarine.HeadingDeg;
        _deckGunBearingDeg = _submarine.HeadingDeg;
        _deckGunElevationDeg = 8f;
        _periscopeHighZoom = false;
        _cameraRig.SetPeriscopeZoom(false);

        // Spawn mission ships & 3D procedural meshes
        ShipEntity[] spawned = def.SpawnShips();
        _shipCount = Math.Min(spawned.Length, MaxShips);
        for (int i = 0; i < _shipCount; i++)
        {
            _ships[i] = spawned[i];
            _shipVisuals[i] = _shipMeshProvider.CreateShipEntity(_game, spawned[i].Class, _rootScene);
            _shipMeshProvider.UpdateShipVisual(_shipVisuals[i]!, spawned[i], _world.ElapsedSeconds);
        }

        RecordShipTrackSamples();
    }

    // -------------------------------------------------------------------------
    // Zero-Allocation Snapshot Publishing for HUD & Tactical Plot
    // -------------------------------------------------------------------------

    private void PublishSnapshots()
    {
        float sunkTonnage = _shipCount > 0
            ? MissionOutcomeEvaluator.ComputeSunkTargetTonnage(_ships.AsSpan(0, _shipCount)!)
            : 0f;

        bool anyHunting = false;
        for (int i = 0; i < _shipCount; i++)
        {
            ShipEntity? s = _ships[i];
            if (s is not null && !s.IsSunk && !s.IsSinking &&
                (s.EscortAiState == DestroyerAiState.AttackRun || s.EscortAiState == DestroyerAiState.ActiveSearch || s.EscortAiState == DestroyerAiState.WakeAlert))
            {
                anyHunting = true;
                break;
            }
        }

        int unlockedMask = 0;
        for (int i = 0; i < _profile.UnlockedMissionIds.Count; i++)
        {
            int id = _profile.UnlockedMissionIds[i];
            if (id is >= 1 and <= 30)
            {
                unlockedMask |= 1 << id;
            }
        }

        int? lockedId = _tdc.LockedShipId;
        ShipEntity? lockedShip = lockedId.HasValue ? FindShipById(lockedId.Value) : null;
        float lockedRange = lockedShip is not null ? NumVec2.Distance(lockedShip.Position, _submarine.Position) : 0f;

        float elevRad = _deckGunElevationDeg * DegToRad;
        float estGunRange = (ProjectileSimulation.DeckGunEffectiveVelocityMps * ProjectileSimulation.DeckGunEffectiveVelocityMps * MathF.Sin(2f * elevRad)) / 9.81f;

        lock (_snapshotLock)
        {
            _hudSnapshot = new HudSnapshot
            {
                MissionId = _currentMission.Id,
                IsFreePlay = _currentMission.IsFreePlay,
                MissionTitle = _currentMission.Title,
                TargetTonnageRequired = _currentMission.TargetTonnageRequired,
                SunkTargetTonnage = sunkTonnage,
                EscapeRadiusMeters = _currentMission.EscapeRadiusMeters,
                ConvoyOrigin = _currentMission.ConvoyOrigin,
                Outcome = _missionOutcome,
                TimeOfDay = _world.Environment.TimeOfDay,

                SubPosition = _submarine.Position,
                SubHeadingDeg = _submarine.HeadingDeg,
                SubSpeedKnots = _submarine.SpeedKnots,
                DepthFeet = _submarine.DepthFeet,
                TargetDepthFeet = _submarine.TargetDepthFeet,
                RudderDeg = _submarine.RudderDeg,
                Telegraph = _submarine.Telegraph,
                CurrentStation = _submarine.CurrentStation,
                PeriscopeRaised = _submarine.PeriscopeRaised,
                IsCrashDiving = _submarine.IsCrashDiving,
                BatteryPercent = _submarine.BatteryPercent,
                AirPercent = _submarine.AirPercent,
                HullIntegrity = _submarine.HullIntegrity,
                ActiveBurstPipes = _submarine.ActiveBurstPipes,
                ActiveSparkingConduits = _submarine.ActiveSparkingConduits,
                DecoyChargesRemaining = _submarine.DecoyChargesRemaining,
                EmergencyRepairActive = _emergencyRepairTimer > 0f,

                PeriscopeBearingDeg = _periscopeBearingDeg,
                PeriscopeZoomLevel = _cameraRig.PeriscopeZoomLevel,
                HydrophoneBearingDeg = _hydrophoneBearingDeg,
                DeckGunBearingDeg = _deckGunBearingDeg,
                DeckGunElevationDeg = _deckGunElevationDeg,
                DeckGunEstimatedRangeMeters = estGunRange,

                HasTdcLock = lockedShip is not null,
                LockedShipId = lockedShip?.Id ?? 0,
                LockedShipClass = lockedShip?.Class ?? ShipClass.MerchantFreighter,
                LockedShipRangeMeters = lockedRange,
                TdcSolution = _tdc.CurrentSolution,
                SelectedTorpedoType = _selectedTorpedoType,
                TorpedoReserves = _tubeBank.ReservesRemaining,
                Tube0Status = _tubeBank.GetTubeStatus(0),
                Tube1Status = _tubeBank.GetTubeStatus(1),
                Tube2Status = _tubeBank.GetTubeStatus(2),
                Tube3Status = _tubeBank.GetTubeStatus(3),
                Tube0Type = _tubeBank.GetLoadedType(0) ?? _selectedTorpedoType,
                Tube1Type = _tubeBank.GetLoadedType(1) ?? _selectedTorpedoType,
                Tube2Type = _tubeBank.GetLoadedType(2) ?? _selectedTorpedoType,
                Tube3Type = _tubeBank.GetLoadedType(3) ?? _selectedTorpedoType,

                TimeCompressionScale = _world.Clock.Scale,
                LastAlertDropReason = _world.Clock.LastDropReason,
                AlertBannerTimer = _alertBannerTimer,

                HasLoudestContact = _acousticReadingCount > 0,
                LoudestBearingDeg = _acousticReadingCount > 0 ? _acousticReadings[0].BearingDeg : 0f,
                LoudestPerceivedDb = _acousticReadingCount > 0 ? _acousticReadings[0].PerceivedDb : 0f,
                LoudestBladeRateHz = _acousticReadingCount > 0 ? _acousticReadings[0].BladeRateHz : 0f,
                AnyDestroyerHunting = anyHunting,
                ElapsedSeconds = _missionElapsedSeconds,
                IsPaused = _isPaused,
                UnlockedMissionMask = unlockedMask,
                CareerTonnageSunk = _profile.TotalTonnageSunk,
                MissionsCompleted = _profile.MissionsCompleted,
            };

            // Tactical contacts
            _tacticalContactCount = 0;
            bool canSeeSurface = _submarine.PeriscopeRaised || !_submarine.IsSubmerged;
            float visRange = _world.Environment.VisibilityMeters;

            for (int i = 0; i < _shipCount; i++)
            {
                ShipEntity? ship = _ships[i];
                if (ship is null)
                {
                    continue;
                }

                NumVec2 delta = ship.Position - _submarine.Position;
                float dist = delta.Length();
                float bearing = dist > 1e-3f ? NormalizeAngle360(MathF.Atan2(delta.X, delta.Y) * RadToDeg) : 0f;
                bool spotted = canSeeSurface && dist <= visRange;

                float perceivedDb = 0f;
                for (int r = 0; r < _acousticReadingCount; r++)
                {
                    if (_acousticReadings[r].SourceId == ship.Id)
                    {
                        perceivedDb = _acousticReadings[r].PerceivedDb;
                        break;
                    }
                }

                // Uncertainty cone narrows with stronger hydrophone SNR or visual contact
                float uncertaintyHalfAngle = spotted
                    ? 2.5f
                    : Math.Clamp(18f - (perceivedDb - 20f) * 0.22f, 5f, 22f);

                int baseTrack = i * TrackSamplesPerShip;
                int tCount = _shipTrackCounts[i];

                _tacticalContacts[_tacticalContactCount++] = new TacticalContact
                {
                    Id = ship.Id,
                    Class = ship.Class,
                    Position = ship.Position,
                    HeadingDeg = ship.HeadingDeg,
                    SpeedKnots = ship.SpeedKnots,
                    IsSinking = ship.IsSinking,
                    IsSunk = ship.IsSunk,
                    IsBurning = ship.IsBurning,
                    AiState = ship.EscortAiState,
                    VisuallySpotted = spotted,
                    BearingDeg = bearing,
                    PerceivedDb = perceivedDb,
                    UncertaintyHalfAngleDeg = uncertaintyHalfAngle,
                    TrackPointCount = tCount,
                    Track0 = tCount > 0 ? _shipTrackHistory[baseTrack] : default,
                    Track1 = tCount > 1 ? _shipTrackHistory[baseTrack + 1] : default,
                    Track2 = tCount > 2 ? _shipTrackHistory[baseTrack + 2] : default,
                    Track3 = tCount > 3 ? _shipTrackHistory[baseTrack + 3] : default,
                };
            }

            // Active torpedoes
            _tacticalTorpedoCount = 0;
            for (int i = 0; i < MaxTorpedoes; i++)
            {
                if (_torpedoes[i].IsActive)
                {
                    _tacticalTorpedoes[_tacticalTorpedoCount++] = new TacticalTorpedo
                    {
                        Type = _torpedoes[i].Type,
                        Position = _torpedoes[i].Position,
                        HeadingDeg = _torpedoes[i].HeadingDeg,
                        LeavesVisibleWake = _torpedoes[i].LeavesVisibleWake,
                    };
                }
            }

            // Active decoys
            _tacticalDecoyCount = 0;
            for (int i = 0; i < _decoyCount; i++)
            {
                DecoySlick d = _decoys[i];
                float age = _missionElapsedSeconds - d.CreatedAtSimTime;
                float rem = d.DurationSeconds > 0f ? Math.Clamp(1f - age / d.DurationSeconds, 0f, 1f) : 0f;
                _tacticalDecoys[_tacticalDecoyCount++] = new TacticalDecoy
                {
                    Position = d.Position,
                    RemainingFraction = rem,
                };
            }

            // Recent active sonar echoes (visible for 14 seconds after ping)
            _tacticalEchoCount = 0;
            float pingAge = _missionElapsedSeconds - _lastPingSimTime;
            if (pingAge >= 0f && pingAge <= 14f)
            {
                for (int i = 0; i < _sonarEchoCount; i++)
                {
                    SonarEcho echo = _sonarEchoes[i];
                    float rad = echo.BearingDeg * DegToRad;
                    var pos = _submarine.Position + new NumVec2(MathF.Sin(rad) * echo.RangeMeters, MathF.Cos(rad) * echo.RangeMeters);
                    _tacticalEchoes[_tacticalEchoCount++] = new TacticalSonarEcho
                    {
                        Position = pos,
                        RangeMeters = echo.RangeMeters,
                        AgeSeconds = pingAge,
                    };
                }
            }
        }
    }

    // -------------------------------------------------------------------------
    // Helpers (Zero Allocations)
    // -------------------------------------------------------------------------

    private void RecordShipTrackSamples()
    {
        for (int i = 0; i < _shipCount; i++)
        {
            ShipEntity? ship = _ships[i];
            if (ship is null || ship.IsSunk)
            {
                continue;
            }

            int baseIdx = i * TrackSamplesPerShip;
            int count = _shipTrackCounts[i];
            if (count < TrackSamplesPerShip)
            {
                _shipTrackHistory[baseIdx + count] = ship.Position;
                _shipTrackCounts[i] = count + 1;
            }
            else
            {
                for (int k = 1; k < TrackSamplesPerShip; k++)
                {
                    _shipTrackHistory[baseIdx + k - 1] = _shipTrackHistory[baseIdx + k];
                }

                _shipTrackHistory[baseIdx + TrackSamplesPerShip - 1] = ship.Position;
            }
        }
    }

    private void PruneExpiredDecoys()
    {
        int write = 0;
        float now = _missionElapsedSeconds;
        for (int i = 0; i < _decoyCount; i++)
        {
            if (_decoys[i].IsActive(now))
            {
                _decoys[write++] = _decoys[i];
            }
        }

        _decoyCount = write;
    }

    private void TriggerTimeDrop(AlertDropReason reason)
    {
        if (_world.Clock.Scale > 1)
        {
            _alertBannerTimer = 4.0f;
        }

        _world.Clock.TriggerAutoDrop(reason);
    }

    private ShipEntity? FindShipById(int id)
    {
        for (int i = 0; i < _shipCount; i++)
        {
            ShipEntity? s = _ships[i];
            if (s is not null && s.Id == id)
            {
                return s;
            }
        }

        return null;
    }

    private float ComputeStereoPan(NumVec2 worldPos)
    {
        NumVec2 delta = worldPos - _submarine.Position;
        if (delta.LengthSquared() < 1f)
        {
            return 0f;
        }

        float bearing = NormalizeAngle360(MathF.Atan2(delta.X, delta.Y) * RadToDeg);
        float relRad = NormalizeSignedAngle180(bearing - _submarine.HeadingDeg) * DegToRad;
        return Math.Clamp(MathF.Sin(relRad), -1f, 1f);
    }

    private static float NormalizeAngle360(float deg)
    {
        float w = deg % 360f;
        return w < 0f ? w + 360f : w;
    }

    private static float NormalizeSignedAngle180(float deg)
    {
        float w = (deg + 180f) % 360f;
        if (w < 0f)
        {
            w += 360f;
        }

        return w - 180f;
    }
}
