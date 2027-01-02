// SMSM r18 — FF14 weather.shpk[ps1] (Hash b1b9156e8b1607b6) Native Rain Streak + DoF CoC Takeover Pixel Shader (ps_5_0)
// Exact ABI match to native weather.shpk PS1: cb0[4] (64B), cb1[1] (16B), cb2[4] (64B), t0/s0, t1/s1, v0..v3 -> o0, o1.
// Fail-safe: IniParams[4].y = NativeRainSuppress (0.0 = 100% native rain when unbound/disabled, 1.0 = full discard of o0 & o1).

cbuffer g_CommonParameter : register(b0)
{
    float4 g_Common[4]; // [3].x = rain brightness scale
}

cbuffer g_PS_DofCocParam : register(b1)
{
    float4 g_DofCoc; // .x = lutStartZ, .y = invRange
}

cbuffer g_MaterialParam : register(b2)
{
    float4 g_Mat[4]; // [0].xy = intensity, [1].xyzw = color/alpha, [3].xy = roof channel weights
}

SamplerState g_DofLutSampler : register(s0);
SamplerState g_RoofSampler   : register(s1);
Texture2D<float4> g_DofLutTex : register(t0);
Texture2D<float4> g_RoofTex   : register(t1);
Texture1D<float4> IniParams   : register(t120);

void main(
    float4 v0 : SV_POSITION0,
    float4 v1 : TEXCOORD1,
    float4 v2 : TEXCOORD2,
    float3 v3 : TEXCOORD3,
    out float4 o0 : SV_TARGET0,
    out float4 o1 : SV_TARGET1)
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
    o1.w = alpha;
    o0.xyz = ((g_Mat[0].x + g_Mat[0].y) * g_Mat[1].xyz) * g_Common[3].x;

    float lutU = (-v1.z - g_DofCoc.x) * g_DofCoc.y;
    o1.x = g_DofLutTex.Sample(g_DofLutSampler, float2(lutU, 0.5)).x;
    o1.yz = float2(0.0, 0.0);
}
