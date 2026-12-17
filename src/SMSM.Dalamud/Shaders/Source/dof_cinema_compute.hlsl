// SMSM r12 — Single-Pass Full-Res Physical Cinema Depth of Field Compute Shader (cs_5_0)
// Operates directly on FF14's sharp, un-blurred HDR scene (t0) + full-res Depth (t1) + CameraParameter (b0).
// Produces crisp polygonal / circular / cat's-eye / soap-bubble / chromatic bokeh with zero pre-blur and zero ghosting.

cbuffer Camera : register(b0)
{
    float4 camera[18]; // camera[14..17] = m_InverseProjectionMatrix
}

cbuffer CinemaDofParams : register(b1)
{
    float2 InvFullRes;       // 1/W, 1/H
    float  FocusDistance;    // Manual focus distance in meters
    float  ApertureScale;    // Blur strength multiplier (e.g. 12..60)
    float  MaxRadiusPx;      // Max bokeh disc radius in full-res pixels (e.g. 12..48)
    float  Blades;           // 0 = Circle, 5/6/8 = Regular Polygon
    float  RotationRad;      // Aperture blade rotation in radians
    float  HighlightBoost;   // HDR highlight bokeh boost (0..20)
    float  CatsEye;          // Optical vignetting near edges (0..1)
    float  RimBubble;        // Vintage soap-bubble rim emphasis (0..1)
    float  ChromaticAb;      // Lateral chromatic aberration on bokeh (0..1)
    float  AutoFocus;        // >0.5 = auto-focus on (FocusX, FocusY)
    float  FocusX;           // Normalized focus X (0..1, default 0.5)
    float  FocusY;           // Normalized focus Y (0..1, default 0.5)
    float2 PadDof;
}

Texture2D<float4> HdrSceneTex : register(t0);
Texture2D<float4> DepthTex    : register(t1);
SamplerState LinearClamp      : register(s0);

RWTexture2D<float4> OutDof    : register(u0);

static const float PI = 3.14159265359;
static const float GOLDEN_ANGLE = 2.39996322973;

float ReconstructLinearDepth(float2 uv, float rawDepth)
{
    if (rawDepth <= 0.00012)
        return 500.0; // Sky / far plane
    float4 clip = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, rawDepth, 1.0);
    float w = dot(camera[17], clip);
    float3 vp = float3(dot(camera[14], clip), dot(camera[15], clip), dot(camera[16], clip)) / (abs(w) > 1e-6 ? w : 1e-6);
    return length(vp);
}

// Signed CoC in pixels: positive = background, negative = foreground, ~0 = in focus.
float ComputeSignedCoC(float dist, float focusDist)
{
    float safeDist = max(dist, 0.15);
    float safeFocus = max(focusDist, 0.15);
    float coc = ((safeDist - safeFocus) / safeDist) * ApertureScale;
    return clamp(coc, -MaxRadiusPx, MaxRadiusPx);
}

// Converts FF14's sqrt-linear HDR into true linear HDR for physically accurate bokeh summation.
float3 ToLinear(float3 c)
{
    float3 x = max(c, 0.0);
    return x * x;
}

float HighlightWeight(float3 linRgb, float boost)
{
    float peak = max(max(linRgb.r, linRgb.g), linRgb.b);
    float h = saturate((peak - 0.55) / 1.8);
    return 1.0 + boost * h * h;
}

