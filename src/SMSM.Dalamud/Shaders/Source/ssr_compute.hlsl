// SMSM r12 — Half-Resolution Compute Screen-Space Reflections (SSR) & Rain Wet Ground (cs_5_0)
// Uses FF14's live Linear HDR (t0), Depth (t1), World Normal (t2), and CameraParameter (b0).

cbuffer Camera : register(b0)
{
    float4 camera[22]; // 0..2 = View, 14..17 = InvProj, 18..21 = Proj
}

cbuffer SsrParams : register(b1)
{
    float2 InvHalfRes;
    float  Wetness;       // 0..1 effective wetness / reflectivity
    float  MaxDistance;   // Max raymarch distance in meters (e.g. 12..35)
    float  Thickness;     // Hit depth thickness in meters (e.g. 0.4..1.5)
    float  GroundOnly;    // >0.5 = upward-facing wet ground/puddles only; <=0.5 = all surfaces
    float  FresnelPower;  // 2.0..5.0
    float  PuddleScale;   // Organic puddle breakup (0..1)
}

Texture2D<float4> HdrSceneTex : register(t0);
Texture2D<float4> DepthTex    : register(t1);
Texture2D<float4> NormalTex   : register(t2);
SamplerState LinearClamp      : register(s0);

RWTexture2D<float4> OutSsr    : register(u0);

float3 ReconstructViewPos(float2 uv, float rawDepth)
{
    float d = max(rawDepth, 1e-6);
    float4 clip = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, d, 1.0);
    float w = dot(camera[17], clip);
    return float3(dot(camera[14], clip), dot(camera[15], clip), dot(camera[16], clip)) / (abs(w) > 1e-6 ? w : 1e-6);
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
        // Restrict rain reflections to upward-facing wet ground, flagstones, stairs, and roofs.
        surfaceMask = smoothstep(0.62, 0.88, worldNormal.y);
        if (surfaceMask <= 0.005)
        {
            OutSsr[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
            return;
        }
    }

    float3 viewPos = ReconstructViewPos(uv, centerDepth);
    float3 viewNormal = normalize(float3(
        dot(camera[0].xyz, worldNormal),
        dot(camera[1].xyz, worldNormal),
        dot(camera[2].xyz, worldNormal)));

    float3 viewDir = normalize(viewPos); // Camera -> surface
    float3 reflDir = normalize(reflect(viewDir, viewNormal));

    // Don't trace rays pointing back toward the camera.
    float ndotv = saturate(dot(-viewDir, viewNormal));
    float fresnel = lerp(0.08, 1.0, pow(1.0 - ndotv, max(FresnelPower, 1.0)));

    float ign = InterleavedGradientNoise(float2(tid.xy));
    float maxDist = max(MaxDistance, 4.0);
    float thick = max(Thickness, 0.25);

    static const uint STEPS = 24;
    float3 hitColor = 0.0;
    float hitAlpha = 0.0;

    [loop] for (uint i = 1; i <= STEPS; ++i)
    {
        float t = ((float)i - 0.5 + ign * 0.5) / (float)STEPS;
        // Quadratic step spacing: dense near contact points, long reach for distant buildings/lamps.
        float marchDist = maxDist * (t * t);
        float3 rayPos = viewPos + reflDir * marchDist;

        float2 rayUV;
        if (!ProjectViewToUV(rayPos, rayUV))
            break;

        float sceneDepth = DepthTex.SampleLevel(LinearClamp, rayUV, 0.0).x;
        if (sceneDepth <= 0.00015)
            continue;

        float3 scenePos = ReconstructViewPos(rayUV, sceneDepth);
        float rayLen = length(rayPos);
        float sceneLen = length(scenePos);
        float delta = rayLen - sceneLen;

        // Ray crossed behind a visible surface within thickness tolerance -> reflection hit!
        if (delta > 0.02 && delta < thick * (1.0 + t * 2.5))
        {
            float3 sampleRaw = max(HdrSceneTex.SampleLevel(LinearClamp, rayUV, 0.0).rgb, 0.0);
            float3 sampleLin = sampleRaw * sampleRaw;
            float luma = dot(sampleLin, float3(0.2126, 0.7152, 0.0722));
            if (luma > 6.0)
                sampleLin *= (6.0 / luma);

            float2 edge2 = saturate(min(rayUV, 1.0 - rayUV) * 12.0);
            float edgeFade = edge2.x * edge2.y;
            float distFade = saturate(1.0 - t);

            hitColor = sampleLin;
            hitAlpha = edgeFade * distFade * surfaceMask * fresnel * saturate(Wetness);
            break;
        }
    }

    OutSsr[tid.xy] = float4(hitColor, saturate(hitAlpha));
}
