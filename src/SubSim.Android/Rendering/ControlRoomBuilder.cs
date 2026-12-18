using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Colors;
using Stride.Rendering.Lights;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using Stride.Rendering.ProceduralModels;
using SubSim.Core.Submarine;

namespace SubSim.Android.Rendering;

/// <summary>
/// Runtime handles for the 3D submarine control room, including camera station anchors,
/// animated brass instrument needles, damage VFX emitter anchors, and crimson battle lights.
/// </summary>
public sealed class ControlRoomRig
{
    public ControlRoomRig(
        Entity root,
        TransformComponent helmAnchor,
        TransformComponent periscopeAnchor,
        TransformComponent periscopeMastAnchor,
        TransformComponent hydrophoneAnchor,
        TransformComponent deckGunAnchor,
        TransformComponent[] pipeBurstAnchors,
        TransformComponent[] conduitSparkAnchors,
        TransformComponent depthNeedle,
        TransformComponent rudderNeedle,
        TransformComponent batteryNeedle,
        TransformComponent airNeedle,
        LightComponent[] battleLights,
        LightComponent emergencyLight,
        float baseBattleLightIntensity,
        float baseEmergencyLightIntensity)
    {
        Root = root;
        HelmAnchor = helmAnchor;
        PeriscopeAnchor = periscopeAnchor;
        PeriscopeMastAnchor = periscopeMastAnchor;
        HydrophoneAnchor = hydrophoneAnchor;
        DeckGunAnchor = deckGunAnchor;
        PipeBurstAnchors = pipeBurstAnchors;
        ConduitSparkAnchors = conduitSparkAnchors;
        DepthNeedle = depthNeedle;
        RudderNeedle = rudderNeedle;
        BatteryNeedle = batteryNeedle;
        AirNeedle = airNeedle;
        BattleLights = battleLights;
        EmergencyLight = emergencyLight;
        BaseBattleLightIntensity = baseBattleLightIntensity;
        BaseEmergencyLightIntensity = baseEmergencyLightIntensity;
    }

    public Entity Root { get; }

    public TransformComponent HelmAnchor { get; }

    public TransformComponent PeriscopeAnchor { get; }

    /// <summary>Unobstructed exterior mast-head camera anchor used when the periscope is raised above the waterline.</summary>
    public TransformComponent PeriscopeMastAnchor { get; }

    public TransformComponent HydrophoneAnchor { get; }

    public TransformComponent DeckGunAnchor { get; }

    /// <summary>Overhead hydraulic/steam pipe joints where pressurized burst-pipe water sprays originate.</summary>
    public TransformComponent[] PipeBurstAnchors { get; }

    /// <summary>Bulkhead electrical junction boxes where electrical spark arcs originate.</summary>
    public TransformComponent[] ConduitSparkAnchors { get; }

    public TransformComponent DepthNeedle { get; }

    public TransformComponent RudderNeedle { get; }

    public TransformComponent BatteryNeedle { get; }

    public TransformComponent AirNeedle { get; }

    public LightComponent[] BattleLights { get; }

    public LightComponent EmergencyLight { get; }

    public float BaseBattleLightIntensity { get; }

    public float BaseEmergencyLightIntensity { get; }

    /// <summary>
    /// Returns the camera anchor transform for the requested <see cref="ControlStation"/> with zero allocations.
    /// When <paramref name="station"/> is <see cref="ControlStation.Periscope"/> and <paramref name="periscopeRaised"/>
    /// is <c>true</c>, returns the unobstructed exterior <see cref="PeriscopeMastAnchor"/>.
    /// </summary>
    public TransformComponent GetStationAnchor(ControlStation station, bool periscopeRaised = false) => station switch
    {
        ControlStation.Helm => HelmAnchor,
        ControlStation.Periscope => periscopeRaised ? PeriscopeMastAnchor : PeriscopeAnchor,
        ControlStation.Hydrophone => HydrophoneAnchor,
        ControlStation.DeckGun => DeckGunAnchor,
        _ => HelmAnchor,
    };