[numthreads(8, 8, 1)]
void main(uint3 tid : SV_DispatchThreadID)
{
    uint outW, outH;
    OutDof.GetDimensions(outW, outH);
    if (tid.x >= outW || tid.y >= outH)
        return;

    float2 uv = (float2(tid.xy) + 0.5) * InvFullRes;
    float4 centerRaw = HdrSceneTex.SampleLevel(LinearClamp, uv, 0.0);
    float centerDepthRaw = DepthTex.SampleLevel(LinearClamp, uv, 0.0).x;
    float centerDist = ReconstructLinearDepth(uv, centerDepthRaw);

    float focusDist = FocusDistance;
    if (AutoFocus > 0.5)
    {
        float2 focusUV = saturate(float2(FocusX, FocusY));
        float fDepth = DepthTex.SampleLevel(LinearClamp, focusUV, 0.0).x;
        focusDist = clamp(ReconstructLinearDepth(focusUV, fDepth), 0.4, 80.0);
    }

    float centerCoc = ComputeSignedCoC(centerDist, focusDist);
    float absCenterCoc = abs(centerCoc);

    // Compute local max gather radius: check 4 cardinal probes so foreground blur can softly spill over sharp background.
    float gatherRadius = absCenterCoc;
    if (gatherRadius < MaxRadiusPx * 0.5)
    {
        float2 probeStep = InvFullRes * (MaxRadiusPx * 0.65);
        [unroll] for (int p = 0; p < 4; ++p)
        {
            float2 dir = (p == 0) ? float2(1, 0) : (p == 1) ? float2(-1, 0) : (p == 2) ? float2(0, 1) : float2(0, -1);
            float2 puv = saturate(uv + dir * probeStep);
            float pd = ReconstructLinearDepth(puv, DepthTex.SampleLevel(LinearClamp, puv, 0.0).x);
            float pcoc = ComputeSignedCoC(pd, focusDist);
            // Foreground (negative CoC) can spill onto background.
            if (pcoc < -1.0 && pd < centerDist)
                gatherRadius = max(gatherRadius, abs(pcoc));
        }
    }

    // Fast path: pixel is completely in focus and no foreground blur spills onto it.
    if (gatherRadius < 0.75)
    {
        OutDof[tid.xy] = float4(centerRaw.rgb, 0.0);
        return;
    }

    // Per-pixel interleaved gradient noise jitters spiral phase so taps never form rigid dandelion/sunflower grids.
    float ign = frac(52.9829189 * frac(dot(float2(tid.xy), float2(0.06711056, 0.00583715))));
    float radialJitter = (ign - 0.5) * 0.65;

    // Screen-space radial direction for cat's-eye optical vignetting near corners.
    float2 screenPos = (uv - 0.5) * 2.0;
    float edgeDist = saturate(length(screenPos));
    float2 radialDir = edgeDist > 1e-4 ? (screenPos / edgeDist) : float2(1.0, 0.0);
    float catsEyeFactor = saturate(CatsEye) * edgeDist * edgeDist;

    float3 linAccum = 0.0;
    float weightSum = 0.0;

    // Anchor center pixel when near focus; let deeply out-of-focus bokeh form flat or hollow soap-bubble discs.
    float3 centerLin = ToLinear(centerRaw.rgb);
    float centerWeight = (absCenterCoc < 2.0) ? 1.0 : lerp(0.5, 0.15, saturate(RimBubble));
    float centerHW = centerWeight * HighlightWeight(centerLin, HighlightBoost);
    linAccum += centerLin * centerHW;
    weightSum += centerHW;

    static const uint SAMPLE_COUNT = 64;
    float ca = saturate(ChromaticAb);
    float rim = saturate(RimBubble);

    [loop] for (uint i = 0; i < SAMPLE_COUNT; ++i)
    {
        float fi = max((float)i + 0.5 + radialJitter, 0.1);
        float rNorm = saturate(sqrt(fi / (float)SAMPLE_COUNT));
        float theta = ((float)i + 0.5) * GOLDEN_ANGLE + RotationRad + (Blades < 3.0 ? ign * 2.0 * PI : 0.0);

        // Crisp regular-polygon aperture shaping (0 = circle, 5/6/8 = pentagon/hexagon/octagon).
        float polyScale = 1.0;
        if (Blades >= 3.0)
        {
            float sector = (2.0 * PI) / Blades;
            float halfSector = 0.5 * sector;
            float localAngle = fmod(theta + 100.0 * PI, sector) - halfSector;
            polyScale = cos(halfSector) / max(cos(localAngle), 0.25);
        }

        float2 disk;
        sincos(theta, disk.y, disk.x);
        disk *= (rNorm * polyScale);

        // Cat's-eye optical vignetting near screen edges.
        if (catsEyeFactor > 0.001)
        {
            float vigDist = length(disk - radialDir * (0.52 * catsEyeFactor));
            if (vigDist > 1.02)
                continue;
            float radialProj = dot(disk, radialDir);
            disk -= radialDir * (radialProj * 0.25 * catsEyeFactor);
        }

        float2 offsetPx = disk * gatherRadius;
        float tapDistPx = length(offsetPx);
        float2 sampleUV = saturate(uv + offsetPx * InvFullRes);

        float sampleDepthRaw = DepthTex.SampleLevel(LinearClamp, sampleUV, 0.0).x;
        float sampleDist = ReconstructLinearDepth(sampleUV, sampleDepthRaw);
        float sampleCoc = ComputeSignedCoC(sampleDist, focusDist);
        float absSampleCoc = abs(sampleCoc);

        // Scatter-as-gather depth occlusion rule (prevents sharp foreground character from bleeding into background!):
        // - Background sample (farther than center): only contributes if its own CoC reaches us AND center is also blurred.
        // - Foreground sample (closer than center): contributes if its own CoC reaches us.
        float w = 0.0;
        if (sampleDist >= centerDist - 0.12)
        {
            float reach = saturate((absSampleCoc - tapDistPx + 1.25) * 0.8);
            float centerAllow = saturate((absCenterCoc - 0.5) * 0.65);
            w = reach * centerAllow;
        }
        else
        {
            w = saturate((absSampleCoc - tapDistPx + 1.25) * 0.8);
        }

        if (w <= 0.001)
            continue;

        float3 sRaw = HdrSceneTex.SampleLevel(LinearClamp, sampleUV, 0.0).rgb;

        // Lateral chromatic aberration on out-of-focus bokeh edges.
        if (ca > 0.005 && absSampleCoc > 2.5)
        {
            float caShift = ca * 0.16 * rNorm;
            float2 uvR = saturate(uv + offsetPx * (1.0 + caShift) * InvFullRes);
            float2 uvB = saturate(uv + offsetPx * (1.0 - caShift) * InvFullRes);
            sRaw.r = HdrSceneTex.SampleLevel(LinearClamp, uvR, 0.0).r;
            sRaw.b = HdrSceneTex.SampleLevel(LinearClamp, uvB, 0.0).b;
        }

        float3 sLin = ToLinear(sRaw);

        // Soap-bubble vintage rim emphasis: apply primarily to bright highlights so dark background NPCs stay creamy.
        float sLuma = dot(sLin, float3(0.2126, 0.7152, 0.0722));
        float rimHighlight = saturate((sLuma - 0.35) * 1.2);
        float rimW = lerp(1.0, 0.55, rim * rimHighlight * (1.0 - rNorm))
                   + rim * rimHighlight * 2.4 * smoothstep(0.72, 0.96, rNorm);

        float hw = w * rimW * HighlightWeight(sLin, HighlightBoost);
        linAccum += sLin * hw;
        weightSum += hw;
    }

    float3 outSqrt = sqrt(max(linAccum / max(weightSum, 1e-5), 0.0));
    // Store gatherRadius in alpha so the tent post-filter smooths only out-of-focus bokeh and keeps sharp subjects untouched.
    OutDof[tid.xy] = float4(outSqrt, gatherRadius);
}
