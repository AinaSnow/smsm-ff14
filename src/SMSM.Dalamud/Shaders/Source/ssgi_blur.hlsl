// SMSM r13 — Depth & Normal Aware Bilateral Blur + Temporal Reprojection Denoiser for Half-Res SSGI + SSAO (cs_5_0)

cbuffer BlurParams : register(b0)
{
    float2 InvHalfRes;
    float  TemporalBlend;   // 0 = spatial only, 0.78 = smooth temporal accumulation
    float  HasHistory;      // >0.5 when PrevSsgiTex & PrevCamera are valid
}

cbuffer CurCamera : register(b1)
{
    float4 curCam[22]; // 3..5 = InvView, 14..17 = InvProj
}

cbuffer PrevCamera : register(b2)
{
    float4 prevCam[22]; // 0..2 = View, 18..21 = Proj
}

cbuffer MotionParams : register(b3)
{
    float HasVelocityTex;   // >0.5 when FF14 native sVelocity.T (prevUV - curUV) is bound at t4
    float HasPrevDepthTex;  // >0.5 when FF14 native sDepthPrev.T is bound at t5
    float2 PadMotion;
}

Texture2D<float4> RawSsgiTex   : register(t0);
Texture2D<float4> DepthTex     : register(t1);
Texture2D<float4> NormalTex    : register(t2);
Texture2D<float4> PrevSsgiTex  : register(t3);
Texture2D<float4> VelocityTex  : register(t4); // FF14 sVelocity.T (prevUV - curUV)
Texture2D<float4> PrevDepthTex : register(t5); // FF14 sDepthPrev.T
SamplerState LinearClamp       : register(s0);

RWTexture2D<float4> OutBlur   : register(u0);

static const float KernelWeights[5] = { 0.0625, 0.25, 0.375, 0.25, 0.0625 };

float3 ReconstructCurWorldPos(float2 uv, float rawDepth)
{
    float d = max(rawDepth, 1e-6);
    float4 clip = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, d, 1.0);
    float w = dot(curCam[17], clip);
    float3 vp = float3(dot(curCam[14], clip), dot(curCam[15], clip), dot(curCam[16], clip)) / (abs(w) > 1e-6 ? w : 1e-6);
    float4 v4 = float4(vp, 1.0);
    return float3(dot(curCam[3], v4), dot(curCam[4], v4), dot(curCam[5], v4));
}

bool ProjectToPrevUV(float3 worldPos, out float2 prevUV)
{
    float4 w4 = float4(worldPos, 1.0);
    float3 pvp = float3(dot(prevCam[0], w4), dot(prevCam[1], w4), dot(prevCam[2], w4));
    float4 p4 = float4(pvp, 1.0);
    float x = dot(prevCam[18], p4);
    float y = dot(prevCam[19], p4);
    float w = dot(prevCam[21], p4);
    if (w <= 1e-4)
    {
        prevUV = 0.0;
        return false;
    }
    float2 ndc = float2(x, y) / w;
    prevUV = float2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
    return all(prevUV > 0.002) && all(prevUV < 0.998);
}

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
        OutBlur[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
        return;
    }

    float3 centerNormal = normalize(NormalTex.SampleLevel(LinearClamp, uv, 0.0).xyz - 0.5 + 1e-6);

    float4 accum = 0.0;
    float weightSum = 0.0;
    float4 minNbr = float4(1e6, 1e6, 1e6, 1e6);
    float4 maxNbr = float4(-1e6, -1e6, -1e6, -1e6);

    // 5x5 A-Trous / bilateral filter (step = 2 half-res texels) + neighborhood AABB for anti-ghosting clamp.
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
            float4 s = RawSsgiTex.SampleLevel(LinearClamp, sampleUV, 0.0);
            accum += s * w;
            weightSum += w;

            if (depthW > 0.35 && abs(dx) <= 1 && abs(dy) <= 1)
            {
                minNbr = min(minNbr, s);
                maxNbr = max(maxNbr, s);
            }
        }
    }

    float4 curVal = weightSum > 1e-5 ? (accum / weightSum) : RawSsgiTex.SampleLevel(LinearClamp, uv, 0.0);

    // Temporal Reprojection with FF14 native per-object Motion Vector (prevUV = uv + vel) + soft neighborhood clamping.
    // Falls back cleanly to camera-matrix reprojection if native velocity is unavailable on a frame.
    if (HasHistory > 0.5 && TemporalBlend > 0.01)
    {
        float2 prevUV = uv;
        bool validReproj = false;
        if (HasVelocityTex > 0.5)
        {
            float2 vel = VelocityTex.SampleLevel(LinearClamp, uv, 0.0).xy;
            if (!any(isnan(vel)) && !any(isinf(vel)) && dot(vel, vel) < 0.25)
            {
                prevUV = uv + vel;
                validReproj = all(prevUV > 0.002) && all(prevUV < 0.998);
            }
        }
        if (!validReproj)
        {
            float3 worldPos = ReconstructCurWorldPos(uv, centerDepth);
            validReproj = ProjectToPrevUV(worldPos, prevUV);
        }

        if (validReproj)
        {
            float disoccWeight = 1.0;
            if (HasPrevDepthTex > 0.5)
            {
                float prevD = PrevDepthTex.SampleLevel(LinearClamp, prevUV, 0.0).x;
                float relD = abs(prevD - centerDepth) / max(centerDepth, 0.0005);
                disoccWeight = saturate(1.0 - smoothstep(0.06, 0.20, relD));
            }

            if (disoccWeight > 0.02)
            {
                float4 prevVal = PrevSsgiTex.SampleLevel(LinearClamp, prevUV, 0.0);
                if (!any(isnan(prevVal)) && !any(isinf(prevVal)))
                {
                    float4 pad = max((maxNbr - minNbr) * 0.25, float4(0.03, 0.03, 0.03, 0.06));
                    float4 clampedPrev = clamp(prevVal, minNbr - pad, maxNbr + pad);
                    // Reduce temporal weight if history diverged strongly (moving object disocclusion).
                    float diff = length(prevVal.rgb - clampedPrev.rgb) + abs(prevVal.a - clampedPrev.a);
                    float alpha = saturate(TemporalBlend) * disoccWeight * saturate(1.0 - diff * 2.0);
                    curVal = lerp(curVal, clampedPrev, alpha);
                }
            }
        }
    }

    OutBlur[tid.xy] = curVal;
}
