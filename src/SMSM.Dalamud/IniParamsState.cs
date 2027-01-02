using System.Numerics;
using System.Runtime.InteropServices;

namespace SMSM.Dalamud;

/// <summary>
/// 8 x float4 (128 bytes) layout bound to pixel shader SRV slot t120 (3DMigoto IniParams compatibility).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct IniParamsBuffer : IEquatable<IniParamsBuffer>
{
    public Vector4 Row0;
    public Vector4 Row1; // x1=LegacyD2Enable, y1=Blades(0/5/6/8), z1=RotationRad, w1=RadiusScale
    public Vector4 Row2; // x2=HighlightBoost, y2=CatsEye, z2=RimBubble, w2=ChromaticAberration
    public Vector4 Row3; // x3=SsgiEnable, y3=GiBlend, z3=AoBlend, w3=SsgiDebugMode(0/1/2)
    public Vector4 Row4; // x4=ComputeCinemaDofEnable, y4=NativeRainSuppress (0=native fail-safe, 1=full takeover discard)
    public Vector4 Row5; // x5=NormalShadow, y5=NormalShadowDiag
    public Vector4 Row6; // x6=Sharpen(0..3), y6=Bokeh(0..2), z6=BokehDiag
    public Vector4 Row7; // x7=TonePreset(0/1), y7=CompareLabel, z7=Dither, w7=Radial

    public static IniParamsBuffer FromConfiguration(
        Configuration config,
        SceneMode sceneMode,
        float liveRainWetness,
        float? trackedTargetDistance,
        out bool shouldBypassAll,
        out SsgiComputeSettings ssgiCompute,
        out CinemaDofComputeSettings dofCompute,
        out StudioAtmoSettings studioCompute,
        out BloomSettings bloomCompute,
        out SsrSettings ssrCompute,
        out FilmGradingSettings filmGrading,
        float liveRainPrecipitation = 0f,
        float liveSnowCoverage = 0f,
        float liveGodRayWeatherFactor = 1f,
        float eorzeaHour = 12f,
        byte weatherId = 1,
        float liveEaveDrainage = 0f,
        float liveDynamicRain = 0f,
        Vector2 liveWindXZ = default,
        Vector2 liveRainTiltXZ = default,
        float liveGustPulse = 0f,
        float livePuddleLevel = 0f,
        float livePorousDampness = 0f,
        float liveRainClock = 0f,
        Vector2 liveWindTransportXZ = default)
    {
        shouldBypassAll = !config.Enabled;

        var tone = config.TonePreset;
        var dither = config.DitherEnabled;
        var sharpen = config.SharpenLevel;
        var radial = config.RadialSmsmEnabled;
        var bokeh = config.BokehLevel;
        var cinemaBokeh = config.CinemaBokehEnabled;
        var normalShadow = config.NormalShadowEnabled;
        var ssgiEnabled = config.SsgiEnabled;
        var dutyReduceHeavyFx = false;
        var computeDofActive = config.ComputeDofEnabled && (!config.ComputeDofOnlyInGPose || sceneMode == SceneMode.GPose);
        var studioAllowed = !config.StudioOnlyInGPose || sceneMode == SceneMode.GPose;

        if (config.Enabled && config.EnableAutoProfiles)
        {
            switch (sceneMode)
            {
                case SceneMode.Duty:
                    if (config.AutoBypassInDuty)
                        shouldBypassAll = true;
                    else
                    {
                        if (config.AutoDisableShadowsInDuty)
                            normalShadow = false;
                        if (config.AutoDisableSsgiInDuty)
                        {
                            ssgiEnabled = false;
                            dutyReduceHeavyFx = true;
                        }
                    }
                    if (config.AutoDisableSsgiInDuty || config.AutoBypassInDuty)
                        computeDofActive = false;
                    break;

                case SceneMode.GPose:
                    if (config.AutoBoostInGPose)
                    {
                        bokeh = BokehLevel.Strong;
                        normalShadow = true;
                    }
                    break;
            }
        }

        var active = config.Enabled && !shouldBypassAll;

        ssgiCompute = new SsgiComputeSettings
        {
            Enabled = active && ssgiEnabled,
            RadiusPx = Math.Clamp(config.SsgiRadiusPx, 16f, 200f),
            MaxDistance = Math.Clamp(config.SsgiMaxDistance, 0.5f, 16f),
            BounceIntensity = Math.Clamp(config.SsgiBounceIntensity, 0f, 4f),
            AoIntensity = Math.Clamp(config.SsgiAoIntensity, 0f, 2f),
            Thickness = Math.Clamp(config.SsgiThickness, 0.25f, 4f),
            TemporalBlend = config.SsgiTemporalEnabled ? Math.Clamp(config.SsgiTemporalBlend, 0f, 0.92f) : 0f,
        };

        var useTargetLock = config.ComputeDofTrackTarget && trackedTargetDistance.HasValue;
        dofCompute = new CinemaDofComputeSettings
        {
            Enabled = active && computeDofActive,
            AutoFocus = !useTargetLock && config.ComputeDofAutoFocus,
            FocusX = Math.Clamp(config.ComputeDofFocusX, 0.02f, 0.98f),
            FocusY = Math.Clamp(config.ComputeDofFocusY, 0.02f, 0.98f),
            FocusDistance = Math.Clamp(useTargetLock ? trackedTargetDistance!.Value : config.ComputeDofFocusDistance, 0.3f, 80f),
            ApertureScale = Math.Clamp(config.ComputeDofApertureScale, 2f, 80f),
            MaxRadiusPx = Math.Clamp(config.ComputeDofMaxRadiusPx, 6f, 48f),
            Blades = (float)config.BokehBlades,
            RotationRad = config.BokehRotationDeg * (MathF.PI / 180f),
            HighlightBoost = Math.Clamp(config.BokehHighlightBoost, 0f, 30f),
            CatsEye = Math.Clamp(config.BokehCatsEye, 0f, 1f),
            RimBubble = Math.Clamp(config.BokehRimBubble, 0f, 1f),
            ChromaticAb = Math.Clamp(config.BokehChromaticAberration, 0f, 1f),
        };

        var effectiveWetness = config.SsrAutoRainWetness
            ? Math.Max(liveRainWetness, config.SsrManualWetness)
            : config.SsrManualWetness;
        // Decouple active precipitation from surface wetness so sunny manual wet previews
        // and post-rain evaporating puddles do not spawn phantom falling raindrops or splash ripples.
        var activePrecip = Math.Clamp(liveRainPrecipitation, 0f, 1f);
        var effectiveSnow = config.AutoSnowAccumulationEnabled
            ? Math.Max(Math.Clamp(liveSnowCoverage, 0f, 1f), Math.Clamp(config.ManualSnowCoverage, 0f, 1f))
            : Math.Clamp(config.ManualSnowCoverage, 0f, 1f);

        var adaptiveAtmo = AdaptiveToneEvaluator.Evaluate(
            eorzeaHour,
            weatherId,
            liveRainWetness,
            liveSnowCoverage,
            config.AdaptiveToneEnabled ? config.AdaptiveToneStrength : 0f);

        var effFogColor = (active && config.FogAutoAdaptEnabled)
            ? Vector3.Lerp(config.FogColor, adaptiveAtmo.FogColor, 0.78f)
            : config.FogColor;
        var effFogScale = (active && config.FogAutoAdaptEnabled) ? adaptiveAtmo.FogDensityScale : 1f;

        var puddleDriver = config.SsrAutoRainWetness
            ? Math.Max(Math.Clamp(livePuddleLevel, 0f, 1f), config.SsrManualWetness)
            : config.SsrManualWetness;
        var dampDriver = config.SsrAutoRainWetness
            ? Math.Max(Math.Max(Math.Clamp(livePorousDampness, 0f, 1f), puddleDriver), config.SsrManualWetness)
            : config.SsrManualWetness;
        var puddleStrength = Math.Clamp(config.RainPuddleStrength, 0f, 1.5f);
        var puddleAmt = (active && !dutyReduceHeavyFx && config.RainPuddlesEnabled)
            ? Math.Clamp(puddleDriver * puddleStrength, 0f, 1.5f)
            : 0f;
        var dampAmt = (active && !dutyReduceHeavyFx && config.RainPuddlesEnabled)
            ? Math.Clamp(dampDriver * puddleStrength, 0f, 1.5f)
            : 0f;
        var skyRippleAmt = (active && !dutyReduceHeavyFx && config.RainRipplesEnabled)
            ? Math.Clamp(activePrecip * Math.Clamp(config.RainRippleStrength, 0f, 1.5f), 0f, 1.5f)
            : 0f;
        var eaveRippleAmt = (active && !dutyReduceHeavyFx && config.RainRipplesEnabled && config.EaveRainDripsEnabled)
            ? Math.Clamp(Math.Max(config.SsrManualWetness * 0.65f, Math.Clamp(liveEaveDrainage, 0f, 1f))
                * Math.Clamp(config.RainRippleStrength, 0f, 1.5f), 0f, 1.5f)
            : 0f;
        var rainCurtainAmt = active && !dutyReduceHeavyFx && config.RainHazeEnabled
            ? Math.Clamp(config.RainCurtainStrength, 0f, 1.5f) * activePrecip * Math.Clamp(liveDynamicRain, 0f, 1f)
            : 0f;

        studioCompute = new StudioAtmoSettings
        {
            FillEnabled = active && studioAllowed && config.StudioFillEnabled,
            FillIntensity = Math.Clamp(config.StudioFillIntensity, 0f, 2f),
            FillColor = config.StudioFillColor,
            FillMaxDist = Math.Clamp(config.StudioFillMaxDist, 1f, 30f),
            RimEnabled = active && studioAllowed && config.StudioRimEnabled,
            RimIntensity = Math.Clamp(config.StudioRimIntensity, 0f, 3f),
            RimPower = Math.Clamp(config.StudioRimPower, 1.2f, 6f),
            RimAzimuthRad = config.StudioRimAzimuthDeg * (MathF.PI / 180f),
            RimColor = config.StudioRimColor,
            RimMaxDist = Math.Clamp(config.StudioRimMaxDist, 1f, 30f),
            FogEnabled = active && config.FogEnabled,
            FogDensity = Math.Clamp(config.FogDensity * effFogScale, 0f, 1f),
            FogStartDist = Math.Clamp(config.FogStartDist, 0f, 60f),
            FogMaxOpacity = Math.Clamp(config.FogMaxOpacity * Math.Clamp(effFogScale, 0.55f, 1.35f), 0f, 0.85f),
            FogColor = effFogColor,
            FogHeightFalloff = Math.Clamp(config.FogHeightFalloff, 0f, 1f),
            ContactShadowEnabled = active && config.ContactShadowEnabled && !dutyReduceHeavyFx,
            ContactShadowIntensity = Math.Clamp(config.ContactShadowIntensity, 0f, 1f),
            SsssEnabled = active && config.SsssEnabled && !dutyReduceHeavyFx,
            SsssIntensity = Math.Clamp(config.SsssIntensity, 0f, 1.5f),
            SsssRadius = Math.Clamp(config.SsssRadius, 0.5f, 2.5f),
            LocalMaskEnabled = active && config.LocalMaskEnabled,
            LocalMaskRadius = Math.Clamp(config.LocalMaskRadius, 0.8f, 12f),
            LocalMaskFeather = Math.Clamp(config.LocalMaskFeather, 0.2f, 6f),
            LocalSubjectExposure = Math.Clamp(config.LocalSubjectExposure, -1.5f, 1.5f),
            LocalBackgroundExposure = Math.Clamp(config.LocalBackgroundExposure, -1.5f, 1.5f),
            LocalSkyExposure = Math.Clamp(config.LocalSkyExposure, -1.5f, 1.5f),
            ObjectMotionBlurEnabled = active && config.ObjectMotionBlurEnabled && sceneMode != SceneMode.GPose,
            ObjectMotionBlurStrength = Math.Clamp(config.ObjectMotionBlurStrength, 0f, 1.5f),
            LensRainAmount = (active && config.LensRaindropsEnabled && !dutyReduceHeavyFx)
                ? Math.Clamp(activePrecip * config.LensRaindropStrength, 0f, 1.5f)
                : 0f,
            FroxelFogEnabled = active && config.FroxelFogEnabled && !dutyReduceHeavyFx,
            FroxelDensity = Math.Clamp(config.FroxelDensity * effFogScale, 0f, 1.5f),
            FroxelAnisotropy = Math.Clamp(config.FroxelAnisotropy, 0.1f, 0.90f),
            FroxelLightScatter = Math.Clamp(config.FroxelLightScatter, 0f, 2.0f),
            FroxelNoiseFlow = Math.Clamp(config.FroxelNoiseFlow, 0f, 1f),
            FogAutoSkyMatch = active && config.FogAutoAdaptEnabled,
            FroxelSunMieScale = Math.Clamp(liveGodRayWeatherFactor, 0f, 1f),
            SnowAccumulationAmount = (active && !dutyReduceHeavyFx)
                ? Math.Clamp(effectiveSnow * Math.Clamp(config.SnowAccumulationStrength, 0f, 1.5f), 0f, 1.5f)
                : 0f,
            SnowSparkleIntensity = Math.Clamp(config.SnowSparkleIntensity, 0f, 1f),
            EaveDripAmount = (active && config.EaveRainDripsEnabled && !dutyReduceHeavyFx)
                ? Math.Clamp(Math.Max(config.SsrManualWetness,
                    0.72f * Math.Clamp(liveEaveDrainage, 0f, 1f) + 0.28f * activePrecip * Math.Clamp(liveDynamicRain, 0f, 1f))
                    * Math.Clamp(config.EaveRainDripStrength, 0f, 1.5f), 0f, 1.5f)
                : 0f,
            RainHaze = active && !dutyReduceHeavyFx && config.RainHazeEnabled
                ? Math.Clamp(config.RainHazeStrength, 0f, 1.5f) * activePrecip * Math.Clamp(liveDynamicRain, 0f, 1f)
                : 0f,
            RainCurtain = rainCurtainAmt,
            EaveWindXZ = liveWindXZ,
            RainTiltXZ = liveRainTiltXZ,
            GustPulse = Math.Clamp(liveGustPulse, 0f, 1f),
            LayerRain = liveDynamicRain,
            LayerTime = rainCurtainAmt > 0.005f ? Math.Max(0f, liveRainClock) + 1.0f : 0f,
            LayerOffset = rainCurtainAmt > 0.005f ? liveWindTransportXZ : Vector2.Zero,
            EaveStreamRatio = Math.Clamp(Math.Max(config.SsrManualWetness,
                activePrecip * (0.65f * liveDynamicRain + 0.35f * liveEaveDrainage)), 0f, 1f),
            WorldRoofEnabled = active && config.WorldRoofEnabled && !dutyReduceHeavyFx,
            NativeRainTakeover = active && config.NativeRainTakeoverEnabled && !dutyReduceHeavyFx,
            PuddleAmount = puddleAmt,
            PorousDampAmount = dampAmt,
            SkyRippleAmount = skyRippleAmt,
            EaveRippleAmount = eaveRippleAmt,
        };

        bloomCompute = new BloomSettings
        {
            Enabled = active && config.BloomEnabled,
            Threshold = Math.Clamp(config.BloomThreshold, 0.2f, 4f),
            SoftKnee = Math.Clamp(config.BloomSoftKnee, 0.1f, 1f),
            Intensity = config.BloomEnabled ? Math.Clamp(config.BloomIntensity, 0f, 2.5f) : 0f,
            Radius = Math.Clamp(config.BloomRadius, 0.5f, 4f),
            AnamorphicStrength = config.BloomEnabled ? Math.Clamp(config.AnamorphicStrength, 0f, 2.5f) : 0f,
            AnamorphicTint = config.AnamorphicTint,
            HalationStrength = config.BloomEnabled ? Math.Clamp(config.HalationStrength, 0f, 1.5f) : 0f,
            GodRayIntensity = (active && config.GodRayEnabled)
                ? Math.Clamp(config.GodRayIntensity, 0f, 1.5f) * Math.Clamp(liveGodRayWeatherFactor, 0f, 1f)
                : 0f,
            GodRayColor = config.GodRayColor,
        };

        ssrCompute = new SsrSettings
        {
            Enabled = active && config.SsrEnabled && !dutyReduceHeavyFx,
            Wetness = Math.Clamp(effectiveWetness, 0f, 1f),
            Strength = Math.Clamp(config.SsrStrength, 0f, 1.5f),
            MaxDistance = Math.Clamp(config.SsrMaxDistance, 4f, 40f),
            Thickness = Math.Clamp(config.SsrThickness, 0.25f, 2.5f),
            GroundOnly = config.SsrGroundOnly,
            FresnelPower = Math.Clamp(config.SsrFresnelPower, 1.5f, 6f),
            MaterialAware = config.SsrMaterialAware,
            DryMaterialStrength = Math.Clamp(config.SsrDryStrength, 0f, 1.5f),
            AutoRainRoofAware = config.SsrAutoRainWetness && config.SsrManualWetness < 0.01f && liveRainWetness > 0.05f,
            TemporalBlend = config.SsrTemporalEnabled ? Math.Clamp(config.SsrTemporalBlend, 0f, 0.92f) : 0f,
            RippleStrength = config.RainRipplesEnabled ? Math.Clamp(config.RainRippleStrength * activePrecip, 0f, 1.5f) : 0f,
            UsePuddleField = puddleAmt > 0.005f || dampAmt > 0.005f,
        };

        var finalTemp = config.ColorTemp;
        var finalTint = config.ColorTint;
        var finalSat = config.Saturation;
        var finalCon = config.Contrast;
        var finalSplit = config.SplitStrength;
        var finalShadow = config.ShadowTint;
        var finalHighlight = config.HighlightTint;

        if (active && config.AdaptiveToneEnabled && config.AdaptiveToneStrength > 0.005f)
        {
            var adaptive = AdaptiveToneEvaluator.Evaluate(
                eorzeaHour,
                weatherId,
                liveRainWetness,
                liveSnowCoverage,
                config.AdaptiveToneStrength);
            finalTemp = Math.Clamp(finalTemp + adaptive.TempOffset, -1f, 1f);
            finalTint = Math.Clamp(finalTint + adaptive.TintOffset, -1f, 1f);
            finalSat = Math.Clamp(finalSat + adaptive.SatOffset, 0.4f, 1.6f);
            finalCon = Math.Clamp(finalCon + adaptive.ContrastOffset, 0.7f, 1.4f);

            var addedSplit = adaptive.SplitBoost;
            if (addedSplit > 0.001f)
            {
                var totalSplit = Math.Clamp(finalSplit + addedSplit, 0f, 1f);
                var blendW = addedSplit / MathF.Max(finalSplit + addedSplit, 1e-4f);
                finalShadow = Vector3.Lerp(finalShadow, adaptive.ShadowTint, blendW);
                finalHighlight = Vector3.Lerp(finalHighlight, adaptive.HighlightTint, blendW);
                finalSplit = totalSplit;
            }
        }

        filmGrading = new FilmGradingSettings
        {
            ColorTemp = finalTemp,
            ColorTint = finalTint,
            Saturation = finalSat,
            Contrast = finalCon,
            Vignette = config.Vignette,
            FilmGrain = config.FilmGrain,
            ShadowTint = finalShadow,
            SplitStrength = finalSplit,
            HighlightTint = finalHighlight,
            LutEnabled = config.LutEnabled,
            LutIntensity = config.LutIntensity,
            SplitCompareX = config.SplitCompareEnabled ? Math.Clamp(config.SplitCompareX, 0.01f, 0.99f) : 0f,
        };

        return new IniParamsBuffer
        {
            Row1 = new Vector4(
                cinemaBokeh ? 1f : 0f,
                (float)config.BokehBlades,
                config.BokehRotationDeg * (MathF.PI / 180f),
                Math.Clamp(config.BokehRadiusScale, 0.5f, 1.35f)),
            Row2 = new Vector4(
                Math.Clamp(config.BokehHighlightBoost, 0f, 40f),
                Math.Clamp(config.BokehCatsEye, 0f, 1f),
                Math.Clamp(config.BokehRimBubble, 0f, 1f),
                Math.Clamp(config.BokehChromaticAberration, 0f, 1f)),
            Row3 = new Vector4(
                ssgiEnabled ? 1f : 0f,
                1.0f,
                1.0f,
                (float)(config.SsgiDebugMode is 4 or 11 or 12 or 13 ? 4 : Math.Clamp(config.SsgiDebugMode, 0, 10))),
            Row4 = new Vector4(
                dofCompute.Enabled ? 1f : 0f,
                (active && !dutyReduceHeavyFx && config.NativeRainTakeoverEnabled && studioCompute.RainCurtain > 0.005f)
                    ? Math.Clamp(studioCompute.RainCurtain / 0.35f, 0f, 1f)
                    : 0f,
                0f,
                0f),
            Row5 = new Vector4(
                normalShadow ? 1f : 0f,
                config.DiagnosticStripDirectSun ? 1f : 0f,
                0f,
                0f),
            Row6 = new Vector4(
                (float)(int)sharpen,
                (float)(int)bokeh,
                config.DiagnosticBokehPurple ? 1f : 0f,
                0f),
            Row7 = new Vector4(
                (float)(int)tone,
                config.ShowCompareLabel ? 1f : 0f,
                dither ? 1f : 0f,
                radial ? 1f : 0f),
        };
    }

    public bool Equals(IniParamsBuffer other) =>
        Row0 == other.Row0 && Row1 == other.Row1 && Row2 == other.Row2 && Row3 == other.Row3 &&
        Row4 == other.Row4 && Row5 == other.Row5 && Row6 == other.Row6 && Row7 == other.Row7;

    public override bool Equals(object? obj) => obj is IniParamsBuffer other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Row1, Row2, Row3, Row4, Row5, Row6, Row7);
    public static bool operator ==(IniParamsBuffer left, IniParamsBuffer right) => left.Equals(right);
    public static bool operator !=(IniParamsBuffer left, IniParamsBuffer right) => !left.Equals(right);
}
