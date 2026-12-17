using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;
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
    public int Version { get; set; } = 2;

    // Master
    public bool Enabled { get; set; } = true;

    // Core r11.1 effects
    public TonePreset TonePreset { get; set; } = TonePreset.PresetA;
    public bool DitherEnabled { get; set; } = true;
    public SharpenLevel SharpenLevel { get; set; } = SharpenLevel.Light;
    public bool RadialSmsmEnabled { get; set; } = true;
    public BokehLevel BokehLevel { get; set; } = BokehLevel.Strong;
    public bool NormalShadowEnabled { get; set; } = true;
    public bool ShowCompareLabel { get; set; } = false;
    public bool DiagnosticBokehPurple { get; set; } = false;
    public bool DiagnosticStripDirectSun { get; set; } = false;

    // Legacy game-DoF D2 patch (kept false when using Compute Cinema DoF)
    public bool CinemaBokehEnabled { get; set; } = false;
    public float BokehRadiusScale { get; set; } = 1.15f;

    // SMSM Compute Physical Cinema DoF
    public bool ComputeDofEnabled { get; set; } = true;
    public bool ComputeDofOnlyInGPose { get; set; } = true;
    public bool ComputeDofAutoFocus { get; set; } = true;
    public bool ComputeDofTrackTarget { get; set; } = false;
    public float ComputeDofFocusX { get; set; } = 0.5f;
    public float ComputeDofFocusY { get; set; } = 0.5f;
    public float ComputeDofFocusDistance { get; set; } = 3.5f;
    public float ComputeDofApertureScale { get; set; } = 22f;
    public float ComputeDofMaxRadiusPx { get; set; } = 20f;
    public int BokehBlades { get; set; } = 6;
    public float BokehRotationDeg { get; set; } = 15f;
    public float BokehHighlightBoost { get; set; } = 14f;
    public float BokehCatsEye { get; set; } = 0.45f;
    public float BokehRimBubble { get; set; } = 0.30f;
    public float BokehChromaticAberration { get; set; } = 0.20f;

    // Phase 3: Compute SSGI + Contact SSAO
    public bool SsgiEnabled { get; set; } = true;
    public float SsgiBounceIntensity { get; set; } = 0.85f;
    public float SsgiAoIntensity { get; set; } = 0.65f;
    public float SsgiRadiusPx { get; set; } = 72f;
    public float SsgiMaxDistance { get; set; } = 4.0f;
    public float SsgiThickness { get; set; } = 1.15f;
    public int SsgiDebugMode { get; set; } = 0;

    // Feature 1: 3D Virtual Studio Lighting (Soft Fill + Rim Light)
    public bool StudioOnlyInGPose { get; set; } = false;
    public bool StudioFillEnabled { get; set; } = false;
    public float StudioFillIntensity { get; set; } = 0.55f;
    public Vector3 StudioFillColor { get; set; } = new(1.0f, 0.94f, 0.86f);
    public float StudioFillMaxDist { get; set; } = 6.0f;

    public bool StudioRimEnabled { get; set; } = false;
    public float StudioRimIntensity { get; set; } = 0.90f;
    public float StudioRimPower { get; set; } = 3.0f;
    public float StudioRimAzimuthDeg { get; set; } = 35f;
    public Vector3 StudioRimColor { get; set; } = new(0.85f, 0.92f, 1.0f);
    public float StudioRimMaxDist { get; set; } = 7.0f;

    // Feature 3: 3D Depth & Height Atmosphere Fog
    public bool FogEnabled { get; set; } = false;
    public float FogDensity { get; set; } = 0.25f;
    public float FogStartDist { get; set; } = 14f;
    public float FogMaxOpacity { get; set; } = 0.45f;
    public Vector3 FogColor { get; set; } = new(0.65f, 0.74f, 0.86f);
    public float FogHeightFalloff { get; set; } = 0.65f;

    // Feature 2: Physical Cinema Bloom & Anamorphic Flare
    public bool BloomEnabled { get; set; } = false;
    public float BloomThreshold { get; set; } = 1.15f;
    public float BloomSoftKnee { get; set; } = 0.50f;
    public float BloomIntensity { get; set; } = 0.45f;
    public float BloomRadius { get; set; } = 1.8f;
    public float AnamorphicStrength { get; set; } = 0.0f;
    public Vector3 AnamorphicTint { get; set; } = new(0.60f, 0.82f, 1.0f);

    // Feature 2: Film Color Grading + 3D .cube LUT + A/B Split Compare
    public float ColorTemp { get; set; } = 0.0f;
    public float ColorTint { get; set; } = 0.0f;
    public float Saturation { get; set; } = 1.0f;
    public float Contrast { get; set; } = 1.0f;
    public float Vignette { get; set; } = 0.0f;
    public float FilmGrain { get; set; } = 0.0f;
    public float SplitStrength { get; set; } = 0.0f;
    public Vector3 ShadowTint { get; set; } = new(0.82f, 0.90f, 1.0f);
    public Vector3 HighlightTint { get; set; } = new(1.0f, 0.93f, 0.84f);

    public bool LutEnabled { get; set; } = false;
    public string LutFilePath { get; set; } = string.Empty;
    public float LutIntensity { get; set; } = 0.85f;

    public bool SplitCompareEnabled { get; set; } = false;
    public float SplitCompareX { get; set; } = 0.50f;

    // Feature 1: Compute SSR & Rain Wet Ground Reflections
    public bool SsrEnabled { get; set; } = false;
    public bool SsrAutoRainWetness { get; set; } = true;
    public float SsrManualWetness { get; set; } = 0.0f;
    public float SsrStrength { get; set; } = 0.75f;
    public float SsrMaxDistance { get; set; } = 18f;
    public float SsrThickness { get; set; } = 0.75f;
    public bool SsrGroundOnly { get; set; } = true;
    public float SsrFresnelPower { get; set; } = 3.0f;

    // Auto Scene & Environment (ET / Weather) Profiles
    public bool EnableAutoProfiles { get; set; } = true;
    public bool AutoBypassInDuty { get; set; } = false;
    public bool AutoDisableShadowsInDuty { get; set; } = true;
    public bool AutoDisableSsgiInDuty { get; set; } = true;
    public bool AutoBoostInGPose { get; set; } = true;

    public bool EnableEnvAutoPresets { get; set; } = false;
    public string PresetForDay { get; set; } = string.Empty;
    public string PresetForDusk { get; set; } = string.Empty;
    public string PresetForNight { get; set; } = string.Empty;
    public string PresetForRain { get; set; } = string.Empty;

    // Saved named presets (Name -> ShareCode)
    public Dictionary<string, string> SavedPresets { get; set; } = new();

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

        SsgiEnabled = true;
        SsgiBounceIntensity = 0.85f;
        SsgiAoIntensity = 0.65f;
        SsgiRadiusPx = 72f;
        SsgiMaxDistance = 4.0f;
        SsgiThickness = 1.15f;
        SsgiDebugMode = 0;

        ComputeDofEnabled = true;
        ComputeDofOnlyInGPose = true;
        ComputeDofAutoFocus = true;
        ComputeDofFocusX = 0.5f;
        ComputeDofFocusY = 0.5f;
        ComputeDofApertureScale = 22f;
        ComputeDofMaxRadiusPx = 20f;

        StudioFillEnabled = false;
        StudioRimEnabled = false;
        FogEnabled = false;
        BloomEnabled = false;
        ColorTemp = 0f;
        ColorTint = 0f;
        Saturation = 1f;
        Contrast = 1f;
        Vignette = 0f;
        FilmGrain = 0f;
        SplitStrength = 0f;
    }

    public void ApplyPerformancePreset()
    {
        ApplyDefaultPreset();
        SharpenLevel = SharpenLevel.Off;
        RadialSmsmEnabled = false;
        NormalShadowEnabled = false;
        SsgiEnabled = false;
        ComputeDofEnabled = false;
    }

    public void ApplyCinemaPortraitPreset()
    {
        ApplyDefaultPreset();
        ComputeDofEnabled = true;
        ComputeDofOnlyInGPose = true;
        ComputeDofApertureScale = 26f;
        ComputeDofMaxRadiusPx = 24f;
        BokehBlades = 6;
        BokehHighlightBoost = 16f;
        StudioFillEnabled = true;
        StudioFillIntensity = 0.45f;
        StudioRimEnabled = true;
        StudioRimIntensity = 0.85f;
        BloomEnabled = true;
        BloomIntensity = 0.40f;
        AnamorphicStrength = 0.25f;
        Vignette = 0.25f;
        SplitStrength = 0.25f;
    }

    public string ExportShareCode()
    {
        var clone = JsonSerializer.SerializeToUtf8Bytes(this, ShareJsonOptions);
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            gz.Write(clone, 0, clone.Length);
        return "SMSM1:" + Convert.ToBase64String(ms.ToArray());
    }

    public bool TryImportShareCode(string code, out string message)
    {
        message = string.Empty;
        try
        {
            var trimmed = code.Trim();
            if (!trimmed.StartsWith("SMSM1:", StringComparison.Ordinal))
            {
                message = "无效分享码（需以 SMSM1: 开头）";
                return false;
            }

            var raw = Convert.FromBase64String(trimmed[6..]);
            using var ms = new MemoryStream(raw);
            using var gz = new GZipStream(ms, CompressionMode.Decompress);
            var imported = JsonSerializer.Deserialize<Configuration>(gz, ShareJsonOptions);
            if (imported == null)
            {
                message = "分享码解析失败";
                return false;
            }

            // Copy all visual settings while preserving user's own SavedPresets dictionary.
            var existingPresets = SavedPresets;
            foreach (var prop in typeof(Configuration).GetProperties())
            {
                if (!prop.CanRead || !prop.CanWrite || prop.Name == nameof(SavedPresets))
                    continue;
                prop.SetValue(this, prop.GetValue(imported));
            }
            SavedPresets = existingPresets;
            message = "导入成功";
            return true;
        }
        catch (Exception ex)
        {
            message = $"导入失败：{ex.Message}";
            return false;
        }
    }

    private static readonly JsonSerializerOptions ShareJsonOptions = new()
    {
        IncludeFields = true,
        WriteIndented = false,
    };
}
