using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Stride.Starter;
using SubSim.Android.Scripts;
using SubSim.Android.UI;

namespace SubSim.Android;

/// <summary>
/// Android launcher activity for Iron Depth.
/// Hosts <see cref="IronDepthGame"/> inside Stride's <see cref="StrideActivity"/>,
/// layers the hardware-accelerated <see cref="StationHudRenderer"/> thumb UI &amp; 2D tactical plot
/// on top, and forwards lifecycle <see cref="OnPause"/> / <see cref="OnResume"/> cleanly to
/// <see cref="SimBridgeScript.SetPaused"/> so simulation time freezes without resume spikes.
/// </summary>
[Activity(
    Name = "com.irondepth.subsim.MainActivity",
    Label = "Iron Depth",
    MainLauncher = true,
    ScreenOrientation = ScreenOrientation.SensorLandscape,
    LaunchMode = LaunchMode.SingleTask,
    ConfigurationChanges = ConfigChanges.UiMode |
                           ConfigChanges.Orientation |
                           ConfigChanges.KeyboardHidden |
                           ConfigChanges.ScreenSize |
                           ConfigChanges.SmallestScreenSize)]
public sealed class MainActivity : StrideActivity
{
    private IronDepthGame? _game;
    private StationHudRenderer? _hudView;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        ApplyImmersiveFullscreen();

        _hudView = new StationHudRenderer(this);
        AddContentView(
            _hudView,
            new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
    }

    protected override void OnRun()
    {
        base.OnRun();

        string cacheDir = CacheDir?.AbsolutePath ?? Path.GetTempPath();
        string filesDir = FilesDir?.AbsolutePath ?? cacheDir;
        string profilePath = Path.Combine(filesDir, "iron_depth_profile.json");

        // Code-Only Android apps do not ship a precompiled assets/data/db bundle,
        // so mount a writable local directory at /data/db with an empty ContentIndexMap index.
        string strideDbDir = Path.Combine(filesDir, "stride_db");
        Directory.CreateDirectory(strideDbDir);
        Directory.CreateDirectory(Path.Combine(strideDbDir, "bundles"));
        string indexFile = Path.Combine(strideDbDir, "index");
        if (!File.Exists(indexFile))
        {
            File.WriteAllText(indexFile, string.Empty);
        }
        Stride.Core.IO.VirtualFileSystem.MountFileSystem("/data/db", strideDbDir);

        _game = new IronDepthGame(Assets, cacheDir, profilePath);
        _game.SimBridgeReady += OnSimBridgeReady;
        _game.RunWithScene(GameContext);
    }

    private void OnSimBridgeReady(SimBridgeScript bridge)
    {
        RunOnUiThread(() =>
        {
            _hudView?.BindSimBridge(bridge);
        });
    }

    protected override void OnPause()
    {
        _game?.SimBridge?.SetPaused(true);
        _hudView?.SetActive(false);
        base.OnPause();
    }

    protected override void OnResume()
    {
        base.OnResume();
        ApplyImmersiveFullscreen();
        _game?.SimBridge?.SetPaused(false);
        _hudView?.SetActive(true);
    }

    protected override void OnDestroy()
    {
        if (_game is not null)
        {
            _game.SimBridgeReady -= OnSimBridgeReady;
            _game.Dispose();
            _game = null;
        }

        base.OnDestroy();
    }

    private void ApplyImmersiveFullscreen()
    {
        if (Window is null)
        {
            return;
        }

        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(35))
            {
                Window.SetDecorFitsSystemWindows(false);
            }

            var controller = Window.InsetsController;
            if (controller is not null)
            {
                controller.Hide(WindowInsets.Type.StatusBars() | WindowInsets.Type.NavigationBars());
                controller.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
            }
        }
    }
}
