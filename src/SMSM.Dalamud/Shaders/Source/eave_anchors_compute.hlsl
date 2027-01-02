// SMSM r18 — Dedicated World-Space Eave Anchor Ring-Buffer Update Compute Shader (cs_5_0)
// Split out of studio_fx_compute.hlsl for clean pipeline modularity & minimal register pressure.
// Mirrors EaveAnchorPlan in RoofRedirectPlan.cs (0.18 m cells, 384x384 ring buffer).

#include "Ff14Common.hlsli"
#include "RoofCommon.hlsli"

cbuffer Camera : register(b0)
{
    float4 camera[6]; // 0..2 = View, 3..5 = InvView
}

cbuffer EaveAnchorParams : register(b1)
{
    float RoofUsesPrevCamera;
    float EaveDelta;
    float2 Pad;
}

cbuffer PrevCamera : register(b2)
{
    float4 prevCam[3]; // 0..2 = PrevView
}

cbuffer RoofMatrixCb : register(b3)
{
    float4 RoofMatrix[4]; // FF14 weather.shpk g_RoofMatrix
}

cbuffer RoofMatParamCb : register(b4)
{
    float4 RoofMatParam[4]; // FF14 weather.shpk g_MaterialParam (row 3 .xy selects active roof channels)
}

Texture2D<float4> RoofMapTex : register(t0);
Texture2D<float4> EaveAtlas  : register(t1);

RWTexture2D<float4> OutEaveAtlas : register(u0);

static const float EAVE_CELL = 0.18;
static const int   EAVE_SIDE = 384;

int2 EaveSlot(int2 cell)
{
    return cell - int2(floor(float2(cell) / EAVE_SIDE)) * EAVE_SIDE;
}

float EaveTile(int2 cell)
{
    int2 tile = int2(floor(float2(cell) / EAVE_SIDE));
    return float(tile.x + 4096 * tile.y);
}

float2 EavePoint(int2 cell, uint hash)
{
    float2 jitter = float2(hash & 1023u, (hash >> 10u) & 1023u) / 1023.0;
    return (float2(cell) + 0.18 + 0.64 * jitter) * EAVE_CELL;
}

bool WorldToRoofCoord(float3 wp, out float3 rCoord)
{
    return Ff14WorldToRoofCoord(
        wp,
        RoofUsesPrevCamera > 0.5,
        camera[0], camera[1], camera[2],
        prevCam[0], prevCam[1], prevCam[2],
        RoofMatrix[0], RoofMatrix[1], RoofMatrix[2], RoofMatrix[3],
        0.02,
        rCoord);
}

float LoadRoofZ(int2 tc, int2 maxTex, float2 chW)
{
    int2 q = clamp(tc, int2(0, 0), maxTex);
    return Ff14DecodeRoofLogit(RoofMapTex.Load(int3(q, 0)).xy, chW);
}

bool SampleRoofWorldY(float3 rc, float camY, float invDzPerMeter, float2 roofSize, int2 maxTex, float2 chW, out float worldY)
{
    if (!all(rc.xy > 0.015) || !all(rc.xy < 0.985))
    {
        worldY = camY;
        return false;
    }
    int2 tc = clamp(int2(rc.xy * roofSize), int2(0, 0), maxTex);
    worldY = camY + (LoadRoofZ(tc, maxTex, chW) - rc.z) * invDzPerMeter;
    return true;
}

