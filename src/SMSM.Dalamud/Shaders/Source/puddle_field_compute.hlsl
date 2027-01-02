// SMSM r18 Phase 3 — Full-Resolution Ground Puddle, Porous Wetness & Dual-Source Ripple Field (cs_5_0)
// Output (RGBA16F):
//   R = standing puddle depth [0..1] (0 under covered porches, non-env, real water, lush grass)
//   G = porous stone/cobble dampness [0..1] (wets faster & wider halo, evaporates slower than puddles)
//   BA = combined surface ripple normal perturbation XZ (open-sky raindrops + synchronized eave impacts + wind capillary waves)

#include "Ff14Common.hlsli"
#include "RoofCommon.hlsli"

cbuffer Camera : register(b0)
{
    float4 camera[22]; // 0..2=View, 3..5=InvView, 14..17=InvProj, 18..21=Proj
}

cbuffer PuddleFieldParams : register(b1)
{
    float2 InvFullRes;
    float  ElapsedTime;
    float  PuddleAmount;
    float  PorousDampAmount;
    float  SkyRippleAmount;
    float  EaveRippleAmount;
    float  HasMaterialTex;
    float  HasAlbedoTex;
    float  HasShaderTypeTable;
    float  HasRoofMap;
    float  RoofUsesPrevCamera;
    float  HasDepthWithWater;
    float  HasEaveAtlas;
    float  WorldRoofEnable;
    float  GustPulse;
    float2 EaveWindXZ;
    float2 Pad0;
}

cbuffer LightDrawParam : register(b2)
{
    float4 LightDrawCtrl; // .x selects NormalTex.a vs MaterialTex.r for MaterialShaderTypeID
}

cbuffer PrevCamera : register(b3)
{
    float4 prevCam[22]; // 0..2 = PrevView
}

cbuffer RoofMatrixCb : register(b4)
{
    float4 RoofMatrix[4];
}

cbuffer RoofMatParamCb : register(b5)
{
    float4 RoofMatParam[4];
}

cbuffer WorldRoofParams : register(b6)
{
    float WorldRoofInvW;
    float WorldRoofInvH;
    float WorldRoofCellSize;
    float WorldRoofHalfExtent;
    float WorldRoofOriginX;
    float WorldRoofOriginZ;
    float WorldRoofHeightBias;
    float WorldRoofMaxAge;
    float WorldRoofGridSize;
    float WorldRoofMaxDist;
    float WorldRoofHasMaterial;
    float WorldRoofPad2;
    uint  WorldRoofFrame;
    uint  WorldRoofPad3;
    uint  WorldRoofPad4;
    uint  WorldRoofPad5;
}

Texture2D<float4> DepthTex           : register(t0);
Texture2D<float4> NormalTex          : register(t1);
Texture2D<float4> MaterialTex        : register(t2);
Texture2D<float4> AlbedoTex          : register(t3);
StructuredBuffer<Ff14ShaderTypeParam> ShaderTypeTable : register(t4);
Texture2D<float4> RoofMapTex         : register(t5);
Texture2D<float4> DepthWithWaterTex  : register(t6);
Texture2D<float4> EaveAtlas          : register(t7);
Texture2D<float>  WorldRoofHeightTex : register(t8);
Texture2D<uint>   WorldRoofFrameTex  : register(t9);
SamplerState LinearClamp             : register(s0);

RWTexture2D<float4> OutPuddle        : register(u0);

static const float EAVE_CELL = 0.18;
static const int   EAVE_SIDE = 384;

float3 ReconstructViewPos(float2 uv, float rawDepth)
{
    return Ff14ReconstructViewPos(uv, rawDepth, camera[14], camera[15], camera[16], camera[17]);
}

