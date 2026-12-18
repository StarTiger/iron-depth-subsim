using Android.Content.Res;
using Stride.CommunityToolkit.Bepu;
using Stride.CommunityToolkit.Engine;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Games;
using Stride.Graphics;
using Stride.Graphics.GeometricPrimitives;
using Stride.Rendering;
using Stride.Rendering.Compositing;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using Stride.Rendering.ProceduralModels;
using SubSim.Android.Audio;
using SubSim.Android.Rendering;
using SubSim.Android.Scripts;
using SubSim.Core.Missions;

namespace SubSim.Android;

/// <summary>
/// Pre-allocated 3D torpedo wake ribbon pool bound to <c>TorpedoWakeShader</c>.
/// All entities, transforms, and model components are created once during scene bootstrap
/// and toggled via <see cref="ActivableEntityComponent.Enabled"/> with zero per-frame allocations.
/// </summary>
public sealed class TorpedoWakeVisualPool
{
    public TorpedoWakeVisualPool(
        TransformComponent[] transforms,
        ModelComponent[] models,
        ParameterCollection? wakeParameters)
    {
        Transforms = transforms;
        Models = models;
        WakeParameters = wakeParameters;
    }

    public TransformComponent[] Transforms { get; }

    public ModelComponent[] Models { get; }

    public ParameterCollection? WakeParameters { get; }
}

/// <summary>
/// Zero-allocation <see cref="SceneRendererBase"/> wrapper that executes <see cref="UnderwaterFogEffect"/>
/// and <see cref="PeriscopeOpticsEffect"/> over Stride's compositor output when active, falling back
/// gracefully if runtime SDSL compilation is unavailable on a target device.
/// </summary>
internal sealed class SubSimPostProcessRenderer : SceneRendererBase
{
    private readonly ISceneRenderer? _inner;
    private readonly PeriscopeOpticsEffect? _periscopeEffect;
    private readonly UnderwaterFogEffect? _underwaterFogEffect;

    private Texture? _copyTarget;
    private bool _periscopeInitialized;
    private bool _fogInitialized;
    private bool _shaderFallbackDisabled;

    public SubSimPostProcessRenderer()
    {
    }

    public SubSimPostProcessRenderer(
        ISceneRenderer inner,
        PeriscopeOpticsEffect periscopeEffect,
        UnderwaterFogEffect underwaterFogEffect)
    {
        _inner = inner;
        _periscopeEffect = periscopeEffect;
        _underwaterFogEffect = underwaterFogEffect;
    }

    public bool EnablePeriscopeOptics { get; set; }

    public bool EnableUnderwaterFog { get; set; }

    protected override void CollectCore(RenderContext context)
    {
        _inner?.Collect(context);
    }

    protected override void DrawCore(RenderContext context, RenderDrawContext drawContext)
    {
        _inner?.Draw(drawContext);

        if (_shaderFallbackDisabled || _periscopeEffect is null || _underwaterFogEffect is null || (!EnablePeriscopeOptics && !EnableUnderwaterFog))
        {
            return;
        }

        Texture? renderTarget = drawContext.CommandList.RenderTarget;
        if (renderTarget is null || renderTarget.Width <= 0 || renderTarget.Height <= 0)
        {
            return;
        }

        try
        {
            EnsureCopyTarget(drawContext.GraphicsDevice, renderTarget);
            if (_copyTarget is null)
            {
                return;
            }

            if (EnableUnderwaterFog)
            {
                if (!_fogInitialized)
                {
                    _underwaterFogEffect.Initialize(context);
                    _fogInitialized = true;
                }

                drawContext.CommandList.Copy(renderTarget, _copyTarget);
                _underwaterFogEffect.SetInput(0, _copyTarget);
                _underwaterFogEffect.SetOutput(renderTarget);
                _underwaterFogEffect.Draw(drawContext);
            }

            if (EnablePeriscopeOptics)
            {
                if (!_periscopeInitialized)
                {
                    _periscopeEffect.Initialize(context);
                    _periscopeInitialized = true;
                }

                drawContext.CommandList.Copy(renderTarget, _copyTarget);
                _periscopeEffect.SetInput(0, _copyTarget);
                _periscopeEffect.SetOutput(renderTarget);
                _periscopeEffect.Draw(drawContext);
            }
        }
        catch
        {
            // Runtime SDSL compilation unavailable on this device; disable post-process cleanly.
            _shaderFallbackDisabled = true;
        }
    }

    private void EnsureCopyTarget(GraphicsDevice device, Texture source)
    {
        if (_copyTarget is not null &&
            _copyTarget.Width == source.Width &&
            _copyTarget.Height == source.Height &&
            _copyTarget.Format == source.Format)
        {
            return;
        }

        _copyTarget?.Dispose();
        _copyTarget = Texture.New2D(
            device,
            source.Width,
            source.Height,
            source.Format,
            TextureFlags.ShaderResource | TextureFlags.RenderTarget);
    }

