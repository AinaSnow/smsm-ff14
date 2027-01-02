// SMSM r12 — 3D Virtual Studio Lighting (Soft Fill + Rim Light) & 3D Depth/Height Atmosphere Fog (cs_5_0)
// Operates in true linear HDR using FF14's live Depth (t1), View Normal (t2), and CameraParameter (b0).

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
    float  ElapsedTime;       // r16 smooth clock (seconds) for sliding lens raindrops
    float  LensRainAmount;    // r16 0..1.5 roof-aware sliding raindrops on lens outer edges
    float  FroxelEnable;      // r16 >0.5 when 160x90x64 3D Froxel volumetric fog Texture3D is bound at t7
    float  HasRoofMap;        // r16 >0.5 when FF14 native weather.shpk 3D Roof Map (t8 + b4 + b5) is bound
    float  HasDepthWithWater; // r17 >0.5 when FF14 pre-water depth snapshot (t9) is fresh & seq-paired
    float  SnowAccumulationAmount; // r17 0..1.5 4-pillar hardware-masked thin snow coverage
    float  SnowSparkleIntensity;   // r17 0..1.0 subtle sunlit micro-crystal snow glint
    float  FogAutoSkyMatch;        // r17 >0.5: match basic height fog to live FF14 horizon sky color
    float  RoofUsesPrevCamera;     // r17 >0.5: weather.shpk ran PreDL (prev frame), reproject via prevCam[0..2]
    float  HasStabilizedRoof;      // r17 >0.5: half-res temporally stabilized RoofMap bound at t10
    float  EaveDripAmount;         // r18 0..1.5 3D world-locked eave rain curtains & falling droplets
    float  EaveDripDebug;          // r18 >0.5: draw 3D eave anchor probe lines (Magenta=eaveY, Gold=groundY, Cyan=drop line)
    float  EaveDelta;              // seconds, zero discards previous atlas
    float2 EaveWindXZ;             // r18 world-space wind vector XZ (0..1 magnitude)
    float  EaveStreamRatio;        // r18 0..1 active rainfall curtain ratio (fades before post-rain single drips)
    float  RainHaze;
    float4 RainParams; // x: strength, y: R2 time + 1 (0 = legacy), zw: integrated wind offset
    float  WorldRoofEnable; // r18.5 >0.5 when the self-built 2048x2048 world-anchored occlusion map is bound at t12/t13
    float  WorldRoofEnablePad0;
    float  WorldRoofEnablePad1;
    float  WorldRoofEnablePad2;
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

// r18.5 Self-built world-anchored top-down occlusion map parameters (layout shared with world_roof_compute.hlsl b1).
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

struct Ff14ShaderTypeParam
{
    uint  ShaderModel;   // offset 0  (0=std, 1=aniso/hair, 2=unlit/sky, 3=alt)
    uint  SssProfileId;  // offset 4
    float Param2;        // offset 8
    float HasSss;        // offset 12 (>0 => TRUE FF14 SUBSURFACE / SKIN!)
    float Pad4;          // offset 16
    float Pad5;          // offset 20
    float Pad6;          // offset 24
    float DisableMetal;  // offset 28 (>0 => t4.b is NOT metallic)
    float Param8;        // offset 32
    float Param9;        // offset 36
    float Param10;       // offset 40
    float Param11;       // offset 44
    float HasHairAniso;  // offset 48 (>0 => HAIR / ANISOTROPIC!)
    uint  Rest[19];      // offset 52..127 (total = 128 bytes exact)
};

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
Texture2D<float>  WorldRoofHeightTex : register(t12); // r18.5 self-built world-anchored top-down height (worldY + bias)
Texture2D<uint>   WorldRoofFrameTex  : register(t13); // r18.5 freshness frame stamp (0 = never written, stale > MaxAge)
SamplerState LinearClamp            : register(s0);

struct DecodedMaterial
{
    bool  IsUnlit;
    bool  IsHair;
    bool  IsSkin;
    bool  HasValidMatId; // F08: true only when both MaterialTex and ShaderTypeTable are bound
    bool  IsEnvironment; // FF14 7.x G-Buffer bit 7: bg.shpk & terrain.shpk write MatId >= 128; character.shpk writes MatId 32..63!
    float Roughness;
    float Metallic;
    float Wetness;
    uint  MatId;
};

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
    float d = max(rawDepth, 1e-6);
    float4 clip = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, d, 1.0);
    float w = dot(camera[17], clip);
    return float3(dot(camera[14], clip), dot(camera[15], clip), dot(camera[16], clip)) / (abs(w) > 1e-6 ? w : 1e-6);
}

float3 ReconstructViewNormal(float2 uv)
{
    float3 n = NormalTex.SampleLevel(LinearClamp, uv, 0.0).xyz - 0.5;
    float3 vn = float3(dot(camera[0].xyz, n), dot(camera[1].xyz, n), dot(camera[2].xyz, n));
    return vn * rsqrt(max(dot(vn, vn), 1e-8));
}

float3 ViewToWorldPos(float3 vp)
{
    float4 v4 = float4(vp, 1.0);
    return float3(dot(camera[3], v4), dot(camera[4], v4), dot(camera[5], v4));
}

bool ProjectViewToUV(float3 vp, out float2 uv)
{
    float4 p = float4(vp, 1.0);
    float x = dot(camera[18], p);
    float y = dot(camera[19], p);
    float w = dot(camera[21], p);
    if (w <= 1e-4)
    {
        uv = 0.0;
        return false;
    }
    float2 ndc = float2(x, y) / w;
    uv = float2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
    return all(uv > 0.002) && all(uv < 0.998);
}

float Ign(float2 p)
{
    return frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715))));
}

