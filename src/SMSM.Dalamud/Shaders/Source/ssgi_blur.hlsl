// SMSM r12 Phase 3 — Depth & Normal Aware Bilateral Blur for Half-Res SSGI + SSAO (cs_5_0)

cbuffer BlurParams : register(b0)
{
    float2 InvHalfRes;
    float2 Padding;
}

Texture2D<float4> RawSsgiTex : register(t0);
Texture2D<float4> DepthTex   : register(t1);
Texture2D<float4> NormalTex  : register(t2);
SamplerState LinearClamp     : register(s0);

RWTexture2D<float4> OutBlur  : register(u0);

static const float KernelWeights[5] = { 0.0625, 0.25, 0.375, 0.25, 0.0625 };

[numthreads(8, 8, 1)]
void main(uint3 tid : SV_DispatchThreadID)
{
    uint outW, outH;
    OutBlur.GetDimensions(outW, outH);
    if (tid.x >= outW || tid.y >= outH)
        return;

    float2 uv = (float2(tid.xy) + 0.5) * InvHalfRes;
    float centerDepth = DepthTex.SampleLevel(LinearClamp, uv, 0.0).x;

    if (centerDepth <= 0.00015)
    {
        OutBlur[tid.xy] = float4(0.0, 0.0, 0.0, 1.0);
        return;
    }

    float3 centerNormal = normalize(NormalTex.SampleLevel(LinearClamp, uv, 0.0).xyz - 0.5 + 1e-6);

    float4 accum = 0.0;
    float weightSum = 0.0;

    // 5x5 À-Trous / bilateral filter (step = 2 half-res texels) for wide, silky-smooth GI without edge bleed.
    [unroll] for (int dy = -2; dy <= 2; ++dy)
    {
        float wy = KernelWeights[dy + 2];
        [unroll] for (int dx = -2; dx <= 2; ++dx)
        {
            float2 offset = float2((float)dx, (float)dy) * (InvHalfRes * 2.0);
            float2 sampleUV = saturate(uv + offset);

            float sampleDepth = DepthTex.SampleLevel(LinearClamp, sampleUV, 0.0).x;
            float depthDiff = abs(sampleDepth - centerDepth) / max(centerDepth, 0.0005);
            float depthW = exp(-depthDiff * 18.0);

            float3 sampleNormal = normalize(NormalTex.SampleLevel(LinearClamp, sampleUV, 0.0).xyz - 0.5 + 1e-6);
            float normalW = pow(saturate(dot(centerNormal, sampleNormal)), 6.0);

            float w = wy * KernelWeights[dx + 2] * depthW * normalW;
            accum += RawSsgiTex.SampleLevel(LinearClamp, sampleUV, 0.0) * w;
            weightSum += w;
        }
    }

    OutBlur[tid.xy] = weightSum > 1e-5 ? (accum / weightSum) : RawSsgiTex.SampleLevel(LinearClamp, uv, 0.0);
}