    protected override void Destroy()
    {
        _copyTarget?.Dispose();
        _copyTarget = null;
        base.Destroy();
    }
}

/// <summary>
/// Main Stride 4.4 (.NET 10 / C# 14) Code-Only game host for Iron Depth.
/// Bootstraps the 3D scene with Bepu physics (<see cref="SceneSetup3D"/> + <c>UseBepu()</c>),
/// constructs the Gerstner ocean plane (<c>OceanSurfaceShader</c>), pooled Steam torpedo wake ribbons
/// (<c>TorpedoWakeShader</c>), red-lit WWII control room, 4-station camera rig, procedural ship
/// provider, pooled cabin damage VFX, spatial naval audio mixer, post-processing optics/fog,
/// and attaches the zero-allocation <see cref="SimBridgeScript"/>.
/// </summary>
public sealed class IronDepthGame : Game
{
    private readonly AssetManager? _assets;
    private readonly string _cacheDir;
    private readonly string _profilePath;
    private readonly string? _shadersDir;

    private AndroidSoundPoolAudioEngine? _soundEngine;
    private NavalAudioMixer? _audioMixer;
    private PeriscopeOpticsEffect? _periscopeEffect;
    private UnderwaterFogEffect? _underwaterFogEffect;
    private SubSimPostProcessRenderer? _postProcessRenderer;

    public IronDepthGame(AssetManager? assets, string cacheDir, string profilePath, string? shadersDir = null)
    {
        _assets = assets;
        _cacheDir = cacheDir;
        _profilePath = profilePath;
        _shadersDir = shadersDir;
    }

    public SimBridgeScript? SimBridge { get; private set; }

    public event Action<SimBridgeScript>? SimBridgeReady;

    /// <summary>
    /// Runs the game using <c>SetupBase3DScene()</c> with Bepu Physics on the supplied Android <see cref="GameContext"/>.
    /// </summary>
    public void RunWithScene(GameContext gameContext)
    {
        this.Run(gameContext, start: OnSceneStart);
    }

    private void OnSceneStart(Scene rootScene)
    {
        this.SetupBase3DScene();
        RegisterShaderSourceDirectory(_shadersDir);

        // 1. Build 12 km x 12 km ocean surface plane bound to OceanSurfaceShader
        ParameterCollection? oceanParams = CreateOceanSurface(rootScene);

        // 2. Build pre-allocated 16-slot 3D torpedo wake ribbon pool bound to TorpedoWakeShader
        TorpedoWakeVisualPool torpedoWakePool = CreateTorpedoWakePool(rootScene, SimBridgeScript.MaxTorpedoes);

        // 3. Build red-lit 3D submarine control room
        ControlRoomRig controlRoom = ControlRoomBuilder.Build(this, rootScene);

        // 4. Locate main camera and parent it to ControlRoomRoot so camera & cabin move together
        Entity? cameraEntity = null;
        CameraComponent? mainCamera = null;
        for (int i = 0; i < rootScene.Entities.Count; i++)
        {
            var e = rootScene.Entities[i];
            var cam = e.Get<CameraComponent>();
            if (cam is not null)
            {
                cameraEntity = e;
                mainCamera = cam;
                break;
            }
        }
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

        // 5. Initialize camera rig, procedural ship provider, damage VFX pool & spatial audio mixer
        var cameraRig = new StationCameraRig(mainCamera, controlRoom);
        var shipMeshProvider = new ProceduralShipMeshProvider();
        var vfxPool = new CabinDamageVfxPool(this, rootScene, controlRoom);

        _soundEngine = new AndroidSoundPoolAudioEngine(_assets, _cacheDir);
        _audioMixer = new NavalAudioMixer();
        _audioMixer.Initialize(_soundEngine);

        // 6. Instantiate & attach PeriscopeOpticsEffect / UnderwaterFogEffect into Stride's GraphicsCompositor
        _periscopeEffect = new PeriscopeOpticsEffect();
        _underwaterFogEffect = new UnderwaterFogEffect();

        GraphicsCompositor? compositor = SceneSystem.GraphicsCompositor;
        if (compositor?.Game is not null)
        {
            _postProcessRenderer = new SubSimPostProcessRenderer(
                compositor.Game,
                _periscopeEffect,
                _underwaterFogEffect);
            compositor.Game = _postProcessRenderer;
        }

        // 7. Attach SimBridgeScript (defaults to Mission 1: Dawn Convoy Ambush)
        ProfileStore? profileStore = string.IsNullOrWhiteSpace(_profilePath) ? null : new ProfileStore(_profilePath);
        var simBridge = new SimBridgeScript();
        simBridge.Configure(
            game: this,
            rootScene: rootScene,
            controlRoom: controlRoom,
            cameraRig: cameraRig,
            shipMeshProvider: shipMeshProvider,
            vfxPool: vfxPool,
            torpedoWakePool: torpedoWakePool,
            audioMixer: _audioMixer,
            mainCamera: mainCamera,
            periscopeEffect: _periscopeEffect,
            underwaterFogEffect: _underwaterFogEffect,
            postProcessFlagsCallback: SetPostProcessActive,
            oceanParameters: oceanParams,
            profileStore: profileStore);

        var bridgeEntity = new Entity("SimBridge");
        bridgeEntity.Add(simBridge);
        bridgeEntity.Scene = rootScene;

        SimBridge = simBridge;
        SimBridgeReady?.Invoke(simBridge);
    }

