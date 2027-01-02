using System.Numerics;
using System.Runtime.InteropServices;

namespace SMSM.Dalamud;

[StructLayout(LayoutKind.Sequential)]
public struct SsgiComputeSettings : IEquatable<SsgiComputeSettings>
{
    public bool Enabled;
    public float RadiusPx;
    public float MaxDistance;
    public float BounceIntensity;
    public float AoIntensity;
    public float Thickness;
    public float TemporalBlend;

    public bool Equals(SsgiComputeSettings other) =>
        Enabled == other.Enabled &&
        RadiusPx == other.RadiusPx &&
        MaxDistance == other.MaxDistance &&
        BounceIntensity == other.BounceIntensity &&
        AoIntensity == other.AoIntensity &&
        Thickness == other.Thickness &&
        TemporalBlend == other.TemporalBlend;

    public override bool Equals(object? obj) => obj is SsgiComputeSettings other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Enabled, RadiusPx, MaxDistance, BounceIntensity, AoIntensity, Thickness, TemporalBlend);
}

[StructLayout(LayoutKind.Sequential)]
public struct CinemaDofComputeSettings
{
    public bool Enabled;
    public bool AutoFocus;
    public float FocusX;
    public float FocusY;
    public float FocusDistance;
    public float ApertureScale;
    public float MaxRadiusPx;
    public float Blades;
    public float RotationRad;
    public float HighlightBoost;
    public float CatsEye;
    public float RimBubble;
    public float ChromaticAb;
}

[StructLayout(LayoutKind.Sequential)]
public struct StudioAtmoSettings
{
    public bool FillEnabled;
    public float FillIntensity;
    public Vector3 FillColor;
    public float FillMaxDist;

    public bool RimEnabled;
    public float RimIntensity;
    public float RimPower;
    public float RimAzimuthRad;
    public Vector3 RimColor;
    public float RimMaxDist;

    public bool FogEnabled;
    public float FogDensity;
    public float FogStartDist;
    public float FogMaxOpacity;
    public Vector3 FogColor;
    public float FogHeightFalloff;

    public bool UseWorldAnchor;
    public Vector3 AnchorWorldPos;
    public bool UseWorldRimDir;
    public Vector3 WorldRimDir;
    public bool ContactShadowEnabled;
    public float ContactShadowIntensity;
    public Vector3 SunWorldDir;

    public Vector4 RigLight0PosRad;
    public Vector4 RigLight0ColInt;
    public Vector4 RigLight1PosRad;
    public Vector4 RigLight1ColInt;
    public Vector4 RigLight2PosRad;
    public Vector4 RigLight2ColInt;

    // r14 Screen-Space Skin Subsurface Scattering (SSSS, driven by FF14 t2+t4 exact skin shader-type decoder)
    public bool SsssEnabled;
    public float SsssIntensity;
    public float SsssRadius;
    public int DebugViewMode; // 0=off, 1=r14 Material Classify, 2=r17 Snow Roof Exposure, 3=r17 Snow Final Mask, 4=r17 MatID Buckets

    // r14 3D Subject / Background / Sky Local Exposure Mask
    public bool LocalMaskEnabled;
    public bool LocalMaskPreview;
    public float LocalMaskRadius;
    public float LocalMaskFeather;
    public float LocalSubjectExposure;
    public float LocalBackgroundExposure;
    public float LocalSkyExposure;

    // r15 Cinematic Per-Object Motion Blur (net object velocity = sVelocity - cameraVelocity)
    public bool ObjectMotionBlurEnabled;
    public float ObjectMotionBlurStrength;

    // r16 3D Roof-Aware Lens Raindrops & 160x90x64 3D Froxel Volumetric Fog
    public float LensRainAmount;
    public bool FroxelFogEnabled;
    public float FroxelDensity;
    public float FroxelAnisotropy;
    public float FroxelLightScatter;
    public float FroxelNoiseFlow;
    public bool FogAutoSkyMatch;
    public float FroxelSunMieScale;

    // r17 4-Pillar Hardware-Masked Physical Thin Snow
    public float SnowAccumulationAmount;
    public float SnowSparkleIntensity;

