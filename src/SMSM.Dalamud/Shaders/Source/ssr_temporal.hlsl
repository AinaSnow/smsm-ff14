// SMSM r15 — Motion-Vector-Driven Half-Res Temporal SSR Denoiser (cs_5_0)
// Reprojects previous-frame SSR along FF14's exact native sVelocity.T (prevUV = uv + vel)
// with 3x3 neighborhood variance clamping and depth-disocclusion rejection for zero-ghosting silky reflections.

cbuffer SsrTemporalParams : register(b0)
{
    float2 InvHalfRes;
    float  TemporalBlend;   // 0..0.90
    float  HasHistory;      // >0.5 when PrevSsrTex & PrevCamera are valid
    float  HasVelocityTex;  // >0.5 when FF14 native sVelocity.T is bound at t3
    float  HasPrevDepthTex; // >0.5 when FF14 native sDepthPrev.T is bound at t4
    float2 Pad;
}

cbuffer CurCamera : register(b1)
{
    float4 curCam[22]; // 3..5 = InvView, 14..17 = InvProj
}

cbuffer PrevCamera : register(b2)
{
    float4 prevCam[22]; // 0..2 = View, 18..21 = Proj
}

Texture2D<float4> RawSsrTex    : register(t0);
Texture2D<float4> DepthTex     : register(t1);
Texture2D<float4> PrevSsrTex   : register(t2);
Texture2D<float4> VelocityTex  : register(t3); // FF14 sVelocity.T (prevUV - curUV)
Texture2D<float4> PrevDepthTex : register(t4); // FF14 sDepthPrev.T
SamplerState LinearClamp       : register(s0);

RWTexture2D<float4> OutSsr     : register(u0);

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
    OutSsr.GetDimensions(outW, outH);
    if (tid.x >= outW || tid.y >= outH)
        return;

    float2 uv = (float2(tid.xy) + 0.5) * InvHalfRes;
    float centerDepth = DepthTex.SampleLevel(LinearClamp, uv, 0.0).x;
    float4 curVal = RawSsrTex.SampleLevel(LinearClamp, uv, 0.0);

    if (centerDepth <= 0.00015 || HasHistory <= 0.5 || TemporalBlend <= 0.01)
    {
        OutSsr[tid.xy] = curVal;
        return;
    }

    // 3x3 depth-aware neighborhood bounds + subtle spatial stabilization for variance clamping.
    float4 minNbr = curVal;
    float4 maxNbr = curVal;
    float4 spatialAccum = curVal * 2.0;
    float spatialW = 2.0;
    [unroll] for (int dy = -1; dy <= 1; ++dy)
    {
        [unroll] for (int dx = -1; dx <= 1; ++dx)
        {
            if (dx == 0 && dy == 0) continue;
            float2 suv = saturate(uv + float2((float)dx, (float)dy) * InvHalfRes);
            float sd = DepthTex.SampleLevel(LinearClamp, suv, 0.0).x;
            float relDiff = abs(sd - centerDepth) / max(centerDepth, 0.0005);
            if (relDiff < 0.08)
            {
                float4 s = RawSsrTex.SampleLevel(LinearClamp, suv, 0.0);
                minNbr = min(minNbr, s);
                maxNbr = max(maxNbr, s);
                float w = exp(-relDiff * 24.0);
                spatialAccum += s * w;
                spatialW += w;
            }
        }
    }
    curVal = spatialAccum / max(spatialW, 1e-4);

    // Prefer FF14's exact per-pixel + per-object sVelocity.T (prevUV = uv + vel); fall back to camera matrix reprojection.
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
        // Reject disoccluded pixels using FF14's native sDepthPrev.T when available.
        float disoccWeight = 1.0;
        if (HasPrevDepthTex > 0.5)
        {
            float prevD = PrevDepthTex.SampleLevel(LinearClamp, prevUV, 0.0).x;
            float relD = abs(prevD - centerDepth) / max(centerDepth, 0.0005);
            disoccWeight = saturate(1.0 - smoothstep(0.06, 0.20, relD));
        }

        if (disoccWeight > 0.02)
        {
            float4 prevVal = PrevSsrTex.SampleLevel(LinearClamp, prevUV, 0.0);
            if (!any(isnan(prevVal)) && !any(isinf(prevVal)))
            {
                float4 pad = max((maxNbr - minNbr) * 0.22, float4(0.02, 0.02, 0.02, 0.03));
                float4 clampedPrev = clamp(prevVal, minNbr - pad, maxNbr + pad);
                float diff = length(prevVal.rgb - clampedPrev.rgb) + abs(prevVal.a - clampedPrev.a) * 1.5;
                float alpha = saturate(TemporalBlend) * disoccWeight * saturate(1.0 - diff * 2.2);
                curVal = lerp(curVal, clampedPrev, alpha);
            }
        }
    }

    OutSsr[tid.xy] = max(curVal, 0.0);
}