float Hash21W(float2 p)
{
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

// 32-bit integer PCG hash: zero float32 frac/sin precision striping at large world coordinates!
uint PcgHash3(int3 v)
{
    uint h = (uint)v.x * 747796405u + (uint)v.y * 2891336453u + (uint)v.z * 1181783497u + 277803737u;
    h = ((h >> ((h >> 28u) + 4u)) ^ h) * 277803737u;
    return (h >> 22u) ^ h;
}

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

// Helper: single-tap roof lookup in FF14's native 3D top-down Roof Map (weather.shpk).
// Used by the 9-tap lens raindrop spatial filter so total roof samples remain 9 (NOT 36 — F06).
float SampleFf14RoofOpenSingle(float3 viewPosOffset, out bool valid)
{
    valid = false;
    float4 camV = float4(viewPosOffset, 1.0);
    float4 rc = float4(
        dot(RoofMatrix[0], camV),
        dot(RoofMatrix[1], camV),
        dot(RoofMatrix[2], camV),
        dot(RoofMatrix[3], camV));
    if (abs(rc.w) <= 1e-5)
        return 0.0;

    float3 rCoord = (rc.xyz / rc.w) * float3(0.5, -0.5, 1.0) + float3(0.5, 0.5, 0.0);
    if (!all(rCoord.xy > 0.008) || !all(rCoord.xy < 0.992))
        return 0.0;

    float2 rawR = clamp(RoofMapTex.SampleLevel(LinearClamp, rCoord.xy, 0.0).xy, 1e-4, 0.9999);
    float2 decR = -log2(1.0 / rawR - 1.0) * 0.069315 + 0.5;
    float2 chW = RoofMatParam[3].xy;
    float roofH = (dot(chW, chW) > 1e-4) ? dot(chW, decR) : decR.x;
    valid = true;
    return smoothstep(-0.004, 0.005, roofH - rCoord.z);
}

// Helper: 12-tap gap-free bilinear octagon PCF (exact 1-texel spacing at ±0.5 & ±1.5 texels = 48cm penumbra)
// + world-locked domain warp + thin-beam rejection.
// Completely suppresses 1-to-2 texel camera-rotation rasterization flicker along roof eaves & thin overhead beams!
float SampleFf14RoofOpenPcfWithEdge(float3 viewPosOffset, out bool valid, out float edgeFade)
{
    valid = false;
    edgeFade = 0.0;
    float3 wpWarp = ViewToWorldPos(viewPosOffset);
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

    // F12: True Compare-Before-Interpolate 21-tap discrete RoofMap PCF (exact Oct12 kernel weights).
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
            // Exact inverse-sigmoid decode from FF14 weather_ps_0: 0.5 - log2(1/raw - 1) * 0.069315
            float2 decR = 0.5 - log2(1.0 / rawR - 1.0) * 0.069315;
            float roofH = useWeights ? dot(chW, decR) : decR.x;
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

// Helper: project a 3D world point to FF14 RoofMap UVZ space (honors RoofUsesPrevCamera when PreDL).
bool WorldToRoofCoord(float3 wp, out float3 rCoord)
{
    float4 w4 = float4(wp, 1.0);
    float3 vp = (RoofUsesPrevCamera > 0.5)
        ? float3(dot(prevCam[0], w4), dot(prevCam[1], w4), dot(prevCam[2], w4))
        : float3(dot(camera[0], w4), dot(camera[1], w4), dot(camera[2], w4));
    float4 camV = float4(vp, 1.0);
    float4 rc = float4(
        dot(RoofMatrix[0], camV),
        dot(RoofMatrix[1], camV),
        dot(RoofMatrix[2], camV),
        dot(RoofMatrix[3], camV));
    if (abs(rc.w) <= 1e-5)
    {
        rCoord = 0.0;
        return false;
    }
    rCoord = (rc.xyz / rc.w) * float3(0.5, -0.5, 1.0) + float3(0.5, 0.5, 0.0);
    return all(rCoord.xy > 0.02) && all(rCoord.xy < 0.98);
}

// r18.5: Sample the self-built world-anchored occlusion map.
// Returns 1.0 (open) with valid=0 when disabled or no fresh cell exists (caller keeps native RoofMap).
// Returns 0..1 openness from a 5-tap cross of world-space roof height above pos.y.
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
        // r18.6: narrowed from 0.05..0.30 so the 0.05 m world grid no longer dominates the eave boundary.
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
        float2 r = clamp(RoofMapTex.SampleLevel(LinearClamp, rc.xy, 0).xy, 0.0001, 0.9999);
        float2 decoded = 0.5 - log2(1.0 / r - 1.0) * 0.069315;
        float2 weights = RoofMatParam[3].xy;
        float z = dot(weights, weights) > 1e-4 ? dot(weights, decoded) : decoded.x;
        float edge = 0.5 - max(abs(rc.x - 0.5), abs(rc.y - 0.5));
        nativeOpen = smoothstep(-0.002, 0.008, z - rc.z) * smoothstep(0.02, 0.09, edge);
    }
    float wrValid;
    float wrOpen = WorldRoofOpen(pos, wrValid);
    if (wrValid > 0.5)
    {
        // Conservative fusion: the native map records occluded roofs that depth scatter cannot see,
        // so the fine 0.05 m world map can only tighten (never open up) the native result.
        return min(nativeOpen, wrOpen);
    }
    return nativeOpen;
}

// Two intersecting sets of world planes. Vertical motion advances the particle
// index, not just the highlight. A streak only exists in front of visible depth.
float RainStreaks(float3 eye, float3 ray, float sceneDist)
{
    float streaks = 0;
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
            float speed = 5.7 + 2.1 * Hash21W(float2(planeId, axis + 3));
            float crossPos = axis == 0 ? pos.x : pos.z;
            // Fixed shear keeps tall scenery from jumping when the gust changes.
            float shear = axis == 0 ? 0.185 : 0.053;
            float drift = 0.12 * sin(ElapsedTime * 1.6 + planeId) * lateralWind;
            float2 cellUV = float2((crossPos + shear * pos.y - drift) / 0.29,
                                   (pos.y + speed * ElapsedTime) / 0.91);
            uint h = PcgHash3(int3(int2(floor(cellUV)), (int)planeId * 2 + axis));
            float2 centre = 0.21 + 0.58 * float2(h & 1023u, (h >> 10u) & 1023u) / 1023.0;
            float2 xy = (frac(cellUV) - centre) * float2(0.29, 0.91);
            float halfLength = 0.056 + 0.086 * ((h >> 20u) & 63u) / 63.0;
            float width = clamp(depth * InvFullRes.y * 1.15, 0.004, 0.026);
            float profile = saturate(1.0 - abs(xy.x) / width) * saturate(1.0 - abs(xy.y) / halfLength);
            if (profile > 0.0)
            {
                float fade = smoothstep(3.0, 5.0, depth) * (1.0 - smoothstep(13.0, 17.5, depth));
                float gust = ValueNoise2W(pos.xz * 0.24 - float2(0.32,0.08) * ElapsedTime);
                float population = saturate(0.13 + RainParams.x * (0.25 + 0.70 * gust));
                float gate = saturate((population - (h >> 26u) / 64.0) * 8.0);
                streaks += profile * weight * fade * gate * RainExposure(pos) *
                           smoothstep(0.0, 0.35, sceneDist - depth);
            }
        }
    }
    return min(streaks, 1.4);
}

