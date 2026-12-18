using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Graphics.GeometricPrimitives;
using Stride.Rendering;
using Stride.Rendering.Colors;
using Stride.Rendering.Lights;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using Stride.Rendering.ProceduralModels;
using SubSim.Core.Submarine;

namespace SubSim.Android.Rendering;

/// <summary>
/// Strictly zero-allocation pooled damage VFX system containing:
/// - 64 pressurized water-spray billboard quad particles
/// - 64 electrical-spark billboard quad particles + intermittent blue-white arc-flash <see cref="LightComponent"/>
/// - 16 surface water-plume geyser emitters (for depth-charge, torpedo, and naval shell splashes)
/// All entities, transforms, and value-type state arrays are pre-allocated at construction time.
/// </summary>
public sealed class CabinDamageVfxPool
{
    public const int WaterSprayCapacity = 64;
    public const int SparkCapacity = 64;
    public const int SurfacePlumeCapacity = 16;

    private const float GravityMps2 = 9.81f;
    private const float ArcFlashDecayRate = 18.0f;

    private struct ParticleSlot
    {
        public bool Active;
        public float Age;
        public float MaxAge;
        public Vector3 Position;
        public Vector3 Velocity;
        public float BaseScale;
        public TransformComponent Transform;
        public ModelComponent Model;
    }

    private struct PlumeSlot
    {
        public bool Active;
        public float Age;
        public float MaxAge;
        public Vector3 BasePosition;
        public float MaxHeight;
        public float BaseRadius;
        public TransformComponent Transform;
        public ModelComponent Model;
    }

    private readonly ParticleSlot[] _waterSprayPool = new ParticleSlot[WaterSprayCapacity];
    private readonly ParticleSlot[] _sparkPool = new ParticleSlot[SparkCapacity];
    private readonly PlumeSlot[] _plumePool = new PlumeSlot[SurfacePlumeCapacity];

    private readonly ControlRoomRig _controlRoom;
    private readonly LightComponent _arcFlashLight;
    private readonly TransformComponent _arcFlashTransform;

    private int _waterCursor;
    private int _sparkCursor;
    private int _plumeCursor;
    private int _pipeAnchorCursor;
    private int _conduitAnchorCursor;

    private float _waterEmitAccumulator;
    private float _sparkEmitAccumulator;
    private float _arcFlashIntensity;
    private uint _rngState = 0x9E3779B9u;

    public CabinDamageVfxPool(Game game, Scene rootScene, ControlRoomRig controlRoom)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(rootScene);
        ArgumentNullException.ThrowIfNull(controlRoom);

        _controlRoom = controlRoom;
        GraphicsDevice device = game.GraphicsDevice;
        IServiceRegistry services = game.Services;

        // Shared procedural billboard/column materials & unit meshes.
        Material waterMat = CreateVfxMaterial(
            device,
            diffuse: new Color4(0.72f, 0.88f, 0.96f, 1f),
            emissive: new Color4(0.28f, 0.42f, 0.52f, 1f),
            emissiveIntensity: 0.65f);
        Material sparkMat = CreateVfxMaterial(
            device,
            diffuse: new Color4(0.75f, 0.92f, 1.0f, 1f),
            emissive: new Color4(0.72f, 0.90f, 1.0f, 1f),
            emissiveIntensity: 3.5f);
        Material plumeMat = CreateVfxMaterial(
            device,
            diffuse: new Color4(0.84f, 0.92f, 0.96f, 1f),
            emissive: new Color4(0.18f, 0.25f, 0.30f, 1f),
            emissiveIntensity: 0.45f);

        Model quadWaterModel = CreateUnitModel(services, new PlaneProceduralModel { Size = Vector2.One, Normal = NormalDirection.UpZ }, waterMat);
        Model quadSparkModel = CreateUnitModel(services, new PlaneProceduralModel { Size = Vector2.One, Normal = NormalDirection.UpZ }, sparkMat);
        Model plumeColumnModel = CreateUnitModel(services, new CylinderProceduralModel { Radius = 0.5f, Height = 1.0f, Tessellation = 10 }, plumeMat);

        var cabinVfxRoot = new Entity("CabinDamageVfxRoot");
        var surfacePlumeRoot = new Entity("SurfacePlumeVfxRoot");

