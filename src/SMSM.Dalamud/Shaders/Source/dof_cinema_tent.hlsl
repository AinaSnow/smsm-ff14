// SMSM r12 — CoC-Aware 5x5 Bokeh Flood-Fill / Tent Post-Filter (cs_5_0)
// Eliminates discrete Vogel-spiral stippling ("dandelion dots") on large bokeh discs
// while keeping in-focus characters and silhouettes 100% razor sharp.

cbuffer TentParams : register(b0)
{
    float2 InvFullRes;
    float2 Padding;
}

Texture2D<float4> RawDofTex : register(t0); // rgb = sqrt-linear color, a = gatherRadius (px)
SamplerState LinearClamp    : register(s0);

RWTexture2D<float4> OutDof  : register(u0);

static const float W5[5] = { 0.0625, 0.25, 0.375, 0.25, 0.0625 };

[numthreads(8, 8, 1)]
void main(uint3 tid : SV_DispatchThreadID)
{
    uint outW, outH;
    OutDof.GetDimensions(outW, outH);
    if (tid.x >= outW || tid.y >= outH)
        return;

    float2 uv = (float2(tid.xy) + 0.5) * InvFullRes;
    float4 center = RawDofTex.SampleLevel(LinearClamp, uv, 0.0);
    float centerCoc = center.a;

    // Completely in-focus pixels pass through 100% untouched.
    if (centerCoc < 1.2)
    {
        OutDof[tid.xy] = float4(center.rgb, 1.0);
        return;
    }

    // Adaptive tent step scales gently with bokeh radius (1..2.5 px) to melt discrete taps into creamy discs.
    float stepPx = clamp(centerCoc * 0.10, 0.75, 2.5);
    float2 stepUV = InvFullRes * stepPx;

    float3 accumLin = 0.0;
    float weightSum = 0.0;

    [unroll] for (int dy = -2; dy <= 2; ++dy)
    {
        float wy = W5[dy + 2];
        [unroll] for (int dx = -2; dx <= 2; ++dx)
        {
            float2 suv = saturate(uv + float2((float)dx, (float)dy) * stepUV);
            float4 s = RawDofTex.SampleLevel(LinearClamp, suv, 0.0);

            // Protect sharp foreground boundaries: never bleed in-focus pixels into blurred background or vice versa.
            float cocDiff = abs(s.a - centerCoc) / max(centerCoc, 2.0);
            float cocW = exp(-cocDiff * 4.5) * step(0.8, s.a);

            float w = wy * W5[dx + 2] * cocW;
            float3 sLin = max(s.rgb, 0.0);
            sLin *= sLin;
            accumLin += sLin * w;
            weightSum += w;
        }
    }

    float3 finalRgb = weightSum > 1e-5 ? sqrt(max(accumLin / weightSum, 0.0)) : center.rgb;
    // Alpha = inFocusMask (1 = sharp in-focus, 0 = blurred bokeh) so ToneMapping keeps sharpening ONLY on sharp subjects.
    float inFocusMask = saturate(1.0 - (centerCoc - 1.2) * 0.5);
    OutDof[tid.xy] = float4(finalRgb, inFocusMask);
}
