// SMSM r12 鈥?3D Virtual Studio Lighting (Soft Fill + Rim Light) & 3D Depth/Height Atmosphere Fog (cs_5_0)
// Operates in true linear HDR using FF14's live Depth (t1), View Normal (t2), and CameraParameter (b0).
// Rain, eave anchors, eave drips, world-roof occlusion, and lens raindrops now live in WeatherRainPipeline
// (eave_anchors_compute.hlsl & weather_rain_compute.hlsl).

#include "Ff14Common.hlsli"
#include "RoofCommon.hlsli"

cbuffer Camera : register(b0)
{
    float4 camera[60]; // 0..2=View, 3..5=InvView, 14..17=InvProj, 18..21=Proj, 48..51=CurClipToPrevClip, 58=TaaJitter
}

cbuffer StudioAtmoParams : register(b1)
{
    float2 InvFullRes;
    float  FillEnable;        // >0.5 = Soft Front Fill Light ON
    float  FillIntensity;     // 0..2.0
    float3 FillColor;         // Linear RGB tint
    float  FillMaxDist;       // Depth falloff in meters (keeps light on foreground character!)
    float  RimEnable;         // >0.5 = 3D Rim Light ON
    float  RimIntensity;      // 0..3.0
    float  RimPower;          // Rim sharpness (1.5..6.0)
    float  RimAzimuthRad;     // Horizontal angle of rim light
    float3 RimColor;          // Linear RGB tint
    float  RimMaxDist;        // Depth falloff in meters
    float  FogEnable;         // >0.5 = 3D Depth Atmosphere Fog ON
    float  FogDensity;        // 0..1.0
    float  FogStartDist;      // Start distance in meters (e.g. 8..40)
    float  FogMaxOpacity;     // Max fog opacity (0..0.85)
    float3 FogColor;          // Linear RGB fog color
    float  FogHeightFalloff;  // Vertical fade (0..1)
    float3 AnchorWorldPos;    // Bound character/target 3D world position (torso center)
    float  UseWorldAnchor;    // >0.5 = measure light distance from AnchorWorldPos instead of camera
    float3 WorldRimDir;       // World-space normalized rim light direction (sun/moon or locked world azimuth)
    float  UseWorldRimDir;    // >0.5 = transform WorldRimDir into view space
    float3 SunWorldDir;       // World-space Eorzea Sun/Moon direction for Screen-Space Contact Shadows
    float  ContactShadowInt;  // 0..1.0 Screen-Space Contact Shadow intensity
    float4 RigLight0PosRad;   // xyz = 3D world pos, w = radius (m)
    float4 RigLight0ColInt;   // rgb = sRGB color, a = intensity (<=0 = disabled)
    float4 RigLight1PosRad;
    float4 RigLight1ColInt;
    float4 RigLight2PosRad;
    float4 RigLight2ColInt;
    float  SsssIntensity;     // r14 Screen-Space Skin Subsurface Scattering intensity (0..1.5)
    float  SsssRadius;        // r14 SSSS blur radius multiplier (0.5..2.5)
    float  HasMaterialTex;    // >0.5 when FF14 t4 MaterialTex is bound at t3
    float  HasAlbedoTex;      // >0.5 when FF14 t5 AlbedoTex is bound at t4
    float  HasShaderTypeTable;// >0.5 when FF14 t2 g_ShaderTypeParameter + cb3 g_LightDrawParam are bound
    float  DebugMaterialClassify; // >0.5 = output exact r14 material classification map directly to OutScene
    float  LocalMaskEnable;   // >0.5 = r14 3D Subject / Background / Sky local exposure mask
    float  LocalMaskPreview;  // >0.5 = overlay green(subject) / blue(background) / gold(sky) mask tint
    float  LocalMaskRadius;   // 3D sphere radius around AnchorWorldPos (m)
    float  LocalMaskFeather;  // Feather transition width (m)
    float  LocalSubjectEv;    // -1.5..+1.5 EV exposure for subject
    float  LocalBackgroundEv; // -1.5..+1.5 EV exposure for background
    float  LocalSkyEv;        // -1.5..+1.5 EV exposure for sky
    float  ObjectMotionBlur;  // r15 0..1.5 cinematic per-object motion blur (net velocity = sVelocity - camVelocity)
    float  HasVelocityTex;    // >0.5 when FF14 native sVelocity.T (t6) + PrevCamera (b3) are bound
    float  ElapsedTime;       // smooth clock (seconds)
    float  FroxelEnable;      // r16 >0.5 when 160x90x64 3D Froxel volumetric fog Texture3D is bound at t7
    float  HasRoofMap;        // r16 >0.5 when FF14 native weather.shpk 3D Roof Map (t8 + b4 + b5) is bound
    float  HasDepthWithWater; // r17 >0.5 when FF14 pre-water depth snapshot (t9) is fresh & seq-paired
    float  SnowAccumulationAmount; // r17 0..1.5 4-pillar hardware-masked thin snow coverage
    float  SnowSparkleIntensity;   // r17 0..1.0 subtle sunlit micro-crystal snow glint
    float  FogAutoSkyMatch;        // r17 >0.5: match basic height fog to live FF14 horizon sky color
    float  RoofUsesPrevCamera;     // r17 >0.5: weather.shpk ran PreDL (prev frame), reproject via prevCam[0..2]
    float  HasStabilizedRoof;      // r17 >0.5: half-res temporally stabilized RoofMap bound at t10
    float  StudioPad0;
}

cbuffer LightDrawParam : register(b2)
{
    float4 LightDrawCtrl; // .x selects t3.a vs t4.r for MaterialShaderTypeID
}

cbuffer PrevCamera : register(b3)
{
    float4 prevCam[22];   // 0..2 = PrevView, 18..21 = PrevProj (for subtracting pure camera motion!)
}

cbuffer RoofMatrixCb : register(b4)
{
    float4 RoofMatrix[4]; // FF14 weather.shpk g_RoofMatrix (View Space -> Top-Down Roof Clip Space)
}

cbuffer RoofMatParamCb : register(b5)
{
    float4 RoofMatParam[4]; // FF14 weather.shpk g_MaterialParam (row 3 .xy selects active roof channels)
}

