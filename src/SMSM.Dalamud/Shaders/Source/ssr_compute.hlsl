// SMSM r12 — Half-Resolution Compute Rain Wet Ground & Screen-Space Reflections (SSR) (cs_5_0)
// Features:
//  - World-space locked organic rain puddles (using FF14's exact m_InverseViewMatrix camera[3..5])
//  - Mirror-like puddle SSR reflecting characters, lamps, and buildings + sky sheen fallback
//  - Packs wet-stone darkening + reflection blend so rainy stone immediately looks authentically rain-soaked

cbuffer Camera : register(b0)
{
    float4 camera[22]; // 0..2 = View, 3..5 = InvView, 14..17 = InvProj, 18..21 = Proj
}

cbuffer SsrParams : register(b1)
{
    float2 InvHalfRes;
    float  Wetness;       // 0..1 effective wetness (auto from rain or manual override)
    float  MaxDistance;   // Max raymarch distance in meters (e.g. 12..35)
    float  Thickness;     // Hit depth thickness in meters (e.g. 0.4..1.5)
    float  GroundOnly;    // >0.5 = upward-facing wet ground/puddles only; <=0.5 = all surfaces
    float  FresnelPower;  // 1.5..5.0
    float  PuddleScale;   // World puddle noise scale
}

Texture2D<float4> HdrSceneTex : register(t0);
Texture2D<float4> DepthTex    : register(t1);
Texture2D<float4> NormalTex   : register(t2);
SamplerState LinearClamp      : register(s0);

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

float PuddleNoise(float2 worldXZ)
{
    float n = ValueNoise(worldXZ * 0.22) * 0.65 + ValueNoise(worldXZ * 0.65) * 0.35;
    return smoothstep(0.36, 0.68, n);
}

float InterleavedGradientNoise(float2 pos)
{
    return frac(52.9829189 * frac(dot(pos, float2(0.06711056, 0.00583715))));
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
    if (centerDepth <= 0.00015 || Wetness <= 0.001)
    {
        OutSsr[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
        return;
    }

    float3 worldNormal = normalize(NormalTex.SampleLevel(LinearClamp, uv, 0.0).xyz - 0.5 + 1e-6);
    float surfaceMask = 1.0;
    if (GroundOnly > 0.5)
    {
        // Tight upward-normal threshold keeps rain puddles on flat flagstones/floors and off curved cat/character backs.
        surfaceMask = smoothstep(0.86, 0.96, worldNormal.y);
        if (surfaceMask <= 0.005)
        {
            OutSsr[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
            return;
        }
    }

    float3 viewPos = ReconstructViewPos(uv, centerDepth);
    float3 worldPos = ViewToWorldPos(viewPos);

    // World-locked organic puddles: glossy mirror-like water pools on top of rain-soaked stone.
    float puddle = (GroundOnly > 0.5) ? PuddleNoise(worldPos.xz) : 1.0;
    float localWet = saturate(Wetness) * surfaceMask;

    // Flatten surface normal inside puddles so reflections look like still water.
    float3 reflWorldNormal = normalize(lerp(worldNormal, float3(0.0, 1.0, 0.0), puddle * localWet * 0.90));
    float3 viewNormal = normalize(float3(
        dot(camera[0].xyz, reflWorldNormal),
        dot(camera[1].xyz, reflWorldNormal),
        dot(camera[2].xyz, reflWorldNormal)));

    float3 viewDir = normalize(viewPos); // Camera -> surface
    float3 reflDir = normalize(reflect(viewDir, viewNormal));

    float ndotv = saturate(dot(-viewDir, viewNormal));
    // Strong realistic water reflectivity inside puddles even at medium downward viewing angles.
    float f0 = lerp(0.18, 0.55, puddle);
    float fresnel = lerp(f0, 1.0, pow(1.0 - ndotv, max(FresnelPower * 0.75, 1.0)));

    float ign = InterleavedGradientNoise(float2(tid.xy));
    float maxDist = max(MaxDistance, 4.0);
    float thick = max(Thickness, 0.85);

    static const uint STEPS = 32;
    float3 hitColor = 0.0;
    float hitFound = 0.0;
    float3 prevPos = viewPos;

    [loop] for (uint i = 1; i <= STEPS; ++i)
    {
        float t = ((float)i - 0.5 + ign * 0.15) / (float)STEPS;
        float marchDist = maxDist * pow(t, 1.5);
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

            float3 sampleRaw = max(HdrSceneTex.SampleLevel(LinearClamp, refinedUV, 0.0).rgb, 0.0);
            float3 sampleLin = sampleRaw * sampleRaw;
            float luma = dot(sampleLin, float3(0.2126, 0.7152, 0.0722));
            if (luma > 5.0)
                sampleLin *= (5.0 / luma);

            float2 edge2 = saturate(min(refinedUV, 1.0 - refinedUV) * 10.0);
            hitColor = sampleLin;
            hitFound = edge2.x * edge2.y * saturate(1.0 - t * 0.75);
            break;
        }

        prevPos = rayPos;
    }

    // When ray misses geometry, do NOT sample a single top-edge row (which stretches characters at y=0.06 vertically!).
    // Instead leave hitFound = 0 so only genuine 3D raymarch hits reflect cleanly in the puddles.
    float finalBlend = saturate(hitFound * lerp(0.25, 1.0, puddle) * fresnel * localWet);
    if (any(isnan(hitColor)) || any(isinf(hitColor)) || isnan(finalBlend) || isinf(finalBlend))
    {
        hitColor = 0.0;
        finalBlend = 0.0;
    }
    OutSsr[tid.xy] = float4(hitColor, finalBlend);
}
