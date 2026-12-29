// SMSM r16 — Single-Pass 160x90x64 3D Frustum-Aligned Voxel (Froxel) Volumetric Fog (cs_5_0)
// Marches all 64 exponential depth slices (0.5m..120m) in registers per (x,y) froxel column:
//  - Drifting 3D world-space animated mist density with height falloff
//  - Henyey-Greenstein Mie forward scattering from FF14's live Sun/Moon directional light
//  - Real-time volumetric light scattering from all 3 draggable 3D Virtual Studio Rig Lights (L1/L2/L3)
// Single Texture3D (7.3 MB VRAM), single 20x12x1 dispatch (~0.20 ms at 1080p/4K).

cbuffer Camera : register(b0)
{
    float4 camera[22]; // 3..5 = InvView, 14..17 = InvProj
}

cbuffer FroxelParams : register(b1)
{
    float2 InvFroxelXY;    // 1/160, 1/90
    float  DepthSlices;    // 64
    float  ElapsedTime;    // Smooth animation time in seconds
    float3 FogColor;       // sRGB fog color
    float  Density;        // 0..1.5 volumetric fog density
    float3 SunWorldDir;    // Real FF14 Sun/Moon world direction
    float  Anisotropy;     // 0.1..0.90 Henyey-Greenstein g (forward Mie scatter)
    float  HeightFalloff;  // 0..1.0 vertical mist concentration near ground
    float  LightScatter;   // 0..2.0 Sun + L1/L2/L3 volumetric scatter intensity
    float  NoiseFlow;      // 0..1.0 3D animated mist cloud variation
    float  MaxOpacity;     // 0.1..0.92 max extinction opacity
    float4 RigLight0PosRad;
    float4 RigLight0ColInt;
    float4 RigLight1PosRad;
    float4 RigLight1ColInt;
    float4 RigLight2PosRad;
    float4 RigLight2ColInt;
    float  AutoSkyMatch;   // r17 >0.5: sample live FF14 horizon sky color from HdrSceneTex (t0)
    float  SunMieScale;    // r17 0..1 weather-driven solar Mie scatter transmittance
    float  Pad0;
    float  Pad1;
}

Texture2D<float4> HdrSceneTex : register(t0);
Texture2D<float4> DepthTex    : register(t1);
SamplerState LinearClamp      : register(s0);

RWTexture3D<float4> OutFroxel : register(u0); // rgb = accumulated linear scattering, a = transmittance [0..1]

static const float FROXEL_NEAR = 0.5;
static const float FROXEL_FAR  = 120.0;
static const float FROXEL_RATIO = 240.0; // FAR / NEAR

float Hash31(float3 p)
{
    p = frac(p * float3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yxz + 33.33);
    return frac((p.x + p.y) * p.z);
}

float ValueNoise3D(float3 p)
{
    float3 i = floor(p);
    float3 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);

    float n000 = Hash31(i + float3(0, 0, 0));
    float n100 = Hash31(i + float3(1, 0, 0));
    float n010 = Hash31(i + float3(0, 1, 0));
    float n110 = Hash31(i + float3(1, 1, 0));
    float n001 = Hash31(i + float3(0, 0, 1));
    float n101 = Hash31(i + float3(1, 0, 1));
    float n011 = Hash31(i + float3(0, 1, 1));
    float n111 = Hash31(i + float3(1, 1, 1));

    float nx00 = lerp(n000, n100, f.x);
    float nx10 = lerp(n010, n110, f.x);
    float nx01 = lerp(n001, n101, f.x);
    float nx11 = lerp(n011, n111, f.x);
    return lerp(lerp(nx00, nx10, f.y), lerp(nx01, nx11, f.y), f.z);
}

float HenyeyGreenstein(float cosTheta, float g)
{
    float g2 = g * g;
    float denom = max(1.0 + g2 - 2.0 * g * cosTheta, 0.08);
    return (1.0 - g2) / (4.0 * 3.14159265 * pow(denom, 1.5));
}