        // Pre-allocate 64 water-spray billboard particles (parented to controlRoom.Root, disabled until spawned).
        for (int i = 0; i < WaterSprayCapacity; i++)
        {
            var e = new Entity($"WaterSpray_{i}");
            e.Transform.Scale = Vector3.Zero;
            var modelComp = new ModelComponent(quadWaterModel) { Enabled = false };
            e.Add(modelComp);
            cabinVfxRoot.AddChild(e);

            _waterSprayPool[i] = new ParticleSlot
            {
                Active = false,
                Transform = e.Transform,
                Model = modelComp,
            };
        }

        // Pre-allocate 64 electrical-spark billboard particles (parented to controlRoom.Root, disabled until spawned).
        for (int i = 0; i < SparkCapacity; i++)
        {
            var e = new Entity($"ElectricSpark_{i}");
            e.Transform.Scale = Vector3.Zero;
            var modelComp = new ModelComponent(quadSparkModel) { Enabled = false };
            e.Add(modelComp);
            cabinVfxRoot.AddChild(e);

            _sparkPool[i] = new ParticleSlot
            {
                Active = false,
                Transform = e.Transform,
                Model = modelComp,
            };
        }

        // Pre-allocate 16 surface water-plume geyser emitters (world space under rootScene, disabled until spawned).
        for (int i = 0; i < SurfacePlumeCapacity; i++)
        {
            var e = new Entity($"SurfacePlume_{i}");
            e.Transform.Scale = Vector3.Zero;
            var modelComp = new ModelComponent(plumeColumnModel) { Enabled = false };
            e.Add(modelComp);
            surfacePlumeRoot.AddChild(e);

            _plumePool[i] = new PlumeSlot
            {
                Active = false,
                Transform = e.Transform,
                Model = modelComp,
            };
        }

        // Intermittent blue-white electrical arc-flash point light (local to controlRoom.Root).
        var arcLightEntity = new Entity("ElectricalArcFlashLight");
        _arcFlashLight = new LightComponent
        {
            Type = new LightPoint
            {
                Radius = 5.5f,
                Color = new ColorRgbProvider(new Color3(0.58f, 0.84f, 1.0f)),
            },
            Intensity = 0f,
        };
        arcLightEntity.Add(_arcFlashLight);
        cabinVfxRoot.AddChild(arcLightEntity);
        _arcFlashTransform = arcLightEntity.Transform;

