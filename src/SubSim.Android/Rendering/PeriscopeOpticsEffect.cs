using Stride.Rendering;
using Stride.Rendering.Images;
using SubSim.Core.Submarine;
using SubSim.Core.World;

namespace SubSim.Android.Rendering;

/// <summary>
/// Full-screen WWII attack-periscope optics post-processing effect backed by <c>PeriscopeOpticsShader.sdsl</c>.
/// Performs zero heap allocations in <see cref="DrawCore"/>.
/// </summary>
public sealed class PeriscopeOpticsEffect : ImageEffect
{
    private static readonly ValueParameterKey<float> ZoomLevelKey =
        ParameterKeys.NewValue(1.5f, "PeriscopeOpticsShader.ZoomLevel");

    private static readonly ValueParameterKey<float> WaterDropAmountKey =
        ParameterKeys.NewValue(0f, "PeriscopeOpticsShader.WaterDropAmount");

    private static readonly ValueParameterKey<float> BearingDegKey =
        ParameterKeys.NewValue(0f, "PeriscopeOpticsShader.BearingDeg");

    private static readonly ValueParameterKey<float> TimeKey =
        ParameterKeys.NewValue(0f, "PeriscopeOpticsShader.Time");

    private static readonly ValueParameterKey<float> AspectRatioKey =
        ParameterKeys.NewValue(16f / 9f, "PeriscopeOpticsShader.AspectRatio");

    private static readonly ValueParameterKey<float> VignetteRadiusKey =
        ParameterKeys.NewValue(0.46f, "PeriscopeOpticsShader.VignetteRadius");

    private static readonly ValueParameterKey<float> ReticleOpacityKey =
        ParameterKeys.NewValue(0.82f, "PeriscopeOpticsShader.ReticleOpacity");

    private ImageEffectShader? _shader;

    /// <summary>Optical magnification factor (typically 1.5x wide or 6.0x attack zoom).</summary>
    public float ZoomLevel { get; set; } = 1.5f;

    /// <summary>Normalized water-droplet sheet coverage on the lens [0..1].</summary>
    public float WaterDropAmount { get; set; }

    /// <summary>Current periscope bearing in degrees [0..360).</summary>
    public float BearingDeg { get; set; }

    /// <summary>Elapsed simulation time in seconds for animated droplet flow.</summary>
    public float Time { get; set; }

    /// <summary>Fallback viewport aspect ratio if output dimensions are unavailable.</summary>
    public float AspectRatio { get; set; } = 16f / 9f;

    /// <summary>Normalized circular ocular radius in vertical-UV units.</summary>
    public float VignetteRadius { get; set; } = 0.46f;

    /// <summary>Etched stadimeter reticle opacity [0..1].</summary>
    public float ReticleOpacity { get; set; } = 0.82f;

    /// <summary>
    /// Updates optics parameters from live simulation state with zero allocations.
    /// </summary>
    public void UpdateFromState(SubmarineState submarine, EnvironmentState environment, float elapsedSeconds, float bearingDeg)
    {
        Time = elapsedSeconds;
        BearingDeg = bearingDeg;

        // Sea spray increases with sea state and when the lens is skimming near wave height (<= 55 ft).
        float seaSpray = Math.Clamp(environment.SeaState, 0f, 1f) * 0.65f;
        float washFactor = submarine.PeriscopeRaised
            ? Math.Clamp((submarine.DepthFeet - 30f) / 30f, 0f, 1f) * 0.55f
            : 1f;
        WaterDropAmount = Math.Clamp(seaSpray + washFactor, 0f, 1f);
    }

    protected override void InitializeCore()
    {
        base.InitializeCore();
        _shader = ToLoadAndUnload(new ImageEffectShader("PeriscopeOpticsShader"));
    }

    protected override void DrawCore(RenderDrawContext context)
    {
        var input = GetSafeInput(0);
        var output = GetSafeOutput(0);
        if (input is null || output is null || _shader is null)
        {
            return;
        }

        float aspect = output.Height > 0 ? (float)output.Width / output.Height : AspectRatio;

        var parameters = _shader.Parameters;
        parameters.Set(ZoomLevelKey, Math.Clamp(ZoomLevel, 1.5f, 6.0f));
        parameters.Set(WaterDropAmountKey, Math.Clamp(WaterDropAmount, 0f, 1f));
        parameters.Set(BearingDegKey, BearingDeg);
        parameters.Set(TimeKey, Time);
        parameters.Set(AspectRatioKey, aspect);
        parameters.Set(VignetteRadiusKey, VignetteRadius);
        parameters.Set(ReticleOpacityKey, Math.Clamp(ReticleOpacity, 0f, 1f));

        _shader.SetInput(0, input);
        _shader.SetOutput(output);
        _shader.Draw(context, Name);
    }
}
