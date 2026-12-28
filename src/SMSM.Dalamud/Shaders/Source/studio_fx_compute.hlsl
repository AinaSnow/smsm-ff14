// SMSM r12 — 3D Virtual Studio Lighting (Soft Fill + Rim Light) & 3D Depth/Height Atmosphere Fog (cs_5_0)
// Operates in true linear HDR using FF14's live Depth (t1), View Normal (t2), and CameraParameter (b0).

cbuffer Camera : register(b0)
{
    float4 camera[22]; // 0..2 = View, 3..5 = InvView, 14..17 = InvProj, 18..21 = Proj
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
    float  PadM;
}

cbuffer LightDrawParam : register(b2)
{
    float4 LightDrawCtrl; // .x selects t3.a vs t4.r for MaterialShaderTypeID
}

cbuffer PrevCamera : register(b3)
{
    float4 prevCam[22];   // 0..2 = PrevView, 18..21 = PrevProj (for subtracting pure camera motion!)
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
SamplerState LinearClamp      : register(s0);

struct DecodedMaterial
{
    bool  IsUnlit;
    bool  IsHair;
    bool  IsSkin;
    float Roughness;
    float Metallic;
    float Wetness;
};

DecodedMaterial DecodeFf14Material(float2 uv)
{
    DecodedMaterial dm;
    dm.IsUnlit = false;
    dm.IsHair = false;
    dm.IsSkin = false;
    dm.Roughness = 0.85;
    dm.Metallic = 0.0;
    dm.Wetness = 0.0;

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

    // r14 exact material classification visualization (directly decoded from FF14 t2+t3+t4+Depth):
    // Black/Navy = Sky/Unlit, Pink-Red = True Skin SSS, Violet = Hair, Gold = True Metallic/Smooth SSR, Cyan = Native Wetness, Charcoal = Matte.
    if (DebugMaterialClassify > 0.5)
    {
        if (rawDepth <= 1e-5)
        {
            OutScene[tid.xy] = float4(0.03, 0.05, 0.09, 1.0);
            return;
        }
        DecodedMaterial dm = DecodeFf14Material(uv);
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
        if (FogEnable > 0.5 && FogDensity > 0.001)
        {
            float horizonBand = smoothstep(0.28, 0.62, uv.y);
            float heightFade = lerp(1.0, saturate(1.0 - max(uv.y < 0.5 ? (0.5 - uv.y) * 1.6 : 0.0, 0.0)), saturate(FogHeightFalloff));
            float skyFogAmt = min(horizonBand * heightFade * saturate(FogDensity * 2.5), saturate(FogMaxOpacity) * 0.65);
            float3 fogLin = FogColor * FogColor * 0.28;
            lin = lerp(lin, fogLin, skyFogAmt);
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

    // 2.5 Screen-Space Contact Shadows (10-step short-range raymarch toward Eorzea Sun/Moon to ground feet & crevices).
    if (ContactShadowInt > 0.001 && dist < 35.0)
    {
        float3 sunV = float3(dot(camera[0].xyz, SunWorldDir), dot(camera[1].xyz, SunWorldDir), dot(camera[2].xyz, SunWorldDir));
        sunV *= rsqrt(max(dot(sunV, sunV), 1e-8));
        float ndotl = dot(viewNormal, sunV);
        if (ndotl > 0.05)
        {
            float jitter = Ign(float2(tid.xy));
            float rayLen = lerp(0.28, 0.65, saturate(dist / 20.0));
            float occ = 0.0;
            [unroll] for (int s = 0; s < 10; ++s)
            {
                float t = ((float)s + 0.35 + 0.5 * jitter) / 10.0;
                float3 sampleVP = viewPos + sunV * (t * t * rayLen);
                float2 suv;
                if (!ProjectViewToUV(sampleVP, suv))
                    break;
                float sDepth = DepthTex.SampleLevel(LinearClamp, suv, 0.0).x;
                if (sDepth <= 1e-5)
                    continue;
                float3 hitVP = ReconstructViewPos(suv, sDepth);
                float dz = sampleVP.z - hitVP.z; // View-space Z is negative forward; closer surface has larger (less negative) Z
                // In FF14 right-handed view space, closer = less negative Z, so hitVP.z > sampleVP.z means hit is closer to camera.
                float blocker = hitVP.z - sampleVP.z;
                if (blocker > 0.018 && blocker < 0.22)
                {
                    float fade = saturate(1.0 - t * 0.75) * saturate(1.0 - (blocker - 0.018) / 0.20);
                    occ = max(occ, fade);
                }
            }
            float distFade = saturate(1.0 - smoothstep(22.0, 35.0, dist));
            float shadowFactor = 1.0 - occ * saturate(ContactShadowInt) * distFade * 0.52;
            lin *= shadowFactor;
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
            float2 sssStep = InvFullRes * clamp((14.0 * SsssRadius) / max(dist, 0.8), 1.5, 16.0);
            static const float2 SssKernel[8] = {
                float2( 1.00,  0.00), float2(-1.00,  0.00), float2( 0.00,  1.00), float2( 0.00, -1.00),
                float2( 0.45,  0.45), float2(-0.45,  0.45), float2( 0.45, -0.45), float2(-0.45, -0.45)
            };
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
                float w = exp(-depthDiff * 38.0) * (k < 4 ? 0.55 : 0.85);
                float3 sCol = max(HdrSceneTex.SampleLevel(LinearClamp, suv, 0.0).rgb, 0.0);
                sssAccum += (sCol * sCol) * w;
                sssW += w;
            }
            float3 diffused = sssAccum / max(sssW, 1e-4);
            // Physical skin RGB scattering profile: crimson penetrates deepest, green medium, blue stays sharp.
            float3 scatterProfile = float3(0.85, 0.32, 0.16) * saturate(SsssIntensity * 0.72) * skinWeight;
            float3 sssResult = lerp(lin, diffused, scatterProfile);

            // Subtle warm translucent glow along shadow terminators & backlit ears/cheeks/fingers.
            float3 sunV = float3(dot(camera[0].xyz, SunWorldDir), dot(camera[1].xyz, SunWorldDir), dot(camera[2].xyz, SunWorldDir));
            sunV *= rsqrt(max(dot(sunV, sunV), 1e-8));
            float ndotl = dot(viewNormal, sunV);
            float terminator = exp(-pow((ndotl - 0.05) * 2.8, 2.0));
            float backWrap = pow(saturate(dot(-viewDir, sunV)), 3.0) * pow(saturate(1.0 - abs(dot(viewNormal, viewDir))), 1.5);
            float3 albedoTint = (HasAlbedoTex > 0.5)
                ? max(AlbedoTex.SampleLevel(LinearClamp, uv, 0.0).rgb, 0.08)
                : saturate(baseSqrt * 1.1);
            float3 warmScatter = float3(1.0, 0.28, 0.14) * (albedoTint * albedoTint);
            float lum = dot(lin, float3(0.2126, 0.7152, 0.0722));
            sssResult += warmScatter * ((terminator * 0.16 + backWrap * 0.35) * SsssIntensity * skinWeight * (0.25 + 0.75 * saturate(lum * 1.5)));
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

    // 2.9 r15 Cinematic Per-Object Motion Blur (subtract camera motion from FF14 native sVelocity -> zero 3D nausea!).
    // Spinning the camera produces zero blur; sprinting, sword swings & spells trail crisply with depth protection.
    if (ObjectMotionBlur > 0.001 && HasVelocityTex > 0.5)
    {
        float2 totalVel = VelocityTex.SampleLevel(LinearClamp, uv, 0.0).xy;
        if (!any(isnan(totalVel)) && !any(isinf(totalVel)) && dot(totalVel, totalVel) < 0.25)
        {
            // Compute pure static-world camera velocity at this exact 3D worldPos.
            float4 w4 = float4(worldPos, 1.0);
            float3 pvp = float3(dot(prevCam[0], w4), dot(prevCam[1], w4), dot(prevCam[2], w4));
            float4 p4 = float4(pvp, 1.0);
            float pw = dot(prevCam[21], p4);
            if (pw > 1e-4)
            {
                float2 pndc = float2(dot(prevCam[18], p4), dot(prevCam[19], p4)) / pw;
                float2 prevCamUV = float2(pndc.x * 0.5 + 0.5, 0.5 - pndc.y * 0.5);
                float2 camVel = prevCamUV - uv;
                float2 objVel = totalVel - camVel;
                float speed = length(objVel);
                if (speed > 0.0018)
                {
                    float blurScale = clamp(speed * ObjectMotionBlur * 1.15, 0.0, 0.032) / speed;
                    float2 dir = objVel * blurScale;
                    float jitter = (Ign(float2(tid.xy)) - 0.5) * 0.35;
                    float3 blurAccum = lin * 1.6;
                    float blurW = 1.6;
                    [unroll] for (int mb = -3; mb <= 3; ++mb)
                    {
                        if (mb == 0) continue;
                        float fracStep = ((float)mb + jitter) / 3.0;
                        float2 suv = saturate(uv + dir * fracStep);
                        float sd = DepthTex.SampleLevel(LinearClamp, suv, 0.0).x;
                        // Allow moving foreground object to streak smoothly without pulling distant static background over it.
                        float depthOk = saturate(1.0 - smoothstep(0.0, 0.04, abs(sd - rawDepth) / max(rawDepth, 0.0005)) * 0.65);
                        float3 sRaw = max(HdrSceneTex.SampleLevel(LinearClamp, suv, 0.0).rgb, 0.0);
                        float w = (1.0 - abs(fracStep) * 0.45) * depthOk;
                        blurAccum += (sRaw * sRaw) * w;
                        blurW += w;
                    }
                    lin = blurAccum / max(blurW, 1e-4);
                }
            }
        }
    }

    // 3. 3D Depth & Height Atmosphere Fog (exponential distance fog with vertical fade).
    if (FogEnable > 0.5 && FogDensity > 0.001)
    {
        float dAfterStart = max(dist - FogStartDist, 0.0);
        float expFog = 1.0 - exp(-dAfterStart * FogDensity * 0.014);
        // Vertical attenuation in view space (more mist near ground/horizon, clearer high up).
        float heightFade = lerp(1.0, saturate(1.0 - max(uv.y < 0.5 ? (0.5 - uv.y) * 1.6 : 0.0, 0.0)), saturate(FogHeightFalloff));
        float fogAmt = min(expFog * heightFade, saturate(FogMaxOpacity));
        // Calibrated to FF14's pre-tonemap linear HDR scale so fog stays airy and translucent.
        float3 fogLin = FogColor * FogColor * 0.28;
        lin = lerp(lin, fogLin, fogAmt);
    }

    OutScene[tid.xy] = float4(sqrt(max(lin, 0.0)), 1.0);
}
