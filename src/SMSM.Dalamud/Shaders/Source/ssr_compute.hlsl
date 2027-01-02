// SMSM r12 — Half-Resolution Compute Rain Wet Ground & Screen-Space Reflections (SSR) (cs_5_0)
// Features:
//  - World-space locked organic rain puddles (using FF14's exact m_InverseViewMatrix camera[3..5])
//  - Mirror-like puddle SSR reflecting characters, lamps, and buildings + sky sheen fallback
//  - Packs wet-stone darkening + reflection blend so rainy stone immediately looks authentically rain-soaked

#include "RoofCommon.hlsli"

cbuffer Camera : register(b0)
{
    float4 camera[22]; // 0..2 = View, 3..5 = InvView, 14..17 = InvProj, 18..21 = Proj
}

cbuffer SsrParams : register(b1)
{
    float2 InvHalfRes;
    float  Wetness;              // 0..1 effective wetness (auto from rain or manual override)
    float  MaxDistance;          // Max raymarch distance in meters (e.g. 12..35)
    float  Thickness;            // Hit depth thickness in meters (e.g. 0.4..1.5)
    float  GroundOnly;           // >0.5 = upward-facing wet ground/puddles only; <=0.5 = all surfaces
    float  FresnelPower;         // 1.5..5.0
    float  PuddleScale;          // World puddle noise scale
    float  MaterialAware;        // >0.5 = r14 FF14 G-Buffer t4/t5 material-aware SSR
    float  DryMaterialStrength;  // 0..1.5 dry metallic/marble/water reflection intensity
    float  HasMaterialTex;       // >0.5 when FF14 t4 MaterialTex is bound at t3
    float  HasAlbedoTex;         // >0.5 when FF14 t5 AlbedoTex is bound at t4
    float  AutoRainRoofAware;    // >0.5 = modulate automatic rain puddles with paired RoofMap + FF14 native wetness (t4.a)
    float  HasShaderTypeTable;   // >0.5 = FF14 t2 g_ShaderTypeParameter + cb3 g_LightDrawParam bound
    float  ElapsedTime;          // r16 smooth animation clock (seconds) for live raindrop ripples
    float  RippleStrength;       // r16 0..1.5 animated concentric raindrop puddle ripples + eave splash zone
    float  HasRoofMap;           // r18 >0.5 when paired FF14 weather.shpk 3D RoofMap (t6 + b4 + b5) is bound
    float  RoofUsesPrevCamera;   // r18 >0.5 when paired RoofMap uses PrevCamera (b3)
    float  HasPuddleField;       // r18 Phase 3 >0.5 when full-res PuddleFieldTex is bound at t7
    float  SsrPad0;
}

cbuffer LightDrawParam : register(b2)
{
    float4 LightDrawCtrl; // .x selects t3.a vs t4.r for MaterialShaderTypeID
}

cbuffer PrevCamera : register(b3)
{
    float4 prevCam[22];
}

cbuffer RoofMatrixCb : register(b4)
{
    float4 RoofMatrix[4];
}

cbuffer RoofMatParamCb : register(b5)
{
    float4 RoofMatParam[4];
}

struct Ff14ShaderTypeParam
{
    uint  ShaderModel;   // offset 0  (0=std, 1=aniso/hair, 2=unlit/sky, 3=alt)
    uint  SssProfileId;  // offset 4
    float Param2;        // offset 8
    float HasSss;        // offset 12 (>0 => TRUE SUBSURFACE / SKIN)
    float Pad4;          // offset 16
    float Pad5;          // offset 20
    float Pad6;          // offset 24
    float DisableMetal;  // offset 28 (>0 => t4.b is NOT metallic)
    float Param8;        // offset 32
    float Param9;        // offset 36
    float Param10;       // offset 40
    float Param11;       // offset 44
    float HasHairAniso;  // offset 48 (>0 => HAIR / ANISOTROPIC)
    uint  Rest[19];      // offset 52..127 (total = 128 bytes)
};

