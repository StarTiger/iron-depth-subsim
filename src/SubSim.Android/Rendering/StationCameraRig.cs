using Stride.Core.Mathematics;
using Stride.Engine;
using SubSim.Core.Submarine;

namespace SubSim.Android.Rendering;

/// <summary>
/// Zero-allocation 4-station camera rig (<see cref="ControlStation.Helm"/>, <see cref="ControlStation.Periscope"/>,
/// <see cref="ControlStation.Hydrophone"/>, <see cref="ControlStation.DeckGun"/>) with smooth damped transitions,
/// periscope optical zoom FOV control (1.5x wide vs 6.0x attack), and damped-spring depth-charge shockwave shake.
/// </summary>
public sealed class StationCameraRig
{
    public const float WidePeriscopeZoom = 1.5f;
    public const float AttackPeriscopeZoom = 6.0f;

    private const float CabinFovDeg = 60.0f;
    private const float DeckGunFovDeg = 54.0f;
    private const float PeriscopeBaseFovDeg = 63.0f; // 1.5x -> 42 deg, 6.0x -> 10.5 deg

    private const float PositionDampingSpeed = 9.5f;
    private const float RotationDampingSpeed = 11.0f;
    private const float FovDampingSpeed = 10.0f;

    // Damped spring constants for depth-charge shockwave camera jolt.
    private const float ShockSpringStiffness = 195.0f;
    private const float ShockSpringDamping = 14.5f;
    private const float ShockEnvelopeDecayRate = 1.85f;
    private const float MaxSpringSubstepSeconds = 0.02f;

    private readonly CameraComponent _camera;
    private readonly TransformComponent _cameraTransform;
    private readonly ControlRoomRig _controlRoom;

    private ControlStation _targetStation = ControlStation.Helm;
    private Vector3 _smoothedPosition;
    private Quaternion _smoothedRotation;
    private float _smoothedFovDeg = CabinFovDeg;
    private bool _initialized;
    private bool _wasAboveWaterView;

    // Damped-spring shockwave state (value types only -> zero allocations).
    private Vector3 _shakeOffset;
    private Vector3 _shakeVelocity;
    private float _shakeRollRad;
    private float _shakeRollVelocity;
    private float _shockwaveEnvelope;
    private uint _impulseSeed = 0x517CC1B7u;

    public StationCameraRig(CameraComponent camera, ControlRoomRig controlRoom)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(controlRoom);

        _camera = camera;
        _cameraTransform = camera.Entity.Transform;
        _controlRoom = controlRoom;

