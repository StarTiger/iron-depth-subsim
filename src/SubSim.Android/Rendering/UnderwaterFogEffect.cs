using Stride.Core.Mathematics;
using Stride.Rendering;
using Stride.Rendering.Images;
using SubSim.Core.Submarine;

namespace SubSim.Android.Rendering;

/// <summary>
/// Full-screen underwater depth-graded fog, caustic shimmer, depth-charge shockwave,
/// and battle-stations crimson tint post-process backed by <c>UnderwaterFogShader.sdsl</c>.
/// Performs zero heap allocations in <see cref="DrawCore"/>.
/// </summary>
public sealed class UnderwaterFogEffect : ImageEffect
{
    private static readonly ValueParameterKey<float> DepthFeetKey =
        ParameterKeys.NewValue(0f, "UnderwaterFogShader.DepthFeet");

    private static readonly ValueParameterKey<float> ShockwaveIntensityKey =
        ParameterKeys.NewValue(0f, "UnderwaterFogShader.ShockwaveIntensity");

    private static readonly ValueParameterKey<float> RedBattleTintKey =
        ParameterKeys.NewValue(0f, "UnderwaterFogShader.RedBattleTint");

    private static readonly ValueParameterKey<float> TimeKey =
        ParameterKeys.NewValue(0f, "UnderwaterFogShader.Time");

    private static readonly ValueParameterKey<Vector4> ShallowFogColorKey =
        ParameterKeys.NewValue(new Vector4(0.05f, 0.24f, 0.30f, 1f), "UnderwaterFogShader.ShallowFogColor");

    private static readonly ValueParameterKey<Vector4> AbyssFogColorKey =
        ParameterKeys.NewValue(new Vector4(0.01f, 0.04f, 0.08f, 1f), "UnderwaterFogShader.AbyssFogColor");

    private static readonly ValueParameterKey<Vector4> BattleTintColorKey =
        ParameterKeys.NewValue(new Vector4(0.55f, 0.08f, 0.06f, 1f), "UnderwaterFogShader.BattleTintColor");

    private ImageEffectShader? _shader;

    /// <summary>Current keel/camera depth in feet [0..600].</summary>
    public float DepthFeet { get; set; }

    /// <summary>Depth-charge shockwave radial blur &amp; vignette intensity [0..1].</summary>
    public float ShockwaveIntensity { get; set; }

    /// <summary>Battle-stations crimson lighting tint intensity [0..1].</summary>
    public float RedBattleTint { get; set; }

    /// <summary>Elapsed simulation time in seconds for caustic shimmer and shockwave ripple.</summary>
    public float Time { get; set; }

    public Vector4 ShallowFogColor { get; set; } = new(0.05f, 0.24f, 0.30f, 1f);

    public Vector4 AbyssFogColor { get; set; } = new(0.01f, 0.04f, 0.08f, 1f);

    public Vector4 BattleTintColor { get; set; } = new(0.55f, 0.08f, 0.06f, 1f);

    /// <summary>
    /// Updates fog and battle-tint uniforms from live <see cref="SubmarineState"/> with zero allocations.
    /// </summary>
    public void UpdateFromState(SubmarineState submarine, float elapsedSeconds, float shockwaveIntensity = 0f, bool battleStations = false)
    {
        DepthFeet = Math.Clamp(submarine.DepthFeet, SubmarineState.MinDepthFeet, SubmarineState.MaxDepthFeet);
        Time = elapsedSeconds;
        ShockwaveIntensity = Math.Clamp(shockwaveIntensity, 0f, 1f);

        float damageStress = submarine.ActiveBurstPipes > 0 || submarine.ActiveSparkingConduits > 0 ? 0.35f : 0f;
        RedBattleTint = battleStations ? Math.Max(0.45f, damageStress) : damageStress;
    }

    protected override void InitializeCore()
    {
        base.InitializeCore();
        _shader = ToLoadAndUnload(new ImageEffectShader("UnderwaterFogShader"));
    }

    protected override void DrawCore(RenderDrawContext context)
    {
        var input = GetSafeInput(0);
        var output = GetSafeOutput(0);
        if (input is null || output is null || _shader is null)
        {
            return;
        }

        var parameters = _shader.Parameters;
        parameters.Set(DepthFeetKey, Math.Clamp(DepthFeet, 0f, 600f));
        parameters.Set(ShockwaveIntensityKey, Math.Clamp(ShockwaveIntensity, 0f, 1f));
        parameters.Set(RedBattleTintKey, Math.Clamp(RedBattleTint, 0f, 1f));
        parameters.Set(TimeKey, Time);
        parameters.Set(ShallowFogColorKey, ShallowFogColor);
        parameters.Set(AbyssFogColorKey, AbyssFogColor);
        parameters.Set(BattleTintColorKey, BattleTintColor);

        _shader.SetInput(0, input);
        _shader.SetOutput(output);
        _shader.Draw(context, Name);
    }
}