Texture2D<float4> HdrSceneTex : register(t0);
Texture2D<float4> DepthTex    : register(t1);
Texture2D<float4> NormalTex   : register(t2);
Texture2D<float4> MaterialTex : register(t3); // FF14 g_SamplerGBuffer1 (r=matIdB, g=roughness, b=shared Metal/SSS, a=wetness)
Texture2D<float4> AlbedoTex   : register(t4); // FF14 g_SamplerGBuffer2 (rgb=unlit albedo)
StructuredBuffer<Ff14ShaderTypeParam> ShaderTypeTable : register(t5); // FF14 t2 g_ShaderTypeParameter (stride 128B)
Texture2D<float4> RoofMapTex     : register(t6); // r18 paired FF14 weather.shpk top-down RoofMap
Texture2D<float4> PuddleFieldTex : register(t7); // r18 Phase 3 full-res PuddleField (R=puddleDepth, G=porousDamp, BA=rippleNormalXZ)
SamplerState LinearClamp         : register(s0);

RWTexture2D<float4> OutSsr    : register(u0); // rgb = reflected linear HDR, a = reflection blend [0..1]

float3 ReconstructViewPos(float2 uv, float rawDepth)
{
    float d = max(rawDepth, 1e-6);
    float4 clip = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, d, 1.0);
    float w = dot(camera[17], clip);
    return float3(dot(camera[14], clip), dot(camera[15], clip), dot(camera[16], clip)) / (abs(w) > 1e-6 ? w : 1e-6);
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

