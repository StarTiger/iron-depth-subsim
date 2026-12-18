using Android.Content.Res;
using Stride.CommunityToolkit.Bepu;
using Stride.CommunityToolkit.Engine;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Games;
using Stride.Graphics;
using Stride.Graphics.GeometricPrimitives;
using Stride.Rendering;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using Stride.Rendering.ProceduralModels;
using SubSim.Android.Audio;
using SubSim.Android.Rendering;
using SubSim.Android.Scripts;
using SubSim.Core.Missions;

namespace SubSim.Android;

/// <summary>
/// Main Stride 4.4 (.NET 10 / C# 14) Code-Only game host for Iron Depth.
/// Bootstraps the 3D scene with Bepu physics (<see cref="SceneSetup3D"/> + <c>UseBepu()</c>),
/// constructs the ocean plane, red-lit WWII control room, 4-station camera rig, procedural ship
/// provider, pooled cabin damage VFX, spatial naval audio mixer, post-processing optics/fog,
/// and attaches the zero-allocation <see cref="SimBridgeScript"/>.
/// </summary>
public sealed class IronDepthGame : Game
{
    private readonly AssetManager? _assets;
    private readonly string _cacheDir;
    private readonly string _profilePath;

    private AndroidSoundPoolAudioEngine? _soundEngine;
    private NavalAudioMixer? _audioMixer;
    private PeriscopeOpticsEffect? _periscopeEffect;
    private UnderwaterFogEffect? _underwaterFogEffect;

    public IronDepthGame(AssetManager? assets, string cacheDir, string profilePath)
    {
        _assets = assets;
        _cacheDir = cacheDir;
        _profilePath = profilePath;
    }

    public SimBridgeScript? SimBridge { get; private set; }

    public event Action<SimBridgeScript>? SimBridgeReady;

    /// <summary>
    /// Runs the game using <see cref="SceneSetup3D"/> with Bepu Physics on the supplied Android <see cref="GameContext"/>.
    /// </summary>
    public void RunWithScene(GameContext gameContext)
    {
        var setup = new SceneSetup3D
        {
            Ground = null,
            Camera = CameraSetup.Perspective(position: new Vector3(0f, 0.56f, -1.35f)),
            Lighting = LightingSetup.Directional(intensity: 1.35f, shadows: false),
            ClearColor = new Color(10, 22, 36, 255),
        }.UseBepu();

        Stride.CommunityToolkit.Engine.GameExtensions.Run(this, setup, OnSceneStart, null, gameContext);
    }

    private void OnSceneStart(Scene rootScene)
    {
        // 1. Build 12 km x 12 km ocean surface plane at Y = 0
        ParameterCollection? oceanParams = CreateOceanSurface(rootScene);

        // 2. Build red-lit 3D submarine control room
        ControlRoomRig controlRoom = ControlRoomBuilder.Build(this, rootScene);

        // 3. Locate main camera and parent it to ControlRoomRoot so camera & cabin move together
        Entity? cameraEntity = this.GetCameraEntity();
        CameraComponent? mainCamera = cameraEntity?.Get<CameraComponent>();
        if (cameraEntity is null || mainCamera is null)
        {
            cameraEntity = new Entity("MainCamera");
            mainCamera = new CameraComponent
            {
                NearClipPlane = 0.1f,
                FarClipPlane = 12000f,
                VerticalFieldOfView = 60f,
            };
            cameraEntity.Add(mainCamera);
            controlRoom.Root.AddChild(cameraEntity);
        }
        else
        {
            mainCamera.NearClipPlane = 0.1f;
            mainCamera.FarClipPlane = 12000f;
            cameraEntity.Scene = null;
            controlRoom.Root.AddChild(cameraEntity);
        }

        // 4. Initialize camera rig, procedural ship provider, damage VFX pool & spatial audio mixer
        var cameraRig = new StationCameraRig(mainCamera, controlRoom);
        var shipMeshProvider = new ProceduralShipMeshProvider();
        var vfxPool = new CabinDamageVfxPool(this, rootScene, controlRoom);

        _soundEngine = new AndroidSoundPoolAudioEngine(_assets, _cacheDir);
        _audioMixer = new NavalAudioMixer();
        _audioMixer.Initialize(_soundEngine);

        // 5. Instantiate post-processing effects (uniforms updated zero-alloc each frame)
        _periscopeEffect = new PeriscopeOpticsEffect();
        _underwaterFogEffect = new UnderwaterFogEffect();

        // 6. Attach SimBridgeScript (defaults to Mission 1: Dawn Convoy Ambush)
        ProfileStore? profileStore = string.IsNullOrWhiteSpace(_profilePath) ? null : new ProfileStore(_profilePath);
        var simBridge = new SimBridgeScript();
        simBridge.Configure(
            game: this,
            rootScene: rootScene,
            controlRoom: controlRoom,
            cameraRig: cameraRig,
            shipMeshProvider: shipMeshProvider,
            vfxPool: vfxPool,
            audioMixer: _audioMixer,
            mainCamera: mainCamera,
            periscopeEffect: _periscopeEffect,
            underwaterFogEffect: _underwaterFogEffect,
            oceanParameters: oceanParams,
            profileStore: profileStore);

        var bridgeEntity = new Entity("SimBridge");
        bridgeEntity.Add(simBridge);
        bridgeEntity.Scene = rootScene;

        SimBridge = simBridge;
        SimBridgeReady?.Invoke(simBridge);
    }

    private ParameterCollection? CreateOceanSurface(Scene rootScene)
    {
        var attributes = new MaterialAttributes
        {
            Diffuse = new MaterialDiffuseMapFeature(new ComputeColor(new Color4(0.02f, 0.08f, 0.14f, 1f))),
            DiffuseModel = new MaterialDiffuseLambertModelFeature(),
            Specular = new MaterialMetalnessMapFeature(new ComputeFloat(0.25f)),
            SpecularModel = new MaterialSpecularMicrofacetModelFeature(),
            MicroSurface = new MaterialGlossinessMapFeature(new ComputeFloat(0.78f)),
        };

        Material oceanMaterial = Material.New(GraphicsDevice, new MaterialDescriptor { Attributes = attributes });
        var model = new Model();
        var planeGen = new PlaneProceduralModel
        {
            Size = new Vector2(12000f, 12000f),
            Tessellation = new Int2(32, 32),
            Normal = NormalDirection.UpY,
        };
        planeGen.Generate(Services, model);
        model.Materials.Add(oceanMaterial);

        var oceanEntity = new Entity("OceanSurface");
        oceanEntity.Transform.Position = new Vector3(0f, 0f, 0f);
        oceanEntity.Add(new ModelComponent(model));
        oceanEntity.Scene = rootScene;

        return oceanMaterial.Passes.Count > 0 ? oceanMaterial.Passes[0].Parameters : null;
    }

    protected override void Destroy()
    {
        _audioMixer?.StopAll();
        _soundEngine?.Dispose();
        _soundEngine = null;
        base.Destroy();
    }
}