bool ProbeEave(float3 camW, float2 dripXZ, float4 old, out float2 heights)
{
    heights = 0;
    uint rw, rh;
    RoofMapTex.GetDimensions(rw, rh);
    float2 roofSize = float2(rw, rh);
    int2 maxTex = int2(rw, rh) - 1;
    float2 chW = RoofMatParam[3].xy;

    float3 origin, unitX, unitY, unitZ;
    if (!WorldToRoofCoord(camW, origin) ||
        !WorldToRoofCoord(camW + float3(1, 0, 0), unitX) ||
        !WorldToRoofCoord(camW + float3(0, 1, 0), unitY) ||
        !WorldToRoofCoord(camW + float3(0, 0, 1), unitZ))
        return false;
    float dzPerMeter = unitY.z - origin.z;
    if (abs(dzPerMeter) < 1e-5) return false;
    float invDzPerMeter = rcp(dzPerMeter);

    float3 basisX = unitX - origin;
    float3 basisZ = unitZ - origin;
    float texPerMeter = max(length(basisX.xy * roofSize), length(basisZ.xy * roofSize));
    if (texPerMeter < 0.5) return false;
    float texelM = rcp(texPerMeter);

    // Texel-aware world distances for the 2048 R16G16_UNORM roof map (mirrors EaveAnchorPlan.Steps).
    float stepEdge = max(0.20, texelM * 1.50);
    float stepMid  = max(0.27, texelM * 2.30);
    float stepDeep = stepMid + max(0.36, texelM * 1.15);
    float stepOut1 = max(0.13, texelM * 1.25);
    float stepOut2 = max(0.28, texelM * 2.45);

    float3 rc0;
    if (!WorldToRoofCoord(float3(dripXZ.x, camW.y, dripXZ.y), rc0)) return false;
    float hC;
    if (!SampleRoofWorldY(rc0, camW.y, invDzPerMeter, roofSize, maxTex, chW, hC)) return false;

    static const float2 Dirs8[8] = {
        float2( 1.0,  0.0), float2(-1.0,  0.0), float2( 0.0,  1.0), float2( 0.0, -1.0),
        float2( 0.70710678,  0.70710678), float2(-0.70710678,  0.70710678),
        float2( 0.70710678, -0.70710678), float2(-0.70710678, -0.70710678)
    };
    float2 dirSum = 0.0;
    int highCount = 0;
    [unroll] for (int i = 0; i < 8; ++i)
    {
        float2 off = Dirs8[i] * stepMid;
        float h;
        if (SampleRoofWorldY(rc0 + basisX * off.x + basisZ * off.y, camW.y, invDzPerMeter, roofSize, maxTex, chW, h))
        {
            if (h > hC + 1.35)
            {
                highCount++;
                dirSum += Dirs8[i];
            }
        }
    }

    if (highCount >= 2 && highCount <= 5 && dot(dirSum, dirSum) > 0.04)
    {
        float2 N = normalize(dirSum);
        float2 T = float2(-N.y, N.x);
        float3 dN = basisX * N.x + basisZ * N.y;
        float3 dT = basisX * T.x + basisZ * T.y;

        float hEdge, hIn2, hIn3, hIn4, hOut1, hOut2;
        float stepCatch = stepDeep + 0.52;
        if (SampleRoofWorldY(rc0 + dN * stepMid,   camW.y, invDzPerMeter, roofSize, maxTex, chW, hIn2) &&
            SampleRoofWorldY(rc0 + dN * stepDeep,  camW.y, invDzPerMeter, roofSize, maxTex, chW, hIn3) &&
            SampleRoofWorldY(rc0 + dN * stepCatch, camW.y, invDzPerMeter, roofSize, maxTex, chW, hIn4) &&
            SampleRoofWorldY(rc0 - dN * stepOut1,  camW.y, invDzPerMeter, roofSize, maxTex, chW, hOut1) &&
            SampleRoofWorldY(rc0 - dN * stepOut2,  camW.y, invDzPerMeter, roofSize, maxTex, chW, hOut2))
        {
            float slopeIn = hIn3 - hIn2;
            float slopeCatch = (hIn4 - hIn3) * (max(stepDeep - stepMid, 0.15) / 0.52);
            float slopePerM = clamp(slopeIn / max(stepDeep - stepMid, 0.15), 0.0, 1.35);
            float lo = 0, hi = stepMid;
            [unroll] for (int j = 0; j < 4; ++j)
            {
                float mid = (lo + hi) * 0.5;
                float hm;
                if (!SampleRoofWorldY(rc0 + dN * mid, camW.y, invDzPerMeter, roofSize, maxTex, chW, hm))
                    return false;
                if (hm > hC + 1.25) hi = mid;
                else lo = mid;
            }
            float lipPos = (lo + hi) * 0.5;
            float edgeProbe = max(lipPos + 0.07, stepEdge);
            if (!SampleRoofWorldY(rc0 + dN * edgeProbe, camW.y, invDzPerMeter, roofSize, maxTex, chW, hEdge))
                return false;
            float lipDist = max(stepMid - lipPos, 0.05);
            float roofLipTop = hIn2 - slopePerM * lipDist;
            float eaveY = clamp(roofLipTop - 0.12, min(hEdge, roofLipTop) - 0.18, hIn2 - 0.06);

            bool roofPlanarOk = (slopeIn >= -0.32 && slopeIn <= 0.72) &&
                                (abs(slopeCatch - slopeIn) < 0.34) &&
                                (hEdge <= roofLipTop + 0.55 && hEdge >= roofLipTop - 1.25);

            bool groundOk = false;
            float groundY = hC;
            if (hOut1 < eaveY - 1.25 && hOut2 < eaveY - 1.15)
            {
                if (abs(hOut1 - hOut2) < 0.42 && hC > hOut1 && (hC - hOut1) < 1.35)
                {
                    groundY = min(hOut1, hOut2);
                    groundOk = true;
                }
                else if (abs(hOut1 - hC) < 0.70 && abs(hOut2 - hOut1) < 0.70)
                {
                    groundY = min(hC, hOut1);
                    groundOk = true;
                }
            }

            float cliff = eaveY - groundY;
            bool cliffOk = roofPlanarOk && groundOk &&
                           (cliff > 1.55 && cliff < 7.5) &&
                           (hC < eaveY - 1.05) &&
                           (hEdge > groundY + 1.10) &&
                           (hIn2 > groundY + 1.50) &&
                           (hIn3 > groundY + 1.45) &&
                           (hIn4 > groundY + 1.45);

            if (cliffOk)
            {
                bool tangentOk = false;
                [unroll] for (int side = 0; side < 2; ++side)
                {
                    float s = (side == 0) ? 1.0 : -1.0;
                    float hr1, hr2, hr3, hr2Deep, hg1, hg2, hg3;
                    if (SampleRoofWorldY(rc0 + dN * stepMid  + dT * (s * 0.38), camW.y, invDzPerMeter, roofSize, maxTex, chW, hr1) &&
                        SampleRoofWorldY(rc0 + dN * stepMid  + dT * (s * 0.76), camW.y, invDzPerMeter, roofSize, maxTex, chW, hr2) &&
                        SampleRoofWorldY(rc0 + dN * stepMid  + dT * (s * 1.14), camW.y, invDzPerMeter, roofSize, maxTex, chW, hr3) &&
                        SampleRoofWorldY(rc0 + dN * stepDeep + dT * (s * 0.76), camW.y, invDzPerMeter, roofSize, maxTex, chW, hr2Deep) &&
                        SampleRoofWorldY(rc0 - dN * stepOut1 + dT * (s * 0.38), camW.y, invDzPerMeter, roofSize, maxTex, chW, hg1) &&
                        SampleRoofWorldY(rc0 - dN * stepOut1 + dT * (s * 0.76), camW.y, invDzPerMeter, roofSize, maxTex, chW, hg2) &&
                        SampleRoofWorldY(rc0 - dN * stepOut1 + dT * (s * 1.14), camW.y, invDzPerMeter, roofSize, maxTex, chW, hg3))
                    {
                        float deepSlopeT = hr2Deep - hr2;
                        float3 rise = float3(hr1, hr2, hr3) - hIn2;
                        float3 steps = float3(1, 2, 3);
                        float grade = dot(rise, steps) / 14.0;
                        float tolerance = clamp(0.12 + texelM * 0.50, 0.12, 0.22);
                        if (abs(grade) < 0.44 && all(abs(rise - grade * steps) < tolerance) &&
                            abs(deepSlopeT - slopeIn) < 0.38 &&
                            deepSlopeT >= -0.30 && deepSlopeT <= 0.74 &&
                            (hr1 - hg1) > 1.30 &&
                            (hr2 - hg2) > 1.25 &&
                            (hr3 - hg3) > 1.20 &&
                            abs(hg1 - groundY) < 1.05 &&
                            abs(hg2 - groundY) < 1.30)
                        {
                            tangentOk = true;
                        }
                    }
                }

                if (tangentOk)
                {
                    heights = float2(eaveY, groundY);
                    return true;
                }
            }
        }
    }

    if (old.z > 0 && hC < old.x - 1.10 && (old.x - old.y) < 7.5)
    {
        static const float2 Axes4[4] = {
            float2(1.0, 0.0), float2(0.0, 1.0),
            float2(0.70710678, 0.70710678), float2(-0.70710678, 0.70710678)
        };
        float reStep = max(0.15, texelM * 1.45);
        [unroll] for (int a = 0; a < 4; ++a)
        {
            float3 dA = (basisX * Axes4[a].x + basisZ * Axes4[a].y) * reStep;
            float hp, hn;
            if (SampleRoofWorldY(rc0 + dA, camW.y, invDzPerMeter, roofSize, maxTex, chW, hp) &&
                SampleRoofWorldY(rc0 - dA, camW.y, invDzPerMeter, roofSize, maxTex, chW, hn))
            {
                float sgn = (hp >= hn) ? 1.0 : -1.0;
                float hHi = max(hp, hn);
                float hLo = min(hp, hn);
                float hHi2, hLo2;
                if (SampleRoofWorldY(rc0 + dA * (sgn * 1.85), camW.y, invDzPerMeter, roofSize, maxTex, chW, hHi2) &&
                    SampleRoofWorldY(rc0 - dA * (sgn * 1.85), camW.y, invDzPerMeter, roofSize, maxTex, chW, hLo2))
                {
                    if (abs(max(hHi, hHi2) - old.x) < 0.55 &&
                        abs(min(hLo, hLo2) - old.y) < 0.38 &&
                        hHi2 > old.y + 1.55 &&
                        hLo2 < old.x - 1.35)
                    {
                        heights = old.xy;
                        return true;
                    }
                }
            }
        }
    }

    return false;
}

