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

    // Phase 3: Compute SSGI + Contact SSAO + Temporal Reprojection
    public bool SsgiEnabled { get; set; } = true;
    public float SsgiBounceIntensity { get; set; } = 0.85f;
    public float SsgiAoIntensity { get; set; } = 0.65f;
    public float SsgiRadiusPx { get; set; } = 72f;
    public float SsgiMaxDistance { get; set; } = 4.0f;
    public float SsgiThickness { get; set; } = 1.15f;
    public bool SsgiTemporalEnabled { get; set; } = true;
    public float SsgiTemporalBlend { get; set; } = 0.78f;
    public int SsgiDebugMode { get; set; } = 0;

    // r13: Screen-Space Contact Shadows (along Eorzea Sun/Moon 3D direction)
    public bool ContactShadowEnabled { get; set; } = true;
    public float ContactShadowIntensity { get; set; } = 0.45f;

    // Feature 1: 3D Virtual Studio Lighting (Soft Fill + Rim Light + 3-Light GPose Rig)
    public bool StudioOnlyInGPose { get; set; } = false;
    public int StudioAnchorMode { get; set; } = 0; // 0=Camera, 1=Self, 2=Target, 3=Head/Face Bone (Self/Target)
    public int StudioRimDirMode { get; set; } = 0; // 0=Camera-Relative, 1=World-Locked, 2=Auto-Track Sun/Moon (ET)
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

    // r14: 3-Light Draggable 3D Studio Rig (offsets relative to bound character/target in meters)
    public bool StudioRigEnabled { get; set; } = false;
    public bool ShowLightGizmo { get; set; } = false;
    public bool RigLight0Enabled { get; set; } = true;
    public Vector3 RigLight0Offset { get; set; } = new(1.4f, 0.8f, 1.2f);
    public Vector3 RigLight0Color { get; set; } = new(1.0f, 0.90f, 0.78f);
    public float RigLight0Intensity { get; set; } = 1.2f;
    public float RigLight0Radius { get; set; } = 4.5f;

    public bool RigLight1Enabled { get; set; } = true;
    public Vector3 RigLight1Offset { get; set; } = new(-1.5f, 0.6f, 0.8f);
    public Vector3 RigLight1Color { get; set; } = new(0.72f, 0.88f, 1.0f);
    public float RigLight1Intensity { get; set; } = 1.0f;
    public float RigLight1Radius { get; set; } = 4.5f;

    public bool RigLight2Enabled { get; set; } = false;
    public Vector3 RigLight2Offset { get; set; } = new(0.0f, 1.4f, -1.4f);
    public Vector3 RigLight2Color { get; set; } = new(1.0f, 0.78f, 0.88f);
    public float RigLight2Intensity { get; set; } = 1.2f;
    public float RigLight2Radius { get; set; } = 4.5f;

    // r14: 3D Depth-Occluded Volumetric God Rays
    public bool GodRayEnabled { get; set; } = false;
    public float GodRayIntensity { get; set; } = 0.55f;
    public Vector3 GodRayColor { get; set; } = new(1.0f, 0.88f, 0.68f);

    // Feature 3: 3D Depth & Height Atmosphere Fog
    public bool FogEnabled { get; set; } = false;
    public bool FogAutoAdaptEnabled { get; set; } = true;
    public float FogDensity { get; set; } = 0.12f;
    public float FogStartDist { get; set; } = 24f;
    public float FogMaxOpacity { get; set; } = 0.25f;
    public Vector3 FogColor { get; set; } = new(0.65f, 0.74f, 0.86f);
    public float FogHeightFalloff { get; set; } = 0.70f;

    // Feature 2: Physical Cinema Bloom & Anamorphic Flare
    public bool BloomEnabled { get; set; } = false;
    public float BloomThreshold { get; set; } = 1.15f;
    public float BloomSoftKnee { get; set; } = 0.50f;
    public float BloomIntensity { get; set; } = 0.45f;
    public float BloomRadius { get; set; } = 1.8f;
    public float AnamorphicStrength { get; set; } = 0.0f;
    public Vector3 AnamorphicTint { get; set; } = new(0.60f, 0.82f, 1.0f);
    public float HalationStrength { get; set; } = 0.0f;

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

    // r17 Continuous ET & Weather Adaptive Film Tone (non-destructive offset over manual grading)
    public bool AdaptiveToneEnabled { get; set; } = true;
    public float AdaptiveToneStrength { get; set; } = 0.65f;

    public bool LutEnabled { get; set; } = false;
    public int BuiltInLutIndex { get; set; } = 0; // 0 = custom .cube file, 1..6 = built-in film LUTs
    public string LutFilePath { get; set; } = string.Empty;
    public float LutIntensity { get; set; } = 0.85f;

    public bool SplitCompareEnabled { get; set; } = false;
    public float SplitCompareX { get; set; } = 0.50f;

    // Feature 1: Compute SSR & r14/r15 Material-Aware / Temporal / Rain Wet Reflections
    public bool SsrEnabled { get; set; } = false;
    public bool SsrMaterialAware { get; set; } = true;
    public float SsrDryStrength { get; set; } = 0.65f;
    public bool SsrTemporalEnabled { get; set; } = true;
    public float SsrTemporalBlend { get; set; } = 0.80f;
    public bool SsrAutoRainWetness { get; set; } = true;
    public float SsrManualWetness { get; set; } = 0.0f;
    public float SsrStrength { get; set; } = 0.75f;
    public float SsrMaxDistance { get; set; } = 18f;
    public float SsrThickness { get; set; } = 0.75f;
    public bool SsrGroundOnly { get; set; } = true;
    public float SsrFresnelPower { get; set; } = 3.0f;

    // r15 Cinematic Per-Object Motion Blur (uses FF14 native sVelocity minus camera motion -> zero 3D nausea!)
    public bool ObjectMotionBlurEnabled { get; set; } = false;
    public float ObjectMotionBlurStrength { get; set; } = 0.75f;

    // r16 Dynamic Realistic Rain (Puddle Ripples + 3D Roof-Aware Sliding Lens Raindrops)
    public bool RainRipplesEnabled { get; set; } = true;
    public float RainRippleStrength { get; set; } = 0.75f;
    public bool RainPuddlesEnabled { get; set; } = true;
    public float RainPuddleStrength { get; set; } = 0.85f;
    public bool LensRaindropsEnabled { get; set; } = false;
    public float LensRaindropStrength { get; set; } = 0.65f;

    // r18 Experimental 3D World-Locked Eave Rain Curtains & Falling Droplets (driven by FF14 RoofMap height cliffs)
    public float RainCurtainStrength { get; set; } = 0.85f;
    public bool RainHazeEnabled { get; set; }
    public float RainHazeStrength { get; set; } = 0.75f;
    public bool EaveRainDripsEnabled { get; set; } = false;
    public float EaveRainDripStrength { get; set; } = 0.85f;
    // r18 Route A: redirect the native 256x256 roof-map producer draws into a self-built 2048x2048 R16G16_UNORM target
    public bool RoofMapHiResRedirect { get; set; } = true;

    // r18 Phase 2: weather.shpk PS0/PS1 shader takeover (smoothly suppresses native rain streaks when SMSM custom rain is active)
    public bool NativeRainTakeoverEnabled { get; set; } = true;

    // r18.5 Self-built 2048x2048 world-anchored occlusion map (0.05 m cells; refines native 256x256 RoofMap)
    public bool WorldRoofEnabled { get; set; } = false;

    // r17 4-Pillar Hardware-Masked Physical Thin Snow (RoofMap + MatID>=128 + PreWaterDepth + Slope)
    public bool AutoSnowAccumulationEnabled { get; set; } = true;
    public float SnowAccumulationStrength { get; set; } = 0.65f;
    public float ManualSnowCoverage { get; set; } = 0.0f;
    public float SnowSparkleIntensity { get; set; } = 0.28f;

    // r16 160x90x64 3D Froxel Volumetric Fog (Sun Mie + 3 Virtual Studio Rig Lights scattering)
    public bool FroxelFogEnabled { get; set; } = false;
    public float FroxelDensity { get; set; } = 0.45f;
    public float FroxelAnisotropy { get; set; } = 0.68f;
    public float FroxelLightScatter { get; set; } = 0.85f;
    public float FroxelNoiseFlow { get; set; } = 0.45f;

    // r14 Screen-Space Skin Subsurface Scattering (SSSS, driven by FF14 G-Buffer t4.b)
    public bool SsssEnabled { get; set; } = true;
    public float SsssIntensity { get; set; } = 0.40f;
    public float SsssRadius { get; set; } = 1.10f;

    // r14 3D Local Subject / Background / Sky Exposure Mask (backlit portrait lifesaver)
    public bool LocalMaskEnabled { get; set; } = false;
    public float LocalMaskRadius { get; set; } = 2.6f;
    public float LocalMaskFeather { get; set; } = 1.2f;
    public float LocalSubjectExposure { get; set; } = 0.25f;
    public float LocalBackgroundExposure { get; set; } = -0.20f;
    public float LocalSkyExposure { get; set; } = -0.35f;

    // Auto Scene, Cutscene Cinema Mode, Zone Presets, Hotkeys & Dynamic Perf Guard
    public bool EnableAutoProfiles { get; set; } = true;
    public bool AutoBypassInDuty { get; set; } = false;
    public bool AutoDisableShadowsInDuty { get; set; } = true;
    public bool AutoDisableSsgiInDuty { get; set; } = true;
    public bool AutoBoostInGPose { get; set; } = true;
    public float PresetTransitionSeconds { get; set; } = 2.5f;

    public bool CutsceneCinemaEnabled { get; set; } = false;
    public float CutsceneLetterboxHeight { get; set; } = 0.11f;
    public string PresetForCutscene { get; set; } = string.Empty;

    public bool EnableZoneAutoPresets { get; set; } = false;
    public Dictionary<uint, string> ZonePresets { get; set; } = new();

    public bool EnableHotkeys { get; set; } = false;
    public bool EnableDynamicPerfGuard { get; set; } = false;
    public float PerfGuardMinFps { get; set; } = 45f;
    public bool AllowPathSignatureFallback { get; set; } = false;

    public bool EnableEnvAutoPresets { get; set; } = false;
    public string PresetForDawn { get; set; } = string.Empty;
    public string PresetForDay { get; set; } = string.Empty;
    public string PresetForDusk { get; set; } = string.Empty;
    public string PresetForNight { get; set; } = string.Empty;
    public string PresetForRain { get; set; } = string.Empty;
    public string PresetForSnow { get; set; } = string.Empty;
    public string PresetForFog { get; set; } = string.Empty;
    public string PresetForExotic { get; set; } = string.Empty;

    // Saved named presets (Name -> ShareCode)
    public Dictionary<string, string> SavedPresets { get; set; } = new();

    public readonly record struct OfficialPresetMeta(string Name, string ShortTag, string Description);

    public static readonly OfficialPresetMeta[] OfficialEnvPresetCatalog =
    [
        new("官方·清晨朝霞", "清晨 05:00-07:30", "柔和玫瑰晨雾、日出体积光柱与清爽晨风通透感"),
        new("官方·晴日通透", "白天 07:30-16:30", "清澈高透日光、轻盈远景空气感与真实材质反光"),
        new("官方·黄金日落", "黄昏 16:30-19:30", "珊瑚暖金晚霞、丁达尔斜阳与 35mm 温暖红晕"),
        new("官方·霓虹星夜", "深夜 19:30-05:00", "深邃靛蓝夜空、冷月光柱、立体灯晕与胶片高光"),
        new("官方·雨夜镜面", "雨天自动切换", "屋檐感知镜面水洼、雨滴涟漪与镜头滑落雨滴"),
        new("官方·雪境冬日", "雪天自动切换", "冷冽冬日空气、四支柱硬件薄雪与近景冰晶微闪"),
        new("官方·薄雾幽林", "薄雾/阴云切换", "通透柔雾层次、轻柔林间散射与干净暗部反差"),
        new("官方·异界星海", "宇宙/异界/磁暴", "零日光灰雾干扰、保真原生星海黑位与通透人像"),
    ];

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
        SsgiTemporalEnabled = true;
        SsgiTemporalBlend = 0.78f;
        SsgiDebugMode = 0;

        ContactShadowEnabled = true;
        ContactShadowIntensity = 0.42f;

        ComputeDofEnabled = true;
        ComputeDofOnlyInGPose = true;
        ComputeDofAutoFocus = true;
        ComputeDofFocusX = 0.5f;
        ComputeDofFocusY = 0.5f;
        ComputeDofApertureScale = 20f;
        ComputeDofMaxRadiusPx = 18f;
        BokehBlades = 0;
        BokehRotationDeg = 0f;
        BokehHighlightBoost = 12f;
        BokehCatsEye = 0.30f;
        BokehRimBubble = 0.15f;
        BokehChromaticAberration = 0.10f;

        StudioFillEnabled = false;
        StudioRimEnabled = false;
        StudioRigEnabled = false;
        RigLight0Enabled = false;
        RigLight1Enabled = false;
        RigLight2Enabled = false;

        GodRayEnabled = true;
        GodRayIntensity = 0.42f;
        GodRayColor = new Vector3(1.0f, 0.90f, 0.74f);

        FogEnabled = false;
        FogDensity = 0.06f;
        FogStartDist = 28f;
        FogMaxOpacity = 0.14f;
        FogColor = new Vector3(0.68f, 0.78f, 0.92f);
        FogHeightFalloff = 0.78f;
        FogAutoAdaptEnabled = true;

        FroxelFogEnabled = true;
        FroxelDensity = 0.14f;
        FroxelAnisotropy = 0.70f;
        FroxelLightScatter = 0.60f;
        FroxelNoiseFlow = 0.32f;

        BloomEnabled = true;
        BloomIntensity = 0.22f;
        BloomThreshold = 1.32f;
        BloomRadius = 1.65f;
        AnamorphicStrength = 0.0f;
        AnamorphicTint = new Vector3(0.58f, 0.82f, 1.0f);
        HalationStrength = 0.12f;

        SsrEnabled = true;
        SsrMaterialAware = true;
        SsrDryStrength = 0.62f;
        SsrTemporalEnabled = true;
        SsrTemporalBlend = 0.80f;
        SsrAutoRainWetness = true;
        SsrManualWetness = 0.0f;
        SsrGroundOnly = true;
        SsrStrength = 0.72f;
        SsrMaxDistance = 20f;
        SsrThickness = 0.75f;
        SsrFresnelPower = 3.0f;

        ObjectMotionBlurEnabled = false;
        ObjectMotionBlurStrength = 0.55f;

        RainRipplesEnabled = true;
        RainRippleStrength = 0.75f;
        RainPuddlesEnabled = true;
        RainPuddleStrength = 0.85f;
        LensRaindropsEnabled = false;
        LensRaindropStrength = 0.60f;
        RainHazeEnabled = false;
        EaveRainDripsEnabled = false;
        WorldRoofEnabled = false;
        RainCurtainStrength = 0.85f;
        RainHazeStrength = 0.75f;
        EaveRainDripStrength = 0.85f;

        AutoSnowAccumulationEnabled = true;
        SnowAccumulationStrength = 0.68f;
        ManualSnowCoverage = 0.0f;
        SnowSparkleIntensity = 0.28f;

        SsssEnabled = true;
        SsssIntensity = 0.40f;
        SsssRadius = 1.10f;

        LocalMaskEnabled = false;
        LocalMaskRadius = 2.6f;
        LocalMaskFeather = 1.2f;
        LocalSubjectExposure = 0.25f;
        LocalBackgroundExposure = -0.20f;
        LocalSkyExposure = -0.35f;

        ColorTemp = 0f;
        ColorTint = 0f;
        Saturation = 1.03f;
        Contrast = 1.02f;
        Vignette = 0f;
        FilmGrain = 0f;
        SplitStrength = 0f;
        AdaptiveToneEnabled = true;
        AdaptiveToneStrength = 0.65f;

        LutEnabled = false;
        BuiltInLutIndex = 0;
        LutIntensity = 0.75f;
    }

    public void ApplyFreshAnimePreset()
    {
        ApplyDefaultPreset();
        SsgiBounceIntensity = 0.78f;
        SsgiAoIntensity = 0.55f;
        ContactShadowIntensity = 0.34f;
        SsssIntensity = 0.44f;
        GodRayIntensity = 0.36f;
        FroxelFogEnabled = true;
        FroxelDensity = 0.10f;
        FroxelLightScatter = 0.48f;
        BloomEnabled = true;
        BloomIntensity = 0.26f;
        BloomThreshold = 1.26f;
        BloomRadius = 1.75f;
        HalationStrength = 0.08f;
        ColorTemp = -0.07f;
        ColorTint = -0.02f;
        Saturation = 1.07f;
        Contrast = 1.03f;
        Vignette = 0f;
        FilmGrain = 0f;
        SplitStrength = 0.18f;
        ShadowTint = new Vector3(0.84f, 0.94f, 1.0f);
        HighlightTint = new Vector3(1.0f, 0.97f, 0.94f);
        AdaptiveToneEnabled = true;
        AdaptiveToneStrength = 0.45f;
    }

    public void ApplyPerformancePreset()
    {
        ApplyDefaultPreset();
        AdaptiveToneEnabled = false;
        FogAutoAdaptEnabled = false;
        SharpenLevel = SharpenLevel.Off;
        RadialSmsmEnabled = false;
        NormalShadowEnabled = false;
        ContactShadowEnabled = false;
        GodRayEnabled = false;
        BloomEnabled = false;
        SsgiEnabled = false;
        ComputeDofEnabled = false;
        SsrEnabled = false;
        SsssEnabled = false;
        FroxelFogEnabled = false;
        FogEnabled = false;
        RainRipplesEnabled = false;
        RainPuddlesEnabled = false;
        LensRaindropsEnabled = false;
        RainHazeEnabled = false;
        EaveRainDripsEnabled = false;
        WorldRoofEnabled = false;
        AutoSnowAccumulationEnabled = false;
        ManualSnowCoverage = 0.0f;
        ObjectMotionBlurEnabled = false;
        Saturation = 1.0f;
        Contrast = 1.0f;
    }

    public void ApplyCinemaPortraitPreset()
    {
        ApplyDefaultPreset();
        ComputeDofEnabled = true;
        ComputeDofOnlyInGPose = true;
        ComputeDofApertureScale = 26f;
        ComputeDofMaxRadiusPx = 24f;
        BokehBlades = 6;
        BokehRotationDeg = 15f;
        BokehHighlightBoost = 16f;
        BokehCatsEye = 0.45f;
        BokehRimBubble = 0.28f;
        StudioFillEnabled = true;
        StudioFillIntensity = 0.42f;
        StudioFillColor = new Vector3(1.0f, 0.95f, 0.89f);
        StudioRimEnabled = true;
        StudioRimIntensity = 0.78f;
        StudioRimColor = new Vector3(1.0f, 0.86f, 0.70f);
        GodRayEnabled = true;
        GodRayIntensity = 0.45f;
        FroxelFogEnabled = true;
        FroxelDensity = 0.24f;
        FroxelAnisotropy = 0.72f;
        FroxelLightScatter = 0.92f;
        FroxelNoiseFlow = 0.32f;
        BloomEnabled = true;
        BloomIntensity = 0.36f;
        BloomThreshold = 1.18f;
        AnamorphicStrength = 0.22f;
        HalationStrength = 0.26f;
        ColorTemp = 0.06f;
        Saturation = 1.04f;
        Contrast = 1.05f;
        Vignette = 0.22f;
        FilmGrain = 0.010f;
        SplitStrength = 0.24f;
        ShadowTint = new Vector3(0.76f, 0.86f, 0.98f);
        HighlightTint = new Vector3(1.0f, 0.91f, 0.80f);
        SsssEnabled = true;
        SsssIntensity = 0.48f;
        SsssRadius = 1.20f;
        ObjectMotionBlurEnabled = false;
        LensRaindropsEnabled = false;
    }

    /// <summary>
    /// Populates 7 cohesive FF14-calibrated presets (Dawn / Day / Dusk / Night / Rain / Snow / Fog) and binds them to ET/Weather auto-switching.
    /// </summary>
    public void InstallOfficialEnvPresetSuite()
    {
        const string nameDawn = "官方·清晨朝霞";
        const string nameDay = "官方·晴日通透";
        const string nameDusk = "官方·黄金日落";
        const string nameNight = "官方·霓虹星夜";
        const string nameRain = "官方·雨夜镜面";
        const string nameSnow = "官方·雪境冬日";
        const string nameFog = "官方·薄雾幽林";
        const string nameExotic = "官方·异界星海";

        // 0. Dawn (05:00-07:30): Soft rose-blue morning mist, crisp sunrise God Rays, fresh morning air.
        var dawn = new Configuration();
        dawn.ApplyDefaultPreset();
        dawn.AdaptiveToneEnabled = false;
        dawn.SsgiEnabled = true; dawn.SsgiBounceIntensity = 0.85f; dawn.SsgiAoIntensity = 0.65f;
        dawn.ContactShadowEnabled = true; dawn.ContactShadowIntensity = 0.42f;
        dawn.SsssEnabled = true; dawn.SsssIntensity = 0.44f; dawn.SsssRadius = 1.12f;
        dawn.GodRayEnabled = true; dawn.GodRayIntensity = 0.56f; dawn.GodRayColor = new Vector3(1.0f, 0.88f, 0.78f);
        dawn.FogEnabled = true; dawn.FogDensity = 0.07f; dawn.FogStartDist = 26f; dawn.FogMaxOpacity = 0.16f;
        dawn.FogColor = new Vector3(0.76f, 0.78f, 0.90f); dawn.FogHeightFalloff = 0.76f;
        dawn.FroxelFogEnabled = true; dawn.FroxelDensity = 0.18f; dawn.FroxelAnisotropy = 0.72f; dawn.FroxelLightScatter = 0.72f; dawn.FroxelNoiseFlow = 0.35f;
        dawn.BloomEnabled = true; dawn.BloomIntensity = 0.28f; dawn.BloomThreshold = 1.25f; dawn.BloomRadius = 1.75f;
        dawn.AnamorphicStrength = 0.08f; dawn.HalationStrength = 0.20f;
        dawn.ColorTemp = 0.05f; dawn.ColorTint = 0.02f; dawn.Saturation = 1.05f; dawn.Contrast = 1.02f; dawn.Vignette = 0.10f;
        dawn.SplitStrength = 0.20f; dawn.ShadowTint = new Vector3(0.82f, 0.88f, 1.0f); dawn.HighlightTint = new Vector3(1.0f, 0.92f, 0.86f);
        dawn.SsrEnabled = true; dawn.SsrMaterialAware = true; dawn.SsrDryStrength = 0.62f;
        dawn.SsrAutoRainWetness = true; dawn.SsrManualWetness = 0f; dawn.SsrStrength = 0.70f;
        dawn.RainRipplesEnabled = true; dawn.RainRippleStrength = 0.75f; dawn.LensRaindropsEnabled = false;
        dawn.ObjectMotionBlurEnabled = false;
        SavedPresets[nameDawn] = dawn.ExportShareCode();

        // 1. Day (07:30-16:30): Ultra-clear airy daylight with light aerial depth, real-sun God Rays & Material-Aware SSR.
        var day = new Configuration();
        day.ApplyDefaultPreset();
        day.AdaptiveToneEnabled = false;
        day.SsgiEnabled = true; day.SsgiBounceIntensity = 0.80f; day.SsgiAoIntensity = 0.65f;
        day.ContactShadowEnabled = true; day.ContactShadowIntensity = 0.42f;
        day.SsssEnabled = true; day.SsssIntensity = 0.40f; day.SsssRadius = 1.10f;
        day.GodRayEnabled = true; day.GodRayIntensity = 0.42f; day.GodRayColor = new Vector3(1.0f, 0.92f, 0.78f);
        day.FogEnabled = true; day.FogDensity = 0.05f; day.FogStartDist = 32f; day.FogMaxOpacity = 0.12f;
        day.FogColor = new Vector3(0.66f, 0.79f, 0.94f); day.FogHeightFalloff = 0.80f;
        day.FroxelFogEnabled = true; day.FroxelDensity = 0.14f; day.FroxelAnisotropy = 0.70f; day.FroxelLightScatter = 0.55f; day.FroxelNoiseFlow = 0.30f;
        day.BloomEnabled = true; day.BloomIntensity = 0.24f; day.BloomThreshold = 1.32f; day.BloomRadius = 1.6f;
        day.AnamorphicStrength = 0.0f; day.HalationStrength = 0.14f;
        day.ColorTemp = -0.05f; day.ColorTint = -0.02f; day.Saturation = 1.05f; day.Contrast = 1.03f; day.Vignette = 0.06f;
        day.SplitStrength = 0.14f; day.ShadowTint = new Vector3(0.86f, 0.94f, 1.0f); day.HighlightTint = new Vector3(1.0f, 0.98f, 0.95f);
        day.SsrEnabled = true; day.SsrMaterialAware = true; day.SsrDryStrength = 0.60f;
        day.SsrAutoRainWetness = true; day.SsrManualWetness = 0f; day.SsrStrength = 0.70f;
        day.RainRipplesEnabled = true; day.RainRippleStrength = 0.75f; day.LensRaindropsEnabled = false;
        day.ObjectMotionBlurEnabled = false;
        SavedPresets[nameDay] = day.ExportShareCode();

        // 2. Dusk (16:30-19:30): Coral-rose sunset transparency (zero murky olive haze!), vivid God Rays & 35mm halation.
        var dusk = new Configuration();
        dusk.ApplyDefaultPreset();
        dusk.AdaptiveToneEnabled = false;
        dusk.SsgiEnabled = true; dusk.SsgiBounceIntensity = 0.92f; dusk.SsgiAoIntensity = 0.68f;
        dusk.ContactShadowEnabled = true; dusk.ContactShadowIntensity = 0.45f;
        dusk.SsssEnabled = true; dusk.SsssIntensity = 0.45f; dusk.SsssRadius = 1.15f;
        dusk.GodRayEnabled = true; dusk.GodRayIntensity = 0.68f; dusk.GodRayColor = new Vector3(1.0f, 0.80f, 0.58f);
        dusk.FogEnabled = true; dusk.FogDensity = 0.07f; dusk.FogStartDist = 28f; dusk.FogMaxOpacity = 0.14f;
        dusk.FogColor = new Vector3(0.86f, 0.64f, 0.66f); dusk.FogHeightFalloff = 0.78f;
        dusk.FroxelFogEnabled = true; dusk.FroxelDensity = 0.18f; dusk.FroxelAnisotropy = 0.76f; dusk.FroxelLightScatter = 0.75f; dusk.FroxelNoiseFlow = 0.36f;
        dusk.BloomEnabled = true; dusk.BloomIntensity = 0.34f; dusk.BloomThreshold = 1.22f; dusk.BloomRadius = 1.85f;
        dusk.AnamorphicStrength = 0.14f; dusk.AnamorphicTint = new Vector3(1.0f, 0.82f, 0.64f); dusk.HalationStrength = 0.32f;
        dusk.ColorTemp = 0.16f; dusk.ColorTint = 0.02f; dusk.Saturation = 1.05f; dusk.Contrast = 1.04f; dusk.Vignette = 0.16f;
        dusk.SplitStrength = 0.26f; dusk.ShadowTint = new Vector3(0.76f, 0.82f, 0.98f); dusk.HighlightTint = new Vector3(1.0f, 0.88f, 0.76f);
        dusk.SsrEnabled = true; dusk.SsrMaterialAware = true; dusk.SsrDryStrength = 0.68f;
        dusk.SsrAutoRainWetness = true; dusk.SsrManualWetness = 0f; dusk.SsrStrength = 0.72f;
        dusk.RainRipplesEnabled = true; dusk.RainRippleStrength = 0.75f; dusk.LensRaindropsEnabled = false;
        dusk.ObjectMotionBlurEnabled = false;
        SavedPresets[nameDusk] = dusk.ExportShareCode();

        // 3. Night (19:30-05:00): Clean deep indigo blacks, moonlight shafts, Froxel lamp halos & CineStill 800T halation.
        var night = new Configuration();
        night.ApplyDefaultPreset();
        night.AdaptiveToneEnabled = false;
        night.SsgiEnabled = true; night.SsgiBounceIntensity = 1.10f; night.SsgiAoIntensity = 0.72f;
        night.ContactShadowEnabled = true; night.ContactShadowIntensity = 0.45f;
        night.SsssEnabled = true; night.SsssIntensity = 0.38f; night.SsssRadius = 1.10f;
        night.GodRayEnabled = true; night.GodRayIntensity = 0.38f; night.GodRayColor = new Vector3(0.72f, 0.84f, 1.0f);
        night.FogEnabled = true; night.FogDensity = 0.08f; night.FogStartDist = 24f; night.FogMaxOpacity = 0.18f;
        night.FogColor = new Vector3(0.14f, 0.22f, 0.38f); night.FogHeightFalloff = 0.76f;
        night.FroxelFogEnabled = true; night.FroxelDensity = 0.20f; night.FroxelAnisotropy = 0.65f; night.FroxelLightScatter = 0.88f; night.FroxelNoiseFlow = 0.36f;
        night.BloomEnabled = true; night.BloomIntensity = 0.38f; night.BloomThreshold = 1.18f; night.BloomRadius = 1.95f;
        night.AnamorphicStrength = 0.28f; night.AnamorphicTint = new Vector3(0.58f, 0.82f, 1.0f); night.HalationStrength = 0.40f;
        night.ColorTemp = -0.10f; night.ColorTint = 0.02f; night.Saturation = 1.04f; night.Contrast = 1.07f; night.Vignette = 0.20f;
        night.SplitStrength = 0.26f; night.ShadowTint = new Vector3(0.72f, 0.82f, 1.0f); night.HighlightTint = new Vector3(1.0f, 0.94f, 0.84f);
        night.SsrEnabled = true; night.SsrMaterialAware = true; night.SsrDryStrength = 0.75f;
        night.SsrAutoRainWetness = true; night.SsrManualWetness = 0f; night.SsrStrength = 0.78f;
        night.RainRipplesEnabled = true; night.RainRippleStrength = 0.75f; night.LensRaindropsEnabled = false;
        night.ObjectMotionBlurEnabled = false;
        SavedPresets[nameNight] = night.ExportShareCode();

        // 4. Rain: Roof-aware wet-stone Compute SSR puddles, rain ripples, 3D roof-aware lens raindrops & humid slate mist.
        var rain = new Configuration();
        rain.ApplyDefaultPreset();
        rain.AdaptiveToneEnabled = false;
        rain.SsgiEnabled = true; rain.SsgiBounceIntensity = 0.90f; rain.SsgiAoIntensity = 0.75f;
        rain.ContactShadowEnabled = true; rain.ContactShadowIntensity = 0.48f;
        rain.SsssEnabled = true; rain.SsssIntensity = 0.36f; rain.SsssRadius = 1.05f;
        rain.GodRayEnabled = false;
        rain.FogEnabled = true; rain.FogDensity = 0.12f; rain.FogStartDist = 20f; rain.FogMaxOpacity = 0.22f;
        rain.FogColor = new Vector3(0.42f, 0.52f, 0.64f); rain.FogHeightFalloff = 0.70f;
        rain.FroxelFogEnabled = true; rain.FroxelDensity = 0.32f; rain.FroxelAnisotropy = 0.62f; rain.FroxelLightScatter = 0.82f; rain.FroxelNoiseFlow = 0.50f;
        rain.BloomEnabled = true; rain.BloomIntensity = 0.34f; rain.BloomThreshold = 1.18f; rain.BloomRadius = 1.85f;
        rain.AnamorphicStrength = 0.22f; rain.AnamorphicTint = new Vector3(0.62f, 0.84f, 1.0f); rain.HalationStrength = 0.30f;
        rain.ColorTemp = -0.12f; rain.ColorTint = -0.02f; rain.Saturation = 0.96f; rain.Contrast = 1.07f; rain.Vignette = 0.22f;
        rain.SplitStrength = 0.28f; rain.ShadowTint = new Vector3(0.72f, 0.85f, 0.98f); rain.HighlightTint = new Vector3(0.95f, 0.98f, 1.0f);
        rain.SsrEnabled = true; rain.SsrMaterialAware = true; rain.SsrDryStrength = 0.65f;
        rain.SsrAutoRainWetness = true; rain.SsrManualWetness = 0f;
        rain.SsrStrength = 0.78f; rain.SsrMaxDistance = 22f; rain.SsrThickness = 0.75f; rain.SsrGroundOnly = true; rain.SsrFresnelPower = 2.8f;
        rain.RainRipplesEnabled = true; rain.RainRippleStrength = 0.82f;
        rain.RainPuddlesEnabled = true; rain.RainPuddleStrength = 0.90f;
        rain.RainHazeEnabled = true; rain.RainCurtainStrength = 0.85f; rain.RainHazeStrength = 0.42f;
        rain.EaveRainDripsEnabled = true; rain.EaveRainDripStrength = 0.90f;
        rain.NativeRainTakeoverEnabled = true;
        rain.LensRaindropsEnabled = true; rain.LensRaindropStrength = 0.60f;
        rain.ObjectMotionBlurEnabled = false;
        SavedPresets[nameRain] = rain.ExportShareCode();

        // 5. Snow / Blizzard: Crisp alpine winter air, 4-pillar hardware-masked thin snow + subtle ice sparkle.
        var snow = new Configuration();
        snow.ApplyDefaultPreset();
        snow.AdaptiveToneEnabled = false;
        snow.SsgiEnabled = true; snow.SsgiBounceIntensity = 0.88f; snow.SsgiAoIntensity = 0.68f;
        snow.ContactShadowEnabled = true; snow.ContactShadowIntensity = 0.44f;
        snow.SsssEnabled = true; snow.SsssIntensity = 0.40f; snow.SsssRadius = 1.10f;
        snow.GodRayEnabled = false;
        snow.FogEnabled = true; snow.FogDensity = 0.10f; snow.FogStartDist = 22f; snow.FogMaxOpacity = 0.20f;
        snow.FogColor = new Vector3(0.76f, 0.84f, 0.94f); snow.FogHeightFalloff = 0.74f;
        snow.FroxelFogEnabled = true; snow.FroxelDensity = 0.22f; snow.FroxelAnisotropy = 0.64f; snow.FroxelLightScatter = 0.70f; snow.FroxelNoiseFlow = 0.48f;
        snow.BloomEnabled = true; snow.BloomIntensity = 0.26f; snow.BloomThreshold = 1.32f; snow.BloomRadius = 1.70f;
        snow.AnamorphicStrength = 0.10f; snow.AnamorphicTint = new Vector3(0.75f, 0.88f, 1.0f); snow.HalationStrength = 0.16f;
        snow.ColorTemp = -0.10f; snow.ColorTint = 0.0f; snow.Saturation = 0.97f; snow.Contrast = 1.04f; snow.Vignette = 0.14f;
        snow.SplitStrength = 0.22f; snow.ShadowTint = new Vector3(0.76f, 0.87f, 1.0f); snow.HighlightTint = new Vector3(0.98f, 0.99f, 1.0f);
        snow.SsrEnabled = true; snow.SsrMaterialAware = true; snow.SsrDryStrength = 0.55f;
        snow.SsrAutoRainWetness = true; snow.SsrManualWetness = 0f; snow.SsrStrength = 0.65f;
        snow.AutoSnowAccumulationEnabled = true; snow.SnowAccumulationStrength = 0.80f; snow.SnowSparkleIntensity = 0.30f;
        snow.RainRipplesEnabled = true; snow.RainRippleStrength = 0.75f; snow.LensRaindropsEnabled = false;
        snow.ObjectMotionBlurEnabled = false;
        SavedPresets[nameSnow] = snow.ExportShareCode();

        // 6. Fog / Overcast Mist: Translucent layered forest mist with clean darks and soft crepuscular shafts.
        var fog = new Configuration();
        fog.ApplyDefaultPreset();
        fog.AdaptiveToneEnabled = false;
        fog.SsgiEnabled = true; fog.SsgiBounceIntensity = 0.82f; fog.SsgiAoIntensity = 0.72f;
        fog.ContactShadowEnabled = true; fog.ContactShadowIntensity = 0.46f;
        fog.SsssEnabled = true; fog.SsssIntensity = 0.38f; fog.SsssRadius = 1.08f;
        fog.GodRayEnabled = true; fog.GodRayIntensity = 0.36f; fog.GodRayColor = new Vector3(0.86f, 0.92f, 0.96f);
        fog.FogEnabled = true; fog.FogDensity = 0.12f; fog.FogStartDist = 18f; fog.FogMaxOpacity = 0.24f;
        fog.FogColor = new Vector3(0.62f, 0.70f, 0.76f); fog.FogHeightFalloff = 0.68f;
        fog.FroxelFogEnabled = true; fog.FroxelDensity = 0.28f; fog.FroxelAnisotropy = 0.62f; fog.FroxelLightScatter = 0.74f; fog.FroxelNoiseFlow = 0.52f;
        fog.BloomEnabled = true; fog.BloomIntensity = 0.26f; fog.BloomThreshold = 1.24f; fog.BloomRadius = 1.85f;
        fog.AnamorphicStrength = 0.06f; fog.HalationStrength = 0.14f;
        fog.ColorTemp = -0.06f; fog.ColorTint = -0.03f; fog.Saturation = 0.96f; fog.Contrast = 1.04f; fog.Vignette = 0.14f;
        fog.SplitStrength = 0.20f; fog.ShadowTint = new Vector3(0.76f, 0.86f, 0.90f); fog.HighlightTint = new Vector3(0.96f, 0.98f, 0.97f);
        fog.SsrEnabled = true; fog.SsrMaterialAware = true; fog.SsrDryStrength = 0.58f;
        fog.SsrAutoRainWetness = true; fog.SsrManualWetness = 0f; fog.SsrStrength = 0.68f;
        fog.RainRipplesEnabled = true; fog.RainRippleStrength = 0.75f; fog.LensRaindropsEnabled = false;
        fog.ObjectMotionBlurEnabled = false;
        SavedPresets[nameFog] = fog.ExportShareCode();

        // 7. Exotic / Cosmic / Otherworldly (Ultima Thule, Mare Lamentorum, The Tempest, Heritage Found, Astromagnetic Storms):
        // Preserves FF14's original alien/space palette with zero daytime sunbeams or hazy blue/violet fog washout.
        var exotic = new Configuration();
        exotic.ApplyDefaultPreset();
        exotic.AdaptiveToneEnabled = false;
        exotic.FogAutoAdaptEnabled = false;
        exotic.SsgiEnabled = true; exotic.SsgiBounceIntensity = 0.72f; exotic.SsgiAoIntensity = 0.65f;
        exotic.ContactShadowEnabled = true; exotic.ContactShadowIntensity = 0.38f;
        exotic.SsssEnabled = true; exotic.SsssIntensity = 0.40f; exotic.SsssRadius = 1.08f;
        exotic.GodRayEnabled = false;
        exotic.FogEnabled = false;
        exotic.FroxelFogEnabled = false;
        exotic.BloomEnabled = true; exotic.BloomIntensity = 0.28f; exotic.BloomThreshold = 1.28f; exotic.BloomRadius = 1.75f;
        exotic.AnamorphicStrength = 0.14f; exotic.AnamorphicTint = new Vector3(0.66f, 0.84f, 1.0f); exotic.HalationStrength = 0.18f;
        exotic.ColorTemp = 0.0f; exotic.ColorTint = 0.0f; exotic.Saturation = 1.02f; exotic.Contrast = 1.04f; exotic.Vignette = 0.12f;
        exotic.SplitStrength = 0.08f; exotic.ShadowTint = new Vector3(0.86f, 0.90f, 1.0f); exotic.HighlightTint = new Vector3(1.0f, 0.98f, 0.98f);
        exotic.SsrEnabled = true; exotic.SsrMaterialAware = true; exotic.SsrDryStrength = 0.58f;
        exotic.SsrAutoRainWetness = true; exotic.SsrManualWetness = 0f; exotic.SsrStrength = 0.68f;
        exotic.RainRipplesEnabled = true; exotic.RainRippleStrength = 0.75f; exotic.LensRaindropsEnabled = false;
        exotic.ObjectMotionBlurEnabled = false;
        SavedPresets[nameExotic] = exotic.ExportShareCode();

        PresetForDawn = nameDawn;
        PresetForDay = nameDay;
        PresetForDusk = nameDusk;
        PresetForNight = nameNight;
        PresetForRain = nameRain;
        PresetForSnow = nameSnow;
        PresetForFog = nameFog;
        PresetForExotic = nameExotic;
        EnableEnvAutoPresets = true;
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

            // Copy only visual/rendering parameters; preserve user's global automation, tracking, UI, and preset-binding preferences.
            foreach (var prop in typeof(Configuration).GetProperties())
            {
                if (!prop.CanRead || !prop.CanWrite || PreservedPreferenceProps.Contains(prop.Name))
                    continue;
                prop.SetValue(this, prop.GetValue(imported));
            }
            message = "导入成功";
            return true;
        }
        catch (Exception ex)
        {
            message = $"导入失败：{ex.Message}";
            return false;
        }
    }

    private static readonly HashSet<string> PreservedPreferenceProps = new(StringComparer.Ordinal)
    {
        nameof(Version),
        nameof(Enabled),
        nameof(SavedPresets),
        nameof(EnableAutoProfiles),
        nameof(AutoBypassInDuty),
        nameof(AutoDisableShadowsInDuty),
        nameof(AutoDisableSsgiInDuty),
        nameof(AutoBoostInGPose),
        nameof(EnableEnvAutoPresets),
        nameof(PresetTransitionSeconds),
        nameof(PresetForDawn),
        nameof(PresetForDay),
        nameof(PresetForDusk),
        nameof(PresetForNight),
        nameof(PresetForRain),
        nameof(PresetForSnow),
        nameof(PresetForFog),
        nameof(PresetForExotic),
        nameof(ShowCompareLabel),
        nameof(DiagnosticBokehPurple),
        nameof(DiagnosticStripDirectSun),
        nameof(SsgiDebugMode),
        nameof(SplitCompareEnabled),
        nameof(SplitCompareX),
        nameof(ComputeDofOnlyInGPose),
        nameof(ComputeDofTrackTarget),
        nameof(StudioOnlyInGPose),
        nameof(StudioAnchorMode),
        nameof(StudioRimDirMode),
        nameof(ShowLightGizmo),
        nameof(LutFilePath),
        nameof(CutsceneCinemaEnabled),
        nameof(CutsceneLetterboxHeight),
        nameof(PresetForCutscene),
        nameof(EnableZoneAutoPresets),
        nameof(ZonePresets),
        nameof(EnableHotkeys),
        nameof(EnableDynamicPerfGuard),
        nameof(PerfGuardMinFps),
        nameof(AllowPathSignatureFallback),
    };

    public static IReadOnlySet<string> PreservedPreferencePropertyNames => PreservedPreferenceProps;

    public static bool IsPreservedPreferenceProperty(string propertyName) =>
        !string.IsNullOrEmpty(propertyName) && PreservedPreferenceProps.Contains(propertyName);

    public static bool AreVisualParametersEqual(Configuration a, Configuration b)
    {
        if (ReferenceEquals(a, b))
            return true;

        foreach (var prop in typeof(Configuration).GetProperties())
        {
            if (!prop.CanRead || !prop.CanWrite || PreservedPreferenceProps.Contains(prop.Name))
                continue;
            if (!Equals(prop.GetValue(a), prop.GetValue(b)))
                return false;
        }
        return true;
    }

    public bool HasVisualDifferenceFromShareCode(string shareCode)
    {
        if (string.IsNullOrWhiteSpace(shareCode) || !TryDeserializeShareCode(shareCode, out var parsed) || parsed == null)
            return true;
        return !AreVisualParametersEqual(this, parsed);
    }

    public Configuration CloneVisualSnapshot()
    {
        var copy = new Configuration();
        foreach (var prop in typeof(Configuration).GetProperties())
        {
            if (!prop.CanRead || !prop.CanWrite || prop.Name == nameof(SavedPresets) || prop.Name == nameof(ZonePresets))
                continue;
            prop.SetValue(copy, prop.GetValue(this));
        }
        return copy;
    }

    /// <summary>
    /// Creates a persistence copy that keeps all current non-visual preferences, preset dictionaries,
    /// and automation switches while replacing visual parameters with the specified manual baseline share code (S02).
    /// </summary>
    public Configuration CreatePersistenceCopyWithVisualShareCode(string visualShareCode)
    {
        var copy = CloneVisualSnapshot();
        copy.SavedPresets = new Dictionary<string, string>(SavedPresets, StringComparer.Ordinal);
        copy.ZonePresets = new Dictionary<uint, string>(ZonePresets);
        if (!string.IsNullOrWhiteSpace(visualShareCode))
            copy.TryImportShareCode(visualShareCode, out _);
        return copy;
    }

    public bool TryDeserializeShareCode(string code, out Configuration? parsed)
    {
        parsed = null;
        try
        {
            var trimmed = code.Trim();
            if (!trimmed.StartsWith("SMSM1:", StringComparison.Ordinal))
                return false;
            var raw = Convert.FromBase64String(trimmed[6..]);
            using var ms = new MemoryStream(raw);
            using var gz = new GZipStream(ms, CompressionMode.Decompress);
            parsed = JsonSerializer.Deserialize<Configuration>(gz, ShareJsonOptions);
            return parsed != null;
        }
        catch
        {
            return false;
        }
    }

    private static readonly JsonSerializerOptions ShareJsonOptions = new()
    {
        IncludeFields = true,
        WriteIndented = false,
    };
}
