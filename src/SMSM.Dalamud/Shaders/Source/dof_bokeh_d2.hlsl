// SMSM r12 — GPose Cinema Physical Bokeh (D2) for 00f2b6068017c6c6 (DepthOfFieldDiscBlur).
// Preserves 100% backward compatibility with r11.1 D1 / vanilla modes when IniParams[1].x < 0.5.
//
// IniParams (t120) layout:
//   Row 1: x = D2 enable (0/1), y = aperture blades (0=circle, 5/6/8=polygon),
//          z = blade rotation (rad), w = radius scale (0.5..1.8)
//   Row 2: x = highlight boost (0..40), y = cat's-eye optical vignetting (0..1),
//          z = soap-bubble rim emphasis (0..1), w = bokeh chromatic aberration (0..1)
//   Row 6: y = legacy D1 level (0/1/2), z = D0 purple diagnostic (0/1)

cbuffer Viewport : register(b0) { float4 viewport[2]; }
SamplerState inputSampler : register(s0);
Texture2D<float4> inputTexture : register(t0);
Texture1D<float4> IniParams : register(t120);

static const float PI = 3.14159265359;
static const float GOLDEN_ANGLE = 2.39996322973;

static const float4 rings[4] = {
    float4(3.771236, 3.000000, 4.000000, 0.250000),
    float4(10.000000, 2.000000, 4.500000, 0.222222),
    float4(10.917875, 2.500000, 5.500000, 0.181818),
    float4(10.917875, 2.500000, 5.500000, 0.181818)
};

float RingWeight(float alpha, float4 ring)
{
    return saturate((rcp(1.000100 - alpha) + ring.z - ring.x) * ring.w);
}

float SmoothRingWeight(float alpha, float rNorm)
{
    float rx = lerp(3.771236, 10.917875, rNorm);
    float rz = lerp(4.000000, 5.500000, rNorm);
    float rw = lerp(0.250000, 0.181818, rNorm);
    return saturate((rcp(1.000100 - alpha) + rz - rx) * rw);
}

// 1 for ordinary values; up to 1 + k for bright lights. u = c/(1+c) keeps it HDR scale-tolerant.
float HighlightWeight(float3 rgb, float k)
{
    float peak = max(max(rgb.r, rgb.g), rgb.b);
    float u = max(peak, 0.0) / (1.0 + max(peak, 0.0));
    float h = saturate((u - 0.42) / 0.38);
    return 1.0 + k * h * h;
}

float2 ClampViewportUV(float2 uv)
{
    return min(saturate(uv) * viewport[0].xy, viewport[0].zw);
}