float3 ViewToWorldPos(float3 vp)
{
    return Ff14ViewToWorldPos(vp, camera[3], camera[4], camera[5]);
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

bool SampleRoofOpenSingle(float3 pos, out float openSky)
{
    float3 rc;
    if (!WorldToRoofCoord(pos, rc))
    {
        openSky = 0.0;
        return false;
    }
    float z = Ff14DecodeRoofLogit(RoofMapTex.SampleLevel(LinearClamp, rc.xy, 0.0).xy, RoofMatParam[3].xy);
    openSky = smoothstep(-0.002, 0.008, z - rc.z);
    return true;
}

float WorldRoofOpen(float3 pos, out float valid)
{
    valid = 0.0;
    if (WorldRoofEnable < 0.5 || WorldRoofFrame == 0u)
        return 1.0;
    int grid = (int)WorldRoofGridSize;
    int2 c = (int2)floor((pos.xz - float2(WorldRoofOriginX, WorldRoofOriginZ)) / WorldRoofCellSize);
    static const int2 Offsets[5] = { int2(0, 0), int2(1, 0), int2(-1, 0), int2(0, 1), int2(0, -1) };
    float sum = 0.0;
    float cnt = 0.0;
    [unroll] for (int i = 0; i < 5; ++i)
    {
        int2 q = c + Offsets[i];
        if (any(q < 0) || any(q >= grid))
            continue;
        uint f = WorldRoofFrameTex.Load(int3(q, 0));
        if (f == 0u || f > WorldRoofFrame || (WorldRoofFrame - f) > (uint)WorldRoofMaxAge)
            continue;
        float h = WorldRoofHeightTex.Load(int3(q, 0)) - WorldRoofHeightBias;
        sum += 1.0 - smoothstep(0.02, 0.10, h - pos.y);
        cnt += 1.0;
    }
    if (cnt < 0.5)
        return 1.0;
    valid = 1.0;
    return sum / cnt;
}

// 5-tap geometric shelter openness combining 2048 R16G16_UNORM RoofMap + 0.05m WorldRoof (min).
bool ComputeShelterOpenness(float3 worldPos, out float openness)
{
    openness = 0.0;
    bool hasNative = false;
    float nativeOpen = 1.0;

    if (HasRoofMap > 0.5)
    {
        float3 probe = worldPos + float3(0.0, 0.08, 0.0);
        float cOpen;
        if (SampleRoofOpenSingle(probe, cOpen))
        {
            float sum = cOpen * 2.0;
            float wSum = 2.0;
            static const float2 Off4[4] = {
                float2(0.38, 0.0), float2(-0.38, 0.0),
                float2(0.0, 0.38), float2(0.0, -0.38)
            };
            [unroll] for (int i = 0; i < 4; ++i)
            {
                float o;
                if (SampleRoofOpenSingle(probe + float3(Off4[i].x, 0.0, Off4[i].y), o))
                {
                    sum += o;
                    wSum += 1.0;
                }
            }
            nativeOpen = smoothstep(0.08, 0.88, sum / wSum);
            hasNative = true;
        }
    }

    float wrValid;
    float wrOpen = WorldRoofOpen(worldPos + float3(0.0, 0.08, 0.0), wrValid);
    if (hasNative && wrValid > 0.5)
    {
        openness = min(nativeOpen, wrOpen);
        return true;
    }
    if (hasNative)
    {
        openness = nativeOpen;
        return true;
    }
    if (wrValid > 0.5)
    {
        openness = wrOpen;
        return true;
    }
    return false;
}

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

// Open-sky raindrop concentric ripple rings (2 staggered organic world-space grids).
float2 ComputeSkyRippleNormal(float2 worldXZ, float t)
{
    float2 grad = float2(0.0, 0.0);
    [unroll] for (int layer = 0; layer < 2; ++layer)
    {
        float scale = (layer == 0) ? 1.65 : 2.85;
        float speed = (layer == 0) ? 1.18 : 1.62;
        float2 p = worldXZ * scale + float2(layer * 17.3, layer * 31.7);
        int2 cell = int2(floor(p));
        float2 local = frac(p) - 0.5;

        uint h = Ff14PcgHash3(int3(cell, 5113 + layer * 97));
        float h1 = (h & 1023u) / 1023.0;
        float h2 = ((h >> 10u) & 1023u) / 1023.0;
        float h3 = ((h >> 20u) & 1023u) / 1023.0;
        float2 dropCenter = (float2(h1, h2) - 0.5) * 0.52;
        float phase = frac(t * speed + h1 * 7.13 + h3 * 5.41);

        float2 dVec = local - dropCenter;
        float dist = length(dVec);
        float radius = phase * 0.47;
        float ringDist = dist - radius;
        float envelope = exp(-ringDist * ringDist * 88.0) * (1.0 - phase) * smoothstep(0.0, 0.05, phase);
        float wave = sin(ringDist * 40.0) * envelope;
        float lw = (layer == 0) ? 1.0 : 0.76;
        grad += (dVec / max(dist, 0.004)) * wave * lw;
    }
    return grad;
}

// Wind-driven directional capillary wavelets across standing water.
float2 ComputeWindCapillaryNormal(float2 worldXZ, float2 windXZ, float gustPulse, float t)
{
    float wLen = length(windXZ);
    if (wLen < 0.03)
        return float2(0.0, 0.0);
    float2 wDir = windXZ / wLen;
    float2 wPerp = float2(-wDir.y, wDir.x);
    float along = dot(worldXZ, wDir);
    float across = dot(worldXZ, wPerp);

    float speed = (0.85 + 1.45 * wLen) * (0.75 + 0.45 * gustPulse);
    float p1 = along * 11.5 - t * speed * 4.2 + sin(across * 3.1 + t * 0.8) * 0.7;
    float p2 = along * 19.0 - t * speed * 6.5 + cos(across * 5.4 - t * 1.1) * 0.5;
    float w = cos(p1) * 0.62 + cos(p2) * 0.38;
    float amp = saturate(wLen * (0.45 + 0.55 * gustPulse)) * 0.24;
    return (wDir * w + wPerp * sin(across * 7.2 + t * 1.6) * 0.18) * amp;
}

// Deterministic synchronized eave drip-line pooling & expanding impact rings.
void EvaluateEaveImpacts(
    float3 worldPos,
    float distM,
    out float eavePoolBoost,
    out float2 eaveRippleGrad)
{
    eavePoolBoost = 0.0;
    eaveRippleGrad = float2(0.0, 0.0);
    if (HasEaveAtlas <= 0.5 || distM > 32.0)
        return;

    float windLen = length(EaveWindXZ);
    float2 windDir = (windLen > 1e-4) ? (EaveWindXZ / windLen) : float2(1.0, 0.0);
    float2 windPerp = float2(-windDir.y, windDir.x);
    int upwindSteps = (windLen > 0.05) ? 4 : 1;

    int2 seen[6];
    int seenCount = 0;

    static const float GRAV = 5.4;
    float ripFade = 1.0 - smoothstep(18.0, 28.0, distM);

    [loop] for (int s = 0; s <= upwindSteps; ++s)
    {
        [unroll] for (int o = -1; o <= 1; ++o)
        {
            float2 probeXZ = worldPos.xz - windDir * (s * EAVE_CELL) + windPerp * (o * EAVE_CELL);
            int2 c = (int2)floor(probeXZ / EAVE_CELL);

            bool dup = false;
            [unroll] for (int k = 0; k < 6; ++k)
            {
                if (k < seenCount && all(seen[k] == c))
                    dup = true;
            }
            if (dup)
                continue;

            float4 anchor = EaveAtlas.Load(int3(EaveSlot(c), 0));
            if (anchor.z <= 0.0 || anchor.w != EaveTile(c))
                continue;

            if (seenCount < 6)
                seen[seenCount++] = c;

            float eaveY = anchor.x;
            float groundY = anchor.y;
            if (abs(worldPos.y - groundY) > 0.45)
                continue;

            uint h0 = Ff14PcgHash3(int3(c.x, 73, c.y));
            float r1 = ((h0 >> 10u) & 1023u) / 1023.0;
            float2 dripXZ = EavePoint(c, h0);
            float dropSpan = clamp(eaveY - groundY, 0.40, 22.0);
            float tFallTotal = sqrt(2.0 * (dropSpan - 0.03) / GRAV);
            float2 landXZ = dripXZ + EaveWindOffsetXZ(EaveWindXZ, tFallTotal);

            float2 dLand = worldPos.xz - landXZ;
            float distLand = length(dLand);
            float anchorVis = smoothstep(0.0, 0.30, anchor.z);

            if (distLand < 0.42)
                eavePoolBoost = max(eavePoolBoost, smoothstep(0.42, 0.06, distLand) * anchorVis);

            if (EaveRippleAmount > 0.01 && distLand < 0.34 && ripFade > 0.005)
            {
                uint h1 = Ff14PcgHash3(int3(c.x * 3 + 11, 137, c.y * 5 + 7));
                float rEmit = (h1 & 1023u) * (1.0 / 1023.0);
                float phase = ((h1 >> 10u) & 1023u) * (1.0 / 1023.0);
                float emitInterval = lerp(0.62, 1.48, rEmit);
                float tCling = 0.28 + 0.16 * r1;
                float kHit = floor((ElapsedTime - tFallTotal - tCling) / emitInterval + phase);
                float impactAge = ElapsedTime - (kHit - phase) * emitInterval - tCling - tFallTotal;

                if (impactAge > 0.0 && impactAge < 0.65)
                {
                    float u = impactAge / 0.65;
                    float ringR = 0.018 + impactAge * 0.46;
                    float ringDiff = distLand - ringR;
                    float env = exp(-ringDiff * ringDiff * 340.0) * (1.0 - u) * smoothstep(0.0, 0.025, impactAge);
                    float wave = sin(ringDiff * 56.0) * env;
                    eaveRippleGrad += (dLand / max(distLand, 0.004)) * (wave * 1.45 * anchorVis * ripFade);
                }
            }
        }
    }
}

[numthreads(8, 8, 1)]
void main(uint3 tid : SV_DispatchThreadID)
{
    uint outW, outH;
    OutPuddle.GetDimensions(outW, outH);
    if (tid.x >= outW || tid.y >= outH)
        return;

    if (PuddleAmount <= 0.005 && PorousDampAmount <= 0.005)
    {
        OutPuddle[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
        return;
    }

    float2 uv = (float2(tid.xy) + 0.5) * InvFullRes;
    float rawDepth = DepthTex.SampleLevel(LinearClamp, uv, 0.0).x;
    if (rawDepth <= 0.00015)
    {
        OutPuddle[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
        return;
    }

    // Exclude real water surfaces (PreWaterDepth vs PostWaterDepth divergence).
    if (HasDepthWithWater > 0.5)
    {
        float dWater = DepthWithWaterTex.SampleLevel(LinearClamp, uv, 0.0).x;
        if (abs(dWater - rawDepth) > max(rawDepth * 0.004, 2e-6))
        {
            OutPuddle[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
            return;
        }
    }

    float3 viewPos = ReconstructViewPos(uv, rawDepth);
    float distM = length(viewPos);
    if (distM > 78.0)
    {
        OutPuddle[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
        return;
    }

    float4 normRaw = NormalTex.SampleLevel(LinearClamp, uv, 0.0);
    float3 worldNormal = normalize(normRaw.xyz - 0.5 + 1e-6);

    float roughness = 0.85;
    float nativeWet = 0.0;
    float grassReject = 0.0;
    float creviceHint = 0.0;

    if (HasMaterialTex > 0.5)
    {
        float4 mat = MaterialTex.SampleLevel(LinearClamp, uv, 0.0);
        roughness = mat.g;
        nativeWet = saturate((mat.a - 0.20) * 1.25);

        if (HasShaderTypeTable > 0.5)
        {
            float idFloat = lerp(normRaw.a, mat.r, LightDrawCtrl.x);
            uint matId = min((uint)(idFloat * 255.0 + 0.5), 255u);
            Ff14ShaderTypeParam st = ShaderTypeTable[matId];
            bool isUnlit = (st.ShaderModel == 2u);
            bool isHair = (!isUnlit) && ((st.HasHairAniso > 0.0) || (st.ShaderModel == 1u));
            bool isSkin = (!isUnlit) && (!isHair) && (st.HasSss > 0.0);
            bool isEnvironment = (matId >= 128u);
            if (!isEnvironment || isUnlit || isSkin || isHair)
            {
                OutPuddle[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
                return;
            }
        }
    }

    if (HasAlbedoTex > 0.5)
    {
        float3 alb = max(AlbedoTex.SampleLevel(LinearClamp, uv, 0.0).rgb, 0.0);
        grassReject = saturate((alb.g - max(alb.r, alb.b) * 1.04) * 8.0) * smoothstep(0.70, 0.90, roughness);
        float albLum = dot(alb * alb, float3(0.2126, 0.7152, 0.0722));
        creviceHint = (1.0 - smoothstep(0.06, 0.34, albLum)) * 0.14;
    }

    float3 worldPos = ViewToWorldPos(viewPos);

    // 5-tap geometric shelter: strictly 0 inside covered porches.
    float shelterOpen = 1.0;
    bool hasShelter = ComputeShelterOpenness(worldPos, shelterOpen);
    if (!hasShelter && HasMaterialTex > 0.5)
        shelterOpen = smoothstep(0.06, 0.90, nativeWet);

    // Eave drip-line pooling & deterministic synchronized eave impact ripples.
    float eavePoolBoost = 0.0;
    float2 eaveRippleGrad = float2(0.0, 0.0);
    if (worldNormal.y > 0.72)
        EvaluateEaveImpacts(worldPos, distM, eavePoolBoost, eaveRippleGrad);

    // Allow subtle dampness right on an exposed drip line, while keeping deep covered porches strictly 0.
    float effectiveOpen = saturate(max(shelterOpen, eavePoolBoost * smoothstep(0.04, 0.28, shelterOpen) * 0.85));
    if (effectiveOpen <= 0.004)
    {
        OutPuddle[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
        return;
    }

    // Topographic & normal-concavity basin estimation (screen-space 2px cross with depth discontinuity guard).
    float concavity = 0.0;
    if (worldNormal.y > 0.82 && distM < 36.0)
    {
        float2 px2 = InvFullRes * 2.0;
        float dL = DepthTex.SampleLevel(LinearClamp, saturate(uv - float2(px2.x, 0.0)), 0.0).x;
        float dR = DepthTex.SampleLevel(LinearClamp, saturate(uv + float2(px2.x, 0.0)), 0.0).x;
        float dU = DepthTex.SampleLevel(LinearClamp, saturate(uv - float2(0.0, px2.y)), 0.0).x;
        float dD = DepthTex.SampleLevel(LinearClamp, saturate(uv + float2(0.0, px2.y)), 0.0).x;

        float3 wpL = ViewToWorldPos(ReconstructViewPos(saturate(uv - float2(px2.x, 0.0)), dL));
        float3 wpR = ViewToWorldPos(ReconstructViewPos(saturate(uv + float2(px2.x, 0.0)), dR));
        float3 wpU = ViewToWorldPos(ReconstructViewPos(saturate(uv - float2(0.0, px2.y)), dU));
        float3 wpD = ViewToWorldPos(ReconstructViewPos(saturate(uv + float2(0.0, px2.y)), dD));

        float avgY = 0.0;
        float wCnt = 0.0;
        if (dL > 0.00015 && abs(wpL.y - worldPos.y) < 0.22) { avgY += wpL.y; wCnt += 1.0; }
        if (dR > 0.00015 && abs(wpR.y - worldPos.y) < 0.22) { avgY += wpR.y; wCnt += 1.0; }
        if (dU > 0.00015 && abs(wpU.y - worldPos.y) < 0.22) { avgY += wpU.y; wCnt += 1.0; }
        if (dD > 0.00015 && abs(wpD.y - worldPos.y) < 0.22) { avgY += wpD.y; wCnt += 1.0; }
        if (wCnt >= 2.0)
            concavity = saturate(((avgY / wCnt) - worldPos.y) * 18.0) * 0.22;
    }

    // Organic multi-frequency ground basins + cobblestone mortar seams + eave drip-line troughs.
    float macroBasin = Ff14ValueNoise2W(worldPos.xz * 0.19) * 0.56
                     + Ff14ValueNoise2W(worldPos.xz * 0.54 + 13.1) * 0.29
                     + Ff14ValueNoise2W(worldPos.xz * 1.42 + 27.7) * 0.15;
    float basinField = macroBasin + concavity + creviceHint + eavePoolBoost * 0.32;

    float flatMask = smoothstep(0.90, 0.975, worldNormal.y);
    float porousReject = smoothstep(0.84, 0.95, roughness);
    float puddleSupport = flatMask * (1.0 - grassReject * 0.92) * (1.0 - porousReject * 0.80);

    float puddleAmt = saturate(PuddleAmount);
    float fillShift = lerp(0.18, -0.14, puddleAmt);
    float rawPuddle = smoothstep(0.42 + fillShift, 0.68 + fillShift, basinField);
    float distFade = 1.0 - smoothstep(48.0, 74.0, distM);
    float puddleDepth = saturate(rawPuddle * puddleAmt * puddleSupport * effectiveOpen * distFade);

    // Porous stone/cobble dampness: wider damp halo around puddles + rain-soaked upward & slanted stonework.
    float dampAmt = saturate(PorousDampAmount);
    float slopeDamp = smoothstep(0.28, 0.86, worldNormal.y);
    float haloNoise = smoothstep(0.24 + fillShift * 0.65, 0.56 + fillShift * 0.65, basinField + 0.12);
    float baseDamp = lerp(0.42, 1.0, haloNoise) * dampAmt * slopeDamp * effectiveOpen * (1.0 - grassReject * 0.65) * distFade;
    float porousDamp = saturate(max(puddleDepth, baseDamp));

    // Dual-source ripples (open-sky raindrop rings + synchronized eave impact rings + wind capillary wavelets).
    float2 rippleXZ = float2(0.0, 0.0);
    if (puddleDepth > 0.04 && distM < 34.0)
    {
        float ripDistFade = 1.0 - smoothstep(20.0, 34.0, distM);
        float puddleMask = smoothstep(0.04, 0.32, puddleDepth) * ripDistFade;

        if (SkyRippleAmount > 0.01 && shelterOpen > 0.08)
        {
            float2 skyRip = ComputeSkyRippleNormal(worldPos.xz, ElapsedTime);
            rippleXZ += skyRip * (saturate(SkyRippleAmount) * shelterOpen * puddleMask * 0.72);
        }
        if (EaveRippleAmount > 0.01)
        {
            rippleXZ += eaveRippleGrad * (saturate(EaveRippleAmount) * puddleMask * 0.95);
        }
        rippleXZ += ComputeWindCapillaryNormal(worldPos.xz, EaveWindXZ, GustPulse, ElapsedTime) * puddleMask;
    }

    rippleXZ = clamp(rippleXZ, -1.5, 1.5);
    OutPuddle[tid.xy] = float4(puddleDepth, porousDamp, rippleXZ.x, rippleXZ.y);
}
