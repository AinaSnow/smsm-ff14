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
    float2 Padding;
}

Texture2D<float4> HdrSceneTex : register(t0);
SamplerState LinearClamp      : register(s0);

RWTexture2D<float4> OutBloom  : register(u0);

float3 ExtractBright(float3 sqrtColor)
{
    float3 lin = max(sqrtColor, 0.0);
    lin *= lin;
    float br = max(max(lin.r, lin.g), lin.b);
    float knee = max(Threshold * SoftKnee, 0.05);
    float soft = clamp(br - Threshold + knee, 0.0, 2.0 * knee);
    soft = (soft * soft) / (4.0 * knee + 1e-5);
    float contrib = max(soft, br - Threshold) / max(br, 1e-5);
    float3 extracted = lin * max(contrib, 0.0);
    // Clamp extreme fireflies so bloom stays dreamy and never explodes.
    float luma = dot(extracted, float3(0.2126, 0.7152, 0.0722));
    if (luma > 8.0)
        extracted *= (8.0 / luma);
    return extracted;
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

        bloomAccum = (bloomAccum / max(wSum, 1e-5)) * BloomIntensity;
    }

    // 2. Anamorphic horizontal lens flare streak (iconic cinema widescreen horizontal glow on bright lights).
    if (AnamorphicStrength > 0.001)
    {
        float3 streak = 0.0;
        float swSum = 0.0;
        float hStep = InvQuarterRes.x * (3.2 * BloomRadius);
        [unroll] for (int k = -6; k <= 6; ++k)
        {
            float fk = (float)k;
            float w = exp(-0.18 * fk * fk);
            float2 suv = saturate(float2(uv.x + fk * hStep, uv.y));
            streak += ExtractBright(HdrSceneTex.SampleLevel(LinearClamp, suv, 0.0).rgb) * w;
            swSum += w;
        }
        float3 tint = float3(AnamorphicTintR, AnamorphicTintG, AnamorphicTintB);
        bloomAccum += (streak / max(swSum, 1e-5)) * tint * (AnamorphicStrength * 0.85);
    }

    OutBloom[tid.xy] = float4(max(bloomAccum, 0.0), 1.0);
}