float4 main(float4 position : SV_POSITION0,
    float4 uv0 : TEXCOORD0, float4 uv1 : TEXCOORD1,
    float4 uv2 : TEXCOORD2, float4 uv3 : TEXCOORD3,
    float4 uv4 : TEXCOORD4, float4 uv5 : TEXCOORD5,
    float4 uv6 : TEXCOORD6, float4 uv7 : TEXCOORD7) : SV_TARGET0
{
    float4 taps[8] = {uv0, uv1, uv2, uv3, uv4, uv5, uv6, uv7};
    float4 d2Shape = IniParams.Load(int2(1, 0));
    float4 d2Optics = IniParams.Load(int2(2, 0));
    float4 controls = IniParams.Load(int2(6, 0));
    float4 result;

    if (d2Shape.x > 0.5)
    {
        // Recover exact center UV and aspect-corrected blur radius from the game's 16 symmetric taps.
        float2 centerUV = 0.0;
        [unroll] for (uint c = 0; c < 8; ++c)
            centerUV += taps[c].xy + taps[c].zw;
        centerUV *= (1.0 / 16.0);

        float2 maxRadius = float2(1e-5, 1e-5);
        [unroll] for (uint r = 0; r < 8; ++r)
        {
            maxRadius = max(maxRadius, abs(taps[r].xy - centerUV));
            maxRadius = max(maxRadius, abs(taps[r].zw - centerUV));
        }

        float blades = d2Shape.y;
        float rotation = d2Shape.z;
        float radiusScale = clamp(d2Shape.w, 0.4, 2.0);
        float highlightK = max(d2Optics.x, 0.0);
        float catsEye = saturate(d2Optics.y);
        float rimBubble = saturate(d2Optics.z);
        float caStrength = saturate(d2Optics.w);

        float2 effRadius = maxRadius * radiusScale;

        // Screen-space radial direction for cat's-eye optical vignetting near frame edges.
        float2 screenPos = (centerUV - 0.5) * 2.0;
        float edgeDist = saturate(length(screenPos));
        float2 radialDir = edgeDist > 1e-4 ? (screenPos / edgeDist) : float2(1.0, 0.0);
        float catsEyeFactor = catsEye * edgeDist * edgeDist;

        // 36-tap Vogel spiral physical aperture kernel.
        static const uint SAMPLE_COUNT = 36;
        float3 colourSum = 0.0;
        float colourWeightSum = 0.001;
        float alphaSum = 0.0;
        float alphaWeightSum = 0.001;

        // Always anchor center sample so in-focus regions remain razor sharp.
        float4 centerSample = inputTexture.SampleLevel(inputSampler, ClampViewportUV(centerUV), 0.0);
        float centerW = SmoothRingWeight(centerSample.w, 0.0) * 1.5;
        float centerCW = centerW * HighlightWeight(centerSample.rgb, highlightK);
        colourSum += centerSample.rgb * centerCW;
        colourWeightSum += centerCW;
        alphaSum += centerSample.w * centerW;
        alphaWeightSum += centerW;

        [loop] for (uint i = 0; i < SAMPLE_COUNT; ++i)
        {
            float fi = (float)i + 0.5;
            float rNorm = sqrt(fi / (float)SAMPLE_COUNT);
            float theta = fi * GOLDEN_ANGLE + rotation;

            // Optional regular-polygon aperture shaping (5/6/8 blades).
            float polyScale = 1.0;
            if (blades >= 3.0)
            {
                float sector = (2.0 * PI) / blades;
                float halfSector = 0.5 * sector;
                float localAngle = fmod(theta + 10.0 * PI, sector) - halfSector;
                polyScale = cos(halfSector) / max(cos(localAngle), 0.25);
            }

            float2 disk;
            sincos(theta, disk.y, disk.x);
            disk *= (rNorm * polyScale);

            // Cat's-eye optical vignetting: softly clip/compress the aperture along screen radial axis.
            float catsEyeMask = 1.0;
            if (catsEyeFactor > 0.001)
            {
                float radialProj = dot(disk, radialDir);
                // Shift & squeeze the pupil to form a natural lemon/cat's-eye disc near corners.
                float vigDist = length(disk - radialDir * (0.45 * catsEyeFactor));
                catsEyeMask = saturate((1.08 - vigDist) * 6.0);
                disk -= radialDir * (radialProj * 0.22 * catsEyeFactor);
            }

            float2 offset = disk * effRadius;
            float2 sampleUV = ClampViewportUV(centerUV + offset);
            float4 s = inputTexture.SampleLevel(inputSampler, sampleUV, 0.0);

            // Optional lateral chromatic aberration on out-of-focus bokeh edges.
            float3 rgb = s.rgb;
            if (caStrength > 0.005 && s.w > 0.15)
            {
                float caAmt = caStrength * 0.12 * rNorm;
                float2 uvR = ClampViewportUV(centerUV + offset * (1.0 + caAmt));
                float2 uvB = ClampViewportUV(centerUV + offset * (1.0 - caAmt));
                rgb.r = inputTexture.SampleLevel(inputSampler, uvR, 0.0).r;
                rgb.b = inputTexture.SampleLevel(inputSampler, uvB, 0.0).b;
            }

            float cocW = SmoothRingWeight(s.w, rNorm) * catsEyeMask;

            // Optional soap-bubble / vintage lens rim emphasis on outer aperture ring.
            float rimW = 1.0 + rimBubble * 1.8 * smoothstep(0.62, 0.98, rNorm);

            float cw = cocW * rimW * HighlightWeight(rgb, highlightK);
            colourSum += rgb * cw;
            colourWeightSum += cw;
            alphaSum += s.w * cocW;
            alphaWeightSum += cocW;
        }

        result = float4(colourSum / colourWeightSum, alphaSum / alphaWeightSum);
    }
    else if (controls.y > 0.5)
    {
        // Legacy r11.1 D1 highlight bokeh.
        float k = controls.y > 1.5 ? 16.0 : 6.0;
        float3 colour = 0;
        float colourWeight = 0.001;
        float alphaTotal = 0;
        float alphaWeight = 0.001;
        [loop] for (uint i = 0; i < 8; ++i)
        {
            float4 ring = rings[i >> 1];
            float4 uv = min(saturate(taps[i]) * viewport[0].xyxy, viewport[0].zwzw);
            float4 a = inputTexture.Sample(inputSampler, uv.xy);
            float4 b = inputTexture.Sample(inputSampler, uv.zw);
            float wa = RingWeight(a.w, ring) * ring.y;
            float wb = RingWeight(b.w, ring) * ring.y;
            float ca = wa * HighlightWeight(a.rgb, k), cb = wb * HighlightWeight(b.rgb, k);
            colour += a.rgb * ca + b.rgb * cb;
            colourWeight += ca + cb;
            alphaTotal += a.w * wa + b.w * wb;
            alphaWeight += wa + wb;
        }
        result = float4(colour / colourWeight, alphaTotal / alphaWeight);
    }
    else
    {
        // Game order: mad(sample, w*y, total) per tap, weight sum starts at 0.001.
        float4 total = 0;
        float weightSum = 0.001;
        [loop] for (uint i = 0; i < 8; ++i)
        {
            float4 ring = rings[i >> 1];
            float4 uv = min(saturate(taps[i]) * viewport[0].xyxy, viewport[0].zwzw);
            float4 a = inputTexture.Sample(inputSampler, uv.xy);
            float wa = RingWeight(a.w, ring);
            float4 partial = a * (wa * ring.y) + total;
            float partialWeight = wa * ring.y + weightSum;
            float4 b = inputTexture.Sample(inputSampler, uv.zw);
            float wb = RingWeight(b.w, ring);
            total = b * (wb * ring.y) + partial;
            weightSum = wb * ring.y + partialWeight;
        }
        result = total / weightSum;
    }

    if (controls.z > 0.5)
        result.rgb = result.rgb * float3(1.0, 0.25, 1.0) + float3(0.08, 0.0, 0.08);

    return result;
}
