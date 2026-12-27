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
}

Texture2D<float4> HdrSceneTex : register(t0);
Texture2D<float4> DepthTex    : register(t1);
Texture2D<float4> NormalTex   : register(t2);
SamplerState LinearClamp      : register(s0);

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

    // True skybox pixels (Reverse-Z == 0): skip character studio lights, but allow subtle horizon-only
    // atmospheric haze so distant skybox mountains never get a harsh cutout against mid-ground fog.
    if (rawDepth <= 1e-6)
    {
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