        TransformComponent initialAnchor = _controlRoom.GetStationAnchor(_targetStation);
        _smoothedPosition = initialAnchor.Position;
        _smoothedRotation = initialAnchor.Rotation;
        _smoothedFovDeg = CabinFovDeg;
        _camera.VerticalFieldOfView = _smoothedFovDeg;
    }

    public ControlStation TargetStation => _targetStation;

    /// <summary>True when the submarine's periscope is extended above the waterline.</summary>
    public bool PeriscopeRaised { get; set; }

    /// <summary>Active periscope magnification factor (1.5x wide or 6.0x attack zoom).</summary>
    public float PeriscopeZoomLevel { get; set; } = WidePeriscopeZoom;

    /// <summary>Current normalized shockwave intensity [0..1] for post-process and cabin light coupling.</summary>
    public float ShockwaveIntensity => _shockwaveEnvelope;

    /// <summary>
    /// True when the active station views above the waterline (<see cref="ControlStation.DeckGun"/> or
    /// <see cref="ControlStation.Periscope"/> with <see cref="PeriscopeRaised"/>), allowing
    /// <see cref="UnderwaterFogEffect"/> to be zeroed out.
    /// </summary>
    public bool IsAboveWaterView =>
        _targetStation == ControlStation.DeckGun ||
        (_targetStation == ControlStation.Periscope && PeriscopeRaised);

    public void SetTargetStation(ControlStation station)
    {
        _targetStation = station;
    }

    public void SetPeriscopeZoom(bool highZoom)
    {
        PeriscopeZoomLevel = highZoom ? AttackPeriscopeZoom : WidePeriscopeZoom;
    }

    /// <summary>
    /// Synchronizes station and periscope mast state from <see cref="SubmarineState"/> with zero allocations.
    /// </summary>
    public void SyncFromState(SubmarineState state)
    {
        _targetStation = state.CurrentStation;
        PeriscopeRaised = state.PeriscopeRaised;
    }

    /// <summary>
    /// Injects a depth-charge shockwave impulse into the damped camera shake spring. Zero allocations.
    /// </summary>
    public void AddShockwave(float intensity)
    {
        if (!float.IsFinite(intensity) || intensity <= 0f)
        {
            return;
        }

        float clamped = Math.Clamp(intensity, 0f, 1.5f);
        _shockwaveEnvelope = Math.Clamp(MathF.Max(_shockwaveEnvelope, clamped), 0f, 1f);

        // Deterministic xorshift pseudo-random directional impulse (zero allocations).
        float rx = NextSignedUnit();
        float ry = NextSignedUnit();
        float rz = NextSignedUnit();
        float rRoll = NextSignedUnit();

        _shakeVelocity.X += rx * clamped * 2.15f;
        _shakeVelocity.Y += (MathF.Abs(ry) * 0.6f + 0.4f) * (ry >= 0f ? 1f : -1f) * clamped * 2.40f;
        _shakeVelocity.Z += rz * clamped * 1.45f;
        _shakeRollVelocity += rRoll * clamped * 1.85f;
    }

    /// <summary>
    /// Advances damped station transitions, optical zoom FOV, and depth-charge spring shake.
    /// Strictly zero heap allocations.
    /// </summary>
    public void Update(float dt, float yawOffset, float pitchOffset)
    {
        if (!float.IsFinite(dt) || dt <= 0f)
        {
            return;
        }

        float clampedDt = MathF.Min(dt, 0.1f);
        float safeYaw = float.IsFinite(yawOffset) ? yawOffset : 0f;
        float safePitch = float.IsFinite(pitchOffset) ? pitchOffset : 0f;

        TransformComponent anchor = _controlRoom.GetStationAnchor(_targetStation, PeriscopeRaised);
        Vector3 targetPos = anchor.Position;

        // Clamp pitch offset per station to prevent gimbal inversion.
        float minPitch = _targetStation == ControlStation.Periscope ? -0.25f : -0.55f;
        float maxPitch = _targetStation == ControlStation.DeckGun ? 0.65f : 0.45f;
        float clampedPitch = Math.Clamp(safePitch, minPitch, maxPitch);

        Quaternion lookOffset = Quaternion.RotationYawPitchRoll(safeYaw, clampedPitch, 0f);
        Quaternion targetRot = Quaternion.Multiply(anchor.Rotation, lookOffset);
        targetRot.Normalize();

        float targetFov = _targetStation switch
        {
            ControlStation.Periscope when PeriscopeRaised => PeriscopeBaseFovDeg / Math.Clamp(PeriscopeZoomLevel, WidePeriscopeZoom, AttackPeriscopeZoom),
            ControlStation.DeckGun => DeckGunFovDeg,
            _ => CabinFovDeg,
        };

        bool isAboveWater = IsAboveWaterView;
        if (!_initialized || isAboveWater != _wasAboveWaterView)
        {
            // Snap cleanly when crossing between interior cabin and exterior mast/bridge views so the camera never clips through the hull.
            _smoothedPosition = targetPos;
            _smoothedRotation = targetRot;
            _smoothedFovDeg = targetFov;
            _initialized = true;
            _wasAboveWaterView = isAboveWater;
        }
        else
        {
            float posAlpha = 1f - MathF.Exp(-PositionDampingSpeed * clampedDt);
            float rotAlpha = 1f - MathF.Exp(-RotationDampingSpeed * clampedDt);
            float fovAlpha = 1f - MathF.Exp(-FovDampingSpeed * clampedDt);

            Vector3.Lerp(ref _smoothedPosition, ref targetPos, posAlpha, out _smoothedPosition);
            Quaternion.Slerp(ref _smoothedRotation, ref targetRot, rotAlpha, out _smoothedRotation);
            _smoothedFovDeg += (targetFov - _smoothedFovDeg) * fovAlpha;
        }

        // Integrate damped harmonic spring for depth-charge camera jolt.
        StepShockwaveSpring(clampedDt);

        Quaternion rollJolt = Quaternion.RotationZ(_shakeRollRad);
        _cameraTransform.Position = _smoothedPosition + _shakeOffset;
        _cameraTransform.Rotation = Quaternion.Multiply(_smoothedRotation, rollJolt);
        _camera.VerticalFieldOfView = _smoothedFovDeg;
    }

    private void StepShockwaveSpring(float dt)
    {
        float remaining = dt;
        while (remaining > 0f)
        {
            float step = MathF.Min(remaining, MaxSpringSubstepSeconds);
            remaining -= step;

            if (_shockwaveEnvelope > 0f)
            {
                _shockwaveEnvelope = MathF.Max(0f, _shockwaveEnvelope - ShockEnvelopeDecayRate * step);
            }

            Vector3 accel = (-ShockSpringStiffness * _shakeOffset) - (ShockSpringDamping * _shakeVelocity);
            _shakeVelocity += accel * step;
            _shakeOffset += _shakeVelocity * step;

            float rollAccel = (-ShockSpringStiffness * _shakeRollRad) - (ShockSpringDamping * _shakeRollVelocity);
            _shakeRollVelocity += rollAccel * step;
            _shakeRollRad += _shakeRollVelocity * step;
        }

        // Snap tiny residuals to zero when settled.
        if (_shockwaveEnvelope <= 0.0001f &&
            _shakeOffset.LengthSquared() < 1e-7f &&
            _shakeVelocity.LengthSquared() < 1e-7f &&
            MathF.Abs(_shakeRollRad) < 1e-5f)
        {
            _shakeOffset = Vector3.Zero;
            _shakeVelocity = Vector3.Zero;
            _shakeRollRad = 0f;
            _shakeRollVelocity = 0f;
        }
    }

    private float NextSignedUnit()
    {
        uint x = _impulseSeed;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _impulseSeed = x;
        return ((x & 0x00FFFFFFu) / 8388607.5f) - 1.0f;
    }
}