    /// <summary>
    /// Updates brass gauge needle angles, crimson battle-light power dips during depth-charge blasts,
    /// and emergency lamp flicker. Strictly zero heap allocations.
    /// </summary>
    public void UpdateTelemetryAndLighting(SubmarineState state, float elapsedSeconds, float shockwaveIntensity)
    {
        float safeTime = float.IsFinite(elapsedSeconds) ? elapsedSeconds : 0f;
        float safeShock = float.IsFinite(shockwaveIntensity) ? Math.Clamp(shockwaveIntensity, 0f, 1f) : 0f;

        // Sweep brass needles across a 240-degree dial arc (+120 deg left to -120 deg right).
        float depthNorm = Math.Clamp(state.DepthFeet / SubmarineState.MaxDepthFeet, 0f, 1f);
        float rudderNorm = Math.Clamp((state.RudderDeg - SubmarineState.MinRudderDeg) / (SubmarineState.MaxRudderDeg - SubmarineState.MinRudderDeg), 0f, 1f);
        float batteryNorm = Math.Clamp(state.BatteryPercent / 100f, 0f, 1f);
        float airNorm = Math.Clamp(state.AirPercent / 100f, 0f, 1f);

        const float minAngle = 2.0943951f;  // +120 deg
        const float arcSpan = -4.1887902f;  // -240 deg clockwise

        DepthNeedle.Rotation = Quaternion.RotationZ(minAngle + depthNorm * arcSpan);
        RudderNeedle.Rotation = Quaternion.RotationZ(minAngle + rudderNorm * arcSpan);
        BatteryNeedle.Rotation = Quaternion.RotationZ(minAngle + batteryNorm * arcSpan);
        AirNeedle.Rotation = Quaternion.RotationZ(minAngle + airNorm * arcSpan);

        // Red battle-light power dip on near-miss depth charges and sparking electrical conduits.
        float shockDip = safeShock > 0.01f
            ? safeShock * (0.55f + 0.30f * MathF.Sin(safeTime * 47f))
            : 0f;
        float conduitSag = state.ActiveSparkingConduits > 0
            ? Math.Clamp(state.ActiveSparkingConduits * 0.12f, 0f, 0.36f) * (0.5f + 0.5f * MathF.Sin(safeTime * 29f + 1.1f))
            : 0f;
        float powerFactor = Math.Clamp(1f - shockDip - conduitSag, 0.14f, 1.0f);

        for (int i = 0; i < BattleLights.Length; i++)
        {
            BattleLights[i].Intensity = BaseBattleLightIntensity * powerFactor;
        }

        // Emergency lamp glows dimly when intact and flickers sharply under damage or blast shockwaves.
        bool distressed = state.ActiveBurstPipes > 0 || state.ActiveSparkingConduits > 0 || state.HullIntegrity < 65f || safeShock > 0.10f;
        if (distressed)
        {
            float pulse = 0.5f + 0.5f * MathF.Sin(safeTime * 19.3f) * MathF.Cos(safeTime * 31.7f);
            float stutter = MathF.Sin(safeTime * 73.1f) > -0.25f ? 1f : 0.15f;
            EmergencyLight.Intensity = BaseEmergencyLightIntensity * (0.45f + 1.15f * pulse) * stutter;
        }
        else
        {
            float breathe = 0.85f + 0.15f * MathF.Sin(safeTime * 2.2f);
            EmergencyLight.Intensity = BaseEmergencyLightIntensity * 0.45f * breathe;
        }
    }
}

/// <summary>
/// Procedurally constructs the immersive red-lit WWII submarine control room in Stride 4.4
/// using wet-steel PBR materials, curved pressure hull ribs, overhead pipes, electrical conduit boxes,
/// brass instrument dials, periscope column, and crimson battle lighting.
/// </summary>
public static class ControlRoomBuilder
{
    private const float CabinRadius = 2.45f;
    private const float DeckFloorY = -1.15f;
    private const float DefaultBattleLightIntensity = 3.2f;
    private const float DefaultEmergencyLightIntensity = 2.4f;

    public static ControlRoomRig Build(Game game, Scene rootScene)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(rootScene);

        GraphicsDevice graphicsDevice = game.GraphicsDevice;
        IServiceRegistry services = game.Services;

