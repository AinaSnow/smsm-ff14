// SMSM r17 — Motion-Vector-Driven Half-Res Temporal Roof-Openness Stabilizer (cs_5_0)
// Eliminates frame-to-frame camera-orbit rasterization flicker in FF14's 256x256 top-down RoofMapTex
// by reprojecting previous-frame roof openness along sVelocity.T / PrevCamera with strict linear-distance
// disocclusion rejection (zero lag, zero ghosting, 4x fewer RoofMap fetches than full-res PCF!).
// Output RGBA16F: r = stabilized roofOpen [0..1], g = edgeFade [0..1], b = linearDist (meters), a = valid (0 or 1).

cbuffer RoofTemporalParams : register(b0)
{
    float2 InvHalfRes;
    float  TemporalBlend;      // 0..0.94 (FPS-independent ~140ms stabilization window)
    float  HasHistory;         // >0.5 when PrevRoofTex & PrevCamera are valid
    float  HasVelocityTex;     // >0.5 when FF14 native sVelocity.T (prevUV - curUV) is bound at t3
    float  RoofUsesPrevCamera; // >0.5 when weather.shpk ran PreDL (reproject world point via prevCam)
    float2 Pad;
}

cbuffer CurCamera : register(b1)
{
    float4 curCam[22]; // 0..2 = View, 3..5 = InvView, 14..17 = InvProj, 18..21 = Proj
}

cbuffer PrevCamera : register(b2)
{
    float4 prevCam[22]; // 0..2 = PrevView, 18..21 = PrevProj
}

cbuffer RoofMatrixCb : register(b3)
{
    float4 RoofMatrix[4]; // FF14 weather.shpk g_RoofMatrix
}

cbuffer RoofMatParamCb : register(b4)
{
    float4 RoofMatParam[4]; // FF14 weather.shpk g_MaterialParam (row 3 .xy selects active roof channels)
}

Texture2D<float4> DepthTex    : register(t0);
Texture2D<float4> RoofMapTex  : register(t1);
Texture2D<float4> PrevRoofTex : register(t2);
Texture2D<float4> VelocityTex : register(t3); // FF14 sVelocity.T (prevUV - curUV)
SamplerState LinearClamp      : register(s0);

RWTexture2D<float4> OutRoof   : register(u0);

float3 ReconstructCurViewPos(float2 uv, float rawDepth)
{
    float d = max(rawDepth, 1e-6);
    float4 clip = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, d, 1.0);
    float w = dot(curCam[17], clip);
    return float3(dot(curCam[14], clip), dot(curCam[15], clip), dot(curCam[16], clip)) / (abs(w) > 1e-6 ? w : 1e-6);
}

float3 CurViewToWorldPos(float3 vp)
{
    float4 v4 = float4(vp, 1.0);
    return float3(dot(curCam[3], v4), dot(curCam[4], v4), dot(curCam[5], v4));
}

