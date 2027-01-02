// SMSM Shared FF14 G-Buffer, Camera Reconstruction & Procedural Noise Helpers (SM5.0)
// Included by studio_fx_compute, weather_rain_compute, eave_anchors_compute, ssr_compute, roof_temporal.

#ifndef SMSM_FF14_COMMON_HLSLI
#define SMSM_FF14_COMMON_HLSLI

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

struct DecodedMaterial
{
    bool  IsUnlit;
    bool  IsHair;
    bool  IsSkin;
    bool  HasValidMatId; // F08: true only when both MaterialTex and ShaderTypeTable are bound
    bool  IsEnvironment; // FF14 7.x G-Buffer bit 7: bg.shpk & terrain.shpk write MatId >= 128; character.shpk writes MatId 32..63!
    float Roughness;
    float Metallic;
    float Wetness;
    uint  MatId;
};

float3 Ff14ReconstructViewPos(
    float2 uv,
    float rawDepth,
    float4 invProj0,
    float4 invProj1,
    float4 invProj2,
    float4 invProj3)
{
    float d = max(rawDepth, 1e-6);
    float4 clip = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, d, 1.0);
    float w = dot(invProj3, clip);
    return float3(dot(invProj0, clip), dot(invProj1, clip), dot(invProj2, clip)) / (abs(w) > 1e-6 ? w : 1e-6);
}

float3 Ff14ViewToWorldPos(float3 vp, float4 invView0, float4 invView1, float4 invView2)
{
    float4 v4 = float4(vp, 1.0);
    return float3(dot(invView0, v4), dot(invView1, v4), dot(invView2, v4));
}

bool Ff14ProjectViewToUV(float3 vp, float4 proj0, float4 proj1, float4 proj3, out float2 uv)
{
    float4 p = float4(vp, 1.0);
    float x = dot(proj0, p);
    float y = dot(proj1, p);
    float w = dot(proj3, p);
    if (w <= 1e-4)
    {
        uv = 0.0;
        return false;
    }
    float2 ndc = float2(x, y) / w;
    uv = float2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
    return all(uv > 0.002) && all(uv < 0.998);
}

float Ff14Ign(float2 p)
{
    return frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715))));
}

float Ff14Hash21W(float2 p)
{
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

// 32-bit integer PCG hash: zero float32 frac/sin precision striping at large world coordinates.
uint Ff14PcgHash3(int3 v)
{
    uint h = (uint)v.x * 747796405u + (uint)v.y * 2891336453u + (uint)v.z * 1181783497u + 277803737u;
    h = ((h >> ((h >> 28u) + 4u)) ^ h) * 277803737u;
    return (h >> 22u) ^ h;
}

float Ff14ValueNoise2W(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(
        lerp(Ff14Hash21W(i), Ff14Hash21W(i + float2(1, 0)), f.x),
        lerp(Ff14Hash21W(i + float2(0, 1)), Ff14Hash21W(i + float2(1, 1)), f.x),
        f.y);
}

#endif // SMSM_FF14_COMMON_HLSLI