        // Shared PBR materials for the control room.
        Material wetHullSteel = CreatePbrMaterial(graphicsDevice, new Color4(0.10f, 0.12f, 0.14f, 1f), metalness: 0.78f, glossiness: 0.72f);
        Material ribGunmetal = CreatePbrMaterial(graphicsDevice, new Color4(0.14f, 0.16f, 0.18f, 1f), metalness: 0.85f, glossiness: 0.58f);
        Material deckIron = CreatePbrMaterial(graphicsDevice, new Color4(0.08f, 0.09f, 0.10f, 1f), metalness: 0.72f, glossiness: 0.42f);
        Material pipeCopperSteel = CreatePbrMaterial(graphicsDevice, new Color4(0.28f, 0.22f, 0.19f, 1f), metalness: 0.88f, glossiness: 0.68f);
        Material agedBrass = CreatePbrMaterial(graphicsDevice, new Color4(0.68f, 0.52f, 0.22f, 1f), metalness: 0.92f, glossiness: 0.74f);
        Material conduitEnamel = CreatePbrMaterial(graphicsDevice, new Color4(0.16f, 0.18f, 0.16f, 1f), metalness: 0.55f, glossiness: 0.48f);
        Material gaugeFace = CreatePbrMaterial(graphicsDevice, new Color4(0.76f, 0.72f, 0.60f, 1f), metalness: 0.05f, glossiness: 0.82f, emissive: new Color4(0.24f, 0.08f, 0.06f, 1f));
        Material gaugeNeedleMat = CreatePbrMaterial(graphicsDevice, new Color4(0.85f, 0.12f, 0.08f, 1f), metalness: 0.20f, glossiness: 0.50f, emissive: new Color4(0.45f, 0.05f, 0.04f, 1f));
        Material redLampLens = CreatePbrMaterial(graphicsDevice, new Color4(0.95f, 0.12f, 0.08f, 1f), metalness: 0.10f, glossiness: 0.90f, emissive: new Color4(1.0f, 0.10f, 0.06f, 1f));
        Material emergencyLampLens = CreatePbrMaterial(graphicsDevice, new Color4(1.0f, 0.42f, 0.12f, 1f), metalness: 0.10f, glossiness: 0.90f, emissive: new Color4(1.0f, 0.34f, 0.08f, 1f));

        // Shared procedural unit meshes (reused across ribs, pipes, consoles, and gauges).
        Model cubeModel = CreateProceduralModel(services, new CubeProceduralModel { Size = Vector3.One }, wetHullSteel);
        Model ribModel = CreateProceduralModel(services, new CubeProceduralModel { Size = Vector3.One }, ribGunmetal);
        Model deckModel = CreateProceduralModel(services, new CubeProceduralModel { Size = Vector3.One }, deckIron);
        Model pipeModel = CreateProceduralModel(services, new CylinderProceduralModel { Radius = 0.5f, Height = 1.0f, Tessellation = 12 }, pipeCopperSteel);
        Model brassCylModel = CreateProceduralModel(services, new CylinderProceduralModel { Radius = 0.5f, Height = 1.0f, Tessellation = 16 }, agedBrass);
        Model brassTorusModel = CreateProceduralModel(services, new TorusProceduralModel { Radius = 0.5f, Thickness = 0.09f, Tessellation = 16 }, agedBrass);
        Model conduitModel = CreateProceduralModel(services, new CubeProceduralModel { Size = Vector3.One }, conduitEnamel);
        Model dialModel = CreateProceduralModel(services, new CylinderProceduralModel { Radius = 0.5f, Height = 1.0f, Tessellation = 16 }, gaugeFace);
        Model needleModel = CreateProceduralModel(services, new CubeProceduralModel { Size = Vector3.One }, gaugeNeedleMat);
        Model redLampModel = CreateProceduralModel(services, new SphereProceduralModel { Radius = 0.5f, Tessellation = 10 }, redLampLens);
        Model emergencyLampModel = CreateProceduralModel(services, new SphereProceduralModel { Radius = 0.5f, Tessellation = 10 }, emergencyLampLens);

        var root = new Entity("ControlRoomRoot");

