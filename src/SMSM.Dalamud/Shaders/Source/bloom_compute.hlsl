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
    float  Padding;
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
    // FF14's night auto-exposure pushes normal white clothes/mounts up to ~1.5-1.8 linear;
    // keep the bright-pass floor above that so only true emissive lights bloom.
    float effThresh = max(thresh * 1.45, 1.85);
    float knee = max(effThresh * min(SoftKnee, 0.20), 0.05);
    float soft = clamp(br - effThresh + knee, 0.0, 2.0 * knee);
    soft = (soft * soft) / (4.0 * knee + 1e-5);
    float contrib = max(soft, br - effThresh) / max(br, 1e-5);
    float3 extracted = lin * max(contrib, 0.0);
    // Smooth Reinhard compression on extreme emissive sources (e.g. Il Mheg neon vines).
    float luma = dot(extracted, float3(0.2126, 0.7152, 0.0722));
    extracted *= 1.0 / (1.0 + luma * 0.75);
    return extracted;
}

float3 ExtractBright(float3 sqrtColor)
{
    return ExtractBrightWithThreshold(sqrtColor, Threshold);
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

        bloomAccum = (bloomAccum / max(wSum, 1e-5)) * (BloomIntensity * 0.55);
    }

    // 2. Anamorphic horizontal lens flare streak (dense 25-tap continuous Gaussian streak, zero ghost clones).
    // Uses a high threshold so only true emissive light sources streak, never white outfits.
    if (AnamorphicStrength > 0.001)
    {
        float3 streak = 0.0;
        float swSum = 0.0;
        float anamThresh = max(Threshold * 1.9, 2.4);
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

    // 3. 35mm Cinema Film Halation (warm red-amber emulsion bleed around intense bright lights/fire/lanterns).
    if (HalationStrength > 0.001)
    {
        float3 halAccum = 0.0;
        float hSum = 0.0;
        float halThresh = max(Threshold * 1.65, 2.0);
        float2 halStep = InvQuarterRes * (2.6 * clamp(BloomRadius, 0.9, 2.2));
        static const float2 HalRing[8] = {
            float2(1, 0), float2(-1, 0), float2(0, 1), float2(0, -1),
            float2(0.7071, 0.7071), float2(-0.7071, 0.7071),
            float2(0.7071, -0.7071), float2(-0.7071, -0.7071)
        };
        [unroll] for (int h = 0; h < 8; ++h)
        {
            float3 hs = ExtractBrightWithThreshold(HdrSceneTex.SampleLevel(LinearClamp, saturate(uv + HalRing[h] * halStep), 0.0).rgb, halThresh);
            halAccum += hs;
            hSum += 1.0;
        }
        // Classic Kodak Vision3 red-orange backing-layer scatter tint
        float3 halColor = float3(1.0, 0.24, 0.06);
        float halLuma = dot(halAccum / hSum, float3(0.2126, 0.7152, 0.0722));
        bloomAccum += halColor * (halLuma * HalationStrength * 0.55);
    }

    // 4. 3D Depth-Occluded Volumetric God Rays (12-step radial march toward projected Eorzea Sun/Moon).
    if (GodRayIntensity > 0.001 && SunVisibility > 0.01 && HasDepthTex > 0.5)
    {
        float2 deltaUV = SunScreenUV - uv;
        float distToSun = length(deltaUV);
        float radialMask = saturate(1.0 - distToSun * 0.85);
        radialMask *= radialMask;
        if (radialMask > 0.005)
        {
            float2 stepUV = deltaUV * (1.0 / 12.0) * 0.88;
            float2 curUV = uv;
            float jitter = frac(52.9829189 * frac(dot(float2(tid.xy), float2(0.06711056, 0.00583715))));
            curUV += stepUV * jitter;

            float shaft = 0.0;
            float decay = 1.0;
            [unroll] for (int g = 0; g < 12; ++g)
            {
                curUV += stepUV;
                if (any(curUV < 0.002) || any(curUV > 0.998))
                    break;
                float d = DepthTex.SampleLevel(LinearClamp, curUV, 0.0).x;
                // Sky/far gap lets sun shafts stream through trees, windows, and archways.
                float skyOpen = saturate((0.00045 - d) / 0.00035);
                shaft += skyOpen * decay;
                decay *= 0.88;
            }
            shaft *= (1.0 / 8.5);
            float3 rayLin = GodRayColor * GodRayColor;
            bloomAccum += rayLin * (shaft * radialMask * SunVisibility * GodRayIntensity * 0.42);
        }
    }

    OutBloom[tid.xy] = float4(max(bloomAccum, 0.0), 1.0);
}
