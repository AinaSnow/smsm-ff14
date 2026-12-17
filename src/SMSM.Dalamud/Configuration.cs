using Dalamud.Configuration;

namespace SMSM.Dalamud;

public enum TonePreset
{
    R10 = 0,
    PresetA = 1,
}

public enum SharpenLevel
{
    Off = 0,
    Light = 1,
    Medium = 2,
    Strong = 3,
}

public enum BokehLevel
{
    Off = 0,
    Normal = 1,
    Strong = 2,
}

public enum SceneMode
{
    Normal = 0,
    GPose = 1,
    Duty = 2,
}

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>Master enable switch. When false, PSSetShader passes through vanilla shaders untouched.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Tone mapping preset: A (default) or R10.</summary>
    public TonePreset TonePreset { get; set; } = TonePreset.PresetA;

    /// <summary>Debanding dither in tone mapping and vignette shaders.</summary>
    public bool DitherEnabled { get; set; } = true;

    /// <summary>Adaptive unsharp mask level (0=Off, 1=Light, 2=Medium, 3=Strong).</summary>
    public SharpenLevel SharpenLevel { get; set; } = SharpenLevel.Light;

    /// <summary>8-tap jittered SMSM sun shafts vs game 4-tap radial blur.</summary>
    public bool RadialSmsmEnabled { get; set; } = true;

    /// <summary>GPose depth-of-field highlight bokeh level (0=Off, 1=Normal, 2=Strong) for legacy D1 mode.</summary>
    public BokehLevel BokehLevel { get; set; } = BokehLevel.Strong;

    /// <summary>Legacy game-DoF D2 patch (keep false when using SMSM Compute Cinema DoF).</summary>
    public bool CinemaBokehEnabled { get; set; } = false;

    /// <summary>SMSM Compute Physical Cinema DoF (replaces game DoF completely; turn off game DoF in GPose).</summary>
    public bool ComputeDofEnabled { get; set; } = true;

    /// <summary>Only activate Compute Cinema DoF inside GPose.</summary>
    public bool ComputeDofOnlyInGPose { get; set; } = true;

    /// <summary>Auto-focus on screen center depth.</summary>
    public bool ComputeDofAutoFocus { get; set; } = true;

    /// <summary>Manual focus distance in meters (0.5..40).</summary>
    public float ComputeDofFocusDistance { get; set; } = 3.5f;

    /// <summary>Aperture blur strength (4..65).</summary>
    public float ComputeDofApertureScale { get; set; } = 28f;

    /// <summary>Max bokeh disc radius in full-res pixels (8..42).</summary>
    public float ComputeDofMaxRadiusPx { get; set; } = 24f;

    /// <summary>Aperture blade count: 0=Circle, 5=Pentagon, 6=Hexagon, 8=Octagon.</summary>
    public int BokehBlades { get; set; } = 6;

    /// <summary>Aperture blade rotation angle in degrees (0..90).</summary>
    public float BokehRotationDeg { get; set; } = 15f;

    /// <summary>Legacy D2 blur disc radius multiplier.</summary>
    public float BokehRadiusScale { get; set; } = 1.15f;

    /// <summary>Highlight luminance boost factor (0..25).</summary>
    public float BokehHighlightBoost { get; set; } = 12f;

    /// <summary>Cat's-eye optical vignetting near screen edges (0..1).</summary>
    public float BokehCatsEye { get; set; } = 0.45f;

    /// <summary>Vintage soap-bubble rim emphasis on bokeh edges (0..1).</summary>
    public float BokehRimBubble { get; set; } = 0.35f;

    /// <summary>Lateral chromatic aberration on out-of-focus bokeh (0..1).</summary>
    public float BokehChromaticAberration { get; set; } = 0.25f;

    /// <summary>Phase 3: Enable Half-Resolution Compute SSGI + Contact SSAO.</summary>
    public bool SsgiEnabled { get; set; } = true;

    /// <summary>Indirect light bounce intensity (0..3.0).</summary>
    public float SsgiBounceIntensity { get; set; } = 0.85f;

    /// <summary>Contact ambient occlusion strength (0..1.5).</summary>
    public float SsgiAoIntensity { get; set; } = 0.65f;

    /// <summary>Screen-space trace radius in full-res pixels (16..180).</summary>
    public float SsgiRadiusPx { get; set; } = 72f;

    /// <summary>Max 3D interaction distance in meters (1..12).</summary>
    public float SsgiMaxDistance { get; set; } = 4.0f;

    /// <summary>Depth thickness rejection in meters (0.25..4.0).</summary>
    public float SsgiThickness { get; set; } = 1.15f;

    /// <summary>SSGI debug view: 0=Normal Blend, 1=Indirect GI Only, 2=Contact AO Only.</summary>
    public int SsgiDebugMode { get; set; } = 0;

    /// <summary>Automatically disable Compute SSGI inside instanced duties for maximum FPS.</summary>
    public bool AutoDisableSsgiInDuty { get; set; } = true;

    /// <summary>Screen-space directional normal contact shadows under sunlight.</summary>
    public bool NormalShadowEnabled { get; set; } = true;

    /// <summary>Top-left on-screen status label (A D S R B N).</summary>
    public bool ShowCompareLabel { get; set; } = false;

    /// <summary>Diagnostic: tint GPose DoF blur pass purple.</summary>
    public bool DiagnosticBokehPurple { get; set; } = false;

    /// <summary>Diagnostic: strip direct sunlight to prove normal shadow shaders run.</summary>
    public bool DiagnosticStripDirectSun { get; set; } = false;

    /// <summary>Enable automatic scene profile overrides (GPose / Duty).</summary>
    public bool EnableAutoProfiles { get; set; } = true;

    /// <summary>Automatically bypass all shader replacements inside instanced duties for maximum FPS.</summary>
    public bool AutoBypassInDuty { get; set; } = false;

    /// <summary>Automatically disable normal shadows inside instanced duties while keeping tone/dither/sharpen.</summary>
    public bool AutoDisableShadowsInDuty { get; set; } = true;

    /// <summary>Automatically boost GPose bokeh (Strong) and normal shadows (On) when entering GPose.</summary>
    public bool AutoBoostInGPose { get; set; } = true;

    public void ApplyDefaultPreset()
    {
        Enabled = true;
        TonePreset = TonePreset.PresetA;
        DitherEnabled = true;
        SharpenLevel = SharpenLevel.Light;
        RadialSmsmEnabled = true;
        BokehLevel = BokehLevel.Strong;
        NormalShadowEnabled = true;
        ShowCompareLabel = false;
        DiagnosticBokehPurple = false;
        DiagnosticStripDirectSun = false;
    }

    public void ApplyPerformancePreset()
    {
        Enabled = true;
        TonePreset = TonePreset.PresetA;
        DitherEnabled = true;
        SharpenLevel = SharpenLevel.Off;
        RadialSmsmEnabled = false;
        BokehLevel = BokehLevel.Normal;
        NormalShadowEnabled = false;
        DiagnosticBokehPurple = false;
        DiagnosticStripDirectSun = false;
    }

    public void ApplyGPosePreset()
    {
        Enabled = true;
        TonePreset = TonePreset.PresetA;
        DitherEnabled = true;
        SharpenLevel = SharpenLevel.Light;
        RadialSmsmEnabled = true;
        BokehLevel = BokehLevel.Strong;
        NormalShadowEnabled = true;
        DiagnosticBokehPurple = false;
        DiagnosticStripDirectSun = false;
    }
}