        // 1. Curved pressure hull shell & structural ribs (7 arch rings along Z: -3.6m to +3.6m).
        const int archSegments = 12;
        for (int ring = 0; ring < 7; ring++)
        {
            float z = -3.6f + ring * 1.2f;
            for (int seg = 0; seg < archSegments; seg++)
            {
                // Span from -20 deg to +200 deg around the upper pressure hull.
                float angleDeg = -20f + seg * (220f / (archSegments - 1));
                float angleRad = MathUtil.DegreesToRadians(angleDeg);
                float x = MathF.Cos(angleRad) * CabinRadius;
                float y = MathF.Sin(angleRad) * CabinRadius * 0.92f + 0.15f;

                var rib = CreateMeshEntity(
                    $"PressureRib_{ring}_{seg}",
                    ribModel,
                    new Vector3(x, y, z),
                    Quaternion.RotationZ(angleRad),
                    new Vector3(0.14f, 0.72f, 0.16f));
                root.AddChild(rib);

                // Outer wet-steel hull plating between ribs.
                if (ring < 6)
                {
                    float plateX = MathF.Cos(angleRad) * (CabinRadius + 0.09f);
                    float plateY = MathF.Sin(angleRad) * (CabinRadius + 0.09f) * 0.92f + 0.15f;
                    var plate = CreateMeshEntity(
                        $"HullPlate_{ring}_{seg}",
                        cubeModel,
                        new Vector3(plateX, plateY, z + 0.6f),
                        Quaternion.RotationZ(angleRad),
                        new Vector3(0.06f, 0.78f, 1.22f));
                    root.AddChild(plate);
                }
            }
        }

        // Fore and aft watertight bulkheads + deck grating floor.
        root.AddChild(CreateMeshEntity("ForwardBulkhead", cubeModel, new Vector3(0f, 0.35f, -3.75f), Quaternion.Identity, new Vector3(4.9f, 3.6f, 0.18f)));
        root.AddChild(CreateMeshEntity("AftBulkhead", cubeModel, new Vector3(0f, 0.35f, 3.75f), Quaternion.Identity, new Vector3(4.9f, 3.6f, 0.18f)));
        root.AddChild(CreateMeshEntity("DeckFloor", deckModel, new Vector3(0f, DeckFloorY, 0f), Quaternion.Identity, new Vector3(4.2f, 0.12f, 7.6f)));

        // 2. Overhead hydraulic/steam pipes + 4 burst-pipe VFX anchor transforms.
        var pipeBurstAnchors = new TransformComponent[4];
        float[] pipeXOffsets = [-1.25f, -0.78f, 0.78f, 1.25f];
        float[] pipeYOffsets = [1.82f, 2.02f, 2.02f, 1.82f];
        float[] burstZOffsets = [-2.1f, -0.6f, -1.4f, 0.7f];

        for (int i = 0; i < 4; i++)
        {
            var pipe = CreateMeshEntity(
                $"OverheadPipe_{i}",
                pipeModel,
                new Vector3(pipeXOffsets[i], pipeYOffsets[i], 0f),
                Quaternion.RotationX(MathUtil.PiOverTwo),
                new Vector3(0.11f, 7.2f, 0.11f));
            root.AddChild(pipe);

            // Brass flange valve wheel at the burst joint.
            var valve = CreateMeshEntity(
                $"PipeValve_{i}",
                brassTorusModel,
                new Vector3(pipeXOffsets[i], pipeYOffsets[i] - 0.10f, burstZOffsets[i]),
                Quaternion.RotationZ(MathUtil.PiOverTwo),
                new Vector3(0.22f, 0.22f, 0.22f));
            root.AddChild(valve);

            var burstAnchor = new Entity($"PipeBurstAnchor_{i}");
            burstAnchor.Transform.Position = new Vector3(pipeXOffsets[i], pipeYOffsets[i] - 0.12f, burstZOffsets[i]);
            // Direct spray inward and downward into the control room.
            burstAnchor.Transform.Rotation = Quaternion.RotationZ(pipeXOffsets[i] < 0f ? 0.45f : -0.45f);
            root.AddChild(burstAnchor);
            pipeBurstAnchors[i] = burstAnchor.Transform;
        }

