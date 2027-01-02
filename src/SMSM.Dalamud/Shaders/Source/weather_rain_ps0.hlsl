// SMSM r18 — FF14 weather.shpk[ps0] (Hash 572601c84b1b517f) Native Rain Streak Takeover Pixel Shader (ps_5_0)
// Exact ABI match to native weather.shpk PS0: cb0[4] (64B), cb1[4] (64B), t0, s0, v0..v3 -> o0.
// Fail-safe: IniParams[4].y = NativeRainSuppress (0.0 = 100% native rain when unbound/disabled, 1.0 = full discard).

cbuffer g_CommonParameter : register(b0)
{
    float4 g_Common[4]; // [3].x = rain brightness scale
}

cbuffer g_MaterialParam : register(b1)
{
    float4 g_Mat[4]; // [0].xy = intensity, [1].xyzw = color/alpha, [3].xy = roof channel weights
}

SamplerState g_RoofSampler : register(s0);
Texture2D<float4> g_RoofTex : register(t0);
Texture1D<float4> IniParams : register(t120);

void main(
    float4 v0 : SV_POSITION0,
    float4 v1 : TEXCOORD1,
    float4 v2 : TEXCOORD2,
    float3 v3 : TEXCOORD3,
    out float4 o0 : SV_TARGET0)
{
    float suppress = saturate(IniParams.Load(int2(4, 0)).y);
    if (suppress >= 0.999)
        discard;

    float2 roofRaw = clamp(g_RoofTex.Sample(g_RoofSampler, v3.xy).xy, 1e-5, 0.999999);
    float2 roofDec = 0.5 - log2(1.0 / roofRaw - 1.0) * 0.069315;
    if (dot(g_Mat[3].xy, roofDec) - v3.z < 0.0)
        discard;

    float phaseFade = saturate((0.5 - abs(v2.w - 0.5)) * 10.0) * g_Mat[1].w;
    float dist2 = v2.z * v2.z;
    float a0 = phaseFade * (1.0 - dist2 * dist2);
    float prof = 1.0 - abs(v1.w - 0.3);
    float alpha = a0 * (prof * prof) * (1.0 - suppress);
    if (alpha - 0.001 < 0.0)
        discard;

    o0.w = alpha;
    o0.xyz = ((g_Mat[0].x + g_Mat[0].y) * g_Mat[1].xyz) * g_Common[3].x;
}
