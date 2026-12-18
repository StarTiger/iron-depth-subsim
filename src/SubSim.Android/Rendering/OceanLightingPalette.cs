using Stride.Core.Mathematics;
using Stride.Rendering;
using SubSim.Core.World;

namespace SubSim.Android.Rendering;

/// <summary>
/// Precomputed lighting and Gerstner wave uniforms for <c>OceanSurfaceShader.sdsl</c>.
/// Value type so per-frame updates incur zero heap allocations.
/// </summary>
public readonly struct OceanLightingParams
{
    public Vector4 DeepWaterColor { get; init; }
    public Vector4 ShallowScatterColor { get; init; }
    public Vector4 SkyZenithColor { get; init; }
    public Vector4 SkyHorizonColor { get; init; }
    public Vector4 SunColor { get; init; }
    public Vector4 SunDirection { get; init; }
    public Vector4 FoamColor { get; init; }
    public float SeaState { get; init; }
    public float FoamThreshold { get; init; }
    public float WaveScale { get; init; }
}

/// <summary>
/// Maps <see cref="EnvironmentState"/> (<see cref="TimeOfDay"/> and <see cref="EnvironmentState.SeaState"/>)
/// to <c>OceanSurfaceShader</c> and <c>TorpedoWakeShader</c> uniforms with pre-cached parameter keys.
/// </summary>
public static class OceanLightingPalette
{
    public static readonly ValueParameterKey<float> WaveTimeKey =
        ParameterKeys.NewValue(0f, "OceanSurfaceShader.WaveTime");

    public static readonly ValueParameterKey<float> SeaStateKey =
        ParameterKeys.NewValue(0.35f, "OceanSurfaceShader.SeaState");

    public static readonly ValueParameterKey<float> WaveScaleKey =
        ParameterKeys.NewValue(0.045f, "OceanSurfaceShader.WaveScale");

    public static readonly ValueParameterKey<float> FoamThresholdKey =
        ParameterKeys.NewValue(0.62f, "OceanSurfaceShader.FoamThreshold");

    public static readonly ValueParameterKey<Vector4> DeepWaterColorKey =
        ParameterKeys.NewValue(new Vector4(0.015f, 0.065f, 0.125f, 1f), "OceanSurfaceShader.DeepWaterColor");

    public static readonly ValueParameterKey<Vector4> ShallowScatterColorKey =
        ParameterKeys.NewValue(new Vector4(0.04f, 0.22f, 0.28f, 1f), "OceanSurfaceShader.ShallowScatterColor");

    public static readonly ValueParameterKey<Vector4> SkyZenithColorKey =
        ParameterKeys.NewValue(new Vector4(0.08f, 0.14f, 0.28f, 1f), "OceanSurfaceShader.SkyZenithColor");

    public static readonly ValueParameterKey<Vector4> SkyHorizonColorKey =
        ParameterKeys.NewValue(new Vector4(0.82f, 0.42f, 0.24f, 1f), "OceanSurfaceShader.SkyHorizonColor");

    public static readonly ValueParameterKey<Vector4> SunColorKey =
        ParameterKeys.NewValue(new Vector4(1.0f, 0.68f, 0.38f, 1f), "OceanSurfaceShader.SunColor");

    public static readonly ValueParameterKey<Vector4> SunDirectionKey =
        ParameterKeys.NewValue(new Vector4(0.35f, 0.16f, 0.92f, 1f), "OceanSurfaceShader.SunDirection");

    public static readonly ValueParameterKey<Vector4> FoamColorKey =
        ParameterKeys.NewValue(new Vector4(0.86f, 0.92f, 0.96f, 1f), "OceanSurfaceShader.FoamColor");

    public static readonly ValueParameterKey<float> WakeTimeKey =
        ParameterKeys.NewValue(0f, "TorpedoWakeShader.WakeTime");

    public static readonly ValueParameterKey<float> WakeAgeKey =
        ParameterKeys.NewValue(0f, "TorpedoWakeShader.WakeAge");

    public static readonly ValueParameterKey<float> WakeFlowSpeedKey =
        ParameterKeys.NewValue(2.4f, "TorpedoWakeShader.FlowSpeed");

    public static readonly ValueParameterKey<float> WakeTurbulenceKey =
        ParameterKeys.NewValue(0.65f, "TorpedoWakeShader.Turbulence");

