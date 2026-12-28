// SMSM r17 — Analytical Matrix-Reprojected Half-Res Temporal Roof-Openness Stabilizer (cs_5_0)
// F12: True PCF (compare-before-interpolate via 21 discrete RoofMapTex.Load texels with exact Oct12 weights)
//      eliminates 10x sub-texel height-interpolation cliff amplification along sharp roof eaves.
// F11+F13: Reprojects static world geometry directly via PrevCamera matrices (immune to missing/zero sVelocity.T
//      under FXAA/no-TAA) with strict linear-distance disocclusion rejection.
// Output RGBA16F: r = stabilized roofOpen [0..1], g = edgeFade [0..1], b = linearDist (meters), a = valid (0 or 1).

cbuffer RoofTemporalParams : register(b0)
{
    float2 InvHalfRes;
    float  TemporalBlend;      // 0..0.975 (FPS-independent ~140ms stabilization window up to 240 FPS)
    float  HasHistory;         // >0.5 when PrevRoofTex & PrevCamera are valid
    float  RoofUsesPrevCamera; // >0.5 when RoofMap matches PrevCamera (PreDL / PostAuto / age=1 PostDL)
    float3 Pad;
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

// F12: True Compare-Before-Interpolate 21-tap discrete RoofMap PCF (exact Oct12 kernel weights).
// Never linearly interpolates encoded roof heights across eave cliffs before thresholding!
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

    uint rw, rh;
    RoofMapTex.GetDimensions(rw, rh);
    float2 size = float2(rw, rh);
    int2 maxTex = int2(rw, rh) - 1;

    float2 chW = RoofMatParam[3].xy;
    bool useWeights = (dot(chW, chW) > 1e-4);
    // Gentle world-space organic domain warp (±0.9 RoofMap texels, ~11cm) locked to world XZ
    float2 driftWarp = float2(
        ValueNoise2W(wpWarp.xz * 1.15 + float2(3.7, 9.1)) - 0.5,
        ValueNoise2W(wpWarp.xz * 1.15 + float2(17.3, 5.4)) - 0.5) * (0.90 / size);

    // All 12 half-texel Oct12 taps share the same fractional texel offset f = frac(pos),
    // collapsing 48 bilinear taps into 21 unique discrete RoofMapTex.Load calls (4 corners have 0 weight).
    float2 pos = (rCoord.xy + driftWarp) * size;
    int2 anchor = int2(floor(pos));
    float2 f = frac(pos);
    static const float K[25] = {
        0.0, 1.0, 1.0, 0.0, 0.0,
        1.0, 2.0, 2.0, 1.0, 0.0,
        1.0, 2.0, 2.0, 1.0, 0.0,
        0.0, 1.0, 1.0, 0.0, 0.0,
        0.0, 0.0, 0.0, 0.0, 0.0
    };

    float openSum = 0.0;
    [unroll] for (int y = 0; y < 5; ++y)
    {
        [unroll] for (int x = 0; x < 5; ++x)
        {
            if ((x == 0 || x == 4) && (y == 0 || y == 4))
                continue;
            int i = 5 * y + x;
            int j = 5 * y + (x + 4) % 5;
            float w = lerp(lerp(K[i], K[j], f.x),
                           lerp(K[(i + 20) % 25], K[(j + 20) % 25], f.x), f.y);
            int2 q = clamp(anchor + int2(x - 2, y - 2), int2(0, 0), maxTex);
            float2 rawR = clamp(RoofMapTex.Load(int3(q, 0)).xy, 1e-4, 0.9999);
            float2 decR = 0.5 - log2(1.0 / rawR - 1.0) * 0.069315;
            float roofH = useWeights ? dot(chW, decR) : decR.x;
            openSum += w * smoothstep(-0.007, 0.009, roofH - rCoord.z);
        }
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
        // Analytical PrevCamera reprojection for static world surfaces (immune to FXAA/zero/stale sVelocity.T)
        float4 w4 = float4(worldPos, 1.0);
        float3 prevViewPos = float3(dot(prevCam[0], w4), dot(prevCam[1], w4), dot(prevCam[2], w4));
        float expectedPrevDist = length(prevViewPos);

        float2 prevUV = uv;
        if (ProjectPrevViewToUV(prevViewPos, prevUV))
        {
            float4 prevHist = PrevRoofTex.SampleLevel(LinearClamp, prevUV, 0.0);
            if (prevHist.a > 0.92 && prevHist.b > 0.0 && prevHist.b < 1e4)
            {
                // Strict linear-distance continuity rejects disoccluded ground behind moving characters/pillars!
                float relDist = abs(prevHist.b - expectedPrevDist) / max(expectedPrevDist, 0.5);
                float distMatch = saturate(1.0 - smoothstep(0.025, 0.075, relDist));
                if (distMatch > 0.02)
                {
                    float alpha = saturate(TemporalBlend) * distMatch;
                    finalOpen = lerp(curOpen, saturate(prevHist.r), alpha);
                }
            }
        }
    }

    OutRoof[tid.xy] = float4(saturate(finalOpen), saturate(curEdge), curDist, 1.0);
}
