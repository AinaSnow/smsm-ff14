// SMSM r12 Phase 3 — Half-Resolution 3D View-Space SSGI + Contact SSAO Compute Shader (cs_5_0)
// Uses FF14's live G-Buffer Depth (t1), G-Buffer Normal (t2), CameraParameter (b0),
// and Linear HDR Scene Color (t0) captured right before ToneMapping.

cbuffer Camera : register(b0)
{
    float4 camera[18]; // camera[0..2] = m_ViewMatrix, camera[14..17] = m_InverseProjectionMatrix
}

cbuffer SsgiParams : register(b1)
{
    float2 InvHalfRes;      // 1 / halfWidth, 1 / halfHeight
    float  RadiusPx;        // Screen-space trace radius in full-res pixels (e.g. 72)
    float  MaxDistance;     // Max 3D world/view interaction distance in meters (e.g. 4.5)
    float  BounceIntensity; // Indirect bounce multiplier
    float  AoIntensity;     // Contact AO multiplier
    uint   FrameIndex;      // Temporal phase jitter
    float  Thickness;       // Depth thickness rejection in meters (e.g. 1.2)
}

Texture2D<float4> HdrSceneTex : register(t0);
Texture2D<float4> DepthTex    : register(t1);
Texture2D<float4> NormalTex   : register(t2);
SamplerState LinearClamp      : register(s0);

RWTexture2D<float4> OutSsgi   : register(u0);

static const float PI = 3.14159265359;

float3 ReconstructViewPos(float2 uv, float depth)
{
    float d = max(depth, 1e-6);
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

float InterleavedGradientNoise(float2 pos)
{
    return frac(52.9829189 * frac(dot(pos, float2(0.06711056, 0.00583715))));
}

[numthreads(8, 8, 1)]
void main(uint3 tid : SV_DispatchThreadID)
{
    uint outW, outH;
    OutSsgi.GetDimensions(outW, outH);
    if (tid.x >= outW || tid.y >= outH)
        return;

    float2 uv = (float2(tid.xy) + 0.5) * InvHalfRes;
    float centerDepth = DepthTex.SampleLevel(LinearClamp, uv, 0.0).x;

    // Sky / far-plane early out: no indirect bounce, zero occlusion (occ = 0).
    if (centerDepth <= 0.00015)
    {
        OutSsgi[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
        return;
    }

    float3 viewPos = ReconstructViewPos(uv, centerDepth);
    float3 viewNormal = ReconstructViewNormal(uv);

    // Per-pixel + temporal interleaved gradient noise (when FrameIndex rotates, Temporal Reprojection
    // accumulates 4x-8x effective samples across frames for path-traced smoothness).
    float2 jitterPos = float2(tid.xy) + float2((FrameIndex & 15u) * 5.588238, ((FrameIndex >> 4) & 15u) * 5.588238);
    float ign = InterleavedGradientNoise(jitterPos);
    float baseAngle = ign * (2.0 * PI);
    float jitterStep = frac(ign * 7.31 + 0.37);

    // Radius in UV units (RadiusPx is specified in full-res pixels; half-res texel = 2 full-res px).
    float2 radiusUV = (RadiusPx * 0.5) * InvHalfRes;
    float maxDist = max(MaxDistance, 0.5);
    float invMaxDist = rcp(maxDist);
    float thick = max(Thickness, 0.25);

    static const uint DIR_COUNT = 8;
    static const uint STEP_COUNT = 4;

    float3 giAccum = 0.0;
    float aoAccum = 0.0;
    float weightSum = 0.0;

    [loop] for (uint d = 0; d < DIR_COUNT; ++d)
    {
        float angle = baseAngle + (float)d * ((2.0 * PI) / (float)DIR_COUNT);
        float2 dir2D;
        sincos(angle, dir2D.y, dir2D.x);

        float maxHorizon = 0.0;

        [unroll] for (uint s = 0; s < STEP_COUNT; ++s)
        {
            // Quadratic step distribution puts more samples close for crisp contact AO + far for GI bounce.
            float t = ((float)s + 0.35 + 0.55 * jitterStep) / (float)STEP_COUNT;
            float rFrac = t * t;
            float2 sampleUV = uv + dir2D * (radiusUV * rFrac);

            if (any(sampleUV < 0.002) || any(sampleUV > 0.998))
                continue;

            float sampleDepth = DepthTex.SampleLevel(LinearClamp, sampleUV, 0.0).x;
            if (sampleDepth <= 0.00015)
                continue;

            float3 samplePos = ReconstructViewPos(sampleUV, sampleDepth);
            float3 delta = samplePos - viewPos;
            float distSq = dot(delta, delta);
            if (distSq < 1e-5)
                continue;

            float dist = sqrt(distSq);
            if (dist > maxDist)
                continue;

            float3 dir3D = delta / dist;
            float ndotd = dot(viewNormal, dir3D);
            if (ndotd <= 0.08)
                continue;

            // Distance & thickness falloff so distant background never bleeds across foreground edges.
            float distFalloff = saturate(1.0 - dist * invMaxDist);
            distFalloff *= distFalloff;
            float horizon = saturate((ndotd - 0.08) / 0.92) * distFalloff;

            // Contact AO tracks the highest horizon along each ray direction.
            maxHorizon = max(maxHorizon, horizon);

            // Indirect bounce: FF14 sInput is sqrt-linear, so square to true linear HDR before gathering!
            float3 sampleNormal = ReconstructViewNormal(sampleUV);
            float facing = saturate(dot(sampleNormal, -dir3D) * 0.75 + 0.25);
            float3 sampleRaw = max(HdrSceneTex.SampleLevel(LinearClamp, sampleUV, 0.0).rgb, 0.0);
            float3 sampleLin = sampleRaw * sampleRaw;

            // Gently enhance bounce chroma so colored lights/materials transfer rich tint instead of flat gray.
            float sampleLuma = dot(sampleLin, float3(0.2126, 0.7152, 0.0722));
            sampleLin = max(lerp(sampleLuma.xxx, sampleLin, 1.35), 0.0);

            // Clamp extreme HDR fireflies while keeping saturated colored light (torches, stained glass, spells).
            if (sampleLuma > 6.0)
                sampleLin *= (6.0 / sampleLuma);

            float thickWeight = saturate(1.0 - max(dist - thick, 0.0) / maxDist);
            giAccum += sampleLin * (horizon * facing * thickWeight);
            weightSum += 1.0;
        }

        aoAccum += maxHorizon;
    }

    float aoNorm = aoAccum / (float)DIR_COUNT;
    float occlusion = saturate(aoNorm * AoIntensity);

    float3 gi = (giAccum / max((float)(DIR_COUNT * STEP_COUNT) * 0.25, 1.0)) * BounceIntensity;

    // Fade smoothly near screen borders to hide screen-space edge cutoff.
    float2 edgeFade2 = saturate(min(uv, 1.0 - uv) * 16.0);
    float edgeFade = edgeFade2.x * edgeFade2.y;
    gi *= edgeFade;

    float4 packed = float4(gi, occlusion);
    if (any(isnan(packed)) || any(isinf(packed)))
        packed = float4(0.0, 0.0, 0.0, 0.0);

    OutSsgi[tid.xy] = packed;
}