// R2.2. World-anchored 3D DDA columns (1..20m) + far anisotropic slanting rain curtains (14..29m).
// Fixing rigid grid translation: columns stay locked in world XZ for true depth parallax;
// wind drives per-column differential ballistic tilt, bounded drop drift, and sweeping gust sheets.
float LayeredRain(float3 eye, float3 ray, float distanceM)
{
    if (distanceM <= 0.98)
        return 0.0;
    float t = RainParams.y - 1.0;
    float power = saturate(RainParams.x);
    float2 origin = eye.xz;
    float2 wind = EaveWindXZ * 4.0;
    float sum = 0.0;
    float nearMidLimit = min(distanceM, 20.0);
    float pitch = abs(ray.y);
    [branch] if (pitch < 0.89 && nearMidLimit > 1.0)
    {
        const float cellSize = 0.86;
        int2 stepXZ = int2(ray.x >= 0.0 ? 1 : -1, ray.z >= 0.0 ? 1 : -1);
        int2 cell = int2(floor((origin + ray.xz) / cellSize));
        float2 invAbs = rcp(max(abs(ray.xz), 1e-6));
        float2 stride = cellSize * invAbs;
        float2 boundary = (float2(cell) + saturate(float2(stepXZ))) * cellSize;
        float2 next = (boundary - origin) * stepXZ * invAbs;
        float invFlat = rcp(max(0.2, dot(ray.xz, ray.xz)));
        float weight = 1.0 - smoothstep(0.64, 0.89, pitch);
        float entry = 1.0;
        // 28 world-locked cells cover 1..20m cleanly (~39% fewer raymarch steps; far field uses anisotropic sheets).
        [loop] for (int k = 0; k < 28 && entry < nearMidLimit; ++k)
        {
            int2 column = cell;
            bool xFirst = next.x < next.y;
            entry = min(next.x, next.y);
            if (xFirst) { cell.x += stepXZ.x; next.x += stride.x; }
            else        { cell.y += stepXZ.y; next.y += stride.y; }

            uint seed = PcgHash3(int3(column, 7301));
            float speed = 5.6 + 3.8 * (seed & 1023u) / 1023.0;
            float rowSize = 0.54 + 0.16 * ((seed >> 10u) & 63u) / 63.0;
            float travel = t * speed + rowSize * ((seed >> 16u) & 63u) / 63.0;
            // Lighter, slower drops respond more strongly to wind gusts than fast heavy drops -> natural angle spread!
            float turb = lerp(1.26, 0.76, saturate((speed - 5.6) / 3.8));
            float2 dropWind = wind * turb;

            float2 centre = (float2(column) + 0.5) * cellSize - origin;
            centre += 0.50 * (float2((seed >> 22u) & 31u, seed >> 27u) / 31.0 - 0.5);
            float d0 = dot(centre, ray.xz) * invFlat;
            float2 lateral = centre - ray.xz * d0;
            if (dot(lateral, lateral) > 0.0225) continue;

            float rowCoord = (eye.y + d0 * ray.y + travel) / rowSize;
            int row = (int)floor(rowCoord);
            uint h = PcgHash3(int3(column, row));
            float2 jitter = lerp(0.095, 0.044, smoothstep(0.45, 0.88, pitch)) *
                            (float2(h & 1023u, (h >> 10u) & 1023u) / 1023.0 - 0.5);
            // Bounded ballistic drift within the row's fall slice so columns never slide as one rigid sheet.
            float rowPhase = frac(rowCoord) - 0.5;
            float2 drift = clamp(dropWind * (rowPhase * (rowSize / speed)), -0.11, 0.11);
            float2 rel = centre + jitter + drift;
            float d = dot(rel, ray.xz) * invFlat;
            if (d < 1.0 || d >= nearMidLimit) continue;

            // Near-field (1..4.2m) optical shutter defocus: wider, softer translucent drops right outside the eave.
            float nearDefocus = lerp(1.75, 1.0, smoothstep(1.15, 4.2, d));
            float width = clamp(d * InvFullRes.y * 0.92 * nearDefocus, 0.0024, 0.028);
            float2 miss = rel - ray.xz * d;
            if (dot(miss, miss) > (width + 0.024) * (width + 0.024)) continue;

            float dropY = (row + 0.5) * rowSize - travel + jitter.x * 0.60;
            float dy = eye.y + d * ray.y - dropY;
            float size = ((h >> 20u) & 63u) / 63.0;
            float halfLen = speed * (0.0046 + 0.0056 * size);
            if (abs(dy) > halfLen * 1.65) continue;

            float along = dot(dropWind, ray.xz) * invFlat;
            float y = dy * speed / max(2.5, speed + along * ray.y);
            float2 crossDist = miss - (dropWind - ray.xz * along) * (y / speed);
            float radial = dot(crossDist, crossDist) / (width * width);
            if (radial >= 1.0 || abs(y) >= halfLen) continue;

            float3 pos = float3(eye.x + rel.x, dropY, eye.z + rel.y);
            // Wind-transported macro rain-gust sheets sweep across the courtyard without moving the column grid!
            float2 gustXZ = pos.xz - RainParams.zw * 1.15 - float2(0.12, 0.04) * t;
            float band = ValueNoise2W(gustXZ * 0.16) * 0.68 + ValueNoise2W(gustXZ * 0.37 + 11.3) * 0.32;
            float keep = saturate((power * (0.52 + 0.72 * band) - (h >> 26u) / 64.0) * 8.5);
            if (keep <= 0.001) continue;

            float fade = smoothstep(1.0, 2.5, d) * (1.0 - smoothstep(14.0, 20.0, d));
            float u = y / halfLen;
            // Glassy water-streak profile: soft translucent core + bright lower meniscus tip.
            float core = (1.0 - radial);
            float meniscus = 0.72 + 0.28 * smoothstep(-0.2, 0.85, -u);
            float bead = core * (1.0 - u * u) * meniscus / nearDefocus;
            float energy = lerp(0.88, 0.28, smoothstep(2.8, 19.0, d)) * (0.40 + 0.78 * size);
            sum += weight * bead * energy * fade * keep * smoothstep(0.0, 0.24, distanceM - d) * RainExposure(pos);
        }
    }
    // Far-field (13.5..29m): sub-pixel drops coalesce into wind-slanted anisotropic rain sheets (zero 1px Moiré shimmer).
    [branch] if (pitch < 0.86 && distanceM > 13.8)
    {
        float farWeight = (1.0 - smoothstep(0.62, 0.86, pitch)) * power;
        static const float SheetDepths[2] = { 16.2, 23.4 };
        [unroll] for (int s = 0; s < 2; ++s)
        {
            float sd = SheetDepths[s];
            if (distanceM <= sd + 0.35) continue;
            float3 sPos = eye + ray * sd;
            float sOpen = RainExposure(sPos);
            if (sOpen <= 0.005) continue;

            float fallRate = (s == 0) ? 7.4 : 8.3;
            float2 advXZ = sPos.xz + wind * (sPos.y / fallRate) - RainParams.zw * (0.95 + 0.20 * s);
            float gustSheet = ValueNoise2W(advXZ * 0.12 - float2(0.15, 0.05) * t);
            float fiberA = ValueNoise2W(float2(dot(advXZ, float2(0.82, 0.57)) * 3.4, (sPos.y + t * fallRate) * 0.42));
            float fiberB = ValueNoise2W(float2(dot(advXZ, float2(-0.53, 0.85)) * 4.6 + 19.7, (sPos.y + t * (fallRate * 1.12)) * 0.52));
            float fibers = smoothstep(0.46, 0.88, fiberA * 0.55 + fiberB * 0.45);
            float sheetMask = smoothstep(13.5, 17.5, distanceM) * smoothstep(0.25, 0.85, gustSheet) * (s == 0 ? 0.16 : 0.12);
            sum += farWeight * sOpen * fibers * sheetMask * smoothstep(0.0, 1.2, distanceM - sd);
        }
    }
    // Advect horizontal slices with gravity at steep look-up / look-down angles; world-anchored XZ + per-layer wind shift.
    [branch] if (pitch > 0.63)
    {
        float up = ray.y > 0.0 ? 1.0 : -1.0;
        float limit = min(distanceM, 27.0);
        float phase = eye.y + t * 7.6;
        float firstY = floor((phase * up + pitch) / 3.8) + 1.0;
        float2 screenVelocity = wind + ray.xz * (7.6 / ray.y);
        float speed2D = length(screenVelocity);
        float2 along = speed2D > 0.001 ? screenVelocity / max(0.001, speed2D) : float2(0.0, 1.0);
        float pitchWeight = 0.28 * smoothstep(0.64, 0.89, pitch);
        [loop] for (int k = 0; k < 7; ++k)
        {
            float layer = (firstY + k) * up;
            float depth = (layer * 3.8 - phase) / ray.y;
            if (depth < 1.0 || depth >= limit) continue;
            float3 hitW = eye + depth * ray;
            float2 uv = (hitW.xz + wind * (depth / 12.0)) / 0.31;
            uint seed = PcgHash3(int3(int2(floor(uv)), (int)layer + 4931));
            float2 centre = 0.25 + 0.5 * float2(seed & 1023u, (seed >> 10u) & 1023u) / 1023.0;
            float2 rel = (frac(uv) - centre) * 0.31;
            float radius = clamp(depth * InvFullRes.y * 1.22, 0.004, 0.027);
            float2 q = float2(dot(rel, along) / min(0.076, radius + 0.009 * speed2D),
                              dot(rel, float2(-along.y, along.x)) / radius);
            float drop = saturate(1.0 - dot(q, q)) * saturate((power - (seed >> 24u) / 256.0) * 8.0);
            [branch] if (drop > 0.0)
            {
                float fade = smoothstep(1.0, 2.6, depth) * (1.0 - smoothstep(12.0, 27.0, depth));
                sum += pitchWeight * drop * fade * smoothstep(0.0, 0.24, distanceM - depth) * RainExposure(hitW);
            }
        }
    }
    return min(1.25, sum);
}

