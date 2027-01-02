// SMSM r18.5 — Self-built high-precision world-anchored top-down occlusion map (cs_5_0)
// Scatters visible upward-facing surfaces (roofs, awnings, ground, canopy) from the live scene depth
// into a 2048x2048 world grid at 0.05 m per cell (native weather.shpk RoofMap is 256x256 ~0.25 m).
// Height is stored as positive float bits of (worldY + bias) via InterlockedMax, so larger uint = higher surface.
// Frame is stored via InterlockedMax as a freshness stamp; stale cells fall back to the native RoofMap.

cbuffer Camera : register(b0)
{
    float4 camera[60]; // 0..2=View, 3..5=InvView, 14..17=InvProj, 18..21=Proj
}

cbuffer WorldRoofParams : register(b1)
{
    float InvW;        // 1 / full-res width
    float InvH;        // 1 / full-res height
    float CellSize;    // meters per grid cell (0.05)
    float HalfExtent;  // half window width in meters (GridSize * CellSize * 0.5)
    float OriginX;     // world X of texel (0, 0) corner
    float OriginZ;     // world Z of texel (0, 0) corner
    float HeightBias;  // added before float-bit encoding (8192)
    float MaxAge;      // frames a cell stays fresh
    float GridSize;    // cells per axis (2048)
    float MaxDist;     // ignore surfaces farther than this from the camera (meters)
    float HasMaterial; // >0.5 when MaterialTex + LightDrawParam are bound
    float Pad2;
    uint  Frame;       // current frame stamp (0 = never)
    uint  Pad3;
    uint  Pad4;
    uint  Pad5;
}

cbuffer LightDrawParam : register(b2)
{
    float4 LightDrawCtrl; // .x selects NormalTex.a vs MaterialTex.r for MatID
}

Texture2D<float4> DepthTex    : register(t0);
Texture2D<float4> NormalTex   : register(t1);
Texture2D<float4> MaterialTex : register(t2);

RWTexture2D<uint> OutHeight : register(u0);
RWTexture2D<uint> OutFrame  : register(u1);

[numthreads(8, 8, 1)]
void main(uint3 tid : SV_DispatchThreadID)
{
    float2 uv = (float2(tid.xy) + 0.5) * float2(InvW, InvH);
    if (uv.x >= 1.0 || uv.y >= 1.0)
        return;

    float rawDepth = DepthTex.Load(int3(tid.xy, 0)).x;
    if (rawDepth <= 1e-5)
        return; // reverse-Z sky

    float d = max(rawDepth, 1e-6);
    float4 clip = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, d, 1.0);
    float w = dot(camera[17], clip);
    float3 vp = float3(dot(camera[14], clip), dot(camera[15], clip), dot(camera[16], clip)) / (abs(w) > 1e-6 ? w : 1e-6);
    float dist = length(vp);
    if (dist > MaxDist)
        return;

    float4 v4 = float4(vp, 1.0);
    float3 wp = float3(dot(camera[3], v4), dot(camera[4], v4), dot(camera[5], v4));

    float4 normRaw = NormalTex.Load(int3(tid.xy, 0));
    float3 n = normRaw.xyz - 0.5;
    float nl = length(n);
    if (nl < 0.05)
        return;
    n /= nl;
    // Only upward-facing surfaces (roofs, ground, awnings, canopy) occlude rain; walls are ignored.
    if (n.y < 0.25)
        return;

    // Character / hair / skin surfaces written by character.shpk use MatID 32..63; bg/terrain use >= 128.
    if (HasMaterial > 0.5)
    {
        float4 mat = MaterialTex.Load(int3(tid.xy, 0));
        float idFloat = lerp(normRaw.a, mat.r, LightDrawCtrl.x);
        uint matId = min((uint)(idFloat * 255.0 + 0.5), 255u);
        if (matId < 128u)
            return;
    }

    float2 g = (wp.xz - float2(OriginX, OriginZ)) / CellSize;
    int2 cell = (int2)floor(g);
    int grid = (int)GridSize;
    if (any(cell < 0) || any(cell >= grid))
        return;

    uint encoded = asuint(wp.y + HeightBias);
    InterlockedMax(OutHeight[cell], encoded);
    InterlockedMax(OutFrame[cell], Frame);
}