    // r18 Experimental 3D World-Locked Eave Rain Curtains & Falling Droplets + Wind Field
    public float EaveDripAmount;
    public bool EaveDripDebug;
    public Vector2 EaveWindXZ;
    public Vector2 RainTiltXZ;
    public float GustPulse;
    public float EaveStreamRatio;
    public float RainHaze, RainCurtain;
    public float LayerRain, LayerTime;
    public Vector2 LayerOffset;
    public bool WorldRoofEnabled; // r18.5 self-built 2048x2048 world-anchored occlusion map (refines RainExposure)
    public bool NativeRainTakeover;
    public float PuddleAmount;
    public float PorousDampAmount;
    public float SkyRippleAmount;
    public float EaveRippleAmount;

    public readonly bool NeedsPreWaterDepth =>
        DebugViewMode == 3 || SnowAccumulationAmount > 0.005f || PuddleAmount > 0.005f || PorousDampAmount > 0.005f;

    public readonly bool AnyStudioCoreActive =>
        (FillEnabled && FillIntensity > 0.001f) ||
        (RimEnabled && RimIntensity > 0.001f) ||
        (FogEnabled && FogDensity > 0.001f) ||
        (FroxelFogEnabled && FroxelDensity > 0.001f) ||
        (ContactShadowEnabled && ContactShadowIntensity > 0.001f) ||
        (SsssEnabled && SsssIntensity > 0.001f) ||
        (ObjectMotionBlurEnabled && ObjectMotionBlurStrength > 0.001f) ||
        SnowAccumulationAmount > 0.005f ||
        LocalMaskEnabled ||
        DebugViewMode != 0 ||
        RigLight0ColInt.W > 0.001f || RigLight1ColInt.W > 0.001f || RigLight2ColInt.W > 0.001f;

    public readonly bool AnyWeatherRainActive =>
        LensRainAmount > 0.005f ||
        RainHaze > 0.005f ||
        RainCurtain > 0.005f ||
        PuddleAmount > 0.005f ||
        PorousDampAmount > 0.005f ||
        WorldRoofEnabled ||
        EaveDripAmount > 0.005f ||
        EaveDripDebug;

    public readonly bool AnyActive => AnyStudioCoreActive || AnyWeatherRainActive;
}

[StructLayout(LayoutKind.Sequential)]
public struct BloomSettings
{
    public bool Enabled;
    public float Threshold;
    public float SoftKnee;
    public float Intensity;
    public float Radius;
    public float AnamorphicStrength;
    public Vector3 AnamorphicTint;
    public float HalationStrength;
    public float GodRayIntensity;
    public Vector2 SunScreenUV;
    public float SunVisibility;
    public Vector3 GodRayColor;

    public readonly bool AnyActive =>
        (Enabled && (Intensity > 0.001f || AnamorphicStrength > 0.001f || HalationStrength > 0.001f)) ||
        GodRayIntensity > 0.001f;
}

[StructLayout(LayoutKind.Sequential)]
public struct SsrSettings
{
    public bool Enabled;
    public float Wetness;
    public float Strength;
    public float MaxDistance;
    public float Thickness;
    public bool GroundOnly;
    public float FresnelPower;
    public bool MaterialAware;
    public float DryMaterialStrength;
    public bool AutoRainRoofAware;
    public float TemporalBlend;
    public float RippleStrength;
    public bool UsePuddleField;

    public readonly bool AnyActive =>
        Enabled && Strength > 0.001f &&
        (Wetness > 0.001f || (MaterialAware && DryMaterialStrength > 0.001f));
}

[StructLayout(LayoutKind.Sequential)]
public struct FilmGradingSettings
{
    public float ColorTemp;
    public float ColorTint;
    public float Saturation;
    public float Contrast;
    public float Vignette;
    public float FilmGrain;
    public Vector3 ShadowTint;
    public float SplitStrength;
    public Vector3 HighlightTint;
    public bool LutEnabled;
    public float LutIntensity;
    public float SplitCompareX;
    public float LetterboxHeight;
    public int ProbeSlotIndex;
    public int ProbeChannelMode;
}

public readonly record struct GpuTimingSnapshot(
    double StudioMs,
    double DofMs,
    double SsgiMs,
    double BloomMs,
    double TotalMs,
    double FroxelMs = 0,
    double SsrMs = 0,
    double WeatherMs = 0);
