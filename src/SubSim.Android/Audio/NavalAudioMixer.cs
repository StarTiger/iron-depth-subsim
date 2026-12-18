using Android.Content.Res;
using Android.Media;
using SubSim.Core.Acoustics;
using SubSim.Core.Submarine;
using SubSim.Core.World;

namespace SubSim.Android.Audio;

/// <summary>
/// Platform-agnostic, zero-allocation audio playback backend consumed by <see cref="NavalAudioMixer"/>.
/// Integer sound handles are loaded once during <see cref="NavalAudioMixer.Initialize(IAudioEngine)"/> so per-frame
/// updates never allocate managed memory.
/// </summary>
public interface IAudioEngine
{
    /// <summary>
    /// Attempts to load a packaged <c>.wav</c> asset by relative path (e.g. <c>Audio/asdic_ping.wav</c>)
    /// and returns a valid handle (&gt; 0) on success, or &lt;= 0 if missing/corrupt.
    /// </summary>
    int LoadAsset(NavalSfx sfx, string assetPath);

    /// <summary>
    /// Loads a raw RIFF/WAVE PCM byte buffer (typically from <see cref="ProceduralWavFallback.GenerateWav"/>)
    /// and returns a valid handle (&gt; 0) on success.
    /// </summary>
    int LoadWavBytes(NavalSfx sfx, byte[] wavBytes);

    /// <summary>
    /// Fires a non-looping one-shot sound with stereo pan in [-1, +1] and playback rate in [0.5, 2.0].
    /// Strictly zero heap allocations.
    /// </summary>
    void PlayOneShot(int soundHandle, float volume, float pan, float rate = 1.0f);

    /// <summary>
    /// Starts, updates, or stops a continuous looping sound channel for <paramref name="sfx"/>.
    /// When <paramref name="volume"/> &lt;= 0.001f, the loop is paused/stopped.
    /// Strictly zero heap allocations.
    /// </summary>
    void UpdateLoop(NavalSfx sfx, int soundHandle, float volume, float pan, float rate = 1.0f);

    /// <summary>Stops all active looping channels (e.g. on pause/mission exit).</summary>
    void StopAllLoops();
}

/// <summary>
/// Headless no-op <see cref="IAudioEngine"/> implementation suitable for tests or muted fallback.
/// </summary>
public sealed class NullAudioEngine : IAudioEngine
{
    public int LoadAsset(NavalSfx sfx, string assetPath) => (int)sfx + 1;

    public int LoadWavBytes(NavalSfx sfx, byte[] wavBytes) => (int)sfx + 1;

    public void PlayOneShot(int soundHandle, float volume, float pan, float rate = 1.0f)
    {
    }

    public void UpdateLoop(NavalSfx sfx, int soundHandle, float volume, float pan, float rate = 1.0f)
    {
    }

    public void StopAllLoops()
    {
    }
}

/// <summary>
/// Native Android <see cref="SoundPool"/> implementation of <see cref="IAudioEngine"/>.
/// Loads packaged <c>Assets/Audio/*.wav</c> files via <see cref="AssetManager"/> with automatic
/// validation and fallback to temp-backed procedural WAVs, then performs all per-frame playback
/// and loop modulation with zero GC allocations.
/// </summary>
public sealed class AndroidSoundPoolAudioEngine : IAudioEngine, IDisposable
{
    private const int MaxStreams = 16;

    private readonly SoundPool _soundPool;
    private readonly AssetManager? _assets;
    private readonly string _cacheDir;
    private readonly int[] _loopStreamIds = new int[ProceduralWavFallback.SfxCount];
    private readonly float[] _loopLastLeft = new float[ProceduralWavFallback.SfxCount];
    private readonly float[] _loopLastRight = new float[ProceduralWavFallback.SfxCount];
    private readonly float[] _loopLastRate = new float[ProceduralWavFallback.SfxCount];
    private bool _disposed;