float3 ReconstructViewRayDir(float2 uv)
{
    // Reconstruct a view-space point on a far plane (Reverse-Z d = 0.01) and normalize to unit ray dir.
    float4 clip = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.01, 1.0);
    float w = dot(camera[17], clip);
    float3 vp = float3(dot(camera[14], clip), dot(camera[15], clip), dot(camera[16], clip)) / (abs(w) > 1e-6 ? w : 1e-6);
    return normalize(vp);
}

float3 ViewToWorldPos(float3 vp)
{
    float4 v4 = float4(vp, 1.0);
    return float3(dot(camera[3], v4), dot(camera[4], v4), dot(camera[5], v4));
}

[numthreads(8, 8, 1)]
void main(uint3 tid : SV_DispatchThreadID)
{
    uint w, h, d;
    OutFroxel.GetDimensions(w, h, d);
    if (tid.x >= w || tid.y >= h)
        return;

    float2 uv = (float2(tid.xy) + 0.5) * InvFroxelXY;
    float3 viewRay = ReconstructViewRayDir(uv);
    float3 camWorldPos = ViewToWorldPos(float3(0.0, 0.0, 0.0));
    float3 worldRay = normalize(ViewToWorldPos(viewRay) - camWorldPos);

    float cosSun = dot(worldRay, normalize(SunWorldDir));
    float hgPhase = HenyeyGreenstein(cosSun, clamp(Anisotropy, 0.1, 0.88));
    // Calibrated linear ambient fog, optionally matched in real time to the zone's live horizon sky!
    float3 baseFogLin = FogColor * FogColor * 0.24;
    float3 sunTintLin = lerp(baseFogLin, float3(1.0, 0.84, 0.62) * 0.40, 0.60);
    if (AutoSkyMatch > 0.5)
    {
        // Viewport-uniform 8-tap upper-sky probe (100% independent of uv.x -> zero vertical bands/curtains, ~100% L1 cache hit!)
        float3 skyAccum = 0.0;
        float skyW = 0.0;
        static const float2 SkySamples[8] = {
            float2(0.12, 0.06), float2(0.37, 0.06), float2(0.63, 0.06), float2(0.88, 0.06),
            float2(0.20, 0.20), float2(0.45, 0.20), float2(0.70, 0.20), float2(0.90, 0.20)
        };
        [unroll] for (int si = 0; si < 8; ++si)
        {
            float2 suv = SkySamples[si];
            float sd = DepthTex.SampleLevel(LinearClamp, suv, 0.0).x;
            if (sd <= 0.00025)
            {
                float3 sc = max(HdrSceneTex.SampleLevel(LinearClamp, suv, 0.0).rgb, 0.0);
                float3 sLin = sc * sc;
                // Avoid blinding sun-disk spikes from blowing out the entire sky average
                float sLuma = dot(sLin, float3(0.2126, 0.7152, 0.0722));
                if (sLuma > 0.65) sLin *= (0.65 / sLuma);
                skyAccum += sLin;
                skyW += 1.0;
            }
        }
        float skyConf = saturate(skyW / 3.0);
        if (skyW > 0.5)
        {
            float3 liveSkyLin = clamp(skyAccum / skyW, 0.002, 0.52);
            // Restrain extreme neon sky chroma (e.g. Ultima Thule magenta/purple) so fog never turns garish
            float skyLuma = dot(liveSkyLin, float3(0.2126, 0.7152, 0.0722));
            float3 calmSkyLin = lerp(float3(skyLuma, skyLuma, skyLuma), liveSkyLin, 0.55);
            baseFogLin = lerp(baseFogLin * lerp(0.68, 1.0, skyConf), calmSkyLin * 0.72, 0.76 * skyConf);
            sunTintLin = lerp(baseFogLin, calmSkyLin * 1.15, 0.62 * skyConf);
        }
        else
        {
            // No sky visible (indoors / dungeon / looking straight down): keep ambient mist gentle & subtle
            baseFogLin *= 0.68;
            sunTintLin = baseFogLin;
        }
    }
    float sunElevFade = smoothstep(-0.02, 0.14, normalize(SunWorldDir).y);
    float3 sunScatterLin = sunTintLin * clamp(hgPhase * 2.4, 0.04, 2.2) * LightScatter * saturate(SunMieScale) * sunElevFade;

    float4 rigPos[3] = { RigLight0PosRad, RigLight1PosRad, RigLight2PosRad };
    float4 rigCol[3] = { RigLight0ColInt, RigLight1ColInt, RigLight2ColInt };

    float jitter = frac(52.9829189 * frac(dot(float2(tid.xy), float2(0.06711056, 0.00583715))));
    float minTrans = 1.0 - clamp(MaxOpacity, 0.05, 0.90);

    float3 accumLight = 0.0;
    float transmittance = 1.0;
    float prevDist = FROXEL_NEAR;

    [loop] for (uint z = 0; z < d; ++z)
    {
        float uEnd = (float)(z + 1) / (float)d;
        float uMid = ((float)z + 0.35 + 0.30 * jitter) / (float)d;
        float distEnd = FROXEL_NEAR * pow(FROXEL_RATIO, uEnd);
        float distMid = FROXEL_NEAR * pow(FROXEL_RATIO, uMid);
        float sliceLen = max(distEnd - prevDist, 0.02);
        prevDist = distEnd;

        float3 wp = camWorldPos + worldRay * distMid;

        // Height falloff relative to camera elevation (thicker mist hugging valleys/ground, clearer skyward).
        float relY = max(wp.y - (camWorldPos.y - 1.5), 0.0);
        float heightFactor = exp(-relY * (0.04 + HeightFalloff * 0.16));

        // Drifting 3D animated mist clouds.
        float noiseMod = 1.0;
        if (NoiseFlow > 0.01)
        {
            float3 windPos = wp * 0.065 + float3(ElapsedTime * 0.12, ElapsedTime * 0.02, -ElapsedTime * 0.08);
            float n = ValueNoise3D(windPos);
            noiseMod = lerp(1.0, 0.45 + 1.15 * n, saturate(NoiseFlow));
        }

        // Gentle near-camera clear zone (0.5m..4m) so characters up close stay crisp and luminous.
        float nearFade = smoothstep(1.2, 7.5, distMid);
        float sigmaT = max(Density, 0.0) * 0.013 * heightFactor * noiseMod * nearFade;

        // Ambient + Sun Mie scattering
        float3 localScatter = (baseFogLin + sunScatterLin) * sigmaT;

        // Inject our 3 draggable 3D Virtual Studio Rig Lights into the 3D volume (volumetric light orbs in fog!).
        if (LightScatter > 0.01 && distMid < 45.0)
        {
            [unroll] for (int li = 0; li < 3; ++li)
            {
                if (rigCol[li].a > 0.001)
                {
                    float rad = max(rigPos[li].w * 1.4, 1.5);
                    float3 diff = wp - rigPos[li].xyz;
                    float distSq = dot(diff, diff);
                    if (distSq < rad * rad)
                    {
                        float att = 1.0 - sqrt(distSq) / rad;
                        att = att * att;
                        float3 lLin = rigCol[li].rgb * rigCol[li].rgb;
                        localScatter += lLin * (rigCol[li].a * LightScatter * 0.28 * att * max(sigmaT, 0.004 * Density));
                    }
                }
            }
        }

        float stepTrans = exp(-sigmaT * sliceLen);
        float3 stepInteg = (localScatter / max(sigmaT, 1e-5)) * (1.0 - stepTrans);
        accumLight += transmittance * stepInteg;
        transmittance = max(transmittance * stepTrans, minTrans);

        OutFroxel[uint3(tid.xy, z)] = float4(accumLight, transmittance);
    }
}