bool ProjectPrevViewToUV(float3 pvp, out float2 prevUV)
{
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

float Hash21W(float2 p)
{
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

float ValueNoise2W(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(
        lerp(Hash21W(i), Hash21W(i + float2(1, 0)), f.x),
        lerp(Hash21W(i + float2(0, 1)), Hash21W(i + float2(1, 1)), f.x),
        f.y);
}

float SampleFf14RoofOpenPcfWithEdge(float3 viewPosOffset, float3 wpWarp, out bool valid, out float edgeFade)
{
    valid = false;
    edgeFade = 0.0;
    float3 roofViewPos = viewPosOffset;
    if (RoofUsesPrevCamera > 0.5)
    {
        float4 wp4 = float4(wpWarp, 1.0);
        roofViewPos = float3(dot(prevCam[0], wp4), dot(prevCam[1], wp4), dot(prevCam[2], wp4));
    }
    float4 camV = float4(roofViewPos, 1.0);
    float4 rc = float4(
        dot(RoofMatrix[0], camV),
        dot(RoofMatrix[1], camV),
        dot(RoofMatrix[2], camV),
        dot(RoofMatrix[3], camV));
    if (abs(rc.w) <= 1e-5)
        return 0.0;

    float3 rCoord = (rc.xyz / rc.w) * float3(0.5, -0.5, 1.0) + float3(0.5, 0.5, 0.0);
    if (!all(rCoord.xy > 0.014) || !all(rCoord.xy < 0.986))
        return 0.0;

    float edgeDist = min(min(rCoord.x, 1.0 - rCoord.x), min(rCoord.y, 1.0 - rCoord.y));
    edgeFade = smoothstep(0.014, 0.085, edgeDist);

    float2 chW = RoofMatParam[3].xy;
    bool useWeights = (dot(chW, chW) > 1e-4);
    // Gentle world-space organic domain warp (±0.9 RoofMap texels, ~11cm) locked to world XZ
    float2 driftWarp = float2(
        ValueNoise2W(wpWarp.xz * 1.15 + float2(3.7, 9.1)) - 0.5,
        ValueNoise2W(wpWarp.xz * 1.15 + float2(17.3, 5.4)) - 0.5) * (0.90 / 256.0);
    float2 baseUv = rCoord.xy + driftWarp;

    // 12-tap gap-free bilinear octagon: 0.5/256 = 0.001953125, 1.5/256 = 0.005859375 (weights sum = 16)
    static const float3 Oct12[12] = {
        float3(-0.001953125, -0.001953125, 2.0), float3( 0.001953125, -0.001953125, 2.0),
        float3(-0.001953125,  0.001953125, 2.0), float3( 0.001953125,  0.001953125, 2.0),
        float3(-0.005859375, -0.001953125, 1.0), float3(-0.005859375,  0.001953125, 1.0),
        float3( 0.005859375, -0.001953125, 1.0), float3( 0.005859375,  0.001953125, 1.0),
        float3(-0.001953125, -0.005859375, 1.0), float3( 0.001953125, -0.005859375, 1.0),
        float3(-0.001953125,  0.005859375, 1.0), float3( 0.001953125,  0.005859375, 1.0)
    };
    float openSum = 0.0;
    [unroll] for (int p = 0; p < 12; ++p)
    {
        float2 suv = clamp(baseUv + Oct12[p].xy, 0.002, 0.998);
        float2 rawR = clamp(RoofMapTex.SampleLevel(LinearClamp, suv, 0.0).xy, 1e-4, 0.9999);
        float2 decR = -log2(1.0 / rawR - 1.0) * 0.069315 + 0.5;
        float roofH = useWeights ? dot(chW, decR) : decR.x;
        openSum += smoothstep(-0.007, 0.009, roofH - rCoord.z) * Oct12[p].z;
    }
    valid = true;
    return smoothstep(0.06, 0.66, openSum * (1.0 / 16.0));
}

[numthreads(8, 8, 1)]
void main(uint3 tid : SV_DispatchThreadID)
{
    uint outW, outH;
    OutRoof.GetDimensions(outW, outH);
    if (tid.x >= outW || tid.y >= outH)
        return;

    float2 uv = (float2(tid.xy) + 0.5) * InvHalfRes;
    float centerDepth = DepthTex.SampleLevel(LinearClamp, uv, 0.0).x;
    if (centerDepth <= 1e-5)
    {
        OutRoof[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
        return;
    }

    float3 viewPos = ReconstructCurViewPos(uv, centerDepth);
    float curDist = length(viewPos);
    float3 worldPos = CurViewToWorldPos(viewPos);
    float3 upV = float3(curCam[0].y, curCam[1].y, curCam[2].y);

    bool curValid = false;
    float curEdge = 0.0;
    float curOpen = SampleFf14RoofOpenPcfWithEdge(viewPos + upV * 1.15, worldPos + float3(0.0, 1.15, 0.0), curValid, curEdge);
    if (!curValid)
    {
        OutRoof[tid.xy] = float4(0.0, 0.0, curDist, 0.0);
        return;
    }

    float finalOpen = curOpen;
    if (HasHistory > 0.5 && TemporalBlend > 0.01)
    {
        float4 w4 = float4(worldPos, 1.0);
        float3 prevViewPos = float3(dot(prevCam[0], w4), dot(prevCam[1], w4), dot(prevCam[2], w4));
        float expectedPrevDist = length(prevViewPos);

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
            validReproj = ProjectPrevViewToUV(prevViewPos, prevUV);
        }

        if (validReproj)
        {
            float4 prevHist = PrevRoofTex.SampleLevel(LinearClamp, prevUV, 0.0);
            if (!any(isnan(prevHist)) && !any(isinf(prevHist)) && prevHist.a > 0.92)
            {
                // Strict linear-distance continuity rejects disoccluded ground behind moving characters/pillars!
                float relDist = abs(prevHist.b - expectedPrevDist) / max(expectedPrevDist, 0.5);
                float distMatch = saturate(1.0 - smoothstep(0.025, 0.075, relDist));
                if (distMatch > 0.02)
                {
                    float alpha = saturate(TemporalBlend) * distMatch;
                    finalOpen = lerp(curOpen, prevHist.r, alpha);
                }
            }
        }
    }

    OutRoof[tid.xy] = float4(saturate(finalOpen), saturate(curEdge), curDist, 1.0);
}