    public AndroidSoundPoolAudioEngine(AssetManager? assets, string cacheDir)
    {
        _assets = assets;
        _cacheDir = string.IsNullOrWhiteSpace(cacheDir) ? Path.GetTempPath() : cacheDir;

        var attributes = new AudioAttributes.Builder()
            .SetUsage(AudioUsageKind.Game)!
            .SetContentType(AudioContentType.Sonification)!
            .Build()!;

        _soundPool = new SoundPool.Builder()
            .SetMaxStreams(MaxStreams)!
            .SetAudioAttributes(attributes)!
            .Build()!;
    }

    public int LoadAsset(NavalSfx sfx, string assetPath)
    {
        if (_disposed || _assets is null || string.IsNullOrEmpty(assetPath))
        {
            return 0;
        }

        try
        {
            // Validate RIFF/WAVE 16-bit PCM header before handing off to SoundPool
            using (System.IO.Stream checkStream = _assets.Open(assetPath))
            {
                Span<byte> header = stackalloc byte[128];
                int read = checkStream.Read(header);
                if (read < 44 ||
                    header[0] != (byte)'R' || header[1] != (byte)'I' ||
                    header[2] != (byte)'F' || header[3] != (byte)'F' ||
                    header[8] != (byte)'W' || header[9] != (byte)'A' ||
                    header[10] != (byte)'V' || header[11] != (byte)'E')
                {
                    return 0;
                }

                // If standard canonical fmt chunk starts at offset 12, verify uncompressed 16-bit PCM
                if (header[12] == (byte)'f' && header[13] == (byte)'m' &&
                    header[14] == (byte)'t' && header[15] == (byte)' ')
                {
                    ushort audioFormat = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(20, 2));
                    ushort bitsPerSample = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(34, 2));
                    if (audioFormat != 1 || bitsPerSample != 16)
                    {
                        return 0;
                    }
                }
            }

