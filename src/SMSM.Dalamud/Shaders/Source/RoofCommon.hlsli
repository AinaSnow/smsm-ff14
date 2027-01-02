// SMSM Shared FF14 3D Top-Down RoofMap Projection & Logit Height Decode Helpers (SM5.0)
// Supports native 256x256 B8G8R8A8_UNORM and redirected 2048x2048 R16G16_UNORM / RGBA16F targets.

#ifndef SMSM_ROOF_COMMON_HLSLI
#define SMSM_ROOF_COMMON_HLSLI

// Exact inverse-sigmoid decode from FF14 weather.shpk PS0: 0.5 - log2(1/raw - 1) * 0.069315.
// Clamps to [1e-5, 0.99999] to preserve full 16-bit R16G16_UNORM range (1/65535 ~= 1.53e-5) without NaN/Inf.
float Ff14DecodeRoofLogit(float2 rawRg, float2 chWeights)
{
    float2 r = clamp(rawRg, 1e-5, 0.99999);
    float2 dec = 0.5 - log2(1.0 / r - 1.0) * 0.069315;
    return (dot(chWeights, chWeights) > 1e-4) ? dot(chWeights, dec) : dec.x;
}

bool Ff14ProjectViewToRoof(
    float3 viewPos,
    float4 rm0,
    float4 rm1,
    float4 rm2,
    float4 rm3,
    float margin,
    out float3 rCoord)
{
    float4 camV = float4(viewPos, 1.0);
    float4 rc = float4(dot(rm0, camV), dot(rm1, camV), dot(rm2, camV), dot(rm3, camV));
    if (abs(rc.w) <= 1e-5)
    {
        rCoord = 0.0;
        return false;
    }
    rCoord = (rc.xyz / rc.w) * float3(0.5, -0.5, 1.0) + float3(0.5, 0.5, 0.0);
    return all(rCoord.xy > margin) && all(rCoord.xy < (1.0 - margin));
}

bool Ff14WorldToRoofCoord(
    float3 wp,
    bool usePrevCam,
    float4 curV0,
    float4 curV1,
    float4 curV2,
    float4 prevV0,
    float4 prevV1,
    float4 prevV2,
    float4 rm0,
    float4 rm1,
    float4 rm2,
    float4 rm3,
    float margin,
    out float3 rCoord)
{
    float4 w4 = float4(wp, 1.0);
    float3 vp = usePrevCam
        ? float3(dot(prevV0, w4), dot(prevV1, w4), dot(prevV2, w4))
        : float3(dot(curV0, w4), dot(curV1, w4), dot(curV2, w4));
    return Ff14ProjectViewToRoof(vp, rm0, rm1, rm2, rm3, margin, rCoord);
}

// Shared cross-cell parabolic wind deflection for eave water streams, falling droplets,
// and synchronized puddle impact ripples (mirrors EaveAnchorPlan.ComputeWindDeflectionXZ).
float2 EaveWindOffsetXZ(float2 windXZ, float fallSeconds)
{
    float t = max(fallSeconds, 0.0);
    float2 off = windXZ * (0.14 * t * t + 0.08 * t);
    float len = length(off);
    if (len > 0.62)
        off *= (0.62 / len);
    return off;
}

#endif // SMSM_ROOF_COMMON_HLSLI