        controlRoom.Root.AddChild(cabinVfxRoot);
        surfacePlumeRoot.Scene = rootScene;
    }

    public int ActiveWaterSprayCount { get; private set; }

    public int ActiveSparkCount { get; private set; }

    public int ActivePlumeCount { get; private set; }

    public LightComponent ArcFlashLight => _arcFlashLight;

    /// <summary>
    /// Reacts immediately to a <see cref="DamageEvent"/> by bursting water sprays and electrical sparks
    /// from the control room's pipe and conduit anchors. Strictly zero heap allocations.
    /// </summary>
    public void TriggerDamageEvent(in DamageEvent damageEvent)
    {
        if (damageEvent.NewBurstPipes > 0 && _controlRoom.PipeBurstAnchors.Length > 0)
        {
            int anchorLen = _controlRoom.PipeBurstAnchors.Length;
            int pipeCount = Math.Min(damageEvent.NewBurstPipes, anchorLen);
            for (int i = 0; i < pipeCount; i++)
            {
                int anchorIdx = _pipeAnchorCursor;
                _pipeAnchorCursor = (_pipeAnchorCursor + 1) % anchorLen;
                TransformComponent anchor = _controlRoom.PipeBurstAnchors[anchorIdx];
                Vector3 sprayDir = new(anchor.Position.X < 0f ? 0.55f : -0.55f, -0.75f, 0.15f);
                SpawnWaterSpray(anchor.Position, sprayDir, count: 10);
            }
        }

        if ((damageEvent.NewSparkingConduits > 0 || damageEvent.ShockwaveIntensity >= 0.45f) &&
            _controlRoom.ConduitSparkAnchors.Length > 0)
        {
            int anchorLen = _controlRoom.ConduitSparkAnchors.Length;
            int conduitCount = Math.Clamp(Math.Max(1, damageEvent.NewSparkingConduits), 1, anchorLen);
            for (int i = 0; i < conduitCount; i++)
            {
                int anchorIdx = _conduitAnchorCursor;
                _conduitAnchorCursor = (_conduitAnchorCursor + 1) % anchorLen;
                TransformComponent anchor = _controlRoom.ConduitSparkAnchors[anchorIdx];
                SpawnElectricalSparks(anchor.Position, count: 12);
            }
        }
    }

    /// <summary>
    /// Spawns up to <paramref name="count"/> pressurized water-spray particles from the pre-allocated pool.
    /// Zero heap allocations.
    /// </summary>
    public void SpawnWaterSpray(Vector3 origin, Vector3 direction, int count = 6)
    {
        Vector3 baseDir = direction.LengthSquared() > 1e-5f ? Vector3.Normalize(direction) : new Vector3(0f, -1f, 0f);
        int clampedCount = Math.Clamp(count, 1, WaterSprayCapacity);

        for (int n = 0; n < clampedCount; n++)
        {
            int idx = _waterCursor;
            _waterCursor = (_waterCursor + 1) % WaterSprayCapacity;

            ref ParticleSlot slot = ref _waterSprayPool[idx];
            slot.Active = true;
            slot.Age = 0f;
            slot.MaxAge = 0.45f + NextUnit() * 0.40f;
            slot.Position = origin;
            slot.BaseScale = 0.08f + NextUnit() * 0.08f;

            float speed = 2.8f + NextUnit() * 2.4f;
            Vector3 jitter = new(NextSignedUnit() * 0.42f, NextSignedUnit() * 0.30f, NextSignedUnit() * 0.42f);
            slot.Velocity = (baseDir + jitter) * speed;

            slot.Transform.Position = origin;
            slot.Transform.Scale = new Vector3(slot.BaseScale);
            slot.Model.Enabled = true;
        }
    }

    /// <summary>
    /// Spawns up to <paramref name="count"/> electrical-spark particles and triggers a blue-white arc-flash
    /// pulse at <paramref name="origin"/>. Zero heap allocations.
    /// </summary>
    public void SpawnElectricalSparks(Vector3 origin, int count = 8)
    {
        int clampedCount = Math.Clamp(count, 1, SparkCapacity);
        float inwardX = origin.X < 0f ? 0.65f : -0.65f;

        for (int n = 0; n < clampedCount; n++)
        {
            int idx = _sparkCursor;
            _sparkCursor = (_sparkCursor + 1) % SparkCapacity;

            ref ParticleSlot slot = ref _sparkPool[idx];
            slot.Active = true;
            slot.Age = 0f;
            slot.MaxAge = 0.22f + NextUnit() * 0.32f;
            slot.Position = origin;
            slot.BaseScale = 0.045f + NextUnit() * 0.04f;

            float speed = 2.4f + NextUnit() * 3.8f;
            slot.Velocity = new Vector3(
                (inwardX + NextSignedUnit() * 0.55f) * speed,
                (0.35f + NextSignedUnit() * 0.75f) * speed,
                NextSignedUnit() * 0.75f * speed);

            slot.Transform.Position = origin;
            slot.Transform.Scale = new Vector3(slot.BaseScale);
            slot.Model.Enabled = true;
        }

        // Trigger intermittent blue-white electrical arc-flash light at the conduit box.
        _arcFlashTransform.Position = origin;
        _arcFlashIntensity = 5.5f + NextUnit() * 3.5f;
        _arcFlashLight.Intensity = _arcFlashIntensity;
    }

    /// <summary>
    /// Activates one of the 16 pre-allocated surface water-plume emitters at <paramref name="worldPosition"/>
    /// (for depth-charge explosions, torpedo hits, or naval shell splashes). Zero heap allocations.
    /// </summary>
    public void SpawnSurfacePlume(Vector3 worldPosition, float scale = 1.0f)
    {
        float safeScale = float.IsFinite(scale) ? Math.Clamp(scale, 0.25f, 4.0f) : 1.0f;
        int idx = _plumeCursor;
        _plumeCursor = (_plumeCursor + 1) % SurfacePlumeCapacity;

        ref PlumeSlot slot = ref _plumePool[idx];
        slot.Active = true;
        slot.Age = 0f;
        slot.MaxAge = 2.2f + NextUnit() * 1.1f;
        slot.BasePosition = new Vector3(worldPosition.X, 0f, worldPosition.Z);
        slot.MaxHeight = (14.0f + NextUnit() * 8.0f) * safeScale;
        slot.BaseRadius = (2.6f + NextUnit() * 1.4f) * safeScale;

        slot.Transform.Position = slot.BasePosition;
        slot.Transform.Scale = new Vector3(slot.BaseRadius, 0.5f, slot.BaseRadius);
        slot.Model.Enabled = true;
    }

    /// <summary>
    /// Advances all pooled particles, continuous cabin damage emitters, surface water plumes,
    /// and the blue-white arc-flash light. Strictly zero heap allocations.
    /// </summary>
    public void Update(float dt, SubmarineState? submarineState = null, Vector3 cameraWorldPosition = default)
    {
        if (!float.IsFinite(dt) || dt <= 0f)
        {
            return;
        }

        float clampedDt = MathF.Min(dt, 0.1f);

        // Continuous emission driven by active cabin hazards in SubmarineState.
        if (submarineState is not null)
        {
            if (submarineState.ActiveBurstPipes > 0 && _controlRoom.PipeBurstAnchors.Length > 0)
            {
                _waterEmitAccumulator += clampedDt * Math.Min(submarineState.ActiveBurstPipes, 4) * 28f;
                while (_waterEmitAccumulator >= 1f)
                {
                    _waterEmitAccumulator -= 1f;
                    int anchorIdx = NextIndex(Math.Min(submarineState.ActiveBurstPipes, _controlRoom.PipeBurstAnchors.Length));
                    TransformComponent anchor = _controlRoom.PipeBurstAnchors[anchorIdx];
                    Vector3 dir = new(anchor.Position.X < 0f ? 0.48f : -0.48f, -0.82f, NextSignedUnit() * 0.25f);
                    SpawnWaterSpray(anchor.Position, dir, count: 1);
                }
            }
            else
            {
                _waterEmitAccumulator = 0f;
            }

            if (submarineState.ActiveSparkingConduits > 0 && _controlRoom.ConduitSparkAnchors.Length > 0)
            {
                _sparkEmitAccumulator += clampedDt * Math.Min(submarineState.ActiveSparkingConduits, 4) * 2.6f;
                if (_sparkEmitAccumulator >= 1f)
                {
                    _sparkEmitAccumulator = 0f;
                    int anchorIdx = NextIndex(Math.Min(submarineState.ActiveSparkingConduits, _controlRoom.ConduitSparkAnchors.Length));
                    TransformComponent anchor = _controlRoom.ConduitSparkAnchors[anchorIdx];
                    SpawnElectricalSparks(anchor.Position, count: 6);
                }
            }
            else
            {
                _sparkEmitAccumulator = 0f;
            }
        }

        // Integrate water-spray pool.
        int activeWater = 0;
        for (int i = 0; i < WaterSprayCapacity; i++)
        {
            ref ParticleSlot slot = ref _waterSprayPool[i];
            if (!slot.Active)
            {
                continue;
            }

            slot.Age += clampedDt;
            if (slot.Age >= slot.MaxAge)
            {
                slot.Active = false;
                slot.Transform.Scale = Vector3.Zero;
                slot.Model.Enabled = false;
                continue;
            }

            slot.Velocity.Y -= GravityMps2 * 0.72f * clampedDt;
            slot.Position += slot.Velocity * clampedDt;

            float lifeNorm = slot.Age / slot.MaxAge;
            float scale = slot.BaseScale * (0.65f + lifeNorm * 1.15f) * (1f - lifeNorm * 0.75f);

            slot.Transform.Position = slot.Position;
            slot.Transform.Scale = new Vector3(scale);
            FaceCamera(slot.Transform, slot.Position, cameraWorldPosition);
            activeWater++;
        }

        ActiveWaterSprayCount = activeWater;

        // Integrate electrical-spark pool.
        int activeSparks = 0;
        for (int i = 0; i < SparkCapacity; i++)
        {
            ref ParticleSlot slot = ref _sparkPool[i];
            if (!slot.Active)
            {
                continue;
            }

            slot.Age += clampedDt;
            if (slot.Age >= slot.MaxAge)
            {
                slot.Active = false;
                slot.Transform.Scale = Vector3.Zero;
                slot.Model.Enabled = false;
                continue;
            }

            slot.Velocity.Y -= GravityMps2 * 1.15f * clampedDt;
            slot.Position += slot.Velocity * clampedDt;

            float lifeNorm = slot.Age / slot.MaxAge;
            float scale = slot.BaseScale * (1f - lifeNorm);

            slot.Transform.Position = slot.Position;
            slot.Transform.Scale = new Vector3(scale * 0.7f, scale * 2.2f, scale);
            FaceCamera(slot.Transform, slot.Position, cameraWorldPosition);
            activeSparks++;
        }

        ActiveSparkCount = activeSparks;

        // Integrate 16 surface water-plume geyser emitters (fast rise, slower collapse).
        int activePlumes = 0;
        for (int i = 0; i < SurfacePlumeCapacity; i++)
        {
            ref PlumeSlot slot = ref _plumePool[i];
            if (!slot.Active)
            {
                continue;
            }

            slot.Age += clampedDt;
            if (slot.Age >= slot.MaxAge)
            {
                slot.Active = false;
                slot.Transform.Scale = Vector3.Zero;
                slot.Model.Enabled = false;
                continue;
            }

            float t = slot.Age / slot.MaxAge;
            // Asymmetric arc: rapid upward geyser peaking near t = 0.30, collapsing smoothly to t = 1.0.
            float heightCurve = t < 0.30f
                ? MathF.Sin((t / 0.30f) * MathUtil.PiOverTwo)
                : MathF.Cos(((t - 0.30f) / 0.70f) * MathUtil.PiOverTwo);
            float height = MathF.Max(0.1f, slot.MaxHeight * heightCurve);
            float radius = slot.BaseRadius * (0.75f + 0.65f * t) * (1f - t * 0.45f);

            slot.Transform.Position = new Vector3(slot.BasePosition.X, height * 0.5f, slot.BasePosition.Z);
            slot.Transform.Scale = new Vector3(radius, height, radius);
            activePlumes++;
        }

        ActivePlumeCount = activePlumes;

        // Decay intermittent blue-white arc-flash light intensity.
        if (_arcFlashIntensity > 0f)
        {
            _arcFlashIntensity = MathF.Max(0f, _arcFlashIntensity - ArcFlashDecayRate * clampedDt);
            _arcFlashLight.Intensity = _arcFlashIntensity;
        }
    }

    private static void FaceCamera(TransformComponent transform, Vector3 particlePos, Vector3 cameraPos)
    {
        Vector3 toCam = cameraPos - particlePos;
        if (toCam.LengthSquared() < 1e-5f)
        {
            return;
        }

        float yaw = MathF.Atan2(toCam.X, toCam.Z);
        transform.Rotation = Quaternion.RotationY(yaw);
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

    private float NextSignedUnit() => NextUnit() * 2.0f - 1.0f;

    private int NextIndex(int exclusiveMax)
    {
        if (exclusiveMax <= 1)
        {
            return 0;
        }

        return (int)(NextUnit() * exclusiveMax) % exclusiveMax;
    }

    private static Model CreateUnitModel(IServiceRegistry services, PrimitiveProceduralModelBase generator, Material material)
    {
        var model = new Model();
        generator.Generate(services, model);
        model.Materials.Add(material);
        return model;
    }

    private static Material CreateVfxMaterial(GraphicsDevice device, Color4 diffuse, Color4 emissive, float emissiveIntensity)
    {
        var attributes = new MaterialAttributes
        {
            Diffuse = new MaterialDiffuseMapFeature(new ComputeColor(diffuse)),
            DiffuseModel = new MaterialDiffuseLambertModelFeature(),
            Emissive = new MaterialEmissiveMapFeature(new ComputeColor(emissive))
            {
                Intensity = new ComputeFloat(emissiveIntensity),
            },
        };

        return Material.New(device, new MaterialDescriptor { Attributes = attributes });
    }
}
