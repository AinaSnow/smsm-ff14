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
    public Vector4 Row4; // x4=ComputeCinemaDofEnable
    public Vector4 Row5; // x5=NormalShadow, y5=NormalShadowDiag
    public Vector4 Row6; // x6=Sharpen(0..3), y6=Bokeh(0..2), z6=BokehDiag
    public Vector4 Row7; // x7=TonePreset(0/1), y7=CompareLabel, z7=Dither, w7=Radial

    public static IniParamsBuffer FromConfiguration(
        Configuration config,
        SceneMode sceneMode,
        out bool shouldBypassAll,
        out SsgiComputeSettings ssgiCompute,
        out CinemaDofComputeSettings dofCompute)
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
        var computeDofActive = config.ComputeDofEnabled && (!config.ComputeDofOnlyInGPose || sceneMode == SceneMode.GPose);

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
                            ssgiEnabled = false;
                    }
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

        ssgiCompute = new SsgiComputeSettings
        {
            Enabled = config.Enabled && !shouldBypassAll && ssgiEnabled,
            RadiusPx = Math.Clamp(config.SsgiRadiusPx, 16f, 200f),
            MaxDistance = Math.Clamp(config.SsgiMaxDistance, 0.5f, 16f),
            BounceIntensity = Math.Clamp(config.SsgiBounceIntensity, 0f, 4f),
            AoIntensity = Math.Clamp(config.SsgiAoIntensity, 0f, 2f),
            Thickness = Math.Clamp(config.SsgiThickness, 0.25f, 4f),
        };

        dofCompute = new CinemaDofComputeSettings
        {
            Enabled = config.Enabled && !shouldBypassAll && computeDofActive,
            AutoFocus = config.ComputeDofAutoFocus,
            FocusDistance = Math.Clamp(config.ComputeDofFocusDistance, 0.3f, 80f),
            ApertureScale = Math.Clamp(config.ComputeDofApertureScale, 2f, 80f),
            MaxRadiusPx = Math.Clamp(config.ComputeDofMaxRadiusPx, 6f, 48f),
            Blades = (float)config.BokehBlades,
            RotationRad = config.BokehRotationDeg * (MathF.PI / 180f),
            HighlightBoost = Math.Clamp(config.BokehHighlightBoost, 0f, 30f),
            CatsEye = Math.Clamp(config.BokehCatsEye, 0f, 1f),
            RimBubble = Math.Clamp(config.BokehRimBubble, 0f, 1f),
            ChromaticAb = Math.Clamp(config.BokehChromaticAberration, 0f, 1f),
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
                (float)Math.Clamp(config.SsgiDebugMode, 0, 2)),
            Row4 = new Vector4(
                dofCompute.Enabled ? 1f : 0f,
                0f,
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
        Row0 == other.Row0 &&
        Row1 == other.Row1 &&
        Row2 == other.Row2 &&
        Row3 == other.Row3 &&
        Row4 == other.Row4 &&
        Row5 == other.Row5 &&
        Row6 == other.Row6 &&
        Row7 == other.Row7;

    public override bool Equals(object? obj) => obj is IniParamsBuffer other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Row1, Row2, Row3, Row4, Row5, Row6, Row7);

    public static bool operator ==(IniParamsBuffer left, IniParamsBuffer right) => left.Equals(right);
    public static bool operator !=(IniParamsBuffer left, IniParamsBuffer right) => !left.Equals(right);
}