Texture2D<float4> HdrSceneTex : register(t0);
Texture2D<float4> DepthTex    : register(t1);
Texture2D<float4> NormalTex   : register(t2);
Texture2D<float4> MaterialTex : register(t3); // FF14 g_SamplerGBuffer1 (r=matIdB, g=roughness, b=shared Metal/SSS, a=wetness)
Texture2D<float4> AlbedoTex   : register(t4); // FF14 g_SamplerGBuffer2 (rgb=unlit albedo)
StructuredBuffer<Ff14ShaderTypeParam> ShaderTypeTable : register(t5); // FF14 t2 g_ShaderTypeParameter (stride 128B)
Texture2D<float4> VelocityTex : register(t6); // FF14 sVelocity.T (prevUV - curUV, camera + object)
Texture3D<float4> FroxelTex         : register(t7); // r16 160x90x64 3D Froxel volumetric fog (rgb=scatter, a=transmittance)
Texture2D<float4> RoofMapTex        : register(t8); // r16 FF14 native weather.shpk g_RoofSampler.T (3D top-down roof map)
Texture2D<float4> DepthWithWaterTex : register(t9); // r17 FF14 native character.shpk g_SamplerDepthWithWater (water surface exclusion!)
Texture2D<float4> StabilizedRoofTex : register(t10); // r17 half-res temporally stabilized RoofMap (r=open, g=edgeFade, b=dist, a=valid)
SamplerState LinearClamp            : register(s0);

DecodedMaterial DecodeFf14Material(float2 uv)
{
    DecodedMaterial dm;
    dm.IsUnlit = false;
    dm.IsHair = false;
    dm.IsSkin = false;
    dm.HasValidMatId = false;
    dm.IsEnvironment = false; // F08: never assume environment when material/type table is missing!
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
    else
    {
        // Safe fallback when ShaderTypeTable is unavailable
        dm.IsSkin = (mat.b > 0.35 && mat.r > 0.35 && mat.r < 0.78);
        dm.Metallic = dm.IsSkin ? 0.0 : mat.b;
    }
    return dm;
}

RWTexture2D<float4> OutScene  : register(u0);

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

bool ProjectViewToUV(float3 vp, out float2 uv)
{
    return Ff14ProjectViewToUV(vp, camera[18], camera[19], camera[21], uv);
}

float Ign(float2 p) { return Ff14Ign(p); }
float Hash21W(float2 p) { return Ff14Hash21W(p); }
uint PcgHash3(int3 v) { return Ff14PcgHash3(v); }
float ValueNoise2W(float2 p) { return Ff14ValueNoise2W(p); }

float EvalCrystalLayer(float3 pos, float3 halfV, float scale)
{
    float3 p = pos * scale;
    int3 cell = (int3)floor(p);
    float3 f = frac(p);

    uint h = PcgHash3(cell);
    // Keep only sparse crystals (~6% of micro-cells) so glints look like rare diamond pinpoints
    if ((h & 255u) > 15u)
        return 0.0;

    // Random sub-cell center inside [0.2, 0.8] -> crisp round micro-dot, NEVER a rectangular tile!
    float3 center = float3(
        ((h >> 8u)  & 255u) * (0.6 / 255.0) + 0.2,
        ((h >> 16u) & 255u) * (0.6 / 255.0) + 0.2,
        ((h >> 24u) & 255u) * (0.6 / 255.0) + 0.2);
    float d2 = dot(f - center, f - center);
    float dotShape = smoothstep(0.055, 0.0, d2);
    if (dotShape <= 0.001)
        return 0.0;

    uint h2 = PcgHash3(cell + int3(31, 17, 53));
    float nx = ((h2 & 1023u) * (1.0 / 1023.0) - 0.5) * 1.1;
    float nz = (((h2 >> 10u) & 1023u) * (1.0 / 1023.0) - 0.5) * 1.1;
    float3 crystalN = normalize(float3(nx, 0.86, nz));
    float glint = pow(saturate(dot(crystalN, halfV)), 14.0);
    return dotShape * glint;
}

// Helper: 12-tap gap-free bilinear octagon PCF + world-locked domain warp for 4-Pillar Snow.
float SampleFf14RoofOpenPcfWithEdge(float3 viewPosOffset, out bool valid, out float edgeFade)
{
    valid = false;
    edgeFade = 0.0;
    float3 wpWarp = ViewToWorldPos(viewPosOffset);
    float3 rCoord;
    if (!Ff14WorldToRoofCoord(
        wpWarp,
        RoofUsesPrevCamera > 0.5,
        camera[0], camera[1], camera[2],
        prevCam[0], prevCam[1], prevCam[2],
        RoofMatrix[0], RoofMatrix[1], RoofMatrix[2], RoofMatrix[3],
        0.014,
        rCoord))
    {
        return 0.0;
    }

    float edgeDist = min(min(rCoord.x, 1.0 - rCoord.x), min(rCoord.y, 1.0 - rCoord.y));
    edgeFade = smoothstep(0.014, 0.085, edgeDist);

    uint rw, rh;
    RoofMapTex.GetDimensions(rw, rh);
    float2 size = float2(rw, rh);
    int2 maxTex = int2(rw, rh) - 1;

    float2 chW = RoofMatParam[3].xy;
    // Resolution-independent organic snow edge warp (~20 cm in RoofUV space).
    float2 driftWarp = float2(
        ValueNoise2W(wpWarp.xz * 1.15 + float2(3.7, 9.1)) - 0.5,
        ValueNoise2W(wpWarp.xz * 1.15 + float2(17.3, 5.4)) - 0.5) * (0.90 / 256.0);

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
            float roofH = Ff14DecodeRoofLogit(RoofMapTex.Load(int3(q, 0)).xy, chW);
            openSum += w * smoothstep(-0.007, 0.009, roofH - rCoord.z);
        }
    }
    valid = true;
    return smoothstep(0.06, 0.66, openSum * (1.0 / 16.0));
}

float SampleFf14RoofOpenPcf(float3 viewPosOffset, out bool valid)
{
    float unusedEdge;
    return SampleFf14RoofOpenPcfWithEdge(viewPosOffset, valid, unusedEdge);
}