        // 3. Electrical conduit junction boxes + 4 spark VFX anchor transforms.
        var conduitSparkAnchors = new TransformComponent[4];
        Vector3[] conduitPositions =
        [
            new(-2.05f, 0.55f, -2.35f),
            new(2.05f, 0.60f, -1.95f),
            new(-2.08f, 0.48f, 0.35f),
            new(2.08f, 0.52f, 0.85f),
        ];

        for (int i = 0; i < 4; i++)
        {
            var box = CreateMeshEntity(
                $"ElectricalConduitBox_{i}",
                conduitModel,
                conduitPositions[i],
                Quaternion.Identity,
                new Vector3(0.24f, 0.46f, 0.36f));
            root.AddChild(box);

            var sparkAnchor = new Entity($"ConduitSparkAnchor_{i}");
            float inwardOffset = conduitPositions[i].X < 0f ? 0.16f : -0.16f;
            sparkAnchor.Transform.Position = new Vector3(
                conduitPositions[i].X + inwardOffset,
                conduitPositions[i].Y,
                conduitPositions[i].Z);
            root.AddChild(sparkAnchor);
            conduitSparkAnchors[i] = sparkAnchor.Transform;
        }

        // 4. Forward Helm console, wheel, telegraph pedestal, and 4 brass gauges.
        root.AddChild(CreateMeshEntity("HelmConsoleBase", conduitModel, new Vector3(0f, -0.35f, -2.95f), Quaternion.Identity, new Vector3(2.4f, 1.45f, 0.72f)));
        root.AddChild(CreateMeshEntity("HelmWheel", brassTorusModel, new Vector3(-0.55f, -0.05f, -2.48f), Quaternion.RotationX(MathUtil.PiOverTwo), new Vector3(0.48f, 0.48f, 0.48f)));
        root.AddChild(CreateMeshEntity("EngineTelegraph", brassCylModel, new Vector3(0.68f, -0.12f, -2.52f), Quaternion.RotationZ(MathUtil.PiOverTwo), new Vector3(0.26f, 0.16f, 0.26f)));

        TransformComponent depthNeedle = CreateBrassGauge(root, "DepthGauge", new Vector3(-0.82f, 0.58f, -2.57f), brassTorusModel, dialModel, needleModel);
        TransformComponent rudderNeedle = CreateBrassGauge(root, "RudderGauge", new Vector3(-0.28f, 0.58f, -2.57f), brassTorusModel, dialModel, needleModel);
        TransformComponent batteryNeedle = CreateBrassGauge(root, "BatteryGauge", new Vector3(0.28f, 0.58f, -2.57f), brassTorusModel, dialModel, needleModel);
        TransformComponent airNeedle = CreateBrassGauge(root, "AirGauge", new Vector3(0.82f, 0.58f, -2.57f), brassTorusModel, dialModel, needleModel);

        // 5. Central periscope column, conning hatch ring, and eyepiece handles.
        root.AddChild(CreateMeshEntity("PeriscopeColumn", pipeModel, new Vector3(0f, 0.75f, -0.35f), Quaternion.Identity, new Vector3(0.24f, 3.65f, 0.24f)));
        root.AddChild(CreateMeshEntity("PeriscopeCollar", brassCylModel, new Vector3(0f, 0.48f, -0.35f), Quaternion.Identity, new Vector3(0.32f, 0.26f, 0.32f)));
        root.AddChild(CreateMeshEntity("PeriscopeHandlePort", brassCylModel, new Vector3(-0.24f, 0.45f, -0.22f), Quaternion.RotationX(MathUtil.PiOverTwo), new Vector3(0.05f, 0.26f, 0.05f)));
        root.AddChild(CreateMeshEntity("PeriscopeHandleStbd", brassCylModel, new Vector3(0.24f, 0.45f, -0.22f), Quaternion.RotationX(MathUtil.PiOverTwo), new Vector3(0.05f, 0.26f, 0.05f)));
        root.AddChild(CreateMeshEntity("ConningHatchRing", brassTorusModel, new Vector3(0f, 2.28f, -0.35f), Quaternion.Identity, new Vector3(0.95f, 0.95f, 0.95f)));

