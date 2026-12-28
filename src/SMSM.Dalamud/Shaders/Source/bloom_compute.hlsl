// SMSM r12 — Quarter-Res Physical Cinema Bloom + Anamorphic Horizontal Flare (cs_5_0)
// Single-pass wide multi-ring bright-extract + Gaussian/Anamorphic gather at 1/4 res for ultra-low GPU cost (<0.15ms).

cbuffer BloomParams : register(b0)
{
    float2 InvQuarterRes;
    float  Threshold;          // Linear HDR bright threshold (e.g. 0.7..2.5)
    float  SoftKnee;           // Soft threshold knee (0.5)
    float  BloomIntensity;     // 0..2.0
    float  BloomRadius;        // Spread radius multiplier (1.0..4.0)
    float  AnamorphicStrength; // 0..2.0 horizontal cinema lens streak
    float  AnamorphicTintR;    // Anamorphic streak RGB tint (classic cinema blue/cyan or warm gold)
    float  AnamorphicTintG;
    float  AnamorphicTintB;
    float  HalationStrength;   // 0..1.5 35mm cinema film warm red-amber halation around intense lights
    float  GodRayIntensity;    // 0..1.5 3D depth-occluded volumetric sun shafts
    float2 SunScreenUV;        // Projected Eorzea Sun/Moon screen UV
    float  SunVisibility;      // 0..1 fade when sun is behind camera or far off-screen
    float  HasDepthTex;        // >0.5 when DepthTex (t1) is bound
    float3 GodRayColor;        // Linear tint for volumetric shafts
    float  HasLightCb;         // >0.5 when FF14 live Camera (b1) + DirectionalLight (b2) are bound
}

cbuffer Camera : register(b1)
{
    float4 camera[22]; // 18..21 = ProjMatrix
}

cbuffer DirectionalLight : register(b2)
{
    float4 light[4];   // light[1].xyz = exact FF14 real-time view-space direction TOWARD Sun/Moon
}

Texture2D<float4> HdrSceneTex : register(t0);
Texture2D<float4> DepthTex    : register(t1);
SamplerState LinearClamp      : register(s0);

RWTexture2D<float4> OutBloom  : register(u0);

float3 ExtractBrightWithThreshold(float3 sqrtColor, float thresh)
{
    float3 lin = max(sqrtColor, 0.0);
    lin *= lin;
    float br = max(max(lin.r, lin.g), lin.b);
    // Respect the user's Threshold slider directly (no hidden 1.85 floor that kills daylight/campfire bloom).
    float effThresh = max(thresh, 0.20);
    float knee = max(effThresh * clamp(SoftKnee, 0.10, 0.50), 0.05);
    float soft = clamp(br - effThresh + knee, 0.0, 2.0 * knee);
    soft = (soft * soft) / (4.0 * knee + 1e-5);
    float contrib = max(soft, br - effThresh) / max(br, 1e-5);
    float3 extracted = lin * max(contrib, 0.0);
    // Smooth Reinhard compression on extreme emissive sources (e.g. Il Mheg neon vines).
    float luma = dot(extracted, float3(0.2126, 0.7152, 0.0722));
    extracted *= 1.0 / (1.0 + luma * 0.45);
    return extracted;
}

float3 ExtractBright(float3 sqrtColor)
{
    return ExtractBrightWithThreshold(sqrtColor, Threshold);
}

float ExtractHalationEnergy(float3 sqrtColor, float thresh)
{
    float3 lin = max(sqrtColor, 0.0);
    lin *= lin;
    // 35mm film backing-layer scatter responds only to true high-energy light sources (above white clothes/hair ~0.9-1.2).
    float peak = max(max(lin.r, lin.g), lin.b);
    float luma = dot(lin, float3(0.32, 0.56, 0.12));
    float br = lerp(luma, peak, 0.65);
    float effThresh = max(thresh * 1.18, 1.38);
    float knee = max(effThresh * 0.22, 0.10);
    float soft = clamp(br - effThresh + knee, 0.0, 2.0 * knee);
    soft = (soft * soft) / (4.0 * knee + 1e-5);
    float excess = max(soft, br - effThresh);
    return excess / (1.0 + excess * 0.32);
}