// Fast depth-aware upsample of half-res temporally stabilized RoofMap (t10).
// 98% of pixels take 1 single bilinear fetch; depth silhouettes fall back to 4-tap depth-weighted gather.
float SampleStabilizedRoof(float2 uv, float curDist, out bool valid, out float edgeFade)
{
    float4 s = StabilizedRoofTex.SampleLevel(LinearClamp, uv, 0.0);
    if (s.a <= 0.005)
    {
        valid = false;
        edgeFade = 0.0;
        return 0.0;
    }

    float distTol = max(curDist * 0.08, 0.35);
    if (s.a > 0.95 && abs(s.b - curDist) <= distTol)
    {
        valid = true;
        edgeFade = s.g;
        return s.r;
    }

    float2 stepUv = InvFullRes * 2.0;
    static const float2 Offsets[4] = {
        float2(-0.5, -0.5), float2(0.5, -0.5),
        float2(-0.5,  0.5), float2(0.5,  0.5)
    };
    float openAcc = 0.0;
    float edgeAcc = 0.0;
    float wAcc = 0.0;
    [unroll] for (int i = 0; i < 4; ++i)
    {
        float4 t = StabilizedRoofTex.SampleLevel(LinearClamp, saturate(uv + Offsets[i] * stepUv), 0.0);
        if (t.a > 0.5)
        {
            float dErr = abs(t.b - curDist) / max(curDist, 0.5);
            float w = exp(-dErr * 28.0) * t.a;
            openAcc += t.r * w;
            edgeAcc += t.g * w;
            wAcc += w;
        }
    }
    if (wAcc > 0.05)
    {
        valid = true;
        edgeFade = edgeAcc / wAcc;
        return openAcc / wAcc;
    }
    valid = false;
    edgeFade = 0.0;
    return 0.0;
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

    // Debug visualization modes (zero GPU cost when DebugMaterialClassify <= 0.5):
    // 1 = r14 Material Classification
    // 2 = r17 Snow Roof Exposure (per-pixel 3D Roof Map: White=Open, Black=Sheltered, Magenta=NoMap/OutOfBounds)
    // 3 = r17 Final Snow Candidate Mask (White=Snowable, Black=Excluded, Magenta=Unknown Occlusion)
    // 4 = r17 MatID Buckets (Skin=Red, Hair=Purple, distinct hues per MatID bucket for character-clothes vs terrain discovery)
    if (DebugMaterialClassify > 0.5)
    {
        if (rawDepth <= 1e-5)
        {
            OutScene[tid.xy] = float4(0.03, 0.05, 0.09, 1.0);
            return;
        }
        DecodedMaterial dm = DecodeFf14Material(uv);

        if (DebugMaterialClassify < 1.5)
        {
            if (dm.IsUnlit)
            {
                OutScene[tid.xy] = float4(0.05, 0.06, 0.12, 1.0);
                return;
            }
            float smoothM = max(saturate((0.44 - dm.Roughness) / 0.34), dm.Metallic * saturate((0.72 - dm.Roughness) / 0.45));
            float3 cls = float3(0.11, 0.12, 0.14);
            cls = lerp(cls, float3(0.96, 0.76, 0.20), saturate(smoothM));
            cls = lerp(cls, float3(0.16, 0.86, 0.98), dm.Wetness * 0.85);
            if (dm.IsHair)
                cls = float3(0.62, 0.38, 0.95);
            if (dm.IsSkin)
                cls = float3(1.00, 0.24, 0.44);
            OutScene[tid.xy] = float4(cls, 1.0);
            return;
        }
        else if (DebugMaterialClassify < 3.5)
        {
            // Mode 2 (Roof Exposure) & Mode 3 (Snow Candidate Mask):
            // Lift test point +1.15m straight up in world space: clears the 256x256 8-bit RoofMap quantization step (~0.35m)
            // so open ground/rooftops are 100% solid white, while still well below any walkable roof/canopy (>= 2.3m)!
            float3 vp = ReconstructViewPos(uv, rawDepth);
            float3 upV = float3(camera[0].y, camera[1].y, camera[2].y);
            bool roofValid = false;
            float unusedRoofEdge = 0.0;
            float roofOpen = 0.0;
            if (HasStabilizedRoof > 0.5)
                roofOpen = SampleStabilizedRoof(uv, length(vp), roofValid, unusedRoofEdge);
            else if (HasRoofMap > 0.5)
                roofOpen = SampleFf14RoofOpenPcf(vp + upV * 1.15, roofValid);

            if (DebugMaterialClassify < 2.5)
            {
                // Mode 2: Raw per-pixel 3D Roof Map openness (White=Open, Black=Sheltered, Magenta=NoMap/OutOfBounds).
                float3 col = roofValid ? float3(roofOpen, roofOpen, roofOpen) : float3(0.85, 0.14, 0.85);
                OutScene[tid.xy] = float4(col, 1.0);
                return;
            }
            else
            {
                // Mode 3: Strict Evidence-Gated Snow Candidate Mask (F08):
                // NEVER outputs trusted White when any required input (Material/MatID, PreWaterDepth, or RoofMap) is missing!
                // Black = Excluded, Amber = Missing MatID/ShaderTypeTable, Cyan = Missing WaterDepth, Magenta = Roof Unknown/OOB, White = Verified Snowable.
                float3 wNorm = normalize(NormalTex.SampleLevel(LinearClamp, uv, 0.0).xyz - 0.5 + 1e-6);
                float slopeMask = smoothstep(0.46, 0.86, wNorm.y);
                if (slopeMask <= 0.01)
                {
                    OutScene[tid.xy] = float4(0.04, 0.04, 0.05, 1.0);
                    return;
                }
                if (!dm.HasValidMatId)
                {
                    OutScene[tid.xy] = float4(float3(0.92, 0.72, 0.12) * (0.25 + 0.75 * slopeMask), 1.0);
                    return;
                }
                if (dm.IsUnlit || !dm.IsEnvironment || dm.IsSkin || dm.IsHair || dm.Metallic >= 0.55)
                {
                    OutScene[tid.xy] = float4(0.04, 0.04, 0.05, 1.0);
                    return;
                }
                if (HasDepthWithWater <= 0.5)
                {
                    OutScene[tid.xy] = float4(float3(0.14, 0.78, 0.90) * (0.25 + 0.75 * slopeMask), 1.0);
                    return;
                }
                float dWaterCmp = DepthWithWaterTex.SampleLevel(LinearClamp, uv, 0.0).x;
                float waterEps = max(rawDepth * 0.004, 0.000002);
                bool isWaterSurface = abs(dWaterCmp - rawDepth) > waterEps;
                if (isWaterSurface)
                {
                    OutScene[tid.xy] = float4(0.04, 0.04, 0.05, 1.0);
                    return;
                }
                if (!roofValid)
                {
                    OutScene[tid.xy] = float4(float3(0.88, 0.14, 0.88) * (0.25 + 0.75 * slopeMask), 1.0);
                    return;
                }
                float finalSnow = slopeMask * roofOpen;
                OutScene[tid.xy] = float4(finalSnow, finalSnow, finalSnow, 1.0);
                return;
            }
        }
        else
        {
            // Mode 4: MatID Bucket Discovery (verify whether character clothes have distinct MatIDs from bg/terrain).
            if (dm.IsUnlit) { OutScene[tid.xy] = float4(0.04, 0.05, 0.10, 1.0); return; }
            if (dm.IsSkin)  { OutScene[tid.xy] = float4(1.00, 0.22, 0.35, 1.0); return; }
            if (dm.IsHair)  { OutScene[tid.xy] = float4(0.68, 0.28, 1.00, 1.0); return; }
            // Deterministic vivid hue from MatId so character clothes vs terrain/wood/stone stand out immediately.
            float h = frac((float)dm.MatId * 0.61803398875);
            float3 rgb = saturate(abs(frac(h + float3(0.0, 2.0 / 3.0, 1.0 / 3.0)) * 6.0 - 3.0) - 1.0);
            float shade = 0.35 + 0.65 * (1.0 - dm.Roughness * 0.5);
            OutScene[tid.xy] = float4(rgb * shade, 1.0);
            return;
        }
    }

    // True skybox pixels (Reverse-Z == 0): skip character studio lights, apply optional Sky EV mask & horizon haze.
    if (rawDepth <= 1e-6)
    {
        if (LocalMaskEnable > 0.5)
        {
            if (abs(LocalSkyEv) > 0.001)
                lin *= exp2(clamp(LocalSkyEv, -1.5, 1.5));
            if (LocalMaskPreview > 0.5)
                lin = lerp(lin, float3(0.95, 0.78, 0.25), 0.35);
        }
        if (FroxelEnable > 0.5 || (FogEnable > 0.5 && FogDensity > 0.001))
        {
            float3 skyVP = ReconstructViewPos(uv, 0.01);
            float3 skyRayW = normalize(float3(dot(camera[3].xyz, skyVP), dot(camera[4].xyz, skyVP), dot(camera[5].xyz, skyVP)));
            // True 3D world-horizon elevation band (anchored to horizon regardless of camera pitch).
            float horizonBand = 1.0 - smoothstep(0.01, 0.20, skyRayW.y);
            // Protect vivid/luminous skybox landmarks (Crystal Tower spires, moon, stars, auroras) from muddy gray extinction.
            float skyPeak = max(lin.r, max(lin.g, lin.b));
            float skyChroma = skyPeak - min(lin.r, min(lin.g, lin.b));
            float landmarkProtect = saturate(smoothstep(0.20, 0.68, skyPeak) * 0.65 + smoothstep(0.06, 0.26, skyChroma) * 0.65);
            horizonBand *= (1.0 - landmarkProtect * 0.85);

            if (FroxelEnable > 0.5)
            {
                float4 fx = FroxelTex.SampleLevel(LinearClamp, float3(uv, 0.985), 0.0);
                float fxTrans = lerp(1.0, fx.a, horizonBand);
                lin = lin * fxTrans + fx.rgb * horizonBand;
            }
            else
            {
                float skyFogAmt = min(horizonBand * saturate(FogDensity * 2.0), saturate(FogMaxOpacity) * 0.34);
                float3 fogLin = FogColor * FogColor * 0.24;
                if (FogAutoSkyMatch > 0.5)
                    fogLin = lerp(fogLin, clamp(lin, 0.002, 0.48) * 0.85, 0.78);
                lin = lerp(lin, fogLin, skyFogAmt);
            }
        }
        OutScene[tid.xy] = float4(sqrt(max(lin, 0.0)), 1.0);
        return;
    }

    float3 viewPos = ReconstructViewPos(uv, rawDepth);
    float dist = length(viewPos);
    float3 viewDir = normalize(-viewPos); // From surface toward camera
    float3 viewNormal = ReconstructViewNormal(uv);

    // Surface reflectance proxy so pitch-black eyelashes/ribbons stay crisp black.
    float3 reflectance = saturate(baseSqrt * 1.15);

    // Light falloff distance: either from camera (classic camera-mounted rig) or from bound 3D character/target.
    float3 worldPos = ViewToWorldPos(viewPos);
    float lightDist = UseWorldAnchor > 0.5 ? length(worldPos - AnchorWorldPos) : dist;

    // 0. r17 4-Pillar Hardware-Masked Physical Thin Snow Shading:
    // Near field (0..~25m): 100% exact FF14 3D RoofMap PCF + MatID>=128 + fresh PreWaterDepth + World Slope.
    // Far field (~25m..220m): seamless edge-feathered outdoor continuity (still gated by MatID>=128,
    // relative-precision PreWaterDepth, stricter upward slope, and 3-tap upward screen-space blocker check)
    // so the entire landscape shares one unified winter look with ZERO 25m "snow bubble" split!
    if (SnowAccumulationAmount > 0.005 &&
        HasRoofMap > 0.5 &&
        HasMaterialTex > 0.5 &&
        HasShaderTypeTable > 0.5 &&
        HasDepthWithWater > 0.5 &&
        dist < 240.0)
    {
        float3 wNormSnow = normalize(NormalTex.SampleLevel(LinearClamp, uv, 0.0).xyz - 0.5 + 1e-6);
        float slopeMask = smoothstep(0.46, 0.86, wNormSnow.y);
        if (slopeMask > 0.01)
        {
            DecodedMaterial dmSnow = DecodeFf14Material(uv);
            if (dmSnow.HasValidMatId && !dmSnow.IsUnlit && dmSnow.IsEnvironment &&
                !dmSnow.IsSkin && !dmSnow.IsHair && dmSnow.Metallic < 0.55)
            {
                float dWaterCmp = DepthWithWaterTex.SampleLevel(LinearClamp, uv, 0.0).x;
                float waterEps = max(rawDepth * 0.004, 0.000002);
                if (abs(dWaterCmp - rawDepth) <= waterEps)
                {
                    float3 upV = float3(camera[0].y, camera[1].y, camera[2].y);
                    bool roofValid = false;
                    float edgeFade = 0.0;
                    float nearRoofOpen = (HasStabilizedRoof > 0.5)
                        ? SampleStabilizedRoof(uv, dist, roofValid, edgeFade)
                        : SampleFf14RoofOpenPcfWithEdge(viewPos + upV * 1.15, roofValid, edgeFade);

                    // Seamless far-field continuity outside FF14's ~28m RoofMap box:
                    // Only evaluated when near or beyond the RoofMap edge (edgeFade < 0.99 -> zero near-field cost!).
                    float effectiveRoofOpen = nearRoofOpen;
                    if (!roofValid || edgeFade < 0.99)
                    {
                        float farOpen = smoothstep(0.50, 0.88, wNormSnow.y) / max(slopeMask, 0.01);
                        farOpen = saturate(farOpen);

                        // 5-tap normal-aware upward screen-space canopy/roof detector catches distant covered bridges,
                        // double-sided fabric canopies, awnings & archways without mistaking vertical walls or open slopes for roofs!
                        static const float UpHeights[5] = { 2.0, 3.6, 5.4, 7.6, 10.5 };
                        [unroll] for (int uh = 0; uh < 5; ++uh)
                        {
                            float3 probeVP = viewPos + upV * UpHeights[uh];
                            float2 puv;
                            if (ProjectViewToUV(probeVP, puv))
                            {
                                float pd = DepthTex.SampleLevel(LinearClamp, puv, 0.0).x;
                                if (pd > 1e-5)
                                {
                                    float3 hitVP = ReconstructViewPos(puv, pd);
                                    float dz = hitVP.z - probeVP.z; // >0 closer than probe, ~0 directly overhead, <0 behind
                                    if (dz > -3.5 && dz < 6.0)
                                    {
                                        float3 hitN = normalize(NormalTex.SampleLevel(LinearClamp, puv, 0.0).xyz - 0.5 + 1e-6);
                                        // 1) Literal ceiling / canopy underside directly overhead (hitN.y < -0.08):
                                        float isUnderside = smoothstep(-0.06, -0.25, hitN.y) *
                                                            smoothstep(-3.5, -1.2, dz) * (1.0 - smoothstep(3.5, 6.0, dz));
                                        // 2) Double-sided / top-facing horizontal canopy or bridge roof directly overhead (h >= 3.6m, dz near 0):
                                        //    An open 25-40 deg hillside at h >= 3.6m sits >4.3m behind (dz < -4.3), so dz in [-2.4, +3.2] is strictly overhead!
                                        float isHorizontalCanopy = (uh >= 1)
                                            ? smoothstep(0.40, 0.65, abs(hitN.y)) *
                                              smoothstep(-2.4, -0.8, dz) * (1.0 - smoothstep(2.0, 3.6, dz))
                                            : 0.0;
                                        // 3) Overhanging roof / bridge deck strictly closer than the ground below it:
                                        float isCloserOverhang = smoothstep(0.18, 1.2, dz) * (1.0 - smoothstep(4.2, 6.0, dz)) *
                                                                 smoothstep(0.15, 0.40, abs(hitN.y));
                                        float roofHit = max(isUnderside, max(isHorizontalCanopy, isCloserOverhang * 0.85));
                                        farOpen *= (1.0 - roofHit * 0.94);
                                    }
                                }
                            }
                        }

                        // Softly fade far-field snow into horizon fog past 140m
                        float horizonFade = 1.0 - smoothstep(140.0, 240.0, dist);
                        farOpen *= horizonFade * 0.92;
                        effectiveRoofOpen = roofValid ? lerp(farOpen, nearRoofOpen, edgeFade) : farOpen;
                    }

                    if (effectiveRoofOpen > 0.01)
                    {
                        float cov = saturate(SnowAccumulationAmount);
                        float boost = clamp(SnowAccumulationAmount, 0.0, 1.5);

                        // Organic world-space micro-drift so snow gathers naturally in soft patches rather than uniform paint
                        float macroDrift = ValueNoise2W(worldPos.xz * 0.35 + float2(7.1, 3.4));
                        float microGrain = ValueNoise2W(worldPos.xz * 2.40 + float2(19.3, 11.7));
                        float driftBias = lerp(0.78, 1.14, macroDrift * 0.72 + microGrain * 0.28);

                        // Recover FF14's real-time incoming illumination (shadows, AO, warm lanterns, moonlight) from AlbedoTex
                        float3 albSrgb = (HasAlbedoTex > 0.5)
                            ? max(AlbedoTex.SampleLevel(LinearClamp, uv, 0.0).rgb, 0.0)
                            : float3(0.42, 0.42, 0.42);
                        float3 albLin = albSrgb * albSrgb;
                        float albLuma = dot(albLin, float3(0.2126, 0.7152, 0.0722));
                        float linLuma = dot(lin, float3(0.2126, 0.7152, 0.0722));

                        // Keep dark cobblestone cracks & narrow joints slightly exposed under thin snow for crisp depth
                        float creviceKeep = smoothstep(0.012, 0.11, albLuma + 0.055 * cov);
                        // Single smooth curve (avoid double-smoothstep edge steepening that amplifies 1-texel camera yaw jitter)
                        float snowWeight = saturate(slopeMask * effectiveRoofOpen * driftBias * creviceKeep * boost * 0.76);

                        if (snowWeight > 0.005)
                        {
                            float safeAlbLuma = max(albLuma, 0.085);
                            float scalarIrrad = linLuma / safeAlbLuma;
                            float3 rgbIrrad = lin / max(albLin, float3(0.11, 0.11, 0.11));
                            // 68% scalar irradiance prevents hue inversion on saturated grass/roofs while 32% RGB keeps warm lamps & cool sky!
                            float3 sceneIrrad = clamp(lerp(float3(scalarIrrad, scalarIrrad, scalarIrrad), rgbIrrad, 0.32), 0.0, 2.2);

                            // Natural physical snow reflectance: gentle cool tint in shadow, crisp neutral ivory in direct light
                            float3 snowAlbedo = lerp(float3(0.72, 0.81, 0.94), float3(0.86, 0.89, 0.93), saturate(scalarIrrad * 1.45));
                            float3 snowLit = snowAlbedo * sceneIrrad;

                            // Subtle world-locked pinpoint micro-crystal glint in sunlit close range (< 14m)
                            // Uses 32-bit integer PCG hash + dual rotated micro-grids -> zero stripes, zero rectangular tiles!
                            if (SnowSparkleIntensity > 0.005 && dist < 14.0 && snowWeight > 0.20)
                            {
                                float3 camDirW = normalize(float3(
                                    dot(camera[3].xyz, viewDir),
                                    dot(camera[4].xyz, viewDir),
                                    dot(camera[5].xyz, viewDir)));
                                float3 halfV = normalize(camDirW + normalize(SunWorldDir + float3(0.0, 0.40, 0.0)));
                                // Layer 1 + 37-degree rotated Layer 2 eliminate any grid alignment
                                float3 rotPos = float3(
                                    worldPos.x * 0.7986355 - worldPos.z * 0.6018150,
                                    worldPos.y,
                                    worldPos.x * 0.6018150 + worldPos.z * 0.7986355);
                                float g1 = EvalCrystalLayer(worldPos, halfV, 68.0);
                                float g2 = EvalCrystalLayer(rotPos + float3(11.3, 4.7, 23.9), halfV, 96.0);
                                float sparkle = saturate(g1 + g2 * 0.85) * saturate(1.0 - smoothstep(5.5, 14.0, dist));
                                float litBoost = saturate(scalarIrrad * 1.25 + 0.10);
                                snowLit += float3(0.95, 0.98, 1.0) * (sparkle * SnowSparkleIntensity * litBoost * 0.72);
                            }

                            lin = lerp(lin, snowLit, snowWeight);
                            reflectance = lerp(reflectance, float3(0.85, 0.88, 0.92), snowWeight * 0.5);
                        }
                    }
                }
            }
        }
    }

    // 1. Soft Front Studio Fill Light (softbox reflector in front of camera or around bound object).
    if (FillEnable > 0.5 && FillIntensity > 0.001)
    {
        float distMask = saturate(1.0 - smoothstep(FillMaxDist * 0.55, max(FillMaxDist, 1.0), lightDist));
        float3 fillDir = normalize(float3(0.0, 0.18, 1.0)); // Slightly above camera eye-line
        float ndotl = saturate(dot(viewNormal, fillDir) * 0.65 + 0.35);
        // Protect already-bright highlights from clipping.
        float luma = dot(lin, float3(0.2126, 0.7152, 0.0722));
        float hlGuard = 1.0 / (1.0 + luma * 1.2);
        lin += FillColor * (FillIntensity * 0.38 * ndotl * distMask * hlGuard) * reflectance;
    }

    // 2. 3D Cinema Rim Light (back-side Fresnel edge light: camera-relative, world-locked, or auto-tracking sun/moon).
    if (RimEnable > 0.5 && RimIntensity > 0.001)
    {
        float distMask = saturate(1.0 - smoothstep(RimMaxDist * 0.55, max(RimMaxDist, 1.0), lightDist));
        float fresnel = pow(saturate(1.0 - abs(dot(viewNormal, viewDir))), max(RimPower, 1.0));
        float3 rimLightDir;
        if (UseWorldRimDir > 0.5)
        {
            float3 wd = WorldRimDir;
            float3 vd = float3(dot(camera[0].xyz, wd), dot(camera[1].xyz, wd), dot(camera[2].xyz, wd));
            rimLightDir = vd * rsqrt(max(dot(vd, vd), 1e-8));
        }
        else
        {
            float s, c;
            sincos(RimAzimuthRad, s, c);
            rimLightDir = normalize(float3(c, 0.35, s * 0.4));
        }
        float sideMask = saturate(dot(viewNormal, rimLightDir) * 0.65 + 0.45);
        lin += RimColor * (RimIntensity * 0.65 * fresnel * sideMask * distMask) * lerp(reflectance, 1.0, 0.35);
    }

    // 2.2 Multi-Light 3D Virtual Studio Rig (3 independent draggable 3D world-space point lights for GPose/Portraits).
    if (RigLight0ColInt.a > 0.001 || RigLight1ColInt.a > 0.001 || RigLight2ColInt.a > 0.001)
    {
        float3 worldNormal = normalize(NormalTex.SampleLevel(LinearClamp, uv, 0.0).xyz - 0.5 + 1e-6);
        float lumaBase = dot(lin, float3(0.2126, 0.7152, 0.0722));
        float rigGuard = 1.0 / (1.0 + lumaBase * 1.15);

        float4 rigPos[3] = { RigLight0PosRad, RigLight1PosRad, RigLight2PosRad };
        float4 rigCol[3] = { RigLight0ColInt, RigLight1ColInt, RigLight2ColInt };

        [unroll] for (int li = 0; li < 3; ++li)
        {
            if (rigCol[li].a > 0.001)
            {
                float3 toLight = rigPos[li].xyz - worldPos;
                float d = length(toLight);
                float rad = max(rigPos[li].w, 0.5);
                if (d < rad)
                {
                    float3 lDir = toLight / max(d, 1e-4);
                    float atten = saturate(1.0 - d / rad);
                    atten = atten * atten;
                    float ndotl = saturate(dot(worldNormal, lDir) * 0.72 + 0.28);
                    float3 colLin = rigCol[li].rgb * rigCol[li].rgb;
                    lin += colLin * (rigCol[li].a * 0.55 * atten * ndotl * rigGuard) * reflectance;
                }
            }
        }
    }

    // 2.5 Screen-Space Contact Shadows (12-step full-jitter short-range raymarch toward Eorzea Sun/Moon).
    // Full 1.0-step IGN jitter + multi-step hit accumulation eliminates thin-rod/fishing-rod "comb stripe" echoes,
    // while skin exemption keeps character faces completely clean!
    if (ContactShadowInt > 0.001 && dist < 35.0)
    {
        float csMatScale = 1.0;
        if (HasMaterialTex > 0.5)
        {
            DecodedMaterial dmCs = DecodeFf14Material(uv);
            if (dmCs.IsSkin)
                csMatScale = 0.0;
            else if (dmCs.HasValidMatId && !dmCs.IsEnvironment)
                csMatScale = 0.35;
        }
        if (csMatScale > 0.01)
        {
            float3 sunV = float3(dot(camera[0].xyz, SunWorldDir), dot(camera[1].xyz, SunWorldDir), dot(camera[2].xyz, SunWorldDir));
            sunV *= rsqrt(max(dot(sunV, sunV), 1e-8));
            float ndotl = dot(viewNormal, sunV);
            if (ndotl > 0.05)
            {
                float jitter = Ign(float2(tid.xy));
                float rayLen = lerp(0.18, 0.42, saturate(dist / 20.0));
                float occSum = 0.0;
                [unroll] for (int s = 0; s < 12; ++s)
                {
                    // Full [0..1] step jitter eliminates fixed dead zones between consecutive ray steps!
                    float t = ((float)s + 0.15 + 0.85 * jitter) / 12.0;
                    float3 sampleVP = viewPos + sunV * (t * t * rayLen);
                    float2 suv;
                    if (!ProjectViewToUV(sampleVP, suv))
                        break;
                    float sDepth = DepthTex.SampleLevel(LinearClamp, suv, 0.0).x;
                    if (sDepth <= 1e-5)
                        continue;
                    float3 hitVP = ReconstructViewPos(suv, sDepth);
                    // In FF14 right-handed view space, closer = less negative Z, so hitVP.z > sampleVP.z means hit is closer to camera.
                    float blocker = hitVP.z - sampleVP.z;
                    float thickW = smoothstep(0.014, 0.032, blocker) * (1.0 - smoothstep(0.065, 0.125, blocker));
                    if (thickW > 0.001)
                    {
                        float fade = saturate(1.0 - t * 0.72);
                        occSum += thickW * fade;
                    }
                }
                // Require genuine solid contact (2+ overlapping steps) so 2px floating fishing rods/spears never stamp comb echoes!
                float occ = smoothstep(0.45, 1.45, occSum);
                float distFade = saturate(1.0 - smoothstep(22.0, 35.0, dist));
                float shadowFactor = 1.0 - occ * saturate(ContactShadowInt) * csMatScale * distFade * 0.52;
                lin *= shadowFactor;
            }
        }
    }

    // 2.6 r14 Screen-Space Skin Subsurface Scattering (SSSS, driven by FF14's exact t2 ShaderTypeTable HasSss flag).
    // Preserves eyelashes, eyes, hair, Aetheryte crystals & metallic props at 100% sharpness; ONLY diffuses genuine skin!
    if (SsssIntensity > 0.001 && HasMaterialTex > 0.5 && dist < 16.0)
    {
        DecodedMaterial dmCenter = DecodeFf14Material(uv);
        float skinWeight = (dmCenter.IsSkin ? 1.0 : 0.0) * saturate(1.0 - smoothstep(10.0, 16.0, dist));
        if (skinWeight > 0.02)
        {
            float2 sssStep = InvFullRes * clamp((10.0 * SsssRadius) / max(dist, 0.9), 1.5, 10.0);
            static const float2 SssKernel[8] = {
                float2( 1.00,  0.00), float2(-1.00,  0.00), float2( 0.00,  1.00), float2( 0.00, -1.00),
                float2( 0.45,  0.45), float2(-0.45,  0.45), float2( 0.45, -0.45), float2(-0.45, -0.45)
            };
            float3 centerAlb = (HasAlbedoTex > 0.5) ? max(AlbedoTex.SampleLevel(LinearClamp, uv, 0.0).rgb, 0.0) : float3(0.5, 0.5, 0.5);
            float centerLuma = dot(lin, float3(0.2126, 0.7152, 0.0722));
            float3 sssAccum = lin;
            float sssW = 1.0;
            [unroll] for (int k = 0; k < 8; ++k)
            {
                float2 suv = saturate(uv + SssKernel[k] * sssStep);
                float sd = DepthTex.SampleLevel(LinearClamp, suv, 0.0).x;
                if (sd <= 1e-5)
                    continue;
                DecodedMaterial sdm = DecodeFf14Material(suv);
                if (!sdm.IsSkin)
                    continue;
                float3 sVP = ReconstructViewPos(suv, sd);
                float depthDiff = abs(sVP.z - viewPos.z);
                float3 sCol = max(HdrSceneTex.SampleLevel(LinearClamp, suv, 0.0).rgb, 0.0);
                float3 sLin = sCol * sCol;
                float sLuma = dot(sLin, float3(0.2126, 0.7152, 0.0722));
                // Reject painted dark eyeliner / lash shadow / nostrils so asymmetric RGB scattering never bleeds green-gray eye-bags onto cheeks!
                float darkGuard = smoothstep(centerLuma * 0.52, centerLuma * 0.96 + 1e-4, sLuma);
                float albGuard = 1.0;
                if (HasAlbedoTex > 0.5)
                {
                    float3 sAlb = max(AlbedoTex.SampleLevel(LinearClamp, suv, 0.0).rgb, 0.0);
                    albGuard = exp(-dot(sAlb - centerAlb, sAlb - centerAlb) * 18.0);
                }
                float w = exp(-depthDiff * 42.0) * darkGuard * albGuard * (k < 4 ? 0.55 : 0.85);
                sssAccum += sLin * w;
                sssW += w;
            }
            float3 diffused = sssAccum / max(sssW, 1e-4);
            // Subsurface scattering transmits light into shadows; prevent chromatic red-channel depletion on bright skin!
            float3 safeDiffused = max(diffused, lin * 0.96);
            // Natural creamy-peach skin scattering profile (FF14 already runs base SSS; avoid overly red/sunburned cheeks).
            float3 scatterProfile = float3(0.72, 0.44, 0.26) * saturate(SsssIntensity * 0.65) * skinWeight;
            float3 sssResult = lerp(lin, safeDiffused, scatterProfile);

            // Delicate warm-peach translucency along shadow terminators & backlit ears/cheeks/fingers.
            float3 sunV = float3(dot(camera[0].xyz, SunWorldDir), dot(camera[1].xyz, SunWorldDir), dot(camera[2].xyz, SunWorldDir));
            sunV *= rsqrt(max(dot(sunV, sunV), 1e-8));
            float ndotl = dot(viewNormal, sunV);
            float terminator = exp(-pow((ndotl - 0.05) * 3.0, 2.0));
            float backWrap = pow(saturate(dot(-viewDir, sunV)), 3.0) * pow(saturate(1.0 - abs(dot(viewNormal, viewDir))), 1.5);
            float3 albedoTint = (HasAlbedoTex > 0.5)
                ? max(AlbedoTex.SampleLevel(LinearClamp, uv, 0.0).rgb, 0.08)
                : saturate(baseSqrt * 1.1);
            float3 warmScatter = float3(1.0, 0.56, 0.38) * (albedoTint * albedoTint);
            float lum = dot(lin, float3(0.2126, 0.7152, 0.0722));
            sssResult += warmScatter * ((terminator * 0.065 + backWrap * 0.18) * SsssIntensity * skinWeight * (0.25 + 0.75 * saturate(lum * 1.5)));
            lin = max(sssResult, 0.0);
        }
    }

    // 2.8 r14 3D Local Subject / Background Exposure Mask (anchored to character/target 3D torso, backlit portrait lifesaver).
    if (LocalMaskEnable > 0.5)
    {
        float halfF = max(LocalMaskFeather * 0.5, 0.1);
        float innerR = max(LocalMaskRadius - halfF, 0.05);
        float outerR = LocalMaskRadius + halfF;
        float subjectMask = 1.0 - smoothstep(innerR, outerR, lightDist);
        float ev = lerp(clamp(LocalBackgroundEv, -1.5, 1.5), clamp(LocalSubjectEv, -1.5, 1.5), subjectMask);
        if (abs(ev) > 0.001)
            lin *= exp2(ev);
        if (LocalMaskPreview > 0.5)
        {
            float3 previewTint = lerp(float3(0.15, 0.35, 0.90), float3(0.18, 0.92, 0.42), subjectMask);
            lin = lerp(lin, previewTint, 0.32);
        }
    }

    // 2.9 r15 Cinematic Per-Object Motion Blur (uses FF14's BIT-EXACT camera[48..51] + camera[58].xy from ScreenSpaceVelocity!).
    // Spinning camera in place produces ZERO blur; only genuine moving limbs/skirts/weapons trail smoothly!
    if (ObjectMotionBlur > 0.001 && HasVelocityTex > 0.5)
    {
        float2 totalVel = VelocityTex.SampleLevel(LinearClamp, uv, 0.0).xy;
        if (!any(isnan(totalVel)) && !any(isinf(totalVel)) && dot(totalVel, totalVel) < 0.25)
        {
            // Exact ScreenSpaceVelocity.shcd formula: curClip -> prevClip via camera[48..51] + camera[58].xy TAA jitter!
            float4 clipCur = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, max(rawDepth, 1e-5), 1.0);
            float pw = dot(camera[51], clipCur);
            if (abs(pw) > 1e-4)
            {
                float2 pndc = float2(dot(camera[48], clipCur), dot(camera[49], clipCur)) / pw;
                float2 exactCamVel = ((pndc - clipCur.xy) + camera[58].xy) * float2(0.5, -0.5);
                float2 objVel = totalVel - exactCamVel;
                float camSpeed = length(exactCamVel);
                // Dynamic deadzone cancels tiny skinned-mesh vs depth-buffer residuals during rapid camera whip/spin!
                float deadzone = 0.0025 + camSpeed * 0.30;
                float speed = length(objVel);
                if (speed > deadzone)
                {
                    float effSpeed = speed - deadzone;
                    float blurScale = clamp(effSpeed * ObjectMotionBlur * 1.15, 0.0, 0.026) / speed;
                    float2 dir = objVel * blurScale;
                    float jitter = Ign(float2(tid.xy)) - 0.5;
                    float3 blurAccum = lin * 2.0;
                    float blurW = 2.0;
                    [unroll] for (int mb = -5; mb <= 5; ++mb)
                    {
                        if (mb == 0) continue;
                        float fracStep = ((float)mb + jitter) / 5.0;
                        float2 suv = saturate(uv + dir * fracStep);
                        float sd = DepthTex.SampleLevel(LinearClamp, suv, 0.0).x;
                        // Strict depth equality prevents bright character clothes from bleeding outward onto dark backgrounds!
                        float depthOk = 1.0 - smoothstep(0.002, 0.018, abs(sd - rawDepth) / max(rawDepth, 0.0005));
                        float3 sRaw = max(HdrSceneTex.SampleLevel(LinearClamp, suv, 0.0).rgb, 0.0);
                        float w = (1.0 - abs(fracStep) * 0.55) * depthOk;
                        blurAccum += (sRaw * sRaw) * w;
                        blurW += w;
                    }
                    lin = blurAccum / max(blurW, 1e-4);
                }
            }
        }
    }

    // 3. 3D Volumetric Fog: prefer r16 160x90x64 3D Froxel Texture3D when enabled, else classic exponential height fog.
    // Protects forward-rendered transparent/additive VFX (Aetheryte swirls, magic doors, spell glows) & unlit emissives
    // from being dimmed or cut by opaque background depth behind them.
    if (FroxelEnable > 0.5 || (FogEnable > 0.5 && FogDensity > 0.001))
    {
        float fogLuma = dot(lin, float3(0.2126, 0.7152, 0.0722));
        float vfxProtect = smoothstep(0.55, 2.40, fogLuma) * 0.72;
        if (HasMaterialTex > 0.5)
        {
            DecodedMaterial dmFog = DecodeFf14Material(uv);
            if (dmFog.IsUnlit)
                vfxProtect = max(vfxProtect, 0.86);
        }
        if (HasAlbedoTex > 0.5)
        {
            float3 albF = max(AlbedoTex.SampleLevel(LinearClamp, uv, 0.0).rgb, 0.0);
            float albLumF = dot(albF * albF, float3(0.2126, 0.7152, 0.0722));
            float forwardVfx = smoothstep(0.12, 0.58, fogLuma - albLumF * 1.90);
            vfxProtect = max(vfxProtect, forwardVfx * 0.88);
        }

        if (FroxelEnable > 0.5)
        {
            // Exponential slice inverse: log2(dist / 0.5) / log2(240.0), where log2(240.0) = 7.9068906.
            float sliceU = saturate(log2(max(dist, 0.5) * 2.0) * (1.0 / 7.9068906));
            float4 fx = FroxelTex.SampleLevel(LinearClamp, float3(uv, sliceU), 0.0);
            float effTrans = lerp(fx.a, 1.0, vfxProtect);
            float3 effScatter = fx.rgb * (1.0 - vfxProtect * 0.86);
            lin = lin * effTrans + effScatter;
        }
        else if (FogEnable > 0.5 && FogDensity > 0.001)
        {
            float dAfterStart = max(dist - FogStartDist, 0.0);
            float expFog = 1.0 - exp(-dAfterStart * FogDensity * 0.014);
            // Vertical attenuation in view space (more mist near ground/horizon, clearer high up).
            float heightFade = lerp(1.0, saturate(1.0 - max(uv.y < 0.5 ? (0.5 - uv.y) * 1.6 : 0.0, 0.0)), saturate(FogHeightFalloff));
            float fogAmt = min(expFog * heightFade, saturate(FogMaxOpacity)) * (1.0 - vfxProtect * 0.88);
            // Calibrated to FF14's pre-tonemap linear HDR scale; optionally matches live horizon sky color!
            float3 fogLin = FogColor * FogColor * 0.24;
            if (FogAutoSkyMatch > 0.5)
            {
                // Viewport-uniform 6-tap upper-sky probe (independent of uv.x -> zero vertical bands!)
                float3 skyAccum = 0.0;
                float skyW = 0.0;
                static const float2 SkySamples[6] = {
                    float2(0.15, 0.08), float2(0.50, 0.08), float2(0.85, 0.08),
                    float2(0.25, 0.22), float2(0.50, 0.22), float2(0.75, 0.22)
                };
                [unroll] for (int si = 0; si < 6; ++si)
                {
                    float2 suv = SkySamples[si];
                    float sd = DepthTex.SampleLevel(LinearClamp, suv, 0.0).x;
                    if (sd <= 0.00025)
                    {
                        float3 sc = max(HdrSceneTex.SampleLevel(LinearClamp, suv, 0.0).rgb, 0.0);
                        float3 sLin = sc * sc;
                        float sLuma = dot(sLin, float3(0.2126, 0.7152, 0.0722));
                        if (sLuma > 0.60) sLin *= (0.60 / sLuma);
                        skyAccum += sLin;
                        skyW += 1.0;
                    }
                }
                float skyConf = saturate(skyW / 2.5);
                if (skyW > 0.5)
                {
                    float3 liveSkyLin = clamp(skyAccum / skyW, 0.002, 0.48);
                    float skyLuma = dot(liveSkyLin, float3(0.2126, 0.7152, 0.0722));
                    float3 calmSkyLin = lerp(float3(skyLuma, skyLuma, skyLuma), liveSkyLin, 0.55);
                    fogLin = lerp(fogLin * lerp(0.68, 1.0, skyConf), calmSkyLin * 0.75, 0.76 * skyConf);
                }
                else
                    fogLin *= 0.68;
            }
            lin = lerp(lin, fogLin, fogAmt);
        }
    }

    OutScene[tid.xy] = float4(sqrt(max(lin, 0.0)), 1.0);
}