    private void SetPostProcessActive(bool periscopeActive, bool underwaterFogActive)
    {
        if (_postProcessRenderer is not null)
        {
            _postProcessRenderer.EnablePeriscopeOptics = periscopeActive;
            _postProcessRenderer.EnableUnderwaterFog = underwaterFogActive;
        }
    }

    private ParameterCollection? CreateOceanSurface(Scene rootScene)
    {
        var attributes = new MaterialAttributes
        {
            Diffuse = new MaterialDiffuseMapFeature(new ComputeShaderClassColor { MixinReference = "OceanSurfaceShader" }),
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

    private TorpedoWakeVisualPool CreateTorpedoWakePool(Scene rootScene, int capacity)
    {
        var attributes = new MaterialAttributes
        {
            Diffuse = new MaterialDiffuseMapFeature(new ComputeShaderClassColor { MixinReference = "TorpedoWakeShader" }),
            DiffuseModel = new MaterialDiffuseLambertModelFeature(),
            Transparency = new MaterialTransparencyBlendFeature(),
        };

        Material wakeMaterial = Material.New(GraphicsDevice, new MaterialDescriptor { Attributes = attributes });
        var wakeModel = new Model();
        var ribbonGen = new PlaneProceduralModel
        {
            Size = new Vector2(1f, 1f),
            Tessellation = new Int2(1, 4),
            Normal = NormalDirection.UpY,
        };
        ribbonGen.Generate(Services, wakeModel);
        wakeModel.Materials.Add(wakeMaterial);

        var wakeRoot = new Entity("TorpedoWakePoolRoot");
        var transforms = new TransformComponent[capacity];
        var models = new ModelComponent[capacity];

        for (int i = 0; i < capacity; i++)
        {
            var e = new Entity($"TorpedoWake_{i}");
            var mc = new ModelComponent(wakeModel) { Enabled = false };
            e.Add(mc);
            wakeRoot.AddChild(e);

            transforms[i] = e.Transform;
            models[i] = mc;
        }

        wakeRoot.Scene = rootScene;

        ParameterCollection? wakeParams = wakeMaterial.Passes.Count > 0 ? wakeMaterial.Passes[0].Parameters : null;
        return new TorpedoWakeVisualPool(transforms, models, wakeParams);
    }

    private void RegisterShaderSourceDirectory(string? shadersDir)
    {
        if (string.IsNullOrEmpty(shadersDir) || !Directory.Exists(shadersDir))
        {
            return;
        }

        try
        {
            object? compiler = EffectSystem?.Compiler;
            if (compiler is null)
            {
                return;
            }

            RegisterShaderDirRecursive(compiler, shadersDir, 0);
        }
        catch
        {
            // Leave Stride's default compiler lookup intact if reflection fails.
        }
    }

    private static void RegisterShaderDirRecursive(object node, string shadersDir, int depth)
    {
        if (depth > 4)
        {
            return;
        }

        var t = node.GetType();
        var srcDirsProp = t.GetProperty("SourceDirectories");
        if (srcDirsProp?.GetValue(node) is System.Collections.IList srcDirs && !srcDirs.Contains(shadersDir))
        {
            srcDirs.Add(shadersDir);
        }

        var useFsProp = t.GetProperty("UseFileSystem");
        if (useFsProp is not null && useFsProp.CanWrite && useFsProp.PropertyType == typeof(bool))
        {
            useFsProp.SetValue(node, true);
        }

        if (node is System.Collections.IEnumerable enumerable && node is not string)
        {
            foreach (object? child in enumerable)
            {
                if (child is not null && !ReferenceEquals(child, node))
                {
                    RegisterShaderDirRecursive(child, shadersDir, depth + 1);
                }
            }
        }

        var innerField = t.GetField("compiler", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        if (innerField?.GetValue(node) is object inner && !ReferenceEquals(inner, node))
        {
            RegisterShaderDirRecursive(inner, shadersDir, depth + 1);
        }
    }

    protected override void Destroy()
    {
        _audioMixer?.StopAll();
        _soundEngine?.Dispose();
        _soundEngine = null;

        _postProcessRenderer?.Dispose();
        _postProcessRenderer = null;

        _periscopeEffect?.Dispose();
        _periscopeEffect = null;

        _underwaterFogEffect?.Dispose();
        _underwaterFogEffect = null;

        base.Destroy();
    }
}
