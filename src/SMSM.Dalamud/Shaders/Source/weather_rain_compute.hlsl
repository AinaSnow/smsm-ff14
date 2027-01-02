// SMSM r18 — Dedicated Full-Res Weather & Rain Composite Compute Shader (cs_5_0)
// Split out of studio_fx_compute.hlsl: handles 3D wind-driven space rain, courtyard rain haze,
// outdoor ground splash crowns, world-locked 3D eave rain curtains & droplets, and lens raindrops.
// Runs after StudioFX and before Cinema DoF so raindrops & eave beads enter optical bokeh naturally.

#include "Ff14Common.hlsli"
#include "RoofCommon.hlsli"

cbuffer Camera : register(b0)
{
    float4 camera[60]; // 0..2=View, 3..5=InvView, 14..17=InvProj, 18..21=Proj
}

cbuffer WeatherRainParams : register(b1)
{
    float2 InvFullRes;
    float  ElapsedTime;
    float  LensRainAmount;
    float  HasMaterialTex;
    float  HasShaderTypeTable;
    float  HasRoofMap;
    float  RoofUsesPrevCamera;
    float  EaveDripAmount;
    float  EaveDripDebug;
    float2 EaveWindXZ;
    float  EaveStreamRatio;
    float  RainHaze;
    float2 RainTiltXZ;      // Native VS0 b3 trajectory slope + gust modulation (dx/dy, dz/dy)
    float4 RainParams;      // x: strength, y: R2 time + 1 (0 = legacy), zw: integrated wind offset
    float  WorldRoofEnable; // >0.5 when 2048x2048 self-built world occlusion map is bound at t7/t8
    float  GustPulse;       // 0..1 coherent 3D gust envelope
    float  FogActive;       // >0.5 when StudioFX Fog or Froxel is active (scales courtyard haze)
    float  HasPuddleField;  // >0.5 when full-res PuddleFieldTex is bound at t9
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

Texture2D<float4> HdrSceneTex        : register(t0);
Texture2D<float4> DepthTex           : register(t1);
Texture2D<float4> NormalTex          : register(t2);
Texture2D<float4> MaterialTex        : register(t3);
StructuredBuffer<Ff14ShaderTypeParam> ShaderTypeTable : register(t4);
Texture2D<float4> RoofMapTex         : register(t5);
Texture2D<float4> EaveAtlas          : register(t6);
Texture2D<float>  WorldRoofHeightTex : register(t7);
Texture2D<uint>   WorldRoofFrameTex  : register(t8);
Texture2D<float4> PuddleFieldTex     : register(t9);
SamplerState LinearClamp             : register(s0);

RWTexture2D<float4> OutScene : register(u0);

static const float EAVE_RANGE   = 32.0;
static const float EAVE_CELL    = 0.18;
static const int   EAVE_SIDE    = 384;
static const float EAVE_DENSITY = 0.18 / 0.42;

DecodedMaterial DecodeFf14Material(float2 uv)
{
    DecodedMaterial dm;
    dm.IsUnlit = false;
    dm.IsHair = false;
    dm.IsSkin = false;
    dm.HasValidMatId = false;
    dm.IsEnvironment = false;
    dm.Roughness = 0.85;
    dm.Metallic = 0.0;
    dm.Wetness = 0.0;
    dm.MatId = 0u;

    if (HasMaterialTex <= 0.5)
        return dm;

    float4 mat = MaterialTex.SampleLevel(LinearClamp, uv, 0.0);
    dm.Roughness = mat.g;
    dm.Wetness = saturate((mat.a - 0.20) * 1.25);

    if (HasShaderTypeTable > 0.5)
    {
        float normA = NormalTex.SampleLevel(LinearClamp, uv, 0.0).a;
        float idFloat = lerp(normA, mat.r, LightDrawCtrl.x);
        uint matId = min((uint)(idFloat * 255.0 + 0.5), 255u);
        dm.MatId = matId;
        dm.HasValidMatId = true;
        dm.IsEnvironment = (matId >= 128u);
        Ff14ShaderTypeParam st = ShaderTypeTable[matId];
        dm.IsUnlit = (st.ShaderModel == 2u);
        dm.IsHair = (!dm.IsUnlit) && ((st.HasHairAniso > 0.0) || (st.ShaderModel == 1u));
        dm.IsSkin = (!dm.IsUnlit) && (!dm.IsHair) && (st.HasSss > 0.0);
        dm.Metallic = (!dm.IsUnlit && !dm.IsHair && !dm.IsSkin && st.DisableMetal <= 0.0) ? mat.b : 0.0;
    }
    return dm;
}

float3 ReconstructViewPos(float2 uv, float rawDepth)
{
    return Ff14ReconstructViewPos(uv, rawDepth, camera[14], camera[15], camera[16], camera[17]);
}

float3 ReconstructViewNormal(float2 uv)
{
    float3 n = NormalTex.SampleLevel(LinearClamp, uv, 0.0).xyz - 0.5;
    float3 vn = float3(dot(camera[0].xyz, n), dot(camera[1].xyz, n), dot(camera[2].xyz, n));
    return vn * rsqrt(max(dot(vn, vn), 1e-8));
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

float SampleFf14RoofOpenSingle(float3 viewPosOffset, out bool valid)
{
    valid = false;
    float3 rCoord;
    if (!Ff14ProjectViewToRoof(viewPosOffset, RoofMatrix[0], RoofMatrix[1], RoofMatrix[2], RoofMatrix[3], 0.008, rCoord))
        return 0.0;

    float roofH = Ff14DecodeRoofLogit(RoofMapTex.SampleLevel(LinearClamp, rCoord.xy, 0.0).xy, RoofMatParam[3].xy);
    valid = true;
    return smoothstep(-0.004, 0.005, roofH - rCoord.z);
}

float WorldRoofOpen(float3 pos, out float valid)
{
    valid = 0.0;
    if (WorldRoofEnable < 0.5 || WorldRoofFrame == 0u)
        return 1.0;
    int grid = (int)WorldRoofGridSize;
    int2 c = (int2)floor((pos.xz - float2(WorldRoofOriginX, WorldRoofOriginZ)) / WorldRoofCellSize);
    int2 offsets[5] = { int2(0, 0), int2(1, 0), int2(-1, 0), int2(0, 1), int2(0, -1) };
    float sum = 0.0;
    float cnt = 0.0;
    [unroll] for (int i = 0; i < 5; i++)
    {
        int2 q = c + offsets[i];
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

float RainExposure(float3 pos)
{
    float nativeOpen = 0.0;
    float3 rc;
    if (WorldToRoofCoord(pos, rc))
    {
        float z = Ff14DecodeRoofLogit(RoofMapTex.SampleLevel(LinearClamp, rc.xy, 0).xy, RoofMatParam[3].xy);
        float edge = 0.5 - max(abs(rc.x - 0.5), abs(rc.y - 0.5));
        nativeOpen = smoothstep(-0.002, 0.008, z - rc.z) * smoothstep(0.02, 0.09, edge);
    }
    float wrValid;
    float wrOpen = WorldRoofOpen(pos, wrValid);
    if (wrValid > 0.5)
        return min(nativeOpen, wrOpen);
    return nativeOpen;
}

float RainStreaks(float3 eye, float3 ray, float sceneDist)
{
    float streaks = 0;
    float2 tilt = clamp(RainTiltXZ, -0.55, 0.55);
    [unroll] for (int axis = 0; axis < 2; axis++)
    {
        float dir = axis == 0 ? ray.z : ray.x;
        float weight = smoothstep(0.22, 0.8, abs(dir));
        if (weight <= 0) continue;
        float signD = dir < 0 ? -1.0 : 1.0;
        float from = axis == 0 ? eye.z : eye.x;
        float lateralWind = axis == 0 ? EaveWindXZ.x : EaveWindXZ.y;
        float offset = axis == 0 ? 1.37 : 3.16;
        float first = floor((from + dir * 3.0 - offset) * signD / 5.0) + 1.0;
        [loop] for (int j = 0; j < 3; j++)
        {
            float planeId = (first + j) * signD;
            float depth = (planeId * 5.0 + offset - from) * signD / max(abs(dir), 0.001);
            if (depth >= min(sceneDist, 17.5)) continue;
            float3 pos = eye + ray * depth;
            float speed = 5.7 + 2.1 * Ff14Hash21W(float2(planeId, axis + 3));
            float crossPos = axis == 0 ? pos.x : pos.z;
            float baseShear = axis == 0 ? 0.185 : 0.053;
            float tiltAxis = axis == 0 ? tilt.x : tilt.y;
            float shear = (dot(tilt, tilt) > 1e-4) ? tiltAxis : baseShear;
            float drift = 0.12 * sin(ElapsedTime * 1.6 + planeId) * lateralWind;
            float2 cellUV = float2((crossPos + shear * pos.y - drift) / 0.29,
                                   (pos.y + speed * ElapsedTime) / 0.91);
            uint h = Ff14PcgHash3(int3(int2(floor(cellUV)), (int)planeId * 2 + axis));
            float2 centre = 0.21 + 0.58 * float2(h & 1023u, (h >> 10u) & 1023u) / 1023.0;
            float2 xy = (frac(cellUV) - centre) * float2(0.29, 0.91);
            float halfLength = 0.056 + 0.086 * ((h >> 20u) & 63u) / 63.0;
            float width = clamp(depth * InvFullRes.y * 1.15, 0.004, 0.026);
            float profile = saturate(1.0 - abs(xy.x) / width) * saturate(1.0 - abs(xy.y) / halfLength);
            if (profile > 0.0)
            {
                float fade = smoothstep(3.0, 5.0, depth) * (1.0 - smoothstep(13.0, 17.5, depth));
                float gust = Ff14ValueNoise2W(pos.xz * 0.24 - float2(0.32, 0.08) * ElapsedTime);
                float population = saturate(0.13 + RainParams.x * (0.25 + 0.70 * gust));
                float gate = saturate((population - (h >> 26u) / 64.0) * 8.0);
                streaks += profile * weight * fade * gate * RainExposure(pos) *
                           smoothstep(0.0, 0.35, sceneDist - depth);
            }
        }
    }
    return min(streaks, 1.4);
}

float EvalRainColumnDrop(
    int2 column,
    int seedSalt,
    float cellSize,
    float2 origin,
    float3 eye,
    float3 ray,
    float invFlat,
    float pitch,
    float2 wind,
    float t,
    float power,
    float minD,
    float maxD,
    float sceneDist,
    bool isNearTier)
{
    uint seed = Ff14PcgHash3(int3(column, seedSalt));
    float speed = (isNearTier ? 5.2 : 5.8) + (isNearTier ? 3.2 : 4.0) * (seed & 1023u) / 1023.0;
    float rowSize = (isNearTier ? 0.48 : 0.54) + 0.16 * ((seed >> 10u) & 63u) / 63.0;
    float travel = t * speed + rowSize * ((seed >> 16u) & 63u) / 63.0;
    float turb = lerp(1.28, 0.74, saturate((speed - 5.2) / 4.2));
    float2 dropWind = wind * turb;

    float2 centre = (float2(column) + 0.5) * cellSize - origin;
    centre += (cellSize * 0.56) * (float2((seed >> 22u) & 31u, seed >> 27u) / 31.0 - 0.5);
    float d0 = dot(centre, ray.xz) * invFlat;
    float2 lateral = centre - ray.xz * d0;
    float latBound = isNearTier ? 0.036 : 0.025;
    if (dot(lateral, lateral) > latBound)
        return 0.0;

    float rowCoord = (eye.y + d0 * ray.y + travel) / rowSize;
    int row = (int)floor(rowCoord);
    uint h = Ff14PcgHash3(int3(column, row + seedSalt * 13));
    float2 jitter = lerp(isNearTier ? 0.078 : 0.092, 0.040, smoothstep(0.45, 0.88, pitch)) *
                    (float2(h & 1023u, (h >> 10u) & 1023u) / 1023.0 - 0.5);
    float rowPhase = frac(rowCoord) - 0.5;
    float2 drift = clamp(dropWind * (rowPhase * (rowSize / speed)), -0.12, 0.12);
    float2 rel = centre + jitter + drift;
    float d = dot(rel, ray.xz) * invFlat;
    if (d < minD || d >= maxD)
        return 0.0;

    float nearDefocus = isNearTier
        ? lerp(2.15, 1.0, smoothstep(0.70, 3.6, d))
        : lerp(1.15, 1.0, smoothstep(3.6, 6.0, d));
    float width = clamp(d * InvFullRes.y * (isNearTier ? 1.05 : 0.90) * nearDefocus, 0.0022, isNearTier ? 0.036 : 0.028);
    float2 miss = rel - ray.xz * d;
    if (dot(miss, miss) > (width + 0.026) * (width + 0.026))
        return 0.0;

    float dropY = (row + 0.5) * rowSize - travel + jitter.x * 0.55;
    float dy = eye.y + d * ray.y - dropY;
    float size = ((h >> 20u) & 63u) / 63.0;
    float halfLen = speed * ((isNearTier ? 0.0040 : 0.0048) + 0.0058 * size);
    if (abs(dy) > halfLen * 1.70)
        return 0.0;

    float along = dot(dropWind, ray.xz) * invFlat;
    float y = dy * speed / max(2.5, speed + along * ray.y);
    float2 crossDist = miss - (dropWind - ray.xz * along) * (y / speed);
    float radial = dot(crossDist, crossDist) / (width * width);
    if (radial >= 1.0 || abs(y) >= halfLen)
        return 0.0;

    float3 pos = float3(eye.x + rel.x, dropY, eye.z + rel.y);
    float2 gustXZ = pos.xz - RainParams.zw * 1.15 - float2(0.12, 0.04) * t;
    float band = Ff14ValueNoise2W(gustXZ * 0.16) * 0.68 + Ff14ValueNoise2W(gustXZ * 0.37 + 11.3) * 0.32;
    float keep = saturate((power * (0.50 + 0.74 * band + 0.14 * GustPulse) - (h >> 26u) / 64.0) * 8.5);
    if (keep <= 0.001)
        return 0.0;

    float fade = isNearTier
        ? (smoothstep(0.65, 1.45, d) * (1.0 - smoothstep(3.6, 4.8, d)))
        : (smoothstep(3.6, 5.2, d) * (1.0 - smoothstep(19.5, 26.0, d)));
    float u = y / halfLen;
    float core = (1.0 - radial);
    float meniscus = 0.70 + 0.30 * smoothstep(-0.2, 0.85, -u);
    float bead = core * (1.0 - u * u) * meniscus / sqrt(nearDefocus);
    float energy = isNearTier
        ? (lerp(1.05, 0.68, smoothstep(0.8, 4.4, d)) * (0.48 + 0.72 * size))
        : (lerp(0.76, 0.24, smoothstep(4.0, 25.0, d)) * (0.40 + 0.78 * size));
    return bead * energy * fade * keep * smoothstep(0.0, 0.24, sceneDist - d) * RainExposure(pos);
}

float LayeredRain(float3 eye, float3 ray, float distanceM)
{
    if (distanceM <= 0.66)
        return 0.0;
    float t = RainParams.y - 1.0;
    float power = saturate(RainParams.x);
    float2 origin = eye.xz;
    // Align ballistic rain wind with native VS0 b3 tilt + dynamic gusts when available.
    float2 synthWind = EaveWindXZ * 4.2;
    float2 nativeWind = clamp(RainTiltXZ * 6.8, -2.8, 2.8);
    float nativeMix = saturate(length(RainTiltXZ) * 4.0);
    float2 wind = lerp(synthWind, nativeWind + synthWind * 0.35, nativeMix);
    float sum = 0.0;
    float pitch = abs(ray.y);
    float horizWeight = 1.0 - smoothstep(0.64, 0.89, pitch);

    // Tier 1: Near-field volumetric rain (0.65..4.8 m, 0.52 m cell, 24 DDA steps, soft optical defocus).
    float nearLimit = min(distanceM, 4.8);
    [branch] if (pitch < 0.89 && nearLimit > 0.66)
    {
        const float cellSize = 0.52;
        int2 stepXZ = int2(ray.x >= 0.0 ? 1 : -1, ray.z >= 0.0 ? 1 : -1);
        int2 cell = int2(floor((origin + ray.xz * 0.65) / cellSize));
        float2 invAbs = rcp(max(abs(ray.xz), 1e-6));
        float2 stride = cellSize * invAbs;
        float2 boundary = (float2(cell) + saturate(float2(stepXZ))) * cellSize;
        float2 next = (boundary - origin) * stepXZ * invAbs;
        float invFlat = rcp(max(0.2, dot(ray.xz, ray.xz)));
        float entry = 0.65;
        [loop] for (int k = 0; k < 24 && entry < nearLimit; ++k)
        {
            int2 column = cell;
            bool xFirst = next.x < next.y;
            entry = min(next.x, next.y);
            if (xFirst) { cell.x += stepXZ.x; next.x += stride.x; }
            else        { cell.y += stepXZ.y; next.y += stride.y; }

            sum += horizWeight * EvalRainColumnDrop(
                column, 4219, cellSize, origin, eye, ray, invFlat, pitch, wind, t, power,
                0.65, nearLimit, distanceM, true);
        }
    }

    // Tier 2: Mid-field volumetric rain (3.6..26.0 m, 0.78 m cell, 38 DDA steps + dual-drop sub-layer in heavy rain).
    float midLimit = min(distanceM, 26.0);
    [branch] if (pitch < 0.89 && midLimit > 3.6)
    {
        const float cellSize = 0.78;
        int2 stepXZ = int2(ray.x >= 0.0 ? 1 : -1, ray.z >= 0.0 ? 1 : -1);
        int2 cell = int2(floor((origin + ray.xz * 3.6) / cellSize));
        float2 invAbs = rcp(max(abs(ray.xz), 1e-6));
        float2 stride = cellSize * invAbs;
        float2 boundary = (float2(cell) + saturate(float2(stepXZ))) * cellSize;
        float2 next = (boundary - origin) * stepXZ * invAbs;
        float invFlat = rcp(max(0.2, dot(ray.xz, ray.xz)));
        float dualMix = smoothstep(0.50, 0.92, power);
        float entry = 3.6;
        [loop] for (int k = 0; k < 38 && entry < midLimit; ++k)
        {
            int2 column = cell;
            bool xFirst = next.x < next.y;
            entry = min(next.x, next.y);
            if (xFirst) { cell.x += stepXZ.x; next.x += stride.x; }
            else        { cell.y += stepXZ.y; next.y += stride.y; }

            sum += horizWeight * EvalRainColumnDrop(
                column, 7301, cellSize, origin, eye, ray, invFlat, pitch, wind, t, power,
                3.6, midLimit, distanceM, false);

            if (dualMix > 0.01)
            {
                sum += horizWeight * dualMix * 0.78 * EvalRainColumnDrop(
                    column, 9103, cellSize, origin, eye, ray, invFlat, pitch, wind, t, power,
                    3.6, midLimit, distanceM, false);
            }
        }
    }

    // Tier 3: Far-field 5 anisotropic wind-slanted rain sheets (15..52 m).
    [branch] if (pitch < 0.86 && distanceM > 14.2)
    {
        float farWeight = (1.0 - smoothstep(0.62, 0.86, pitch)) * power;
        static const float SheetDepths[5]  = { 15.0, 21.5, 29.5, 39.5, 52.0 };
        static const float SheetWeights[5] = { 0.14, 0.125, 0.11, 0.095, 0.08 };
        [unroll] for (int s = 0; s < 5; ++s)
        {
            float sd = SheetDepths[s];
            if (distanceM <= sd + 0.35) continue;
            float3 sPos = eye + ray * sd;
            float sOpen = RainExposure(sPos);
            if (sOpen <= 0.005) continue;

            float fallRate = 7.2 + 0.65 * s;
            float2 advXZ = sPos.xz + wind * (sPos.y / fallRate) - RainParams.zw * (0.90 + 0.14 * s);
            float gustSheet = Ff14ValueNoise2W(advXZ * (0.12 - 0.01 * s) - float2(0.15, 0.05) * t);
            float freq = lerp(3.4, 2.2, s * 0.25);
            float fiberA = Ff14ValueNoise2W(float2(dot(advXZ, float2(0.82, 0.57)) * freq + s * 7.3, (sPos.y + t * fallRate) * 0.40));
            float fiberB = Ff14ValueNoise2W(float2(dot(advXZ, float2(-0.53, 0.85)) * (freq * 1.32) + 19.7 + s * 11.1, (sPos.y + t * (fallRate * 1.12)) * 0.50));
            float fibers = smoothstep(0.45, 0.88, fiberA * 0.55 + fiberB * 0.45);
            float sheetMask = smoothstep(13.8, 17.5, distanceM) * smoothstep(0.22, 0.84, gustSheet + 0.10 * GustPulse) * SheetWeights[s];
            sum += farWeight * sOpen * fibers * sheetMask * smoothstep(0.0, 1.4, distanceM - sd);
        }
    }

    // Steep-pitch looking up/down: 10 gravity slices up to 34 m.
    [branch] if (pitch > 0.63)
    {
        float up = ray.y > 0.0 ? 1.0 : -1.0;
        float limit = min(distanceM, 34.0);
        float phase = eye.y + t * 7.8;
        float firstY = floor((phase * up + pitch) / 3.4) + 1.0;
        float2 screenVelocity = wind + ray.xz * (7.8 / ray.y);
        float speed2D = length(screenVelocity);
        float2 along = speed2D > 0.001 ? screenVelocity / max(0.001, speed2D) : float2(0.0, 1.0);
        float pitchWeight = 0.28 * smoothstep(0.64, 0.89, pitch);
        [loop] for (int k = 0; k < 10; ++k)
        {
            float layer = (firstY + k) * up;
            float depth = (layer * 3.4 - phase) / ray.y;
            if (depth < 0.85 || depth >= limit) continue;
            float3 hitW = eye + depth * ray;
            float2 uv = (hitW.xz + wind * (depth / 11.5)) / 0.30;
            uint seed = Ff14PcgHash3(int3(int2(floor(uv)), (int)layer + 4931));
            float2 centre = 0.25 + 0.5 * float2(seed & 1023u, (seed >> 10u) & 1023u) / 1023.0;
            float2 rel = (frac(uv) - centre) * 0.30;
            float radius = clamp(depth * InvFullRes.y * 1.22, 0.004, 0.028);
            float2 q = float2(dot(rel, along) / min(0.078, radius + 0.009 * speed2D),
                              dot(rel, float2(-along.y, along.x)) / radius);
            float drop = saturate(1.0 - dot(q, q)) * saturate((power - (seed >> 24u) / 256.0) * 8.0);
            [branch] if (drop > 0.0)
            {
                float fade = smoothstep(0.85, 2.2, depth) * (1.0 - smoothstep(16.0, 34.0, depth));
                sum += pitchWeight * drop * fade * smoothstep(0.0, 0.24, distanceM - depth) * RainExposure(hitW);
            }
        }
    }
    return min(1.45, sum);
}

float GroundRainSplashes(float3 worldPos, float distanceM, float surfaceUpY, float power, float t, float puddleDepth)
{
    if (power <= 0.02 || surfaceUpY <= 0.72 || distanceM <= 0.95 || distanceM >= 17.5)
        return 0.0;
    float slopeFade = smoothstep(0.72, 0.93, surfaceUpY);
    float distFade = smoothstep(0.95, 1.75, distanceM) * (1.0 - smoothstep(12.0, 17.5, distanceM));
    float openSky = RainExposure(worldPos + float3(0.0, 0.08, 0.0));
    if (openSky <= 0.02)
        return 0.0;

    static const float Scales[3]  = { 4.4, 6.8, 10.2 };
    static const float Weights[3] = { 1.0, 0.78, 0.56 };
    float splash = 0.0;
    [unroll] for (int layer = 0; layer < 3; ++layer)
    {
        float cellScale = Scales[layer];
        float2 p = worldPos.xz * cellScale + float2(layer * 19.1, layer * 37.3);
        int2 cell = int2(floor(p));
        uint h = Ff14PcgHash3(int3(cell, 9137 + layer * 131));
        float gate = saturate((power * (0.86 + 0.16 * puddleDepth) - (h & 255u) / 255.0) * 6.0);
        if (gate <= 0.001) continue;

        float2 center = 0.22 + 0.56 * float2((h >> 8u) & 255u, (h >> 16u) & 255u) / 255.0;
        float rate = 1.65 + 0.90 * ((h >> 24u) & 63u) / 63.0;
        float phase = frac(t * rate + ((h >> 5u) & 1023u) / 1023.0);
        if (phase > 0.17) continue;
        float life = phase / 0.17;
        float2 d = (frac(p) - center) / cellScale;
        float r = length(d);
        float crownR = lerp(0.008, 0.038, sqrt(life));
        float ring = exp(-pow((r - crownR) * 140.0, 2.0)) * (1.0 - life);
        float mist = exp(-r * r * 1850.0) * (1.0 - life) * smoothstep(0.0, 0.25, life) * 0.58;
        splash += (ring + mist) * gate * Weights[layer];
    }
    return min(1.05, splash) * (1.0 + 0.45 * saturate(puddleDepth)) * slopeFade * distFade * openSky;
}

float3 ComputeRainDropLight(float3 sceneLin, float2 uv, float luma, float power)
{
    float3 skyAcc = 0.0;
    float skyW = 0.0;
    static const float2 SkyProbes[4] = {
        float2(0.20, 0.09), float2(0.50, 0.09), float2(0.80, 0.09), float2(0.50, 0.22)
    };
    [unroll] for (int si = 0; si < 4; ++si)
    {
        float sd = DepthTex.SampleLevel(LinearClamp, SkyProbes[si], 0.0).x;
        if (sd <= 0.00025)
        {
            float3 sc = max(HdrSceneTex.SampleLevel(LinearClamp, SkyProbes[si], 0.0).rgb, 0.0);
            float3 sLin = sc * sc;
            float sL = dot(sLin, float3(0.2126, 0.7152, 0.0722));
            if (sL > 0.55) sLin *= (0.55 / sL);
            skyAcc += sLin;
            skyW += 1.0;
        }
    }
    float3 skyAmbient = (skyW > 0.5)
        ? clamp(skyAcc / skyW, float3(0.022, 0.028, 0.038), float3(0.32, 0.36, 0.42))
        : float3(0.034, 0.044, 0.058);

    float3 envAcc = 0.0;
    float2 spread = InvFullRes * 26.0;
    static const float2 BounceDirs[4] = {
        float2(1.0, 0.35), float2(-1.0, 0.35), float2(0.35, -1.0), float2(-0.35, 1.0)
    };
    [unroll] for (int bi = 0; bi < 4; ++bi)
    {
        float3 bc = max(HdrSceneTex.SampleLevel(LinearClamp, saturate(uv + BounceDirs[bi] * spread), 0.0).rgb, 0.0);
        float3 bLin = bc * bc;
        float bL = dot(bLin, float3(0.2126, 0.7152, 0.0722));
        if (bL > 0.45) bLin *= (0.45 / bL);
        envAcc += bLin * 0.25;
    }

    float3 transLight = skyAmbient * 0.52 + envAcc * 0.46 + float3(0.75, 0.87, 1.0) * 0.014;
    float contrastGuard = rcp(1.0 + luma * 2.65);
    return transLight * (0.76 + 0.24 * power) * contrastGuard;
}

float3 ApplyRainHaze(float3 scene, float2 uv, float3 direction, float distanceM, float surfaceUpY, bool allowGroundSplash, float puddleDepth)
{
    if (HasRoofMap < 0.5 || distanceM <= 0.66 || EaveDripDebug > 0.5) return scene;
    float3 eye = float3(camera[3].w, camera[4].w, camera[5].w);
    float luma = dot(scene, float3(0.2126, 0.7152, 0.0722));
    if (RainHaze > 0.005 && distanceM > 3.0)
    {
        float exposed = 0;
        [unroll] for (int i = 0; i < 6; ++i)
        {
            float start = 3.0 + i * 3.5;
            float span = clamp(distanceM - start, 0.0, 3.5);
            if (span > 0) exposed += span * RainExposure(eye + direction * (start + span * 0.5));
        }
        float2 field = (eye + direction * min(distanceM, 14.0)).xz;
        float gust = Ff14ValueNoise2W(field * 0.135 - float2(0.115, 0.027) * ElapsedTime);
        float density = RainHaze * (0.32 + 0.89 * gust) * (1.0 - 0.72 * abs(direction.y));
        if (FogActive > 0.5) density *= 0.68;
        float veil = min(0.24, 1.0 - exp(-0.019 * density * exposed));
        float3 scatter = float3(0.68, 0.83, 0.92) * (0.045 + 0.105 * smoothstep(0.02, 0.32, luma));
        scene = lerp(scene, scatter, veil * (1.0 - 0.70 * smoothstep(0.22, 0.95, luma)));
        luma = dot(scene, float3(0.2126, 0.7152, 0.0722));
    }
    [branch] if (RainParams.y > 0.5 && RainParams.x > 0.005)
    {
        float t = RainParams.y - 1.0;
        float drops = LayeredRain(eye, direction, distanceM);
        float splash = allowGroundSplash
            ? GroundRainSplashes(eye + direction * distanceM, distanceM, surfaceUpY, saturate(RainParams.x), t, puddleDepth)
            : 0.0;
        if (drops + splash <= 1e-4)
            return scene;
        float3 dropLight = ComputeRainDropLight(scene, uv, luma, saturate(RainParams.x));
        return scene + dropLight * (drops + splash * 0.82);
    }
    if (distanceM <= 3.0) return scene;
    if (RainParams.x > 0.005)
    {
        float streaks = RainStreaks(eye, direction, distanceM) * RainParams.x;
        float splash = allowGroundSplash
            ? GroundRainSplashes(eye + direction * distanceM, distanceM, surfaceUpY, saturate(RainParams.x), ElapsedTime, puddleDepth)
            : 0.0;
        if (streaks + splash > 1e-4)
        {
            float3 dropLight = ComputeRainDropLight(scene, uv, luma, saturate(RainParams.x));
            scene += dropLight * (streaks + splash * 0.75);
        }
    }
    return scene;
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

uint PackEaveCellKey(int2 c)
{
    return (((uint)(c.x + 32768) & 0xFFFFu) << 16u) | ((uint)(c.y + 32768) & 0xFFFFu);
}

bool CheckAndInsertSeenEave(uint key, inout uint4 seenA, inout uint2 seenB, inout int seenCount)
{
    if (seenCount > 0 && seenA.x == key) return true;
    if (seenCount > 1 && seenA.y == key) return true;
    if (seenCount > 2 && seenA.z == key) return true;
    if (seenCount > 3 && seenA.w == key) return true;
    if (seenCount > 4 && seenB.x == key) return true;
    if (seenCount > 5 && seenB.y == key) return true;

    uint slot = (uint)seenCount % 6u;
    if (slot == 0u) seenA.x = key;
    else if (slot == 1u) seenA.y = key;
    else if (slot == 2u) seenA.z = key;
    else if (slot == 3u) seenA.w = key;
    else if (slot == 4u) seenB.x = key;
    else seenB.y = key;
    seenCount = min(seenCount + 1, 6);
    return false;
}

float3 ApplyEaveRainDrips(float3 curLin, float2 uv, float3 rayDirW, float sceneDist)
{
    if (HasRoofMap <= 0.5)
        return curLin;
    bool debugOn = (EaveDripDebug > 0.5);
    float amt = saturate(EaveDripAmount);
    if (!debugOn && amt <= 0.005)
        return curLin;

    float2 dirXZ = rayDirW.xz;
    float horizLen = length(dirXZ);
    if (horizLen < 0.001)
        return curLin;
    float2 d = dirXZ / horizLen;
    float2 latAxisXZ = float2(d.y, -d.x);
    float windLen = debugOn ? 0.0 : length(EaveWindXZ);
    float2 windDir = (windLen > 1e-4) ? (EaveWindXZ / windLen) : float2(1.0, 0.0);
    int upwindSteps = debugOn ? 0 : min(4, (int)ceil(min(0.62, windLen * 0.45) / EAVE_CELL));
    float streamDrive = saturate(EaveStreamRatio);

    float3 camW = float3(camera[3].w, camera[4].w, camera[5].w);
    float maxDist = min(sceneDist, EAVE_RANGE);
    if (maxDist <= 0.45)
        return curLin;

    static const float CELL = EAVE_CELL;
    static const float GRAV = 5.4;
    float2 p0 = camW.xz / CELL;
    int2 cell = (int2)floor(p0);
    int2 stepDir = int2(d.x >= 0.0 ? 1 : -1, d.y >= 0.0 ? 1 : -1);
    float2 invAbsD = rcp(max(abs(d), float2(1e-5, 1e-5)));
    float2 tDelta = CELL * invAbsD;
    float2 fracP = p0 - floor(p0);
    float2 tMax = float2(
        (stepDir.x > 0 ? (1.0 - fracP.x) : fracP.x) * tDelta.x,
        (stepDir.y > 0 ? (1.0 - fracP.y) : fracP.y) * tDelta.y);

    float3 outLin = curLin;
    int hits = 0;
    uint4 seenA = uint4(0u, 0u, 0u, 0u);
    uint2 seenB = uint2(0u, 0u);
    int seenCount = 0;

    float2 spans = abs(dirXZ) * (maxDist / CELL);
    int visitLimit = 1 + (int)ceil(spans.x) + (int)ceil(spans.y);
    [loop] for (int step = 0; step < visitLimit && hits < 3; ++step)
    {
        // Cross-cell upwind lookback (0..4 cells along -windDir) so wind-deflected water arcs (up to 0.62 m)
        // never clip at the 0.18 m DDA cell boundary.
        [loop] for (int up = 0; up <= upwindSteps && hits < 3; ++up)
        {
            int2 candCell = (up == 0) ? cell : (cell - (int2)round(windDir * (float)up));
            float4 anchor = EaveAtlas.Load(int3(EaveSlot(candCell), 0));
            if (anchor.z <= 0.0 || anchor.w != EaveTile(candCell))
                continue;

            uint cellKey = PackEaveCellKey(candCell);
            if (CheckAndInsertSeenEave(cellKey, seenA, seenB, seenCount))
                continue;

            float eaveY = anchor.x;
            float groundY = anchor.y;
            float dropSpan = clamp(eaveY - groundY, 0.40, 22.0);

            uint h0 = Ff14PcgHash3(int3(candCell.x, 73, candCell.y));
            float r0 = (h0 & 1023u) / 1023.0;
            float r1 = ((h0 >> 10u) & 1023u) / 1023.0;
            float r2 = ((h0 >> 20u) & 1023u) * (1.0 / 1023.0);
            float2 dripXZ = EavePoint(candCell, h0);

            // 1-step fixed-point 3D ray-to-wind-curve closest approach.
            float2 toP0 = dripXZ - camW.xz;
            float t3D0 = dot(toP0, d) / horizLen;
            float hitY0 = camW.y + rayDirW.y * clamp(t3D0, 0.42, maxDist);
            float below0 = clamp(eaveY - hitY0, 0.0, dropSpan);
            float tFall0 = sqrt(max(2.0 * max(below0 - 0.03, 0.0) / GRAV, 0.0));
            float2 windOff0 = debugOn ? float2(0.0, 0.0) : EaveWindOffsetXZ(EaveWindXZ, tFall0);

            float2 curveXZ = dripXZ + windOff0;
            float2 toP = curveXZ - camW.xz;
            float horizT = dot(toP, d);
            float t3D = horizT / horizLen;

            if (t3D <= 0.42 || t3D >= maxDist)
                continue;

            float pxWorld = t3D * InvFullRes.y * 1.35;
            float hitY = camW.y + rayDirW.y * t3D;
            if (hitY > eaveY + (debugOn ? 0.06 : 0.005) || hitY < groundY - 0.06)
                continue;

            float belowEave = max(eaveY - hitY, 0.0);
            float aboveGround = max(hitY - groundY, 0.0);
            float tFallAtY = sqrt(max(2.0 * max(belowEave - 0.03, 0.0) / GRAV, 0.0));
            float2 windOffAtY = debugOn ? float2(0.0, 0.0) : EaveWindOffsetXZ(EaveWindXZ, tFallAtY);
            float signedLatCurve = dot((dripXZ + windOffAtY) - camW.xz, latAxisXZ);
            float latCurve = abs(signedLatCurve);

            // Reject pixels far from the wind-bent curve (and also far from cling/ground endpoints).
            float hitRad = max(0.032, pxWorld * 2.6) + (debugOn ? 0.02 : 0.085);
            if (latCurve >= hitRad)
                continue;

            float distFade = smoothstep(0.0, 0.30, anchor.z) * (1.0 - smoothstep(debugOn ? 29.0 : 22.0, EAVE_RANGE, t3D)) * smoothstep(0.45, 0.95, t3D);
            bool contributed = false;

            if (debugOn)
            {
                float lineW = max(0.008, pxWorld * 1.1);
                float lineM = smoothstep(lineW, lineW * 0.25, latCurve);
                float topDot = smoothstep(0.14, 0.0, abs(hitY - eaveY)) * smoothstep(lineW * 2.2, 0.0, latCurve);
                float botDot = smoothstep(0.14, 0.0, abs(hitY - groundY)) * smoothstep(lineW * 2.2, 0.0, latCurve);
                float3 dbgCol = float3(0.08, 0.72, 0.92);
                if (topDot > 0.2) dbgCol = float3(1.0, 0.12, 0.85);
                else if (botDot > 0.2) dbgCol = float3(1.0, 0.82, 0.12);
                float alpha = max(lineM * 0.55, max(topDot, botDot)) * distFade;
                contributed = alpha > 0.0;
                outLin = lerp(outLin, dbgCol, saturate(alpha));
            }
            else
            {
                float topSoft = smoothstep(-0.004, 0.012, belowEave);
                float botSoft = smoothstep(0.0, 0.07, aboveGround);
                float tFallTotal = sqrt(2.0 * (dropSpan - 0.03) / GRAV);
                float2 windOffGround = EaveWindOffsetXZ(EaveWindXZ, tFallTotal);
                float signedLatOrigin = dot(dripXZ - camW.xz, latAxisXZ);
                float signedLatGround = dot((dripXZ + windOffGround) - camW.xz, latAxisXZ);

                float runoffCluster = Ff14ValueNoise2W(dripXZ * 0.42 + float2(7.3, 13.7));
                bool isStream = (runoffCluster > 0.58 && r2 < 0.20 * EAVE_DENSITY) || r2 < 0.025 * EAVE_DENSITY;
                float flow = isStream ? smoothstep(0.24 + 0.46 * r0, 0.58 + 0.36 * r0, streamDrive) : 0.0;

                uint h1 = Ff14PcgHash3(int3(candCell.x * 3 + 11, 137, candCell.y * 5 + 7));
                float rEmit = (h1 & 1023u) * (1.0 / 1023.0);
                float phase = ((h1 >> 10u) & 1023u) * (1.0 / 1023.0);
                float dropScale = lerp(1.03, 1.48, r1);
                float emitInterval = lerp(0.62, 1.48, rEmit);
                float beadLight = (1.0 + 0.18 * flow) * sqrt(amt) * smoothstep(0.0, 0.06, amt);
                float tCling = 0.28 + 0.16 * r1;

                if (flow > 0.0)
                {
                    float flutter = sin(ElapsedTime * 2.4 + hitY * 1.85 + r0 * 19.0) * (0.005 + 0.007 * windLen) * saturate(belowEave / dropSpan);
                    float streamOffset = signedLatCurve - flutter;
                    float streamLat = abs(streamOffset);
                    float pulse = 0.5 + 0.5 * sin(hitY * 5.2 + ElapsedTime * (9.0 + 3.5 * r1) + r0 * 23.0);
                    float fineRipple = 0.5 + 0.5 * sin(hitY * 13.5 + ElapsedTime * (15.0 + 4.0 * r0) + r1 * 17.0);
                    float heightTaper = lerp(1.0, 0.44, saturate(belowEave / 2.4));
                    float ribbonRad = max((0.0095 + 0.0055 * r1) * heightTaper * lerp(0.50, 1.32, pulse), pxWorld * 0.92);
                    float coreProfile = smoothstep(ribbonRad, 0.0, streamLat);
                    float parcelAge = frac((ElapsedTime - tCling - tFallAtY) / emitInterval + phase) * emitInterval;
                    float pulseLength = lerp(0.11, 0.29, flow);
                    float neckPulse = smoothstep(0.0, 0.018, parcelAge) *
                                      (1.0 - smoothstep(0.5 * pulseLength, pulseLength, parcelAge));
                    // Heavy roof runoff forms a continuous tapered glass filament that breaks into Rayleigh pulses lower down.
                    float continuousFilament = smoothstep(0.32, 0.85, flow) *
                                               (1.0 - smoothstep(0.45, 2.2 + 1.35 * r1, belowEave)) *
                                               (0.55 + 0.45 * pulse);
                    float pulseStream = neckPulse * (1.0 - smoothstep(0.28, 1.05 + 0.72 * r1, belowEave));
                    float continuity = max(continuousFilament, pulseStream);
                    float streamMask = pow(coreProfile, 1.40) * topSoft * botSoft * continuity;
                    if (streamMask > 0.005)
                    {
                        contributed = true;
                        float sideNorm = clamp(streamOffset / max(ribbonRad, 1e-4), -1.0, 1.0);
                        float2 refrUv = saturate(uv + float2(sideNorm * 0.0034, 0.0008));
                        float3 bgS = max(HdrSceneTex.SampleLevel(LinearClamp, refrUv, 0.0).rgb, 0.0);
                        float3 bgLin = bgS * bgS;
                        float bgLum = dot(bgLin, float3(0.2126, 0.7152, 0.0722));
                        float glassRim = lerp(0.84, 1.12, smoothstep(0.85, 0.18, abs(sideNorm)));
                        float specThread = pow(smoothstep(0.65, 0.0, abs(sideNorm - 0.15)), 2.0) * (0.45 + 0.55 * pulse * fineRipple);
                        float3 streamCol = bgLin * glassRim + float3(0.76, 0.88, 1.0) * ((0.024 + bgLum * 0.38) * (0.55 + 0.45 * pulse) + specThread * (0.048 + bgLum * 0.44));
                        float alpha = saturate(streamMask * 0.54 * amt * flow * distFade);
                        outLin = lerp(outLin, streamCol, alpha);
                    }
                }

                if (isStream || (r2 > 0.20 * EAVE_DENSITY && r2 < 0.74 * EAVE_DENSITY))
                {
                    if (belowEave < 0.16)
                    {
                        float kCling = floor(ElapsedTime / emitInterval + phase);
                        float ageCling = ElapsedTime - (kCling - phase) * emitInterval;
                        if (ageCling >= 0.0 && ageCling < tCling)
                        {
                            float u = ageCling / tCling;
                            float stretch = smoothstep(0.60, 1.0, u);
                            float centre = lerp(0.005, 0.014, u) + 0.016 * stretch;
                            float clingY = eaveY - centre;
                            float radX = max(0.0105 * dropScale * lerp(0.35, 1.0, u), pxWorld * 1.25);
                            float radY = max(0.0165 * dropScale * lerp(0.40, 1.30, u), pxWorld * 1.75);
                            float dy = hitY - clingY;
                            float taper = 1.0 + smoothstep(-0.2, 1.0, dy / max(radY, 0.008)) * 0.85;
                            float2 dp = float2((signedLatOrigin * taper) / radX, dy / radY);
                            float dLen = length(dp);
                            float neckWidth = max(pxWorld * 0.65, radX * lerp(0.63, 0.09, stretch));
                            float neck = (1.0 - smoothstep(0.0, neckWidth, abs(signedLatOrigin))) *
                                (1.0 - smoothstep(centre * 0.8, centre, belowEave)) *
                                (1.0 - smoothstep(0.86, 1.0, u));
                            float clingMask = max(smoothstep(1.0, 0.22, dLen), neck * 0.68) * smoothstep(0.0, 0.18, u);
                            dp = clamp(dp, -1.0, 1.0);
                            if (clingMask > 0.01)
                            {
                                contributed = true;
                                float2 refrUv = saturate(uv + dp * float2(0.0042, -0.0052));
                                float3 bgS = max(HdrSceneTex.SampleLevel(LinearClamp, refrUv, 0.0).rgb, 0.0);
                                float3 bgLin = bgS * bgS;
                                float bgLum = dot(bgLin, float3(0.2126, 0.7152, 0.0722));
                                float rimDark = lerp(0.62, 1.08, smoothstep(0.95, 0.32, dLen));
                                float bottomCaustic = smoothstep(-0.05, -0.78, dp.y) * smoothstep(0.78, 0.12, dLen);
                                float topSpec = smoothstep(0.05, 0.32, dp.y) * smoothstep(0.45, 0.05, length(dp - float2(-0.18, 0.32)));
                                float3 beadCol = bgLin * rimDark + float3(0.84, 0.93, 1.0) * (0.018 + bgLum * 0.26 + bottomCaustic * (0.14 + bgLum * 0.72) + topSpec * (0.12 + 0.12 * (1.0 - smoothstep(0.01, 0.14, bgLum)) + bgLum * 0.55));
                                outLin = lerp(outLin, beadCol, saturate(clingMask * 0.86 * beadLight * distFade));
                            }
                        }
                    }

                    float kFall = round((ElapsedTime - tFallAtY - tCling) / emitInterval + phase);
                    float fallAge = ElapsedTime - (kFall - phase) * emitInterval - tCling;
                    if (fallAge >= 0.0 && fallAge <= tFallTotal + 0.03)
                    {
                        float dropY = eaveY - 0.03 - 0.5 * GRAV * fallAge * fallAge;
                        if (dropY >= groundY - 0.02 && dropY <= eaveY)
                        {
                            float speed = GRAV * fallAge;
                            float2 dropWindOff = EaveWindOffsetXZ(EaveWindXZ, fallAge);
                            float signedLatDrop = dot((dripXZ + dropWindOff) - camW.xz, latAxisXZ);
                            float dy = hitY - dropY;
                            float radX = max(0.0102 * dropScale, pxWorld * 1.28);
                            float radY = max((0.020 + speed * 0.0040) * dropScale, pxWorld * 2.35);
                            float taper = 1.0 + smoothstep(-0.25, 1.0, dy / max(radY, 0.01)) * 0.95;
                            float2 dp = float2((signedLatDrop * taper) / radX, dy / radY);
                            float dLen = length(dp);
                            float beadMask = smoothstep(1.0, 0.22, dLen);
                            if (beadMask > 0.01)
                            {
                                contributed = true;
                                float2 refrUv = saturate(uv + dp * float2(0.0045, -0.0055));
                                float3 bgS = max(HdrSceneTex.SampleLevel(LinearClamp, refrUv, 0.0).rgb, 0.0);
                                float3 bgLin = bgS * bgS;
                                float bgLum = dot(bgLin, float3(0.2126, 0.7152, 0.0722));
                                float rimDark = lerp(0.64, 1.08, smoothstep(0.95, 0.32, dLen));
                                float bottomCaustic = smoothstep(-0.05, -0.78, dp.y) * smoothstep(0.80, 0.12, dLen);
                                float topSpec = smoothstep(0.05, 0.32, dp.y) * smoothstep(0.45, 0.05, length(dp - float2(-0.18, 0.30)));
                                float3 beadCol = bgLin * rimDark + float3(0.84, 0.93, 1.0) * (0.016 + bgLum * 0.24 + bottomCaustic * (0.14 + bgLum * 0.70) + topSpec * (0.10 + 0.14 * (1.0 - smoothstep(0.01, 0.14, bgLum)) + bgLum * 0.50));
                                outLin = lerp(outLin, beadCol, saturate(beadMask * 0.84 * beadLight * distFade));
                            }
                        }
                    }

                    if (aboveGround < 0.18)
                    {
                        float kHit = floor((ElapsedTime - tFallTotal - tCling) / emitInterval + phase);
                        float splashAge = ElapsedTime - (kHit - phase) * emitInterval - tCling - tFallTotal;
                        if (splashAge > 0.0 && splashAge < 0.20)
                        {
                            float sf = splashAge / 0.20;
                            if (flow > 0.0)
                            {
                                float2 mist = float2(signedLatGround / (0.035 + sf * 0.07),
                                                     aboveGround / (0.025 + sf * 0.12));
                                outLin += float3(0.021, 0.028, 0.033) * saturate(1.0 - dot(mist, mist)) *
                                          sin(sf * 3.14159) * flow * amt * distFade;
                            }
                            float splashR = lerp(0.010, 0.062, sf);
                            float splashH = groundY + 0.055 * sin(sf * 3.14159);
                            float sLat = abs(signedLatGround);
                            float sd = length(float2((sLat - splashR * 0.68) / max(0.014, pxWorld * 1.45), (hitY - splashH) / max(0.020, pxWorld * 1.65)));
                            float sMask = smoothstep(1.0, 0.18, sd) * (1.0 - sf);
                            if (sMask > 0.01)
                            {
                                contributed = true;
                                float bgLum = dot(outLin, float3(0.2126, 0.7152, 0.0722));
                                outLin += float3(0.78, 0.89, 1.0) * (sMask * (0.045 + bgLum * 0.42) * beadLight * distFade);
                            }
                        }
                    }
                }
            }

            if (contributed) hits++;
        }

        if (tMax.x < tMax.y)
        {
            if (tMax.x > maxDist * horizLen)
                break;
            tMax.x += tDelta.x;
            cell.x += stepDir.x;
        }
        else
        {
            if (tMax.y > maxDist * horizLen)
                break;
            tMax.y += tDelta.y;
            cell.y += stepDir.y;
        }
    }

    return outLin;
}

void EvalSlidingDropLayer(float2 uv, float aspect, float2 gridDim, float speed, float seed, float densityThresh, inout float2 refrSum, inout float maskSum, inout float rimDarkSum, inout float specSum)
{
    float2 aUv = float2(uv.x * aspect, uv.y);
    float2 st = aUv * gridDim;
    float colId = floor(st.x);
    float colH = Ff14Hash21W(float2(colId + seed * 17.3, 13.7 + seed * 5.1));
    if (colH < densityThresh)
        return;

    float tBase = ElapsedTime * speed * (0.65 + 0.65 * frac(colH * 7.3)) + colH * 37.0;
    float tSlide = tBase + sin(tBase * 2.1 + colH * 9.0) * 0.34;
    st.y -= tSlide;

    float2 cell = floor(st);
    float2 local = frac(st) - 0.5;
    float cellH = Ff14Hash21W(cell + float2(seed * 41.7, 19.3));
    if (cellH < 0.45)
        return;

    float wTrack = (frac(cellH * 11.7) - 0.5) * 0.44 + sin((aUv.y * 14.0 + cellH * 20.0)) * 0.075 * sin(aUv.y * 31.0 + colH * 9.0);
    float dropY = sin(tBase * 2.1 + cellH * 13.0) * 0.24;

    float2 dMain = float2(local.x - wTrack, (local.y - dropY) * 1.38);
    float rBase = lerp(0.11, 0.17, frac(cellH * 5.9));
    float neckTaper = 1.0 + saturate(-dMain.y * 2.4) * 0.58;
    float2 dShape = float2(dMain.x * neckTaper, dMain.y);
    float rDrop = length(dShape);
    float mainMask = smoothstep(rBase, rBase * 0.85, rDrop);
    if (mainMask > 0.001)
    {
        float2 n2 = dShape / max(rBase, 0.02);
        float rn = saturate(length(n2));
        float domeZ = sqrt(max(1.0 - rn * rn, 0.02));
        refrSum += n2 * domeZ * mainMask * 0.011;
        maskSum = max(maskSum, mainMask);
        float meniscus = smoothstep(0.62, 0.96, rn) * mainMask;
        rimDarkSum = max(rimDarkSum, meniscus * 0.30);
        float3 n3 = normalize(float3(-n2.x, -n2.y, domeZ));
        float upperSpec = pow(saturate(dot(n3, normalize(float3(0.32, 0.62, 0.72)))), 28.0);
        float lowerCaustic = pow(saturate(n2.y * 1.15), 2.5) * meniscus;
        specSum += (upperSpec * 0.75 + lowerCaustic * 0.45) * mainMask;
    }

    if (local.y < dropY)
    {
        float trailFade = saturate(1.0 - (dropY - local.y) * 2.3);
        float2 trCell = float2(local.x - wTrack, frac((local.y - dropY) * 5.2) - 0.5);
        float trIdx = floor((local.y - dropY) * 5.2);
        float trH = Ff14Hash21W(cell + float2(trIdx * 7.1, seed * 29.3));
        if (trH > 0.36 && trailFade > 0.08)
        {
            float trR = lerp(0.038, 0.062, frac(trH * 4.3)) * trailFade;
            float2 dTr = float2(trCell.x, trCell.y * 0.20 * 5.2);
            float trLen = length(dTr);
            float trM = smoothstep(trR, trR * 0.78, trLen);
            if (trM > 0.001)
            {
                float2 tn = dTr / max(trR, 0.01);
                refrSum += tn * trM * 0.005;
                maskSum = max(maskSum, trM * 0.90);
                rimDarkSum = max(rimDarkSum, smoothstep(0.65, 0.96, length(tn)) * trM * 0.22);
                specSum += pow(saturate(dot(normalize(float3(-tn.x, -tn.y, 0.65)), normalize(float3(0.32, 0.62, 0.72)))), 22.0) * trM * 0.55;
            }
        }
    }
}

float3 ApplyLensRaindrops(float3 curLin, float2 uv, float amount)
{
    float roofOpen = 1.0;
    bool roofMapResolved = false;
    if (HasRoofMap > 0.5)
    {
        static const float Offsets[3] = { -1.4, 0.0, 1.4 };
        static const float Weights[3] = { 0.25, 0.50, 0.25 };
        float openAcc = 0.0;
        float weightAcc = 0.0;
        [unroll] for (int ix = 0; ix < 3; ++ix)
        {
            [unroll] for (int iz = 0; iz < 3; ++iz)
            {
                bool sValid = false;
                float sOpen = SampleFf14RoofOpenSingle(float3(Offsets[ix], 0.25, Offsets[iz]), sValid);
                if (sValid)
                {
                    float w = Weights[ix] * Weights[iz];
                    openAcc += sOpen * w;
                    weightAcc += w;
                }
            }
        }
        if (weightAcc > 0.1)
        {
            roofOpen = smoothstep(0.05, 0.95, openAcc / weightAcc);
            roofMapResolved = true;
        }
    }
    if (!roofMapResolved)
    {
        float dTop = max(DepthTex.SampleLevel(LinearClamp, float2(0.5, 0.06), 0.0).x,
                     max(DepthTex.SampleLevel(LinearClamp, float2(0.28, 0.08), 0.0).x,
                         DepthTex.SampleLevel(LinearClamp, float2(0.72, 0.08), 0.0).x));
        roofOpen = 1.0 - smoothstep(0.012, 0.032, dTop);
    }

    float edgeMask = smoothstep(0.38, 0.78, length((uv - 0.5) * float2(1.42, 1.0)));
    float effAmt = saturate(amount) * roofOpen * edgeMask;
    if (effAmt <= 0.01)
        return curLin;

    float aspect = InvFullRes.y / max(InvFullRes.x, 1e-6);
    float2 refrSum = float2(0.0, 0.0);
    float maskSum = 0.0;
    float rimDarkSum = 0.0;
    float specSum = 0.0;

    EvalSlidingDropLayer(uv, aspect, float2(10.5, 5.8), 0.22, 1.0, 0.42, refrSum, maskSum, rimDarkSum, specSum);
    EvalSlidingDropLayer(uv + float2(0.13, 0.27), aspect, float2(17.5, 9.6), 0.16, 2.0, 0.48, refrSum, maskSum, rimDarkSum, specSum);

    {
        float2 mSt = float2(uv.x * aspect, uv.y) * float2(28.0, 28.0);
        float2 mCell = floor(mSt);
        float2 mF = frac(mSt) - 0.5;
        float mh = Ff14Hash21W(mCell + float2(73.1, 19.7));
        if (mh > 0.68)
        {
            float life = sin(ElapsedTime * (0.45 + 0.35 * frac(mh * 5.1)) + mh * 29.0);
            float mVis = smoothstep(0.15, 0.75, life);
            float2 jitter = (float2(frac(mh * 13.7), frac(mh * 29.3)) - 0.5) * 0.55;
            float2 dm = mF - jitter;
            float mr = lerp(0.07, 0.13, frac(mh * 9.1)) * mVis;
            float mLen = length(dm);
            float mMask = smoothstep(mr, mr * 0.78, mLen) * mVis;
            if (mMask > 0.001)
            {
                float2 mn = dm / max(mr, 0.01);
                refrSum += mn * mMask * 0.005;
                maskSum = max(maskSum, mMask * 0.85);
                rimDarkSum = max(rimDarkSum, smoothstep(0.65, 0.96, length(mn)) * mMask * 0.20);
                specSum += pow(saturate(dot(normalize(float3(-mn.x, -mn.y, 0.68)), normalize(float3(0.32, 0.62, 0.72)))), 22.0) * mMask * 0.48;
            }
        }
    }

    if (maskSum > 0.002)
    {
        float2 clampedRefr = refrSum * saturate(amount);
        float rLen = length(clampedRefr);
        if (rLen > 0.013)
            clampedRefr *= (0.013 / rLen);
        float2 refrUv = saturate(uv - clampedRefr * roofOpen);
        float3 refrRaw = max(HdrSceneTex.SampleLevel(LinearClamp, refrUv, 0.0).rgb, 0.0);
        float3 refrLin = refrRaw * refrRaw;
        float refrLuma = dot(refrLin, float3(0.2126, 0.7152, 0.0722));
        float3 glassCol = refrLin * (1.0 - rimDarkSum * effAmt)
                        + float3(0.82, 0.91, 1.0) * (specSum * effAmt * (0.045 + refrLuma * 0.42));
        curLin = lerp(curLin, glassCol, saturate(maskSum * roofOpen * edgeMask));
    }
    return curLin;
}

[numthreads(8, 8, 1)]
void main(uint3 tid : SV_DispatchThreadID)
{
    uint outW, outH;
    OutScene.GetDimensions(outW, outH);
    if (tid.x >= outW || tid.y >= outH)
        return;

    float2 uv = (float2(tid.xy) + 0.5) * InvFullRes;
    float4 rawSample = HdrSceneTex.SampleLevel(LinearClamp, uv, 0.0);
    float rawDepth = DepthTex.SampleLevel(LinearClamp, uv, 0.0).x;

    float3 baseSqrt = max(rawSample.rgb, 0.0);
    float3 lin = baseSqrt * baseSqrt;

    if (rawDepth <= 1e-6)
    {
        if (EaveDripAmount > 0.005 || EaveDripDebug > 0.5 || max(RainHaze, RainParams.x) > 0.005)
        {
            float3 skyVP = ReconstructViewPos(uv, 0.5);
            float3 skyRayW = normalize(float3(dot(camera[3].xyz, skyVP), dot(camera[4].xyz, skyVP), dot(camera[5].xyz, skyVP)));
            lin = ApplyRainHaze(lin, uv, skyRayW, 56.0, 0.0, false, 0.0);
            if (EaveDripAmount > 0.005 || EaveDripDebug > 0.5)
                lin = ApplyEaveRainDrips(lin, uv, skyRayW, EAVE_RANGE);
        }
        if (LensRainAmount > 0.01)
            lin = ApplyLensRaindrops(lin, uv, LensRainAmount);
        OutScene[tid.xy] = float4(sqrt(max(lin, 0.0)), 1.0);
        return;
    }

    float3 viewPos = ReconstructViewPos(uv, rawDepth);
    float dist = length(viewPos);
    float3 viewNormal = ReconstructViewNormal(uv);
    float3 worldPos = ViewToWorldPos(viewPos);
    float3 rayDirW = normalize(worldPos - float3(camera[3].w, camera[4].w, camera[5].w));

    // Phase 3: Full-res physical porous stone darkening + puddle sheen & dual-source ripple glints.
    float puddleDepth = 0.0;
    if (HasPuddleField > 0.5)
    {
        float4 pf = PuddleFieldTex.SampleLevel(LinearClamp, uv, 0.0);
        puddleDepth = saturate(pf.r);
        float porousDamp = saturate(pf.g);
        float2 ripXZ = pf.ba;
        float wetDistFade = 1.0 - smoothstep(45.0, 68.0, dist);
        if (porousDamp > 0.004 && wetDistFade > 0.004)
            lin *= (1.0 - 0.34 * porousDamp * wetDistFade);
        if (puddleDepth > 0.01 && wetDistFade > 0.004)
        {
            float3 puddleN = normalize(float3(ripXZ.x * 0.30, 1.0, ripXZ.y * 0.30));
            float fres = pow(1.0 - saturate(dot(-rayDirW, puddleN)), 4.0);
            float ripMag = saturate(length(ripXZ));
            float lumaW = dot(lin, float3(0.2126, 0.7152, 0.0722));
            float3 sheenCol = float3(0.58, 0.70, 0.84) * (0.018 + 0.24 * saturate(lumaW));
            lin += sheenCol * (puddleDepth * (0.35 * fres + 0.85 * ripMag * ripMag) * wetDistFade);
        }
    }

    if (max(RainHaze, RainParams.x) > 0.005)
    {
        float worldUpY = dot(camera[4].xyz, viewNormal);
        bool allowSplash = true;
        if (HasMaterialTex > 0.5 && HasShaderTypeTable > 0.5)
        {
            DecodedMaterial dmRain = DecodeFf14Material(uv);
            allowSplash = !dmRain.IsUnlit && !dmRain.IsSkin && !dmRain.IsHair &&
                          (!dmRain.HasValidMatId || dmRain.IsEnvironment);
        }
        lin = ApplyRainHaze(lin, uv, rayDirW, dist, worldUpY, allowSplash, puddleDepth);
    }

    if (EaveDripAmount > 0.005 || EaveDripDebug > 0.5)
    {
        if (EaveDripDebug > 0.5 && dist < EAVE_RANGE + 4.0)
        {
            float2 grid = abs(frac(worldPos.xz + 0.5) - 0.5);
            float width = max(0.006, dist * InvFullRes.y * 1.6);
            float mask = (1.0 - smoothstep(width * 0.4, width, min(grid.x, grid.y))) *
                         smoothstep(0.65, 0.92, abs(dot(camera[4].xyz, viewNormal)));
            lin = lerp(lin, float3(0.12, 0.85, 0.18), mask * 0.38);
        }
        lin = ApplyEaveRainDrips(lin, uv, rayDirW, dist);
    }

    if (LensRainAmount > 0.01)
        lin = ApplyLensRaindrops(lin, uv, LensRainAmount);

    OutScene[tid.xy] = float4(sqrt(max(lin, 0.0)), 1.0);
}