// World-locked O(1) transient raindrop impact crowns & micro-splash mist on exposed outdoor ground/stone.
float GroundRainSplashes(float3 worldPos, float distanceM, float surfaceUpY, float power, float t)
{
    if (power <= 0.02 || surfaceUpY <= 0.72 || distanceM <= 1.05 || distanceM >= 15.5)
        return 0.0;
    float slopeFade = smoothstep(0.72, 0.93, surfaceUpY);
    float distFade = smoothstep(1.05, 1.9, distanceM) * (1.0 - smoothstep(10.5, 15.5, distanceM));
    float openSky = RainExposure(worldPos + float3(0.0, 0.08, 0.0));
    if (openSky <= 0.02)
        return 0.0;

    float splash = 0.0;
    [unroll] for (int layer = 0; layer < 2; ++layer)
    {
        float cellScale = (layer == 0) ? 4.8 : 7.6; // ~21cm and ~13cm world cells
        float2 p = worldPos.xz * cellScale + float2(layer * 19.1, layer * 37.3);
        int2 cell = int2(floor(p));
        uint h = PcgHash3(int3(cell, 9137 + layer * 131));
        float gate = saturate((power * 0.88 - (h & 255u) / 255.0) * 6.0);
        if (gate <= 0.001) continue;

        float2 center = 0.22 + 0.56 * float2((h >> 8u) & 255u, (h >> 16u) & 255u) / 255.0;
        float rate = 1.65 + 0.85 * ((h >> 24u) & 63u) / 63.0;
        float phase = frac(t * rate + ((h >> 5u) & 1023u) / 1023.0);
        // Quick 14% impact burst lifetime (~65 ms) for crisp crown pop + fast mist dissipation.
        if (phase > 0.16) continue;
        float life = phase / 0.16;
        float2 d = (frac(p) - center) / cellScale;
        float r = length(d);
        float crownR = lerp(0.008, 0.036, sqrt(life));
        float ring = exp(-pow((r - crownR) * 145.0, 2.0)) * (1.0 - life);
        float mist = exp(-r * r * 1900.0) * (1.0 - life) * smoothstep(0.0, 0.25, life) * 0.55;
        splash += (ring + mist) * gate * (layer == 0 ? 1.0 : 0.72);
    }
    return min(0.85, splash) * slopeFade * distFade * openSky;
}

// Sample live upper-sky ambient + wide local scene bounce (e.g. warm porch lanterns) to transilluminate raindrops.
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
    // Storm-sky ambient fallback when camera looks down and no sky pixels are visible in viewport.
    float3 skyAmbient = (skyW > 0.5)
        ? clamp(skyAcc / skyW, float3(0.022, 0.028, 0.038), float3(0.32, 0.36, 0.42))
        : float3(0.034, 0.044, 0.058);

    // Wide neighborhood bounce picks up warm corridor lanterns / lit windows without copying fine dark wall bricks!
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

    // Translucent water droplet irradiance: lit from open sky above + nearby warm lantern glow,
    // naturally compressing additive glare against already-bright sky/highlights so it never looks like chalk lines!
    float3 transLight = skyAmbient * 0.52 + envAcc * 0.46 + float3(0.75, 0.87, 1.0) * 0.014;
    float contrastGuard = rcp(1.0 + luma * 2.65);
    return transLight * (0.76 + 0.24 * power) * contrastGuard;
}

float3 ApplyRainHaze(float3 scene, float2 uv, float3 direction, float distanceM, float surfaceUpY, bool allowGroundSplash)
{
    if (HasRoofMap < 0.5 || distanceM <= 1.0 || EaveDripDebug > 0.5) return scene;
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
        float gust = ValueNoise2W(field * 0.135 - float2(0.115, 0.027) * ElapsedTime);
        float density = RainHaze * (0.32 + 0.89 * gust) * (1.0 - 0.72 * abs(direction.y));
        if (FroxelEnable > 0.5 || FogEnable > 0.5) density *= 0.68;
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
            ? GroundRainSplashes(eye + direction * distanceM, distanceM, surfaceUpY, saturate(RainParams.x), t)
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
            ? GroundRainSplashes(eye + direction * distanceM, distanceM, surfaceUpY, saturate(RainParams.x), ElapsedTime)
            : 0.0;
        if (streaks + splash > 1e-4)
        {
            float3 dropLight = ComputeRainDropLight(scene, uv, luma, saturate(RainParams.x));
            scene += dropLight * (streaks + splash * 0.75);
        }
    }
    return scene;
}

// Helper: discrete texel RoofMap height decode (no linear interpolation across roof cliffs!).
float LoadRoofZ(int2 tc, int2 maxTex, float2 chW, bool useWeights)
{
    int2 q = clamp(tc, int2(0, 0), maxTex);
    float2 rawR = clamp(RoofMapTex.Load(int3(q, 0)).xy, 1e-4, 0.9999);
    float2 decR = 0.5 - log2(1.0 / rawR - 1.0) * 0.069315;
    return useWeights ? dot(chW, decR) : decR.x;
}

// Third-person orbit: measure from the camera, including its offset from the player.
static const float EAVE_RANGE = 32.0;
// r18.6: 0.18 m world anchor cells (was 0.42 m) for the 2048 float roof map (~0.027 m texels).
// Keep in sync with EaveAnchorPlan in RoofRedirectPlan.cs.
static const float EAVE_CELL = 0.18;

// Ring-buffered world cells, not screen pixels. +/-192 cells x 0.18 m = +/-34.56 m covers the 32 m ray.
static const int EAVE_SIDE = 384;
// Per-cell emitter probability scale keeping the world-space drip/stream density of the old 0.42 m grid.
static const float EAVE_DENSITY = 0.18 / 0.42;
Texture2D<float4> EaveAtlas : register(t11);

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