    public static OceanLightingParams FromEnvironment(EnvironmentState environment)
    {
        float seaState = Math.Clamp(environment.SeaState, 0f, 1f);

        return environment.TimeOfDay switch
        {
            TimeOfDay.TwilightDawn => new OceanLightingParams
            {
                DeepWaterColor = new Vector4(0.015f, 0.055f, 0.115f, 1f),
                ShallowScatterColor = new Vector4(0.05f, 0.20f, 0.26f, 1f),
                SkyZenithColor = new Vector4(0.08f, 0.13f, 0.27f, 1f),
                SkyHorizonColor = new Vector4(0.84f, 0.44f, 0.24f, 1f),
                SunColor = new Vector4(1.00f, 0.68f, 0.36f, 1f),
                SunDirection = new Vector4(0.35f, 0.15f, 0.92f, 1.00f),
                FoamColor = new Vector4(0.88f, 0.84f, 0.82f, 1f),
                SeaState = seaState,
                FoamThreshold = 0.62f,
                WaveScale = 0.045f,
            },
            TimeOfDay.MoonlitNight => new OceanLightingParams
            {
                DeepWaterColor = new Vector4(0.006f, 0.018f, 0.042f, 1f),
                ShallowScatterColor = new Vector4(0.018f, 0.068f, 0.105f, 1f),
                SkyZenithColor = new Vector4(0.015f, 0.028f, 0.065f, 1f),
                SkyHorizonColor = new Vector4(0.075f, 0.125f, 0.205f, 1f),
                SunColor = new Vector4(0.62f, 0.74f, 0.92f, 1f),
                SunDirection = new Vector4(-0.28f, 0.34f, 0.89f, 0.65f),
                FoamColor = new Vector4(0.46f, 0.56f, 0.68f, 1f),
                SeaState = seaState,
                FoamThreshold = 0.64f,
                WaveScale = 0.045f,
            },
            TimeOfDay.StormySea => new OceanLightingParams
            {
                DeepWaterColor = new Vector4(0.012f, 0.036f, 0.052f, 1f),
                ShallowScatterColor = new Vector4(0.038f, 0.125f, 0.140f, 1f),
                SkyZenithColor = new Vector4(0.09f, 0.11f, 0.13f, 1f),
                SkyHorizonColor = new Vector4(0.24f, 0.28f, 0.31f, 1f),
                SunColor = new Vector4(0.55f, 0.60f, 0.64f, 1f),
                SunDirection = new Vector4(0.20f, 0.42f, 0.88f, 0.25f),
                FoamColor = new Vector4(0.76f, 0.81f, 0.84f, 1f),
                SeaState = Math.Max(seaState, 0.75f),
                FoamThreshold = 0.52f,
                WaveScale = 0.052f,
            },
            _ => new OceanLightingParams
            {
                DeepWaterColor = new Vector4(0.018f, 0.075f, 0.135f, 1f),
                ShallowScatterColor = new Vector4(0.045f, 0.235f, 0.295f, 1f),
                SkyZenithColor = new Vector4(0.24f, 0.34f, 0.44f, 1f),
                SkyHorizonColor = new Vector4(0.56f, 0.64f, 0.70f, 1f),
                SunColor = new Vector4(0.92f, 0.94f, 0.96f, 1f),
                SunDirection = new Vector4(0.32f, 0.52f, 0.79f, 0.55f),
                FoamColor = new Vector4(0.86f, 0.91f, 0.95f, 1f),
                SeaState = seaState,
                FoamThreshold = 0.62f,
                WaveScale = 0.045f,
            },
        };
    }

    public static void ApplyOceanParameters(ParameterCollection parameters, in OceanLightingParams lighting, float waveTime)
    {
        parameters.Set(WaveTimeKey, waveTime);
        parameters.Set(SeaStateKey, lighting.SeaState);
        parameters.Set(WaveScaleKey, lighting.WaveScale);
        parameters.Set(FoamThresholdKey, lighting.FoamThreshold);
        parameters.Set(DeepWaterColorKey, lighting.DeepWaterColor);
        parameters.Set(ShallowScatterColorKey, lighting.ShallowScatterColor);
        parameters.Set(SkyZenithColorKey, lighting.SkyZenithColor);
        parameters.Set(SkyHorizonColorKey, lighting.SkyHorizonColor);
        parameters.Set(SunColorKey, lighting.SunColor);
        parameters.Set(SunDirectionKey, lighting.SunDirection);
        parameters.Set(FoamColorKey, lighting.FoamColor);
    }

    public static void ApplyWakeParameters(
        ParameterCollection parameters,
        float wakeTime,
        float wakeAge,
        float flowSpeed = 2.4f,
        float turbulence = 0.65f)
    {
        parameters.Set(WakeTimeKey, wakeTime);
        parameters.Set(WakeAgeKey, Math.Clamp(wakeAge, 0f, 1f));
        parameters.Set(WakeFlowSpeedKey, flowSpeed);
        parameters.Set(WakeTurbulenceKey, Math.Clamp(turbulence, 0f, 1f));
    }
}