        // 6. Starboard Hydrophone / Sonar listening desk.
        root.AddChild(CreateMeshEntity("HydrophoneDesk", conduitModel, new Vector3(1.62f, -0.45f, 0.10f), Quaternion.Identity, new Vector3(0.68f, 1.25f, 1.35f)));
        root.AddChild(CreateMeshEntity("HydrophoneBearingDial", brassTorusModel, new Vector3(1.26f, 0.34f, 0.10f), Quaternion.RotationZ(MathUtil.PiOverTwo), new Vector3(0.36f, 0.36f, 0.36f)));
        root.AddChild(CreateMeshEntity("HydrophoneFace", dialModel, new Vector3(1.28f, 0.34f, 0.10f), Quaternion.RotationZ(MathUtil.PiOverTwo), new Vector3(0.32f, 0.04f, 0.32f)));

        // 7. Crimson overhead battle-lighting LightComponents + flickering emergency lamp.
        float[] battleLightZ = [-2.2f, -0.1f, 2.0f];
        var battleLights = new LightComponent[battleLightZ.Length];
        for (int i = 0; i < battleLightZ.Length; i++)
        {
            var lampPos = new Vector3(0f, 2.05f, battleLightZ[i]);
            root.AddChild(CreateMeshEntity($"BattleLampBulb_{i}", redLampModel, lampPos, Quaternion.Identity, new Vector3(0.16f, 0.10f, 0.16f)));

            var lightEntity = new Entity($"BattleLight_{i}");
            lightEntity.Transform.Position = new Vector3(0f, 1.92f, battleLightZ[i]);
            var lightComp = new LightComponent
            {
                Type = new LightPoint
                {
                    Radius = 6.5f,
                    Color = new ColorRgbProvider(new Color3(0.95f, 0.10f, 0.08f)),
                },
                Intensity = DefaultBattleLightIntensity,
            };
            lightEntity.Add(lightComp);
            root.AddChild(lightEntity);
            battleLights[i] = lightComp;
        }

        // Flickering emergency bulkhead lamp near forward port bulkhead.
        var emergencyPos = new Vector3(-1.82f, 1.48f, -2.75f);
        root.AddChild(CreateMeshEntity("EmergencyLampBulb", emergencyLampModel, emergencyPos, Quaternion.Identity, new Vector3(0.14f, 0.14f, 0.14f)));
        var emergencyLightEntity = new Entity("EmergencyLight");
        emergencyLightEntity.Transform.Position = new Vector3(-1.68f, 1.42f, -2.65f);
        var emergencyLight = new LightComponent
        {
            Type = new LightPoint
            {
                Radius = 5.2f,
                Color = new ColorRgbProvider(new Color3(1.0f, 0.32f, 0.09f)),
            },
            Intensity = DefaultEmergencyLightIntensity * 0.45f,
        };
        emergencyLightEntity.Add(emergencyLight);
        root.AddChild(emergencyLightEntity);

        // 8. Station camera anchors (Helm, Periscope interior + raised exterior mast-head, Hydrophone, DeckGun).
        TransformComponent helmAnchor = CreateAnchor(root, "CameraAnchor_Helm", new Vector3(0f, 0.56f, -1.35f), Quaternion.Identity);
        TransformComponent periscopeAnchor = CreateAnchor(root, "CameraAnchor_Periscope", new Vector3(0f, 0.62f, 0.32f), Quaternion.Identity);
        TransformComponent periscopeMastAnchor = CreateAnchor(root, "CameraAnchor_PeriscopeMast", new Vector3(0f, 6.20f, -0.35f), Quaternion.Identity);
        TransformComponent hydrophoneAnchor = CreateAnchor(root, "CameraAnchor_Hydrophone", new Vector3(0.42f, 0.42f, 0.10f), Quaternion.RotationY(-MathUtil.PiOverTwo));
        TransformComponent deckGunAnchor = CreateAnchor(root, "CameraAnchor_DeckGun", new Vector3(0f, 4.35f, -1.60f), Quaternion.Identity);

        root.Scene = rootScene;