            using AssetFileDescriptor afd = _assets.OpenFd(assetPath);
            return _soundPool.Load(afd, priority: 1);
        }
        catch
        {
            return 0;
        }
    }

    public int LoadWavBytes(NavalSfx sfx, byte[] wavBytes)
    {
        if (_disposed || wavBytes is null || wavBytes.Length < 44)
        {
            return 0;
        }

        try
        {
            Directory.CreateDirectory(_cacheDir);
            string tempPath = Path.Combine(_cacheDir, ProceduralWavFallback.GetAssetFileName(sfx));
            File.WriteAllBytes(tempPath, wavBytes);
            return _soundPool.Load(tempPath, priority: 1);
        }
        catch
        {
            return 0;
        }
    }

    public void PlayOneShot(int soundHandle, float volume, float pan, float rate = 1.0f)
    {
        if (_disposed || soundHandle <= 0 || volume <= 0.001f)
        {
            return;
        }

        ComputeStereoVolumes(volume, pan, out float left, out float right);
        float clampedRate = Math.Clamp(rate, 0.5f, 2.0f);
        _soundPool.Play(soundHandle, left, right, priority: 1, loop: 0, rate: clampedRate);
    }

    public void UpdateLoop(NavalSfx sfx, int soundHandle, float volume, float pan, float rate = 1.0f)
    {
        if (_disposed || soundHandle <= 0)
        {
            return;
        }

        int idx = (int)sfx;
        if ((uint)idx >= (uint)_loopStreamIds.Length)
        {
            return;
        }

        int streamId = _loopStreamIds[idx];
        if (volume <= 0.001f)
        {
            if (streamId > 0)
            {
                _soundPool.Stop(streamId);
                _loopStreamIds[idx] = 0;
            }

            return;
        }

        ComputeStereoVolumes(volume, pan, out float left, out float right);
        float clampedRate = Math.Clamp(rate, 0.5f, 2.0f);

        if (streamId <= 0)
        {
            _loopStreamIds[idx] = _soundPool.Play(soundHandle, left, right, priority: 2, loop: -1, rate: clampedRate);
            _loopLastLeft[idx] = left;
            _loopLastRight[idx] = right;
            _loopLastRate[idx] = clampedRate;
        }
        else
        {
            if (MathF.Abs(left - _loopLastLeft[idx]) >= 0.005f || MathF.Abs(right - _loopLastRight[idx]) >= 0.005f)
            {
                _soundPool.SetVolume(streamId, left, right);
                _loopLastLeft[idx] = left;
                _loopLastRight[idx] = right;
            }

            if (MathF.Abs(clampedRate - _loopLastRate[idx]) >= 0.005f)
            {
                _soundPool.SetRate(streamId, clampedRate);
                _loopLastRate[idx] = clampedRate;
            }
        }
    }

    public void StopAllLoops()
    {
        if (_disposed)
        {
            return;
        }

        for (int i = 0; i < _loopStreamIds.Length; i++)
        {
            int streamId = _loopStreamIds[i];
            if (streamId > 0)
            {
                _soundPool.Stop(streamId);
                _loopStreamIds[i] = 0;
                _loopLastLeft[i] = 0f;
                _loopLastRight[i] = 0f;
                _loopLastRate[i] = 0f;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        StopAllLoops();
        _disposed = true;
        _soundPool.Release();
        _soundPool.Dispose();
    }

    private static void ComputeStereoVolumes(float volume, float pan, out float left, out float right)
    {
        float v = Math.Clamp(volume, 0f, 1f);
        float p = Math.Clamp(pan, -1f, 1f);
        // Constant-power stereo pan law
        float angle = (p + 1f) * (MathF.PI * 0.25f);
        left = v * MathF.Cos(angle);
        right = v * MathF.Sin(angle);
    }
}

/// <summary>
/// 3D spatial naval acoustic mixer for Iron Depth.
/// Handles:
/// - Speed-of-sound delayed depth-charge acoustics (splash -> sinking wait -> muffled distant thud vs. close hull-shaking blast)
/// - Overhead destroyer screw volume/resonance curve &amp; directional hydrophone stereo panning
/// - Hydrostatic pressure &amp; blast-shock scaled hull creaks
/// - Continuous cabin damage loops (pressurized pipe spray &amp; arcing electrical conduits)
/// - Seamless fallback to <see cref="ProceduralWavFallback"/> when any <c>.wav</c> asset is missing or corrupt
/// All per-frame methods (<see cref="UpdateAcoustics"/>, <see cref="ScheduleDepthChargeSound"/>, <see cref="PlayOneShot"/>)
/// are strictly zero-allocation.
/// </summary>
public sealed class NavalAudioMixer
{
    public const int DelayedQueueCapacity = 32;
    public const float CloseBlastThresholdMeters = 75f;
    public const float DestroyerBladeRateThresholdHz = 6.0f;

    private const float DegToRad = MathF.PI / 180f;
    private const float SmoothingRate = 7.5f;

    private struct DelayedSoundEvent
    {
        public bool Active;
        public float RemainingSeconds;
        public NavalSfx Sfx;
        public float Volume;
        public float Pan;
        public float Rate;
        public float BlastShockBoost;
    }

    private readonly int[] _soundHandles = new int[ProceduralWavFallback.SfxCount];
    private readonly DelayedSoundEvent[] _delayedQueue = new DelayedSoundEvent[DelayedQueueCapacity];
    private readonly AcousticEngine _acousticEngine = new();

    private IAudioEngine? _audio;
    private float _ambientNoiseDb = 55f;
    private float _recentBlastShock;
    private float _hullCreakTimer = 2.5f;
    private bool _wasCrashDiving;

    private float _smoothedDestroyerVol;
    private float _smoothedDestroyerPan;
    private float _smoothedDestroyerRate = 1.0f;

    private float _smoothedMerchantVol;
    private float _smoothedMerchantPan;
    private float _smoothedMerchantRate = 1.0f;

    private float _smoothedPipeVol;
    private float _smoothedSparkVol;

    private uint _rngState = 0x6D2B79F5u;

    public bool IsInitialized => _audio is not null;

    public int LoadedCueCount { get; private set; }

    public int FallbackCueCount { get; private set; }

    public int PendingDelayedCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < DelayedQueueCapacity; i++)
            {
                if (_delayedQueue[i].Active)
                {
                    count++;
                }
            }

            return count;
        }
    }

    /// <summary>
    /// Initializes the mixer and loads all 14 naval sound cues from packaged assets,
    /// falling back automatically to <see cref="ProceduralWavFallback"/> if any file is missing or corrupt.
    /// </summary>
    public void Initialize(IAudioEngine audio)
    {
        Initialize(audio, assetLoader: null);
    }

    /// <summary>
    /// Initializes the mixer with an optional custom raw-byte asset loader (useful for tests or custom VFS).
    /// </summary>
    public void Initialize(IAudioEngine audio, Func<string, byte[]?>? assetLoader)
    {
        ArgumentNullException.ThrowIfNull(audio);

        _audio = audio;
        LoadedCueCount = 0;
        FallbackCueCount = 0;

        ClearDelayedQueue();
        ResetSmoothedState();

        for (int i = 0; i < ProceduralWavFallback.SfxCount; i++)
        {
            NavalSfx sfx = (NavalSfx)i;
            string assetPath = ProceduralWavFallback.GetAndroidAssetPath(sfx);
            int handle = 0;

            if (assetLoader is not null)
            {
                try
                {
                    byte[]? raw = assetLoader(assetPath);
                    if (raw is not null &&
                        ProceduralWavFallback.TryValidateWavPcm(raw, out _, out _, out _, out _, out _))
                    {
                        handle = audio.LoadWavBytes(sfx, raw);
                    }
                }
                catch
                {
                    handle = 0;
                }
            }
            else
            {
                try
                {
                    handle = audio.LoadAsset(sfx, assetPath);
                }
                catch
                {
                    handle = 0;
                }
            }

            if (handle <= 0)
            {
                byte[] fallbackWav = ProceduralWavFallback.GenerateWav(sfx);
                try
                {
                    handle = audio.LoadWavBytes(sfx, fallbackWav);
                }
                catch
                {
                    handle = 0;
                }

                FallbackCueCount++;
            }

            _soundHandles[i] = handle;
            if (handle > 0)
            {
                LoadedCueCount++;
            }
        }
    }

    /// <summary>
    /// Updates ambient ocean noise floor from <see cref="EnvironmentState"/> (zero allocations).
    /// </summary>
    public void SetEnvironment(EnvironmentState? environment)
    {
        if (environment is null)
        {
            return;
        }

        if (float.IsFinite(environment.AmbientNoiseDb))
        {
            _ambientNoiseDb = Math.Clamp(environment.AmbientNoiseDb, 20f, 95f);
        }
    }

    /// <summary>
    /// Reacts to a <see cref="DamageEvent"/> by boosting hull stress creaks and triggering
    /// an immediate metallic hull groan when cabin damage occurs (zero allocations).
    /// </summary>
    public void OnDamageEvent(in DamageEvent damageEvent)
    {
        float shock = float.IsFinite(damageEvent.ShockwaveIntensity)
            ? Math.Clamp(damageEvent.ShockwaveIntensity, 0f, 1f)
            : 0f;

        if (shock > _recentBlastShock)
        {
            _recentBlastShock = shock;
        }

        if (damageEvent.CausedCabinDamage)
        {
            PlayOneShot(NavalSfx.HullCreak, Math.Clamp(0.55f + shock * 0.45f, 0f, 1f), NextSignedUnit() * 0.35f);
            _hullCreakTimer = 1.6f;
        }
    }

    /// <summary>
    /// Advances delayed depth-charge events, updates directional hydrophone screw loops with overhead
    /// destroyer resonance, triggers depth-scaled hull creaks, and modulates pipe-spray / spark loops.
    /// Strictly zero heap allocations.
    /// </summary>
    public void UpdateAcoustics(SubmarineState sub, ReadOnlySpan<AcousticReading> readings, float dt)
    {
        if (_audio is null || sub is null || !float.IsFinite(dt) || dt <= 0f)
        {
            return;
        }

        float clampedDt = MathF.Min(dt, 0.25f);
        float alpha = 1f - MathF.Exp(-SmoothingRate * clampedDt);

        // 1. Advance fixed-capacity delayed sound queue (depth-charge splashes & detonations)
        for (int i = 0; i < DelayedQueueCapacity; i++)
        {
            ref DelayedSoundEvent evt = ref _delayedQueue[i];
            if (!evt.Active)
            {
                continue;
            }

            evt.RemainingSeconds -= clampedDt;
            if (evt.RemainingSeconds <= 0f)
            {
                evt.Active = false;
                if (evt.BlastShockBoost > _recentBlastShock)
                {
                    _recentBlastShock = evt.BlastShockBoost;
                }

                PlayOneShotInternal(evt.Sfx, evt.Volume, evt.Pan, evt.Rate);
            }
        }

        // Decay recent blast shock smoothly
        if (_recentBlastShock > 0f)
        {
            _recentBlastShock *= MathF.Exp(-0.45f * clampedDt);
            if (_recentBlastShock < 0.005f)
            {
                _recentBlastShock = 0f;
            }
        }

        // 2. Crash-dive klaxon rising-edge trigger
        if (sub.IsCrashDiving && !_wasCrashDiving)
        {
            PlayOneShot(NavalSfx.DiveKlaxon, 0.92f, 0f);
        }

        _wasCrashDiving = sub.IsCrashDiving;

        // 3. Evaluate hydrophone readings for destroyer & merchant screw loops + overhead resonance curve
        float subHeading = float.IsFinite(sub.HeadingDeg) ? sub.HeadingDeg : 0f;
        bool hasDestroyer = false;
        AcousticReading loudestDestroyer = default;
        bool hasMerchant = false;
        AcousticReading loudestMerchant = default;

        for (int i = 0; i < readings.Length; i++)
        {
            AcousticReading r = readings[i];
            if (!float.IsFinite(r.PerceivedDb) || r.PerceivedDb <= 0f)
            {
                continue;
            }

            bool isDestroyer = float.IsFinite(r.BladeRateHz) && r.BladeRateHz >= DestroyerBladeRateThresholdHz;
            if (isDestroyer)
            {
                if (!hasDestroyer || r.PerceivedDb > loudestDestroyer.PerceivedDb)
                {
                    loudestDestroyer = r;
                    hasDestroyer = true;
                }
            }
            else
            {
                if (!hasMerchant || r.PerceivedDb > loudestMerchant.PerceivedDb)
                {
                    loudestMerchant = r;
                    hasMerchant = true;
                }
            }
        }

        // Destroyer screw loop (overhead volume & resonance curve + directional panning)
        float targetDestVol = 0f;
        float targetDestPan = _smoothedDestroyerPan;
        float targetDestRate = 1.0f;
        if (hasDestroyer)
        {
            float overhead = float.IsFinite(loudestDestroyer.OverheadFactor)
                ? Math.Clamp(loudestDestroyer.OverheadFactor, 0f, 1f)
                : 0f;

            float snrDb = loudestDestroyer.PerceivedDb - (_ambientNoiseDb - 28f);
            float baseVol = Math.Clamp(snrDb / 52f, 0f, 1f);
            // Overhead hull resonance curve: dramatic surge as twin screws pass directly over the sub
            float overheadCurve = 1f + 0.55f * MathF.Pow(overhead, 0.75f);
            targetDestVol = Math.Clamp(baseVol * overheadCurve, 0f, 1f);

            targetDestPan = ComputeDirectionalPan(loudestDestroyer.BearingDeg, subHeading, overhead);
            float bladeHz = float.IsFinite(loudestDestroyer.BladeRateHz) ? loudestDestroyer.BladeRateHz : 11.5f;
            targetDestRate = Math.Clamp((bladeHz / 11.5f) * (1f + 0.08f * overhead), 0.65f, 1.45f);
        }

        _smoothedDestroyerVol += (targetDestVol - _smoothedDestroyerVol) * alpha;
        _smoothedDestroyerPan += (targetDestPan - _smoothedDestroyerPan) * alpha;
        _smoothedDestroyerRate += (targetDestRate - _smoothedDestroyerRate) * alpha;
        _audio.UpdateLoop(
            NavalSfx.ScrewDestroyer,
            _soundHandles[(int)NavalSfx.ScrewDestroyer],
            _smoothedDestroyerVol,
            _smoothedDestroyerPan,
            _smoothedDestroyerRate);

        // Merchant screw loop
        float targetMerchVol = 0f;
        float targetMerchPan = _smoothedMerchantPan;
        float targetMerchRate = 1.0f;
        if (hasMerchant)
        {
            float overhead = float.IsFinite(loudestMerchant.OverheadFactor)
                ? Math.Clamp(loudestMerchant.OverheadFactor, 0f, 1f)
                : 0f;

            float snrDb = loudestMerchant.PerceivedDb - (_ambientNoiseDb - 28f);
            float baseVol = Math.Clamp(snrDb / 56f, 0f, 0.85f);
            float overheadCurve = 1f + 0.35f * MathF.Pow(overhead, 0.8f);
            targetMerchVol = Math.Clamp(baseVol * overheadCurve, 0f, 0.92f);

            targetMerchPan = ComputeDirectionalPan(loudestMerchant.BearingDeg, subHeading, overhead);
            float bladeHz = float.IsFinite(loudestMerchant.BladeRateHz) ? loudestMerchant.BladeRateHz : 2.5f;
            targetMerchRate = Math.Clamp(bladeHz / 2.5f, 0.65f, 1.40f);
        }

        _smoothedMerchantVol += (targetMerchVol - _smoothedMerchantVol) * alpha;
        _smoothedMerchantPan += (targetMerchPan - _smoothedMerchantPan) * alpha;
        _smoothedMerchantRate += (targetMerchRate - _smoothedMerchantRate) * alpha;
        _audio.UpdateLoop(
            NavalSfx.ScrewMerchant,
            _soundHandles[(int)NavalSfx.ScrewMerchant],
            _smoothedMerchantVol,
            _smoothedMerchantPan,
            _smoothedMerchantRate);

        // 4. Pressure-scaled hull creaks (depth > 200 ft, hull damage, and recent blast shock)
        float creakIntensity = _acousticEngine.ComputeHullCreakIntensity(sub, _recentBlastShock);
        if (creakIntensity > 0.05f)
        {
            _hullCreakTimer -= clampedDt;
            if (_hullCreakTimer <= 0f)
            {
                float vol = Math.Clamp(0.18f + creakIntensity * 0.78f, 0f, 1f);
                float pan = NextSignedUnit() * 0.45f;
                float pitch = 0.88f + NextUnit() * 0.24f;
                PlayOneShotInternal(NavalSfx.HullCreak, vol, pan, pitch);

                float baseInterval = Math.Clamp(6.5f - creakIntensity * 4.8f, 1.35f, 6.5f);
                _hullCreakTimer = baseInterval * (0.78f + NextUnit() * 0.44f);
            }
        }
        else
        {
            _hullCreakTimer = MathF.Min(_hullCreakTimer, 1.2f);
        }

        // 5. Continuous cabin damage loops: pressurized pipe spray & arcing electrical conduits
        float targetPipeVol = sub.ActiveBurstPipes > 0
            ? Math.Clamp(0.32f + 0.24f * sub.ActiveBurstPipes, 0f, 0.95f)
            : 0f;
        _smoothedPipeVol += (targetPipeVol - _smoothedPipeVol) * alpha;
        _audio.UpdateLoop(
            NavalSfx.PipeSpray,
            _soundHandles[(int)NavalSfx.PipeSpray],
            _smoothedPipeVol,
            pan: -0.18f,
            rate: 1.0f);

        float targetSparkVol = sub.ActiveSparkingConduits > 0
            ? Math.Clamp(0.28f + 0.24f * sub.ActiveSparkingConduits, 0f, 0.92f)
            : 0f;
        _smoothedSparkVol += (targetSparkVol - _smoothedSparkVol) * alpha;
        _audio.UpdateLoop(
            NavalSfx.ElectricSpark,
            _soundHandles[(int)NavalSfx.ElectricSpark],
            _smoothedSparkVol,
            pan: 0.22f,
            rate: 1.0f);
    }

    /// <summary>
    /// Schedules a physically delayed depth-charge acoustic sequence:
    /// 1) Surface splash arriving after underwater speed-of-sound propagation (<c>distance / 1500 m/s</c>).
    /// 2) Sinking wait (<paramref name="delaySeconds"/>) + propagation delay, then either a close
    ///    hull-shaking detonation (<c>&lt;= 75 m</c>) or muffled distant thud (<c>&gt; 75 m</c>).
    /// Strictly zero heap allocations (uses fixed 32-slot ring buffer).
    /// </summary>
    public void ScheduleDepthChargeSound(float distanceMeters, float delaySeconds)
    {
        float safeDist = float.IsFinite(distanceMeters) ? MathF.Max(0f, distanceMeters) : 100f;
        float safeSinkDelay = float.IsFinite(delaySeconds) ? MathF.Max(0f, delaySeconds) : 0f;
        float propDelay = _acousticEngine.ComputeSpeedOfSoundDelaySeconds(safeDist);
        float pan = NextSignedUnit() * Math.Clamp(safeDist / 250f, 0.08f, 0.75f);

        // Stage 1: Depth-charge drum hitting the ocean surface
        float splashVol = Math.Clamp(0.68f / (1f + safeDist / 180f), 0.08f, 0.68f);
        EnqueueDelayed(
            sfx: NavalSfx.DcSplash,
            delaySeconds: propDelay,
            volume: splashVol,
            pan: pan,
            rate: 0.94f + NextUnit() * 0.12f,
            blastShockBoost: 0f);

        // Stage 2: Underwater detonation after sinking wait + speed-of-sound travel
        float totalBlastDelay = safeSinkDelay + propDelay;
        if (safeDist <= CloseBlastThresholdMeters)
        {
            float closeVol = Math.Clamp(1.0f - (safeDist / 110f) * 0.35f, 0.55f, 1.0f);
            float shockBoost = Math.Clamp(1.0f - (safeDist / 100f), 0.35f, 1.0f);
            EnqueueDelayed(
                sfx: NavalSfx.DcBlastClose,
                delaySeconds: totalBlastDelay,
                volume: closeVol,
                pan: pan * 0.45f,
                rate: 0.95f + NextUnit() * 0.10f,
                blastShockBoost: shockBoost);
        }
        else
        {
            float distantVol = Math.Clamp(0.82f / (1f + (safeDist - CloseBlastThresholdMeters) / 140f), 0.10f, 0.82f);
            float shockBoost = Math.Clamp(0.25f * (1f - (safeDist - CloseBlastThresholdMeters) / 250f), 0f, 0.25f);
            EnqueueDelayed(
                sfx: NavalSfx.DcBlastDistant,
                delaySeconds: totalBlastDelay,
                volume: distantVol,
                pan: pan,
                rate: 0.90f + NextUnit() * 0.14f,
                blastShockBoost: shockBoost);
        }
    }

    /// <summary>
    /// Plays a one-shot naval sound effect immediately with clamped volume [0..1] and stereo pan [-1..+1].
    /// Strictly zero heap allocations.
    /// </summary>
    public void PlayOneShot(NavalSfx sfx, float volume, float pan)
    {
        PlayOneShotInternal(sfx, volume, pan, rate: 1.0f);
    }

    /// <summary>Stops all active loops and clears pending delayed events (e.g. on mission end).</summary>
    public void StopAll()
    {
        ClearDelayedQueue();
        ResetSmoothedState();
        _audio?.StopAllLoops();
    }

    private void PlayOneShotInternal(NavalSfx sfx, float volume, float pan, float rate)
    {
        if (_audio is null)
        {
            return;
        }

        int idx = (int)sfx;
        if ((uint)idx >= (uint)_soundHandles.Length)
        {
            return;
        }

        int handle = _soundHandles[idx];
        if (handle <= 0)
        {
            return;
        }

        float safeVol = float.IsFinite(volume) ? Math.Clamp(volume, 0f, 1f) : 0f;
        float safePan = float.IsFinite(pan) ? Math.Clamp(pan, -1f, 1f) : 0f;
        float safeRate = float.IsFinite(rate) ? Math.Clamp(rate, 0.5f, 2.0f) : 1.0f;

        if (safeVol > 0.001f)
        {
            _audio.PlayOneShot(handle, safeVol, safePan, safeRate);
        }
    }

    private void EnqueueDelayed(
        NavalSfx sfx,
        float delaySeconds,
        float volume,
        float pan,
        float rate,
        float blastShockBoost)
    {
        int targetIndex = -1;
        int fallbackIndex = 0;
        float lowestPriority = float.MaxValue;

        for (int i = 0; i < DelayedQueueCapacity; i++)
        {
            if (!_delayedQueue[i].Active)
            {
                targetIndex = i;
                break;
            }

            // Prefer evicting quietest/most-distant event if queue is saturated
            float priority = _delayedQueue[i].Volume + _delayedQueue[i].BlastShockBoost;
            if (priority < lowestPriority)
            {
                lowestPriority = priority;
                fallbackIndex = i;
            }
        }

        if (targetIndex < 0)
        {
            targetIndex = fallbackIndex;
        }

        _delayedQueue[targetIndex] = new DelayedSoundEvent
        {
            Active = true,
            RemainingSeconds = MathF.Max(0f, delaySeconds),
            Sfx = sfx,
            Volume = Math.Clamp(volume, 0f, 1f),
            Pan = Math.Clamp(pan, -1f, 1f),
            Rate = Math.Clamp(rate, 0.5f, 2.0f),
            BlastShockBoost = Math.Clamp(blastShockBoost, 0f, 1f),
        };
    }

    private void ClearDelayedQueue()
    {
        for (int i = 0; i < DelayedQueueCapacity; i++)
        {
            _delayedQueue[i].Active = false;
        }
    }

    private void ResetSmoothedState()
    {
        _recentBlastShock = 0f;
        _hullCreakTimer = 2.5f;
        _wasCrashDiving = false;
        _smoothedDestroyerVol = 0f;
        _smoothedDestroyerPan = 0f;
        _smoothedDestroyerRate = 1.0f;
        _smoothedMerchantVol = 0f;
        _smoothedMerchantPan = 0f;
        _smoothedMerchantRate = 1.0f;
        _smoothedPipeVol = 0f;
        _smoothedSparkVol = 0f;
    }

    private static float ComputeDirectionalPan(float bearingDeg, float subHeadingDeg, float overheadFactor)
    {
        float b = float.IsFinite(bearingDeg) ? bearingDeg : 0f;
        float rel = NormalizeSigned180(b - subHeadingDeg);
        // Starboard (+90 deg) -> +1.0, Port (-90 deg) -> -1.0; collapses toward center when directly overhead
        float rawPan = MathF.Sin(rel * DegToRad);
        return Math.Clamp(rawPan * (1f - overheadFactor * 0.85f), -1f, 1f);
    }

    private static float NormalizeSigned180(float angleDeg)
    {
        float normalized = (angleDeg + 180f) % 360f;
        if (normalized < 0f)
        {
            normalized += 360f;
        }

        return normalized - 180f;
    }

    private float NextUnit()
    {
        uint x = _rngState;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rngState = x;
        return (x & 0x00FFFFFFu) / 16777215.0f;
    }

    private float NextSignedUnit() => NextUnit() * 2f - 1f;
}