float Hash21(float2 p)
{
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

float ValueNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = Hash21(i);
    float b = Hash21(i + float2(1.0, 0.0));
    float c = Hash21(i + float2(0.0, 1.0));
    float d = Hash21(i + float2(1.0, 1.0));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

float PuddleNoise(float2 worldXZ, float wetness)
{
    // Multi-frequency depression noise: stone cracks & low pockets fill first, then expand into linked puddles in heavy rain.
    float n = ValueNoise(worldXZ * 0.20) * 0.58 + ValueNoise(worldXZ * 0.58) * 0.28 + ValueNoise(worldXZ * 1.45) * 0.14;
    float fillShift = lerp(0.14, -0.10, saturate(wetness));
    return smoothstep(0.38 + fillShift, 0.62 + fillShift, n);
}

// r16 Animated Concentric Raindrop Ripples in world XZ space (2 staggered organic drop grids).
float2 ComputeRainRippleNormal(float2 worldXZ, float t, float splashBoost, out float ringCrest)
{
    float2 grad = float2(0.0, 0.0);
    ringCrest = 0.0;
    [unroll] for (int layer = 0; layer < 2; ++layer)
    {
        float scale = (layer == 0) ? 1.55 : 2.55;
        float speed = ((layer == 0) ? 1.15 : 1.55) * lerp(1.0, 1.30, splashBoost);
        float2 p = worldXZ * scale + float2(layer * 17.3, layer * 31.7);
        float2 cell = floor(p);
        float2 local = frac(p) - 0.5;

        float h1 = Hash21(cell + layer * 43.1);
        float h2 = Hash21(cell * 1.73 + 9.2 + layer * 19.7);
        float2 dropCenter = (float2(h1, h2) - 0.5) * 0.50;
        float phase = frac(t * speed + h1 * 7.13 + h2 * 3.71);

        float2 dVec = local - dropCenter;
        float dist = length(dVec);
        float radius = phase * 0.48;
        float ringDist = dist - radius;
        // Crisp expanding concentric wave wide enough to read cleanly at half-res without aliasing.
        float envelope = exp(-ringDist * ringDist * 78.0) * (1.0 - phase) * smoothstep(0.0, 0.06, phase);
        float wave = sin(ringDist * 36.0) * envelope;
        float lw = (layer == 0 ? 1.0 : 0.78);
        grad += (dVec / max(dist, 0.005)) * wave * lw;
        ringCrest += max(wave, 0.0) * lw;
    }
    return grad;
}

float InterleavedGradientNoise(float2 pos)
{
    return frac(52.9829189 * frac(dot(pos, float2(0.06711056, 0.00583715))));
}

bool WorldToRoofCoordSsr(float3 wp, out float3 rCoord)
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

bool SampleRoofOpenSsr(float3 pos, out float openSky)
{
    float3 rc;
    if (!WorldToRoofCoordSsr(pos, rc))
    {
        openSky = 0.0;
        return false;
    }
    float z = Ff14DecodeRoofLogit(RoofMapTex.SampleLevel(LinearClamp, rc.xy, 0.0).xy, RoofMatParam[3].xy);
    openSky = smoothstep(-0.002, 0.008, z - rc.z);
    return true;
}

// 5-tap geometric shelter check: strictly 0.0 inside covered porches (>0.42m from eave),
// smooth splash transition right at the drip line, 1.0 outdoors.
bool ComputeRoofShelterOpenness(float3 worldPos, out float openness)
{
    openness = 0.0;
    if (HasRoofMap <= 0.5)
        return false;
    float3 probe = worldPos + float3(0.0, 0.08, 0.0);
    float cOpen;
    if (!SampleRoofOpenSsr(probe, cOpen))
        return false;

    float sum = cOpen * 2.0;
    float wSum = 2.0;
    static const float2 Off4[4] = {
        float2(0.42, 0.0), float2(-0.42, 0.0),
        float2(0.0, 0.42), float2(0.0, -0.42)
    };
    [unroll] for (int i = 0; i < 4; ++i)
    {
        float o;
        if (SampleRoofOpenSsr(probe + float3(Off4[i].x, 0.0, Off4[i].y), o))
        {
            sum += o;
            wSum += 1.0;
        }
    }
    float avg = sum / wSum;
    // Require genuine open-sky reach so deep covered wooden porches stay 100% dry.
    openness = smoothstep(0.08, 0.88, avg);
    return true;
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
    bool useMat = (MaterialAware > 0.5 && HasMaterialTex > 0.5);
    if (centerDepth <= 0.00015 || (!useMat && Wetness <= 0.001))
    {
        OutSsr[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
        return;
    }

    float4 normRaw = NormalTex.SampleLevel(LinearClamp, uv, 0.0);
    float3 worldNormal = normalize(normRaw.xyz - 0.5 + 1e-6);

    // Decode FF14 7.x G-Buffer Material (t2 ShaderTypeTable + t3.a/t4 + t5 Albedo) when available (r14).
    float roughness = 0.85;
    float specMetal = 0.0;
    float skinOrHairMask = 0.0;
    float nativeWet = 0.0;
    float3 albedoLin = float3(1.0, 1.0, 1.0);
    float grassReject = 0.0;

    if (useMat)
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
            if (isUnlit)
            {
                OutSsr[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
                return;
            }
            skinOrHairMask = (isSkin || isHair) ? 1.0 : 0.0;
            // For non-skin/non-hair materials, t4.b is FF14's TRUE physical Metallic channel!
            specMetal = (!isSkin && !isHair && st.DisableMetal <= 0.0) ? mat.b : 0.0;
        }
        else
        {
            bool isSkinFallback = (mat.b > 0.35 && mat.r > 0.35 && mat.r < 0.78);
            skinOrHairMask = isSkinFallback ? 1.0 : 0.0;
            specMetal = isSkinFallback ? 0.0 : mat.b;
        }

        if (HasAlbedoTex > 0.5)
        {
            float3 alb = max(AlbedoTex.SampleLevel(LinearClamp, uv, 0.0).rgb, 0.0);
            albedoLin = alb * alb;
            // Suppress fake mirror puddles on lush green grass & foliage while keeping stone/marble/roofs reflective.
            grassReject = saturate((alb.g - max(alb.r, alb.b) * 1.04) * 8.0) * smoothstep(0.72, 0.90, roughness);
        }
    }

    // Real rain puddles only pool on level/flat ground (slope < ~15°), never on sloped flowerbeds or hills!
    float surfaceMask = (GroundOnly > 0.5) ? smoothstep(0.91, 0.975, worldNormal.y) : 1.0;

    float3 viewPos = ReconstructViewPos(uv, centerDepth);
    float3 worldPos = ViewToWorldPos(viewPos);

    // 1. Dry material reflections (PBR energy-conserving: true metals & polished marble/lacquer; no mirror sheen on rough wood planks).
    float dryMask = 0.0;
    if (useMat && DryMaterialStrength > 0.001)
    {
        float smoothMask = pow(saturate((0.26 - roughness) / 0.22), 1.75);
        float metalMask = specMetal * saturate((0.68 - roughness) / 0.42);
        // Energy conservation: rougher surfaces scatter light widely and never reflect like 100% mirrors at grazing edges.
        float roughEnergy = (1.0 - saturate(roughness));
        roughEnergy *= roughEnergy;
        dryMask = max(smoothMask * 0.65, metalMask) * lerp(roughEnergy, 1.0, specMetal * 0.5) *
                  (1.0 - skinOrHairMask) * (1.0 - grassReject) * saturate(DryMaterialStrength);
    }

    // 2. Rain / wet ground reflections (coupled with full-res PuddleField when available; zero under-roof leak).
    float4 pfSample = (HasPuddleField > 0.5) ? PuddleFieldTex.SampleLevel(LinearClamp, uv, 0.0) : float4(0.0, 0.0, 0.0, 0.0);
    float pfPuddle = saturate(pfSample.r);
    float pfDamp = saturate(pfSample.g);
    float2 pfRip = pfSample.ba;

    float wetBase = 0.0;
    float roofOpen = 1.0;
    bool hasGeometricRoof = false;
    float puddle = 0.0;
    float wetBlend = 0.0;
    float3 reflWorldNormal = worldNormal;
    float rippleCrestGlow = 0.0;

    if (HasPuddleField > 0.5)
    {
        // Restrict half-res SSR strictly to standing water puddles so non-puddle damp dirt/stone
        // retains 100% full-res texture sharpness (dampness darkening is applied at full-res in weather_rain_compute).
        puddle = smoothstep(0.03, 0.18, pfPuddle) * pfPuddle;
        wetBase = puddle * surfaceMask;
        wetBlend = saturate(wetBase * 1.15);

        if (max(dryMask, wetBlend) <= 0.005)
        {
            OutSsr[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
            return;
        }

        // Flatten puddle water toward true horizontal + dual-source ripple normal (sky + synchronized eave impacts + wind capillary).
        float3 puddleN = normalize(float3(pfRip.x * 0.32, 1.0, pfRip.y * 0.32));
        float flattenAmt = saturate(puddle * 0.96);
        reflWorldNormal = normalize(lerp(worldNormal, puddleN, flattenAmt));

        float ripLen = length(pfRip);
        if (ripLen > 0.01 && puddle > 0.04)
        {
            float distFade = saturate(1.0 - length(viewPos) / 30.0);
            rippleCrestGlow = saturate(ripLen * 0.65) * puddle * distFade * 0.42;
        }
    }
    else
    {
        wetBase = saturate(Wetness) * surfaceMask;
        if (wetBase > 0.001 && AutoRainRoofAware > 0.5)
        {
            hasGeometricRoof = ComputeRoofShelterOpenness(worldPos, roofOpen);
            if (hasGeometricRoof)
            {
                // Under covered porches (roofOpen == 0), wetBase drops strictly to 0 even if mat.a has non-wetness data!
                float matFactor = useMat ? lerp(0.32, 1.0, nativeWet) : 1.0;
                wetBase *= roofOpen * matFactor;
            }
            else if (useMat)
            {
                // Fallback outside RoofMap bounds: zero under-roof floor (no 10% leak!).
                wetBase *= smoothstep(0.06, 0.90, nativeWet);
            }
        }
        if (useMat && wetBase > 0.001)
        {
            // Porous matte soil / flowerbeds / foliage (roughness > 0.84) absorb water instead of forming floating mirror puddles.
            float porousReject = smoothstep(0.83, 0.94, roughness);
            wetBase *= (1.0 - skinOrHairMask) * (1.0 - grassReject * 0.92) * (1.0 - porousReject * 0.85);
        }

        if (max(dryMask, wetBase) <= 0.005)
        {
            OutSsr[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
            return;
        }

        // World-locked organic puddles: depressions & stone cracks fill first, linking into mirror pools in heavy rain.
        puddle = (GroundOnly > 0.5) ? PuddleNoise(worldPos.xz, saturate(Wetness)) : 1.0;
        wetBlend = wetBase * lerp(0.22, 1.0, puddle);

        // Flatten surface normal inside rain puddles, but preserve exact geometry normals on dry curved metal/armor!
        float flattenAmt = saturate(wetBlend * puddle * 0.90);
        reflWorldNormal = normalize(lerp(worldNormal, float3(0.0, 1.0, 0.0), flattenAmt));

        // r16 Animated Raindrop Ripples inside outdoor puddles (amplified right along eave shelter edges for eave splash!).
        if (RippleStrength > 0.01 && wetBlend > 0.06 && worldNormal.y > 0.75)
        {
            float shelterMetric = hasGeometricRoof ? roofOpen : (useMat ? saturate(nativeWet * 1.15) : saturate(Wetness));
            float openSkyRain = saturate(shelterMetric * 1.12);
            // Eave transition band gets extra heavy splashing drips!
            float eaveSplash = (hasGeometricRoof || useMat)
                ? (smoothstep(0.10, 0.36, shelterMetric) * smoothstep(0.86, 0.48, shelterMetric))
                : 0.0;
            float ripAmp = saturate(RippleStrength) * openSkyRain * saturate(wetBlend * 1.5) * (0.14 + 0.12 * eaveSplash);
            if (ripAmp > 0.001)
            {
                float ringCrest = 0.0;
                float2 ripGrad = ComputeRainRippleNormal(worldPos.xz, ElapsedTime, eaveSplash, ringCrest);
                reflWorldNormal = normalize(reflWorldNormal + float3(ripGrad.x, 0.0, ripGrad.y) * ripAmp);
                float distFade = saturate(1.0 - length(viewPos) / 28.0);
                rippleCrestGlow = ringCrest * saturate(RippleStrength) * openSkyRain * wetBlend * puddle * distFade * (0.28 + 0.35 * eaveSplash);
            }
        }
    }
    float3 viewNormal = normalize(float3(
        dot(camera[0].xyz, reflWorldNormal),
        dot(camera[1].xyz, reflWorldNormal),
        dot(camera[2].xyz, reflWorldNormal)));

    float3 viewDir = normalize(viewPos); // Camera -> surface
    float3 reflDir = normalize(reflect(viewDir, viewNormal));

    // Reject rays bouncing back toward the camera (+Z in FF14 right-handed view space) to prevent
    // bright foreground self-reflection blotches on grazing furniture/cabinet sides.
    float camFacingFade = saturate((0.20 - reflDir.z) / 0.45);
    if (camFacingFade <= 0.005)
    {
        OutSsr[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
        return;
    }

    float ndotv = saturate(dot(-viewDir, viewNormal));
    float effRoughness = (HasPuddleField > 0.5)
        ? lerp(roughness, 0.02, saturate(puddle * 1.5))
        : lerp(roughness, 0.06, saturate(wetBlend * 1.4));
    float f0Wet = lerp(0.18, 0.55, puddle);
    float f0Dry = lerp(0.04, 0.58, saturate(specMetal));
    float f0 = lerp(f0Dry, f0Wet, saturate(wetBlend / max(wetBlend + dryMask + 1e-4, 1e-4)));
    float fresnel = lerp(f0, 1.0, pow(1.0 - ndotv, max(FresnelPower * 0.85, 1.2)));
    // Grazing-angle roughness attenuation (real rough/satin surfaces don't turn into white mirrors at silhouettes).
    fresnel *= lerp(1.0, saturate(1.0 - effRoughness * 0.75), pow(1.0 - ndotv, 2.0));

    float ign = InterleavedGradientNoise(float2(tid.xy));
    float maxDist = max(MaxDistance, 4.0);
    float thick = max(Thickness, 0.85);
    float startBias = 0.07 + 0.14 * (1.0 - ndotv);

    static const uint STEPS = 32;
    float3 hitColor = 0.0;
    float hitFound = 0.0;
    float3 prevPos = viewPos + reflDir * startBias;

    [loop] for (uint i = 1; i <= STEPS; ++i)
    {
        float t = ((float)i - 0.5 + ign * 0.15) / (float)STEPS;
        float marchDist = startBias + maxDist * pow(t, 1.5);
        float3 rayPos = viewPos + reflDir * marchDist;

        float2 rayUV;
        if (!ProjectViewToUV(rayPos, rayUV))
            break;

        float sceneDepth = DepthTex.SampleLevel(LinearClamp, rayUV, 0.0).x;
        if (sceneDepth <= 0.00015)
        {
            prevPos = rayPos;
            continue;
        }

        float3 scenePos = ReconstructViewPos(rayUV, sceneDepth);
        float delta = length(rayPos) - length(scenePos);

        if (delta > 0.015 && delta < thick * (1.0 + t * 3.5))
        {
            // 4-step binary search refinement between prevPos and rayPos for razor-sharp, grain-free contact hits!
            float3 lo = prevPos;
            float3 hi = rayPos;
            float2 refinedUV = rayUV;
            [unroll] for (int b = 0; b < 4; ++b)
            {
                float3 mid = 0.5 * (lo + hi);
                float2 midUV;
                if (!ProjectViewToUV(mid, midUV))
                    break;
                float md = DepthTex.SampleLevel(LinearClamp, midUV, 0.0).x;
                if (md <= 0.00015)
                {
                    lo = mid;
                    continue;
                }
                float3 mPos = ReconstructViewPos(midUV, md);
                if (length(mid) - length(mPos) > 0.01)
                {
                    hi = mid;
                    refinedUV = midUV;
                }
                else
                {
                    lo = mid;
                }
            }

            // Roughness-modulated GGX lobe softness: crisp mirrors on true puddles/chrome, wide IGN-rotated disk blur on semi-rough surfaces
            // so wooden floorboards and damp stone never form sharp white character cutouts!
            float coneSpread = saturate((effRoughness - 0.05) * 1.85);
            float blurPx = coneSpread * coneSpread * 8.5;
            float2 bOff = InvHalfRes * blurPx;
            float3 s0 = max(HdrSceneTex.SampleLevel(LinearClamp, refinedUV, 0.0).rgb, 0.0);
            float3 sampleLin = s0 * s0;
            if (blurPx > 0.30)
            {
                float ang = ign * 6.2831853;
                float ca = cos(ang), sa = sin(ang);
                float2x2 rot = float2x2(ca, -sa, sa, ca);
                static const float2 Disk6[6] = {
                    float2( 0.55,  0.00), float2(-0.55,  0.00),
                    float2( 0.28,  0.86), float2(-0.28, -0.86),
                    float2(-0.86,  0.48), float2( 0.86, -0.48)
                };
                float3 acc = sampleLin * 0.22;
                float wAcc = 0.22;
                [unroll] for (int k = 0; k < 6; ++k)
                {
                    float2 tapUv = saturate(refinedUV + mul(rot, Disk6[k]) * bOff);
                    float3 sk = max(HdrSceneTex.SampleLevel(LinearClamp, tapUv, 0.0).rgb, 0.0);
                    float3 skLin = sk * sk;
                    // Softly compress single-pixel bright specular/rain-streak fireflies on rough lobes.
                    float skLuma = dot(skLin, float3(0.2126, 0.7152, 0.0722));
                    float wTap = 1.0 / (1.0 + coneSpread * skLuma * 0.55);
                    acc += skLin * wTap;
                    wAcc += wTap;
                }
                sampleLin = acc / max(wAcc, 1e-4);
            }
            // Tint dry metallic reflections gently with surface albedo (e.g. gold archways & brass buckles).
            if (useMat && HasAlbedoTex > 0.5 && specMetal > 0.35)
            {
                float metalTintAmt = saturate((specMetal - 0.35) * 1.15) * (1.0 - saturate(wetBlend * 2.0));
                sampleLin *= lerp(float3(1.0, 1.0, 1.0), max(albedoLin, 0.15), metalTintAmt * 0.65);
            }
            float luma = dot(sampleLin, float3(0.2126, 0.7152, 0.0722));
            if (luma > 5.0)
                sampleLin *= (5.0 / luma);

            // Attenuate coherent image-forming reflection weight as roughness increases (rough surfaces scatter diffuse energy).
            float roughCoherence = 1.0 - 0.68 * smoothstep(0.14, 0.48, effRoughness);
            float2 edge2 = saturate(min(refinedUV, 1.0 - refinedUV) * 10.0);
            hitColor = sampleLin;
            hitFound = edge2.x * edge2.y * saturate(1.0 - t * 0.75) * roughCoherence;
            break;
        }

        prevPos = rayPos;
    }

    // Combine wet puddle & dry material reflection weights cleanly + crisp sky-glint raindrop ripple rings.
    float combinedReflect = max(wetBlend, dryMask * 0.48);
    float finalBlend = saturate(hitFound * fresnel * combinedReflect * camFacingFade);
    if (rippleCrestGlow > 0.002)
    {
        float3 skyRippleTint = lerp(float3(0.45, 0.56, 0.72), max(hitColor, float3(0.35, 0.45, 0.60)), saturate(hitFound));
        hitColor = lerp(hitColor, skyRippleTint * 1.45, saturate(rippleCrestGlow * 0.85));
        finalBlend = saturate(max(finalBlend, rippleCrestGlow * 0.52));
    }
    if (any(isnan(hitColor)) || any(isinf(hitColor)) || isnan(finalBlend) || isinf(finalBlend))
    {
        hitColor = 0.0;
        finalBlend = 0.0;
    }
    OutSsr[tid.xy] = float4(hitColor, finalBlend);
}