        return new ControlRoomRig(
            root: root,
            helmAnchor: helmAnchor,
            periscopeAnchor: periscopeAnchor,
            periscopeMastAnchor: periscopeMastAnchor,
            hydrophoneAnchor: hydrophoneAnchor,
            deckGunAnchor: deckGunAnchor,
            pipeBurstAnchors: pipeBurstAnchors,
            conduitSparkAnchors: conduitSparkAnchors,
            depthNeedle: depthNeedle,
            rudderNeedle: rudderNeedle,
            batteryNeedle: batteryNeedle,
            airNeedle: airNeedle,
            battleLights: battleLights,
            emergencyLight: emergencyLight,
            baseBattleLightIntensity: DefaultBattleLightIntensity,
            baseEmergencyLightIntensity: DefaultEmergencyLightIntensity);
    }

    private static TransformComponent CreateBrassGauge(
        Entity parent,
        string name,
        Vector3 position,
        Model bezelModel,
        Model dialModel,
        Model needleModel)
    {
        var gaugeRoot = new Entity(name);
        gaugeRoot.Transform.Position = position;
        parent.AddChild(gaugeRoot);

        gaugeRoot.AddChild(CreateMeshEntity(
            $"{name}_Bezel",
            bezelModel,
            Vector3.Zero,
            Quaternion.RotationX(MathUtil.PiOverTwo),
            new Vector3(0.32f, 0.32f, 0.32f)));

        gaugeRoot.AddChild(CreateMeshEntity(
            $"{name}_Dial",
            dialModel,
            new Vector3(0f, 0f, -0.01f),
            Quaternion.RotationX(MathUtil.PiOverTwo),
            new Vector3(0.28f, 0.03f, 0.28f)));

        var needlePivot = new Entity($"{name}_NeedlePivot");
        needlePivot.Transform.Position = new Vector3(0f, 0f, 0.025f);
        gaugeRoot.AddChild(needlePivot);

        needlePivot.AddChild(CreateMeshEntity(
            $"{name}_NeedleBlade",
            needleModel,
            new Vector3(0f, 0.055f, 0f),
            Quaternion.Identity,
            new Vector3(0.016f, 0.115f, 0.012f)));

        return needlePivot.Transform;
    }

    private static TransformComponent CreateAnchor(Entity parent, string name, Vector3 position, Quaternion rotation)
    {
        var anchor = new Entity(name);
        anchor.Transform.Position = position;
        anchor.Transform.Rotation = rotation;
        parent.AddChild(anchor);
        return anchor.Transform;
    }

    private static Entity CreateMeshEntity(string name, Model model, Vector3 position, Quaternion rotation, Vector3 scale)
    {
        var entity = new Entity(name);
        entity.Transform.Position = position;
        entity.Transform.Rotation = rotation;
        entity.Transform.Scale = scale;
        entity.Add(new ModelComponent(model));
        return entity;
    }

    private static Model CreateProceduralModel(IServiceRegistry services, PrimitiveProceduralModelBase generator, Material material)
    {
        var model = new Model();
        generator.Generate(services, model);
        model.Materials.Add(material);
        return model;
    }

    private static Material CreatePbrMaterial(
        GraphicsDevice graphicsDevice,
        Color4 diffuse,
        float metalness,
        float glossiness,
        Color4? emissive = null)
    {
        var attributes = new MaterialAttributes
        {
            Diffuse = new MaterialDiffuseMapFeature(new ComputeColor(diffuse)),
            DiffuseModel = new MaterialDiffuseLambertModelFeature(),
            Specular = new MaterialMetalnessMapFeature(new ComputeFloat(metalness)),
            SpecularModel = new MaterialSpecularMicrofacetModelFeature(),
            MicroSurface = new MaterialGlossinessMapFeature(new ComputeFloat(glossiness)),
        };

        if (emissive.HasValue)
        {
            attributes.Emissive = new MaterialEmissiveMapFeature(new ComputeColor(emissive.Value))
            {
                Intensity = new ComputeFloat(1.0f),
            };
        }

        return Material.New(graphicsDevice, new MaterialDescriptor { Attributes = attributes });
    }
}