bool SampleRoofWorldY(float3 rc, float camY, float invDzPerMeter, float2 roofSize, int2 maxTex, float2 chW, bool useWeights, out float worldY)
{
    if (!all(rc.xy > 0.015) || !all(rc.xy < 0.985))
    {
        worldY = camY;
        return false;
    }
    int2 tc = clamp(int2(rc.xy * roofSize), int2(0, 0), maxTex);
    worldY = camY + (LoadRoofZ(tc, maxTex, chW, useWeights) - rc.z) * invDzPerMeter;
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
    bool useWeights = (dot(chW, chW) > 1e-4);

    // Derive the local orthographic world basis for this paired camera.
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

    // r18.6 texel-aware world distances for the 2048 float roof map (floors sized for the 0.18 m anchor cell):
    // stepEdge >= cell so the lip bracket [0, stepEdge] contains any lip inside the cell;
    // stepMid / sqrt(2) >= cell so the 8-direction cliff probe has no axis-aligned dead zone.
    // Mirrors EaveAnchorPlan.Steps in RoofRedirectPlan.cs.
    float stepEdge = max(0.20, texelM * 1.50);
    float stepMid  = max(0.27, texelM * 2.30);
    float stepDeep = stepMid + max(0.36, texelM * 1.15);
    float stepOut1 = max(0.13, texelM * 1.25);
    float stepOut2 = max(0.28, texelM * 2.45);

    float3 rc0;
    if (!WorldToRoofCoord(float3(dripXZ.x, camW.y, dripXZ.y), rc0)) return false;
    float hC;
    if (!SampleRoofWorldY(rc0, camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, hC)) return false;

    // 1. 8-direction cliff probe at stepMid (~0.58m -> diagonal reach 0.41m > cell width -> zero gap on axis-aligned eaves!).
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
        if (SampleRoofWorldY(rc0 + basisX * off.x + basisZ * off.y, camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, h))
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

        float hEdge, hIn2, hIn3, hOut1, hOut2;
        if (SampleRoofWorldY(rc0 + dN * stepEdge, camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, hEdge) &&
            SampleRoofWorldY(rc0 + dN * stepMid,  camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, hIn2) &&
            SampleRoofWorldY(rc0 + dN * stepDeep, camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, hIn3) &&
            SampleRoofWorldY(rc0 - dN * stepOut1, camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, hOut1) &&
            SampleRoofWorldY(rc0 - dN * stepOut2, camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, hOut2))
        {
            // 2. Extrapolate roof plane all the way to the outer eave lip & step down to underside fascia (fixes drops starting up on rafters/tiles!).
            float slopeIn = hIn3 - hIn2;
            float slopePerM = clamp(slopeIn / max(stepDeep - stepMid, 0.15), 0.0, 1.35);
            // Bracket the last height discontinuity instead of assuming a fixed 8 cm lip.
            // r18.6: 4 iterations over [0, stepEdge] -> 0.0125 m lip precision (about half a 2048 texel).
            float lo = 0, hi = stepEdge;
            [unroll] for (int j = 0; j < 4; ++j)
            {
                float mid = (lo + hi) * 0.5;
                float hm;
                if (!SampleRoofWorldY(rc0 + dN * mid, camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, hm))
                    return false;
                if (hm > hC + 1.35) hi = mid;
                else lo = mid;
            }
            float lipDist = max(stepMid - (lo + hi) * 0.5, 0.05);
            float roofLipTop = hIn2 - slopePerM * lipDist;
            float eaveY = clamp(roofLipTop - 0.12, min(hEdge, roofLipTop) - 0.18, hIn2 - 0.06);

            bool roofPlanarOk = (slopeIn >= -0.32 && slopeIn <= 0.72) &&
                                (hEdge <= roofLipTop + 0.55 && hEdge >= roofLipTop - 1.25);

            // 3. Un-bled exterior ground floor detection (snaps Gold dots cleanly onto true floor; rejects stepped roof tiles!).
            bool groundOk = false;
            float groundY = hC;
            if (hOut1 < eaveY - 1.40 && hOut2 < eaveY - 1.25)
            {
                if (abs(hOut1 - hOut2) < 0.38 && hC > hOut1 && (hC - hOut1) < 1.35)
                {
                    groundY = min(hOut1, hOut2);
                    groundOk = true;
                }
                else if (abs(hOut1 - hC) < 0.65 && abs(hOut2 - hOut1) < 0.65)
                {
                    groundY = min(hC, hOut1);
                    groundOk = true;
                }
            }

            float cliff = eaveY - groundY;
            bool cliffOk = roofPlanarOk && groundOk &&
                           (cliff > 1.65 && cliff < 22.0) &&
                           (hC < eaveY - 1.10) &&
                           (hEdge > groundY + 1.15) &&
                           (hIn2 > groundY + 1.65) &&
                           (hIn3 > groundY + 1.55);

            if (cliffOk)
            {
                // 4. Strict straight-eave 1.65m tangent + deep-roof solidity filter (kills wide pine trees & rock overhangs; keeps real roofs & corners!).
                bool tangentOk = false;
                [unroll] for (int side = 0; side < 2; ++side)
                {
                    float s = (side == 0) ? 1.0 : -1.0;
                    float hr1, hr2, hr3, hr2Deep, hg1, hg2, hg3;
                    if (SampleRoofWorldY(rc0 + dN * stepMid  + dT * (s * 0.55), camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, hr1) &&
                        SampleRoofWorldY(rc0 + dN * stepMid  + dT * (s * 1.10), camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, hr2) &&
                        SampleRoofWorldY(rc0 + dN * stepMid  + dT * (s * 1.65), camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, hr3) &&
                        SampleRoofWorldY(rc0 + dN * stepDeep + dT * (s * 1.10), camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, hr2Deep) &&
                        SampleRoofWorldY(rc0 - dN * stepOut1 + dT * (s * 0.55), camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, hg1) &&
                        SampleRoofWorldY(rc0 - dN * stepOut1 + dT * (s * 1.10), camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, hg2) &&
                        SampleRoofWorldY(rc0 - dN * stepOut1 + dT * (s * 1.65), camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, hg3))
                    {
                        float deepSlopeT = hr2Deep - hr2;
                        // Fit a line anchored at hIn2 in 0.55 m units. Keep deep and exterior checks.
                        float3 rise = float3(hr1, hr2, hr3) - hIn2;
                        float3 steps = float3(1, 2, 3);
                        float grade = dot(rise, steps) / 14.0;
                        // r18.6: float roof map has no 8-bit height noise, so the residual floor drops 0.15 -> 0.08 m.
                        float tolerance = clamp(0.06 + texelM * 0.50, 0.08, 0.22);
                        if (abs(grade) < 0.415 && all(abs(rise - grade * steps) < tolerance) &&
                            abs(deepSlopeT - slopeIn) < 0.36 &&
                            deepSlopeT >= -0.28 && deepSlopeT <= 0.72 &&
                            (hr1 - hg1) > 1.50 &&
                            (hr2 - hg2) > 1.45 &&
                            (hr3 - hg3) > 1.35 &&
                            abs(hg1 - groundY) < 0.65 &&
                            abs(hg2 - groundY) < 0.85)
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

    // 5. Tight sub-texel fallback ONLY for already-confirmed anchors (prevents camera-rotation flicker without multi-row bloat!).
    if (old.z > 0 && hC < old.x - 1.10)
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
            if (SampleRoofWorldY(rc0 + dA, camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, hp) &&
                SampleRoofWorldY(rc0 - dA, camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, hn))
            {
                float sgn = (hp >= hn) ? 1.0 : -1.0;
                float hHi = max(hp, hn);
                float hLo = min(hp, hn);
                float hHi2, hLo2;
                if (SampleRoofWorldY(rc0 + dA * (sgn * 1.85), camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, hHi2) &&
                    SampleRoofWorldY(rc0 - dA * (sgn * 1.85), camW.y, invDzPerMeter, roofSize, maxTex, chW, useWeights, hLo2))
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

// Second entry point, compiled as eave_anchors.bin. Each cell has a single writer.
// xy = fixed source and landing heights, z = negative acquisition time / positive
// remaining confidence, w = world tile. Do not average two unrelated roof levels.
[numthreads(8,8,1)]
void UpdateEaveAnchors(uint3 tid : SV_DispatchThreadID)
{
    float3 camW = float3(camera[3].w, camera[4].w, camera[5].w);
    int2 cell = int2(floor(camW.xz / EAVE_CELL)) + int2(tid.xy) - EAVE_SIDE / 2;
    int2 slot = EaveSlot(cell);
    float tile = EaveTile(cell);
    float4 old = EaveAtlas.Load(int3(slot, 0));
    if (EaveDelta <= 0 || old.w != tile) old = 0;
    float2 heights;
    bool found = ProbeEave(camW, EavePoint(cell, PcgHash3(int3(cell.x,73,cell.y))), old, heights);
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
    OutScene[slot] = result;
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
    float windLatSpeed = debugOn ? 0.0 : dot(EaveWindXZ, latAxisXZ);
    // Fixed broad phase includes wind and the splash footprint.
    float maxWindReach = debugOn ? 0.0 : min(0.18, abs(windLatSpeed) * (0.22 * 22.0 / 5.4)) + 0.065;
    float streamDrive = saturate(EaveStreamRatio);

    float3 camW = float3(camera[3].w, camera[4].w, camera[5].w);
    float maxDist = min(sceneDist, EAVE_RANGE);
    if (maxDist <= 0.45)
        return curLin;

    // World-locked 2D grid (0.18m spacing -> hangs steadily in world space while camera orbits!).
    static const float CELL = EAVE_CELL;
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

    // One visit per crossed X or Z boundary plus the initial cell.
    float2 spans = abs(dirXZ) * (maxDist / CELL);
    int visitLimit = 1 + (int)ceil(spans.x) + (int)ceil(spans.y);
    [loop] for (int step = 0; step < visitLimit; ++step)
    {
        uint h0 = PcgHash3(int3(cell.x, 73, cell.y));
        float r0 = (h0 & 1023u) / 1023.0;
        float r1 = ((h0 >> 10u) & 1023u) / 1023.0;
        float r2 = ((h0 >> 20u) & 1023u) * (1.0 / 1023.0);
        float2 dripXZ = EavePoint(cell, h0);
        float2 toP = dripXZ - camW.xz;
        float horizT = dot(toP, d);
        float t3D = horizT / horizLen;

        if (t3D > 0.42 && t3D < maxDist)
        {
            float signedLat = dot(toP, latAxisXZ);
            float lat = abs(signedLat);
            // Screen-space aware anti-aliased hit radius (+ wind sway envelope when rendering real droplets)
            float pxWorld = t3D * InvFullRes.y * 1.35;
            float hitRad = max(0.024, pxWorld * 2.2) + maxWindReach;

            if (lat < hitRad)
            {
                float4 anchor = EaveAtlas.Load(int3(EaveSlot(cell), 0));
                if (anchor.z > 0 && anchor.w == EaveTile(cell))
                {
                    float hitY = camW.y + rayDirW.y * t3D;
                    float eaveY = anchor.x;
                    float groundY = anchor.y;
                    if (hitY <= eaveY + (debugOn ? 0.06 : 0.005) && hitY >= groundY - 0.06)
                    {
                        float distFade = smoothstep(0.0, 0.30, anchor.z) * (1.0 - smoothstep(debugOn ? 29.0 : 22.0, EAVE_RANGE, t3D)) * smoothstep(0.45, 0.95, t3D);
                        bool contributed = false;
                        if (debugOn)
                        {
                            float lineW = max(0.008, pxWorld * 1.1);
                            float lineM = smoothstep(lineW, lineW * 0.25, lat);
                            float topDot = smoothstep(0.14, 0.0, abs(hitY - eaveY)) * smoothstep(lineW * 2.2, 0.0, lat);
                            float botDot = smoothstep(0.14, 0.0, abs(hitY - groundY)) * smoothstep(lineW * 2.2, 0.0, lat);
                            float3 dbgCol = float3(0.08, 0.72, 0.92);
                            if (topDot > 0.2) dbgCol = float3(1.0, 0.12, 0.85);
                            else if (botDot > 0.2) dbgCol = float3(1.0, 0.82, 0.12);
                            float alpha = max(lineM * 0.55, max(topDot, botDot)) * distFade;
                            contributed = alpha > 0.0;
                            outLin = lerp(outLin, dbgCol, saturate(alpha));
                        }
                        else
                        {
                            float dropSpan = clamp(eaveY - groundY, 0.40, 22.0);
                            float belowEave = max(eaveY - hitY, 0.0);
                            float aboveGround = max(hitY - groundY, 0.0);
                            float topSoft = smoothstep(-0.004, 0.012, belowEave);
                            float botSoft = smoothstep(0.0, 0.07, aboveGround);
                            // Keep the moving centre inside its DDA cell even for an axial ray.
                            float2 margin = CELL * (0.5 - abs((float2(r0,r1) - 0.5) * 0.64));
                            float reach = clamp(min(margin.x, margin.y) - max(0.026, 1.7 * pxWorld), 0.0, 0.18);

                            // Cinematic gravity (5.4 m/s^2) lets the eye enjoy plump glistening drops drifting down!
                            // Parabolic wind deflection: 0 at eave lip (anchor stays 100% pinned!), bends smoothly lower down!
                            static const float GRAV = 5.4;
                            float tFallTotal = sqrt(2.0 * (dropSpan - 0.03) / GRAV);
                            float tFallAtY = sqrt(max(2.0 * max(belowEave - 0.03, 0.0) / GRAV, 0.0));
                            float windShift = clamp(windLatSpeed * 0.11 * tFallAtY * tFallAtY, -reach, reach);
                            float windShiftGround = clamp(windLatSpeed * 0.11 * tFallTotal * tFallTotal, -reach, reach);

                            // Organic spatial clustering breaks up uniform grid "jail bars" into natural roof runoff spots!
                            float runoffCluster = ValueNoise2W(dripXZ * 0.42 + float2(7.3, 13.7));
                            // Stable emitter roles. Stream sites revert to droplets as runoff subsides.
                            // r18.6: thresholds scale with cell area so the 0.18 m grid keeps the same world-space density.
                            bool isStream = (runoffCluster > 0.60 && r2 < 0.18 * EAVE_DENSITY) || r2 < 0.022 * EAVE_DENSITY;
                            float flow = isStream ? smoothstep(0.27 + 0.48 * r0, 0.60 + 0.36 * r0, streamDrive) : 0.0;

                            uint h1 = PcgHash3(int3(cell.x * 3 + 11, 137, cell.y * 5 + 7));
                            float rEmit = (h1 & 1023u) * (1.0 / 1023.0);
                            float phase = ((h1 >> 10u) & 1023u) * (1.0 / 1023.0);
                            float dropScale = lerp(1.03, 1.48, r1);
                            // Time slots never depend on the current rain intensity: no rephasing in flight.
                            float emitInterval = lerp(0.62, 1.48, rEmit);
                            float beadLight = (1.0 + 0.18 * flow) * sqrt(amt) * smoothstep(0.0, 0.06, amt);
                            float tCling = 0.28 + 0.16 * r1;


                            // A short liquid neck trails the same release as the falling bead.
                            if (flow > 0.0)
                            {
                                float flutter = sin(ElapsedTime * 2.2 + hitY * 1.65 + r0 * 19.0) * 0.006 * saturate(belowEave / dropSpan);
                                float streamOffset = signedLat - windShift - flutter;
                                float streamLat = abs(streamOffset);
                                // Soft silky ribbon width (not a rigid 1px gray wire!) with subtle Rayleigh-Plateau thickness pulsing
                                float pulse = 0.5 + 0.5 * sin(hitY * 5.2 + ElapsedTime * (9.0 + 3.5 * r1) + r0 * 23.0);
                                float fineRipple = 0.5 + 0.5 * sin(hitY * 13.5 + ElapsedTime * (15.0 + 4.0 * r0) + r1 * 17.0);
                                float ribbonRad = max((0.0095 + 0.0055 * r1) * lerp(0.48, 1.35, pulse), pxWorld * 0.92);
                                float coreProfile = smoothstep(ribbonRad, 0.0, streamLat);
                                // Retarded time at this height, measured from the bead release.
                                float parcelAge = frac((ElapsedTime - tCling - tFallAtY) / emitInterval + phase) * emitInterval;
                                float pulseLength = lerp(0.10, 0.27, flow);
                                float neckPulse = smoothstep(0.0, 0.018, parcelAge) *
                                                  (1.0 - smoothstep(0.5 * pulseLength, pulseLength, parcelAge));
                                float continuity = neckPulse * (1.0 - smoothstep(0.22, 0.78 + 0.58 * r1, belowEave));
                                float streamMask = pow(coreProfile, 1.45) * topSoft * botSoft * continuity;
                                if (streamMask > 0.005)
                                {
                                    contributed = true;
                                    float sideNorm = clamp(streamOffset / max(ribbonRad, 1e-4), -1.0, 1.0);
                                    float2 refrUv = saturate(uv + float2(sideNorm * 0.0032, 0.0008));
                                    float3 bgS = max(HdrSceneTex.SampleLevel(LinearClamp, refrUv, 0.0).rgb, 0.0);
                                    float3 bgLin = bgS * bgS;
                                    float bgLum = dot(bgLin, float3(0.2126, 0.7152, 0.0722));
                                    // Glassy refraction: slightly cool-dark outer edge, bright shimmering inner specular filament
                                    float glassRim = lerp(0.86, 1.10, smoothstep(0.85, 0.18, abs(sideNorm)));
                                    float specThread = pow(smoothstep(0.65, 0.0, abs(sideNorm - 0.15)), 2.0) * (0.45 + 0.55 * pulse * fineRipple);
                                    float3 streamCol = bgLin * glassRim + float3(0.76, 0.88, 1.0) * ((0.022 + bgLum * 0.36) * (0.55 + 0.45 * pulse) + specThread * (0.045 + bgLum * 0.42));
                                    float alpha = saturate(streamMask * 0.48 * amt * flow * distFade);
                                    outLin = lerp(outLin, streamCol, alpha);
                                }

                            }

                            // Role B (~54% organic anchors): Plump glossy crystal teardrops (like Minecraft rain mod!) + clinging bead + splash!
                            if (isStream || (r2 > 0.20 * EAVE_DENSITY && r2 < 0.74 * EAVE_DENSITY))
                            {
                                // Sub-phase 1: Plump crystal droplet swelling & hanging right under the eave lip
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
                                        float2 dp = float2((signedLat * taper) / radX, dy / radY);
                                        float dLen = length(dp);
                                        float neckWidth = max(pxWorld * 0.65, radX * lerp(0.63, 0.09, stretch));
                                        float neck = (1.0 - smoothstep(0.0, neckWidth, lat)) *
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

                                // Sub-phase 2: Plump glossy falling teardrops (aspect ~2.2:1..3.2:1, zero white sewing-needle look!)
                                float kFall = round((ElapsedTime - tFallAtY - tCling) / emitInterval + phase);
                                float fallAge = ElapsedTime - (kFall - phase) * emitInterval - tCling;
                                if (fallAge >= 0.0 && fallAge <= tFallTotal + 0.03)
                                {
                                    float dropY = eaveY - 0.03 - 0.5 * GRAV * fallAge * fallAge;
                                    if (dropY >= groundY - 0.02 && dropY <= eaveY)
                                    {
                                        float speed = GRAV * fallAge;
                                        float dropWind = clamp(windLatSpeed * 0.11 * fallAge * fallAge, -reach, reach);
                                        float dy = hitY - dropY;
                                        float radX = max(0.0102 * dropScale, pxWorld * 1.28);
                                        float radY = max((0.020 + speed * 0.0040) * dropScale, pxWorld * 2.35);
                                        float taper = 1.0 + smoothstep(-0.25, 1.0, dy / max(radY, 0.01)) * 0.95;
                                        float2 dp = float2(((signedLat - dropWind) * taper) / radX, dy / radY);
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

                                // Sub-phase 3: Lively landing splash crown + subtle bounce mist right at groundY!
                                if (aboveGround < 0.18)
                                {
                                    float kHit = floor((ElapsedTime - tFallTotal - tCling) / emitInterval + phase);
                                    float splashAge = ElapsedTime - (kHit - phase) * emitInterval - tCling - tFallTotal;
                                    if (splashAge > 0.0 && splashAge < 0.20)
                                    {
                                        float sf = splashAge / 0.20;
                                        if (flow > 0.0)
                                        {
                                            float2 mist = float2((signedLat - windShiftGround) / (0.035 + sf * 0.07),
                                                                 aboveGround / (0.025 + sf * 0.12));
                                            outLin += float3(0.021, 0.028, 0.033) * saturate(1.0 - dot(mist, mist)) *
                                                      sin(sf * 3.14159) * flow * amt * distFade;
                                        }
                                        float splashR = lerp(0.010, 0.062, sf);
                                        float splashH = groundY + 0.055 * sin(sf * 3.14159);
                                        float sLat = abs(signedLat - windShiftGround);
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
                        if (hits >= 3)
                            break;
                    }
                }
            }
        }

        // Advance 2D DDA to next world cell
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

// Helper: one layer of photorealistic gravity-sliding glass teardrops + evaporating wake micro-beads (aspect-corrected!).
void EvalSlidingDropLayer(float2 uv, float aspect, float2 gridDim, float speed, float seed, float densityThresh, inout float2 refrSum, inout float maskSum, inout float rimDarkSum, inout float specSum)
{
    float2 aUv = float2(uv.x * aspect, uv.y);
    float2 st = aUv * gridDim;
    float colId = floor(st.x);
    float colH = Hash21W(float2(colId + seed * 17.3, 13.7 + seed * 5.1));
    if (colH < densityThresh)
        return;

    // Intermittent stop-start gravity slip (real water clings to glass, builds weight, then slides down!).
    float tBase = ElapsedTime * speed * (0.65 + 0.65 * frac(colH * 7.3)) + colH * 37.0;
    float tSlide = tBase + sin(tBase * 2.1 + colH * 9.0) * 0.34;
    st.y -= tSlide;

    float2 cell = floor(st);
    float2 local = frac(st) - 0.5;
    float cellH = Hash21W(cell + float2(seed * 41.7, 19.3));
    if (cellH < 0.45)
        return;

    // Gentle organic sinuous track as the drop meanders down the glass.
    float wTrack = (frac(cellH * 11.7) - 0.5) * 0.44 + sin((aUv.y * 14.0 + cellH * 20.0)) * 0.075 * sin(aUv.y * 31.0 + colH * 9.0);
    float dropY = sin(tBase * 2.1 + cellH * 13.0) * 0.24;

    // Crisp liquid-meniscus teardrop silhouette (razor-sharp water edge, NEVER a blurry smudge cloud!).
    float2 dMain = float2(local.x - wTrack, (local.y - dropY) * 1.38);
    float rBase = lerp(0.11, 0.17, frac(cellH * 5.9));
    float neckTaper = 1.0 + saturate(-dMain.y * 2.4) * 0.58;
    float2 dShape = float2(dMain.x * neckTaper, dMain.y);
    float rDrop = length(dShape);
    // Razor-sharp 1-2px anti-aliased surface tension edge (0.86..1.0 instead of blurry 0.48..1.0!).
    float mainMask = smoothstep(rBase, rBase * 0.85, rDrop);
    if (mainMask > 0.001)
    {
        float2 n2 = dShape / max(rBase, 0.02);
        float rn = saturate(length(n2));
        float domeZ = sqrt(max(1.0 - rn * rn, 0.02));
        // Tight local optical refraction (~10-16px max, NEVER pulling distant NPCs 80px away!).
        refrSum += n2 * domeZ * mainMask * 0.011;
        maskSum = max(maskSum, mainMask);
        // Real water surface-tension meniscus ring (subtle dark rim right at outer edge + crisp wet highlight!).
        float meniscus = smoothstep(0.62, 0.96, rn) * mainMask;
        rimDarkSum = max(rimDarkSum, meniscus * 0.30);
        float3 n3 = normalize(float3(-n2.x, -n2.y, domeZ));
        float upperSpec = pow(saturate(dot(n3, normalize(float3(0.32, 0.62, 0.72)))), 28.0);
        float lowerCaustic = pow(saturate(n2.y * 1.15), 2.5) * meniscus;
        specSum += (upperSpec * 0.75 + lowerCaustic * 0.45) * mainMask;
    }

    // Tiny crisp evaporating trailing micro-beads left in the wet wake ABOVE the sliding teardrop.
    if (local.y < dropY)
    {
        float trailFade = saturate(1.0 - (dropY - local.y) * 2.3);
        float2 trCell = float2(local.x - wTrack, frac((local.y - dropY) * 5.2) - 0.5);
        float trIdx = floor((local.y - dropY) * 5.2);
        float trH = Hash21W(cell + float2(trIdx * 7.1, seed * 29.3));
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

// r16 True 3D Roof-Aware Optical Lens Raindrops (9-tap spatial roof fade + crisp meniscus glass teardrops).
float3 ApplyLensRaindrops(float3 curLin, float2 uv, float amount)
{
    float roofOpen = 1.0;
    bool roofMapResolved = false;
    if (HasRoofMap > 0.5)
    {
        // 9-tap 3D spatial Gaussian around the camera lens (±1.4m): smoothly fades droplets as you walk indoors/under eaves!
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
        // Fallback when weather.shpk is inactive or camera is outside roof-map projection bounds.
        float dTop = max(DepthTex.SampleLevel(LinearClamp, float2(0.5, 0.06), 0.0).x,
                     max(DepthTex.SampleLevel(LinearClamp, float2(0.28, 0.08), 0.0).x,
                         DepthTex.SampleLevel(LinearClamp, float2(0.72, 0.08), 0.0).x));
        roofOpen = 1.0 - smoothstep(0.012, 0.032, dTop);
    }

    // Keep center gameplay & character 100% spotless; crisp glass beads only along outer lens edges.
    float edgeMask = smoothstep(0.38, 0.78, length((uv - 0.5) * float2(1.42, 1.0)));
    float effAmt = saturate(amount) * roofOpen * edgeMask;
    if (effAmt <= 0.01)
        return curLin;

    float aspect = InvFullRes.y / max(InvFullRes.x, 1e-6);
    float2 refrSum = float2(0.0, 0.0);
    float maskSum = 0.0;
    float rimDarkSum = 0.0;
    float specSum = 0.0;

    // Layer 0: crisp medium sliding teardrops with tiny evaporating micro-trail.
    EvalSlidingDropLayer(uv, aspect, float2(10.5, 5.8), 0.22, 1.0, 0.42, refrSum, maskSum, rimDarkSum, specSum);
    // Layer 1: smaller fine sliding drops.
    EvalSlidingDropLayer(uv + float2(0.13, 0.27), aspect, float2(17.5, 9.6), 0.16, 2.0, 0.48, refrSum, maskSum, rimDarkSum, specSum);

    // Layer 2: tiny crisp glistening rain mist beads near outer glass corners.
    {
        float2 mSt = float2(uv.x * aspect, uv.y) * float2(28.0, 28.0);
        float2 mCell = floor(mSt);
        float2 mF = frac(mSt) - 0.5;
        float mh = Hash21W(mCell + float2(73.1, 19.7));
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
        // Clamp local refraction tightly (<= 0.013 UV) so droplets NEVER pull distant characters into a blurry ghost!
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
        if (FroxelEnable > 0.5)
        {
            float4 fx = FroxelTex.SampleLevel(LinearClamp, float3(uv, 0.985), 0.0);
            float horizonBand = smoothstep(0.24, 0.62, uv.y);
            float fxTrans = lerp(1.0, fx.a, horizonBand);
            lin = lin * fxTrans + fx.rgb * horizonBand;
        }
        else if (FogEnable > 0.5 && FogDensity > 0.001)
        {
            float horizonBand = smoothstep(0.32, 0.64, uv.y);
            float heightFade = lerp(1.0, saturate(1.0 - max(uv.y < 0.5 ? (0.5 - uv.y) * 1.6 : 0.0, 0.0)), saturate(FogHeightFalloff));
            float skyFogAmt = min(horizonBand * heightFade * saturate(FogDensity * 2.0), saturate(FogMaxOpacity) * 0.36);
            float3 fogLin = FogColor * FogColor * 0.24;
            if (FogAutoSkyMatch > 0.5)
                fogLin = lerp(fogLin, clamp(lin, 0.002, 0.48) * 0.85, 0.78);
            lin = lerp(lin, fogLin, skyFogAmt);
        }
        if (EaveDripAmount > 0.005 || EaveDripDebug > 0.5 || max(RainHaze, RainParams.x) > 0.005)
        {
            float3 skyVP = ReconstructViewPos(uv, 0.5);
            float3 skyRayW = normalize(float3(dot(camera[3].xyz, skyVP), dot(camera[4].xyz, skyVP), dot(camera[5].xyz, skyVP)));
            lin = ApplyRainHaze(lin, uv, skyRayW, EAVE_RANGE, 0.0, false);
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
    if (FroxelEnable > 0.5)
    {
        // Exponential slice inverse: log2(dist / 0.5) / log2(240.0), where log2(240.0) = 7.9068906.
        float sliceU = saturate(log2(max(dist, 0.5) * 2.0) * (1.0 / 7.9068906));
        float4 fx = FroxelTex.SampleLevel(LinearClamp, float3(uv, sliceU), 0.0);
        lin = lin * fx.a + fx.rgb;
    }
    else if (FogEnable > 0.5 && FogDensity > 0.001)
    {
        float dAfterStart = max(dist - FogStartDist, 0.0);
        float expFog = 1.0 - exp(-dAfterStart * FogDensity * 0.014);
        // Vertical attenuation in view space (more mist near ground/horizon, clearer high up).
        float heightFade = lerp(1.0, saturate(1.0 - max(uv.y < 0.5 ? (0.5 - uv.y) * 1.6 : 0.0, 0.0)), saturate(FogHeightFalloff));
        float fogAmt = min(expFog * heightFade, saturate(FogMaxOpacity));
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
        lin = ApplyRainHaze(lin, uv, normalize(worldPos - float3(camera[3].w, camera[4].w, camera[5].w)), dist, worldUpY, allowSplash);
    }

    // 3.5 r18 Experimental 3D World-Locked Eave Rain Curtains & Falling Droplets (depth-tested against real 3D scene!)
    if (EaveDripAmount > 0.005 || EaveDripDebug > 0.5)
    {
        if (EaveDripDebug > 0.5 && dist < EAVE_RANGE + 4.0)
        {
            // Independent 1 m reference on horizontal surfaces, without RoofMap input.
            float2 grid = abs(frac(worldPos.xz + 0.5) - 0.5);
            float width = max(0.006, dist * InvFullRes.y * 1.6);
            float mask = (1.0 - smoothstep(width * 0.4, width, min(grid.x, grid.y))) *
                         smoothstep(0.65, 0.92, abs(dot(camera[4].xyz, viewNormal)));
            lin = lerp(lin, float3(0.12, 0.85, 0.18), mask * 0.38);
        }
        float3 rayDirW = normalize(float3(dot(camera[3].xyz, viewPos), dot(camera[4].xyz, viewPos), dot(camera[5].xyz, viewPos)));
        lin = ApplyEaveRainDrips(lin, uv, rayDirW, dist);
    }

    // 4. r16 Roof-Aware Lens Raindrops (applied before ToneMapping & UI so HUD stays 100% clean).
    if (LensRainAmount > 0.01)
        lin = ApplyLensRaindrops(lin, uv, LensRainAmount);

    OutScene[tid.xy] = float4(sqrt(max(lin, 0.0)), 1.0);
}
