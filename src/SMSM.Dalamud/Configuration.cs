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

    /// <summary>Enable D2 Cinema Physical Bokeh (36-tap polygonal aperture + cat's eye + rim + CA).</summary>
    public bool CinemaBokehEnabled { get; set; } = true;

    /// <summary>Aperture blade count: 0=Circle, 5=Pentagon, 6=Hexagon, 8=Octagon.</summary>
    public int BokehBlades { get; set; } = 6;

    /// <summary>Aperture blade rotation angle in degrees (0..360).</summary>
    public float BokehRotationDeg { get; set; } = 15f;

    /// <summary>Blur disc radius multiplier (0.5..1.8).</summary>
    public float BokehRadiusScale { get; set; } = 1.15f;

    /// <summary>Highlight luminance boost factor (0..40).</summary>
    public float BokehHighlightBoost { get; set; } = 22f;

    /// <summary>Cat's-eye optical vignetting near screen edges (0..1).</summary>
    public float BokehCatsEye { get; set; } = 0.45f;

    /// <summary>Vintage soap-bubble rim emphasis on bokeh edges (0..1).</summary>
    public float BokehRimBubble { get; set; } = 0.25f;

    /// <summary>Lateral chromatic aberration on out-of-focus bokeh (0..1).</summary>
    public float BokehChromaticAberration { get; set; } = 0.20f;

    /// <summary>Phase 3: Enable Half-Resolution Compute SSGI + Contact SSAO.</summary>
    public bool SsgiEnabled { get; set; } = true;

    /// <summary>Indirect light bounce intensity (0..3.0).</summary>
    public float SsgiBounceIntensity { get; set; } = 1.25f;

    /// <summary>Contact ambient occlusion strength (0..1.5).</summary>
    public float SsgiAoIntensity { get; set; } = 0.75f;

    /// <summary>Screen-space trace radius in full-res pixels (16..180).</summary>
    public float SsgiRadiusPx { get; set; } = 80f;

    /// <summary>Max 3D interaction distance in meters (1..12).</summary>
    public float SsgiMaxDistance { get; set; } = 4.5f;

    /// <summary>Depth thickness rejection in meters (0.25..4.0).</summary>
    public float SsgiThickness { get; set; } = 1.2f;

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