// Each cell has a single writer. xy = fixed source and landing heights,
// z = negative acquisition time / positive remaining confidence, w = world tile.
[numthreads(8, 8, 1)]
void UpdateEaveAnchors(uint3 tid : SV_DispatchThreadID)
{
    float3 camW = float3(camera[3].w, camera[4].w, camera[5].w);
    int2 cell = int2(floor(camW.xz / EAVE_CELL)) + int2(tid.xy) - EAVE_SIDE / 2;
    int2 slot = EaveSlot(cell);
    float tile = EaveTile(cell);
    float4 old = EaveAtlas.Load(int3(slot, 0));
    if (EaveDelta <= 0 || old.w != tile) old = 0;
    float2 heights;
    bool found = ProbeEave(camW, EavePoint(cell, Ff14PcgHash3(int3(cell.x, 73, cell.y))), old, heights);
    bool match = found && all(abs(heights - old.xy) < float2(0.30, 0.25));
    float dt = clamp(EaveDelta, 0.001, 0.05);
    float4 result = 0;
    if (old.z > 0)
    {
        float confidence = match ? min(1.0, old.z + dt * 3.0) : old.z - dt * 0.85;
        if (confidence > 0) result = float4(old.xy, confidence, tile);
    }
    else if (found)
    {
        float age = (match ? -old.z : 0.0) + dt;
        result = float4(match && old.z < 0 ? old.xy : heights, age >= 0.18 ? 0.36 : -age, tile);
    }
    OutEaveAtlas[slot] = result;
}