[numthreads(8, 8, 1)]
void main(uint3 tid : SV_DispatchThreadID)
{
    uint outW, outH;
    OutBloom.GetDimensions(outW, outH);
    if (tid.x >= outW || tid.y >= outH)
        return;

    float2 uv = (float2(tid.xy) + 0.5) * InvQuarterRes;
    float3 bloomAccum = 0.0;

    // 1. Smooth 17-tap tight dual-ring cinema bloom (no discrete ring gaps on small bright VFX like fishing '!').
    if (BloomIntensity > 0.001)
    {
        float2 step1 = InvQuarterRes * (1.15 * BloomRadius);
        float2 step2 = InvQuarterRes * (2.35 * BloomRadius);
        float wSum = 0.0;

        // 4-tap sub-texel box average at center to eliminate quarter-res aliasing on tiny bright sparks.
        float2 halfPx = InvQuarterRes * 0.35;
        float3 c0 = (ExtractBright(HdrSceneTex.SampleLevel(LinearClamp, saturate(uv + float2(-halfPx.x, -halfPx.y)), 0.0).rgb)
                   + ExtractBright(HdrSceneTex.SampleLevel(LinearClamp, saturate(uv + float2( halfPx.x, -halfPx.y)), 0.0).rgb)
                   + ExtractBright(HdrSceneTex.SampleLevel(LinearClamp, saturate(uv + float2(-halfPx.x,  halfPx.y)), 0.0).rgb)
                   + ExtractBright(HdrSceneTex.SampleLevel(LinearClamp, saturate(uv + float2( halfPx.x,  halfPx.y)), 0.0).rgb)) * 0.25;
        bloomAccum += c0 * 0.24;
        wSum += 0.24;

        static const float2 Ring8[8] = {
            float2(1, 0), float2(-1, 0), float2(0, 1), float2(-1, 0) * 0 + float2(0, -1),
            float2(0.7071, 0.7071), float2(-0.7071, 0.7071),
            float2(0.7071, -0.7071), float2(-0.7071, -0.7071)
        };

        [unroll] for (int i = 0; i < 8; ++i)
        {
            float3 s1 = ExtractBright(HdrSceneTex.SampleLevel(LinearClamp, saturate(uv + Ring8[i] * step1), 0.0).rgb);
            float3 s2 = ExtractBright(HdrSceneTex.SampleLevel(LinearClamp, saturate(uv + Ring8[i] * step2), 0.0).rgb);
            bloomAccum += s1 * 0.065 + s2 * 0.030;
            wSum += 0.095;
        }

        bloomAccum = (bloomAccum / max(wSum, 1e-5)) * (BloomIntensity * 0.80);
    }

    // 2. Anamorphic horizontal lens flare streak (dense 25-tap continuous Gaussian streak, zero ghost clones).
    // Uses a higher threshold than soft bloom so only true emissive light sources streak, never white outfits.
    if (AnamorphicStrength > 0.001)
    {
        float3 streak = 0.0;
        float swSum = 0.0;
        float anamThresh = max(Threshold * 1.45, 1.40);
        float hStep = InvQuarterRes.x * (0.85 * clamp(BloomRadius, 0.8, 2.0));
        [unroll] for (int k = -12; k <= 12; ++k)
        {
            float fk = (float)k;
            float w = exp(-0.045 * fk * fk);
            float2 suv = saturate(float2(uv.x + fk * hStep, uv.y));
            streak += ExtractBrightWithThreshold(HdrSceneTex.SampleLevel(LinearClamp, suv, 0.0).rgb, anamThresh) * w;
            swSum += w;
        }
        float3 tint = float3(AnamorphicTintR, AnamorphicTintG, AnamorphicTintB);
        bloomAccum += (streak / max(swSum, 1e-5)) * tint * (AnamorphicStrength * 0.45);
    }

    // 3. 35mm Cinema Film Halation (Kodak Vision3 / CineStill 800T 16-angle staggered dual-ring red-orange scatter).
    if (HalationStrength > 0.001)
    {
        float halCenter = ExtractHalationEnergy(HdrSceneTex.SampleLevel(LinearClamp, uv, 0.0).rgb, Threshold);
        float halInner = 0.0;
        float halOuter = 0.0;
        float rad = clamp(BloomRadius, 0.85, 2.1);
        float2 stepInner = InvQuarterRes * (0.78 * rad);
        float2 stepOuter = InvQuarterRes * (1.55 * rad);
        static const float2 HalInnerRing[8] = {
            float2(1, 0), float2(-1, 0), float2(0, 1), float2(0, -1),
            float2(0.7071, 0.7071), float2(-0.7071, 0.7071),
            float2(0.7071, -0.7071), float2(-0.7071, -0.7071)
        };
        // Staggered by 22.5 deg for smooth 16-direction isotropic halo without discrete flame-like lobes.
        static const float2 HalOuterRing[8] = {
            float2( 0.9239,  0.3827), float2( 0.3827,  0.9239),
            float2(-0.3827,  0.9239), float2(-0.9239,  0.3827),
            float2(-0.9239, -0.3827), float2(-0.3827, -0.9239),
            float2( 0.3827, -0.9239), float2( 0.9239, -0.3827)
        };
        [unroll] for (int h = 0; h < 8; ++h)
        {
            halInner += ExtractHalationEnergy(HdrSceneTex.SampleLevel(LinearClamp, saturate(uv + HalInnerRing[h] * stepInner), 0.0).rgb, Threshold);
            halOuter += ExtractHalationEnergy(HdrSceneTex.SampleLevel(LinearClamp, saturate(uv + HalOuterRing[h] * stepOuter), 0.0).rgb, Threshold);
        }
        halInner *= 0.125;
        halOuter *= 0.125;
        // Real 35mm halation blooms smoothly around high-contrast light edges while keeping bright cores clean white/gold.
        float halScatter = halCenter * 0.12 + halInner * 0.56 + halOuter * 0.32;
        float edgeEmphasis = lerp(1.0, 0.35, saturate(halCenter * 0.65));
        float halEnergy = halScatter * edgeEmphasis * HalationStrength;
        // Two-layer emulsion scatter: tight crimson-red inner edge bleed + softer warm amber outer halo.
        float3 innerCrimson = float3(1.00, 0.14, 0.02);
        float3 outerAmber   = float3(1.00, 0.32, 0.05);
        float3 halTint = lerp(outerAmber, innerCrimson, saturate(halInner / max(halScatter + 1e-4, 1e-4)));
        bloomAccum += halTint * (halEnergy * 0.95);
    }

    // 4. 3D Depth-Occluded Volumetric God Rays (32-step radial march toward FF14's exact GPU Sun/Moon direction).
    if (GodRayIntensity > 0.001 && HasDepthTex > 0.5)
    {
        float2 sunUV = SunScreenUV;
        float sunVis = SunVisibility;

        if (HasLightCb > 0.5)
        {
            float3 sunViewDir = light[1].xyz;
            float dirLenSq = dot(sunViewDir, sunViewDir);
            if (dirLenSq > 0.01)
            {
                sunViewDir *= rsqrt(dirLenSq);
                // In FF14 right-handed view space, in front of camera has z < 0.
                float forward = -sunViewDir.z;
                // World-space elevation of FF14's active sun/moon directional light (camera[4] = InvView Y row).
                float sunWorldY = dot(camera[4].xyz, sunViewDir);
                float elevFade = smoothstep(-0.02, 0.14, sunWorldY);
                if (forward > 0.02 && elevFade > 0.005)
                {
                    float4 farSun = float4(sunViewDir * 1000.0, 1.0);
                    float px = dot(camera[18], farSun);
                    float py = dot(camera[19], farSun);
                    float pw = dot(camera[21], farSun);
                    if (pw > 1e-4)
                    {
                        float2 ndc = float2(px, py) / pw;
                        sunUV = float2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
                        float offScreen = max(max(-sunUV.x, sunUV.x - 1.0), max(-sunUV.y, sunUV.y - 1.0));
                        sunVis = saturate(1.0 - offScreen * 1.8) * smoothstep(0.02, 0.22, forward) * elevFade;
                        sunUV = clamp(sunUV, -0.35, 1.35);
                    }
                    else
                    {
                        sunVis = 0.0;
                    }
                }
                else
                {
                    sunVis = 0.0;
                }
            }
        }

        if (sunVis > 0.01)
        {
            float2 deltaUV = sunUV - uv;
            float distToSun = length(deltaUV);
            float radialMask = pow(saturate(1.0 - distToSun * 0.72), 1.55);
            if (radialMask > 0.005)
            {
                // Attenuate volumetric haze over close-up foreground characters (< ~5m) so beams don't wash out faces/ears.
                float centerD = DepthTex.SampleLevel(LinearClamp, uv, 0.0).x;
                float fgAtten = 1.0 - smoothstep(0.014, 0.065, centerD) * 0.78;

                const int RAY_STEPS = 32;
                float2 stepUV = deltaUV * (0.92 / (float)RAY_STEPS);
                float2 curUV = uv;
                float jitter = frac(52.9829189 * frac(dot(float2(tid.xy), float2(0.06711056, 0.00583715))));
                curUV += stepUV * jitter;

                float shaft = 0.0;
                float3 skyColorAccum = 0.0;
                float skyColorW = 0.0;
                float wSum = 0.0;
                float decay = 1.0;
                [unroll] for (int g = 0; g < RAY_STEPS; ++g)
                {
                    curUV += stepUV;
                    if (any(curUV < 0.002) || any(curUV > 0.998))
                        break;
                    float d = DepthTex.SampleLevel(LinearClamp, curUV, 0.0).x;
                    // Sky/far gap lets sun shafts stream cleanly through leaves, branches, and archways.
                    float skyOpen = saturate((0.00045 - d) / 0.00035);
                    if (skyOpen > 0.001)
                    {
                        // Weight strictly by real sky luminance (no high overcast floor) and capture real sky color!
                        float3 sc = max(HdrSceneTex.SampleLevel(LinearClamp, curUV, 0.0).rgb, 0.0);
                        float3 skyLin = sc * sc;
                        float skyLuma = dot(skyLin, float3(0.2126, 0.7152, 0.0722));
                        float skyBoost = smoothstep(0.04, 0.52, skyLuma) * 1.35;
                        float sampleW = skyOpen * decay;
                        shaft += sampleW * skyBoost;
                        skyColorAccum += skyLin * sampleW;
                        skyColorW += sampleW;
                    }
                    wSum += decay;
                    decay *= 0.945;
                }
                shaft = pow(saturate(shaft / max(wSum, 1e-4)), 1.15);
                float3 rayLin = GodRayColor * GodRayColor;
                if (skyColorW > 1e-4)
                {
                    float3 skyAvg = skyColorAccum / skyColorW;
                    float avgLuma = max(dot(skyAvg, float3(0.2126, 0.7152, 0.0722)), 0.05);
                    // Preserve real FF14 time-of-day sky chroma (golden sunset, bright noon, silver moonlight)
                    float3 skyChroma = clamp(skyAvg / avgLuma, 0.45, 1.55);
                    rayLin = lerp(rayLin, rayLin * skyChroma, 0.55);
                }
                bloomAccum += rayLin * (shaft * radialMask * fgAtten * sunVis * GodRayIntensity * 0.92);
            }
        }
    }

    OutBloom[tid.xy] = float4(max(bloomAccum, 0.0), 1.0);
}
