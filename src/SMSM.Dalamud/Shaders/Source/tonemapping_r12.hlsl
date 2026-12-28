// tonemapping.shcd?
// ---- Created with 3Dmigoto v1.2.31 on Wed Mar 02 07:50:27 2016 


cbuffer cCommonTexParam : register(b0)
{
  float4 cCommonTexParam : packoffset(c0);
}

cbuffer cToneMapParam : register(b1)
{
  float4 cToneMapParam[2] : packoffset(c0);
}

//SamplerState sInput.S_s : register(s0);
//SamplerState sToneMap.S_s : register(s1);
//Texture2D<float4> sInput.T : register(t0);
//Texture2D<float4> sToneMap.T : register(t1);

struct Tex2D
{
  SamplerState S_s;
  Texture2D<float4> T;
};

Tex2D sInput;
Tex2D sToneMap;


// 3Dmigoto declarations
#define cmp -
Texture1D<float4> IniParams : register(t120);
Texture2D<float4> SsgiTex : register(t121);
Texture2D<float4> CinemaDofTex : register(t122);
Texture2D<float4> CinemaBloomTex : register(t123);
Texture2D<float4> StudioFxTex : register(t124);
Texture2D<float4> MaterialProbeTex : register(t125);
Texture2D<float4> SsrTex : register(t126);
Texture3D<float4> LutTex : register(t127);
SamplerState SmsmLinearSampler : register(s15);

cbuffer SmsmFilmCb : register(b12)
{
  float  smsmBloomEnable;
  float  smsmStudioFxEnable;
  float  smsmColorTemp;       // -1..+1 (0 = neutral)
  float  smsmColorTint;       // -1..+1 (0 = neutral)
  float  smsmSaturationDelta; // -0.5..+0.5 (0 = neutral 1.0, fail-safe when b12 is unbound!)
  float  smsmContrastDelta;   // -0.3..+0.4 (0 = neutral 1.0, fail-safe when b12 is unbound!)
  float  smsmVignette;        // 0..1.0
  float  smsmFilmGrain;       // 0..0.12
  float3 smsmShadowTint;      // Split toning shadows
  float  smsmSplitStrength;   // 0..1.0
  float3 smsmHighlightTint;   // Split toning highlights
  float  smsmFrameSeed;       // Temporal grain seed
  float  smsmSsrEnable;       // >0.5 = Compute SSR / Wet Ground ON
  float  smsmSsrStrength;     // 0..1.5
  float  smsmLutEnable;       // >0.5 = 3D .cube LUT ON
  float  smsmLutIntensity;    // 0..1.0
  float  smsmSplitCompareX;   // <=0 = off, 0.01..0.99 = A/B split compare line
  float  smsmLetterbox;       // 0 = off, 0.12 = 2.39:1 cinema letterbox bars (rendered before UI so subtitles stay on top!)
  float  smsmProbeChannel;    // r14 read-only G-Buffer probe channel filter (0=RGB, 1=R, 2=G, 3=B, 4=A)
  float  smsmPad2;
}

#include "Configuration.h"
 
  #define DEBUG_MODE 0
  // 1: Shows 3 coloured bars with current shader variables. 
  // 2: Shows the 3 values seperated into RGB components. Note: They are affected by the game's colour grading!

  // Note: This is all guesswork.
  // White point : r1.xyz           based on the cToneMapParam[1] values and a LUT
  // cToneMapParam[1]               x is black level, y is white level, z is mid point
  // Adaptation : cCommonTexParam   overbright, overdark, ???

// Helper functions

#include "Common.h"

#include "Tonemapping.h"

#if TONEMAP_SMSM_PERCENT < 0 || TONEMAP_SMSM_PERCENT > 100
#error TONEMAP_SMSM_PERCENT must be between 0 and 100
#endif

float3 GameToneMap(float3 sourceColor)
{
  float3 exposed = max(sourceColor, 0) * cCommonTexParam.y;
  float3 squared = exposed * exposed;
  float luminance = dot(squared, float3(0.298909992f, 0.586610019f, 0.114480004f));
  luminance = saturate(cToneMapParam[0].z * luminance);
  float lutX = luminance * (cToneMapParam[1].y - cToneMapParam[1].x) + cToneMapParam[1].x;
  return sqrt(sToneMap.T.Sample(sToneMap.S_s, float2(lutX, 0.5)).rgb * squared);
}

// Main effect
void main (
#if (TONEMAP_VANILLA==0)
  float4 v0 : SV_POSITION0,
  float2 v1 : TEXCOORD0,
  out float4 o0 : SV_TARGET0)
{
  float4 color,luma,tonemap;
  uint4 bitmask, uiDest;
  float4 fDest;

  color = sInput.T.Sample(sInput.S_s, v1.xy);
  float3 vanillaRawInput = color.rgb;
  // S2c = S2b with a lighter default level added (user found medium a bit heavy).
  // S2b = S2 with highlight protection: sharpening fades out where the brightest of the
  // 13 taps approaches display white, so lamps keep soft glow and no dark rim.
  // S2 unsharp mask, radius 2 (13 taps), for the 2-3 px soft edges left by DLAA/TAA.
  // x6 = level: 0 off, 1 light, 2 medium, 3 strong (Ctrl+F4 cycles); 0 leaves the input untouched.
  // The detail term is computed in u = c/(1+c) so bright areas do not dominate.
  // Overshoot past the 13-tap min/max is limited to k * (max - min) in linear HDR:
  // S1's hard clamp kept thin hair strands (local maxima) from gaining contrast, and
  // a bound taken in u near 1 would expand to very large linear values at highlights.
  float s2Level = IniParams.Load(int2(6, 0)).x;
  if (s2Level > 0.5)
  {
    // S2c levels: 1 light (1.2x, k 0.1), 2 medium (2x, k 0.2), 3 strong (4x, k 0.4).
    float s2Amount = s2Level > 2.5 ? 4.0 : s2Level > 1.5 ? 2.0 : 1.2;
    float s2Overshoot = s2Level > 2.5 ? 0.4 : s2Level > 1.5 ? 0.2 : 0.1;
    float3 s2L = max(color.rgb, 0);
    float3 s2C = s2L / (1 + s2L);
    float3 s2Sum = s2C * 4;
    float3 s2Min = s2L, s2Max = s2L;
    // Cross (weight 2), diagonals and radius-2 cross (weight 1): total weight 20.
    #define S2_TAP(dx, dy, w) { float3 t = max(sInput.T.Sample(sInput.S_s, v1.xy, int2(dx, dy)).rgb, 0); \
        s2Min = min(s2Min, t); s2Max = max(s2Max, t); s2Sum += t / (1 + t) * w; }
    S2_TAP( 1, 0, 2) S2_TAP(-1, 0, 2) S2_TAP( 0, 1, 2) S2_TAP( 0,-1, 2)
    S2_TAP( 1, 1, 1) S2_TAP( 1,-1, 1) S2_TAP(-1, 1, 1) S2_TAP(-1,-1, 1)
    S2_TAP( 2, 0, 1) S2_TAP(-2, 0, 1) S2_TAP( 0, 2, 1) S2_TAP( 0,-2, 1)
    #undef S2_TAP
    // Display brightness of the neighbourhood peak through the SMSM curve and white point
    // (same constants as TONEMAP_EVILS below). Full strength below 0.9 of white,
    // none from 1.05: hair and cloth at night (0.65-0.8) keep full sharpening; lamp glow stays soft.
    // Brightness alone cannot separate glow curvature from detail, so some glow steepening remains.
    float s2White = (cToneMapParam[1].x + cToneMapParam[1].y) / cCommonTexParam.y + 32.0 / 256.0;
    float s2Peak = max(max(s2Max.r, s2Max.g), s2Max.b);
    float s2Display = genericTonemap(s2Peak, 1.6f, 1.0f, 0.18f, 0.227f, 64.0f)
                    / genericTonemap(s2White, 1.6f, 1.0f, 0.18f, 0.227f, 64.0f);
    s2Amount *= 1 - smoothstep(0.9, 1.05, s2Display);
    float3 s2U = saturate(s2C + s2Amount * (s2C - s2Sum / 20));
    float3 s2Range = s2Max - s2Min;
    float3 s2Low = max(s2Min - s2Overshoot * s2Range, 0);
    float3 s2High = s2Max + s2Overshoot * s2Range;
    // Back to linear (u = 1 maps to the upper bound), then limit.
    color.rgb = clamp(s2U / max(1 - s2U, 1e-6), s2Low, s2High);
  }
  // Phase 2/3: SMSM Compute Cinema DoF (t122) applied AFTER S2c sharpening so blurred background
  // never inherits sharp-edge outlines from sInput.T, while in-focus characters keep full S2c sharpening.
  if (IniParams.Load(int2(4, 0)).x > 0.5)
  {
    float4 dofColor = CinemaDofTex.SampleLevel(sInput.S_s, v1.xy, 0.0);
    if (!any(isnan(dofColor)) && !any(isinf(dofColor)))
      color.rgb = lerp(dofColor.rgb, color.rgb, saturate(dofColor.a));
  }
  else if (smsmStudioFxEnable > 0.5)
  {
    // Apply 3D Studio Fill/Rim Light + 3D Depth Atmosphere Fog (alpha > 0.5 guarantees valid output, never black screen).
    float4 studioCol = StudioFxTex.SampleLevel(sInput.S_s, v1.xy, 0.0);
    if (studioCol.a > 0.5 && !any(isnan(studioCol)) && !any(isinf(studioCol)))
    {
      // Preserve S2c sharpening high-frequency detail delta on top of studio-lit scene.
      float3 rawIn = sInput.T.Sample(sInput.S_s, v1.xy).rgb;
      float3 sharpDelta = color.rgb - rawIn;
      color.rgb = max(studioCol.rgb + sharpDelta, 0.0);
    }
  }
  // Phase 3: Half-res Compute SSGI + Contact SSAO (true linear space, reflectance-modulated).
  // IniParams[3]: x = enable (0/1), y = giBlend (0..3), z = aoBlend (0..1), w = debugMode (0=normal, 1=GI, 2=AO).
  // SsgiTex layout: rgb = linear indirect irradiance, a = occlusion [0..1] (0 = fail-safe neutral).
  float4 ssgiCtrl = IniParams.Load(int2(3, 0));
  float4 ssgiSample = float4(0.0, 0.0, 0.0, 0.0);
  if (ssgiCtrl.x > 0.5)
  {
    ssgiSample = SsgiTex.SampleLevel(SmsmLinearSampler, v1.xy, 0.0);
    if (any(isnan(ssgiSample)) || any(isinf(ssgiSample)))
      ssgiSample = float4(0.0, 0.0, 0.0, 0.0);
    float aoVis = saturate(1.0 - saturate(ssgiSample.a) * saturate(ssgiCtrl.z));
    // FF14's sInput is sqrt-linear; convert to true linear so blacks stay crisp and never wash out/turn milky.
    float3 baseSqrt = max(color.rgb, 0.0);
    float3 baseLin = baseSqrt * baseSqrt;
    float3 reflectance = saturate(baseSqrt * 1.15);
    // Protect already-bright white surfaces (white dresses/mounts) from nuclear highlight clipping under neon GI.
    float baseLuma = dot(baseLin, float3(0.2126, 0.7152, 0.0722));
    float giGuard = 1.0 / (1.0 + baseLuma * 1.35);
    float3 giLin = max(ssgiSample.rgb, 0.0) * max(ssgiCtrl.y, 0.0) * reflectance * (0.45 * giGuard);
    color.rgb = sqrt(max(baseLin * aoVis + giLin, 0.0));
  }
  // Half-Res Compute SSR & Rain Wet Ground Reflections (true linear HDR, before Bloom & ToneMapping).
  if (smsmSsrEnable > 0.5 && smsmSsrStrength > 0.001)
  {
    float4 ssrSample = SsrTex.SampleLevel(SmsmLinearSampler, v1.xy, 0.0);
    if (!any(isnan(ssrSample)) && !any(isinf(ssrSample)) && ssrSample.a > 0.001)
    {
      float3 cLin = max(color.rgb, 0.0);
      cLin *= cLin;
      float blend = saturate(ssrSample.a * smsmSsrStrength);
      // Gentle diffuse darkening + crisp HDR reflection blend (avoids over-darkening dry varnished wood indoors).
      float3 wetBase = cLin * (1.0 - 0.28 * saturate(blend * 1.2));
      cLin = lerp(wetBase, ssrSample.rgb, blend);
      color.rgb = sqrt(max(cLin, 0.0));
    }
  }
  // Physical Cinema Bloom + Anamorphic Horizontal Flare (linear HDR, before ToneMapping).
  if (smsmBloomEnable > 0.5)
  {
    float3 bloomLin = max(CinemaBloomTex.SampleLevel(SmsmLinearSampler, v1.xy, 0.0).rgb, 0.0);
    if (!any(isnan(bloomLin)) && !any(isinf(bloomLin)))
    {
      float bLuma = dot(bloomLin, float3(0.2126, 0.7152, 0.0722));
      bloomLin *= 1.0 / (1.0 + bLuma * 0.65);
      float3 cLin = max(color.rgb, 0.0);
      cLin = cLin * cLin + bloomLin;
      color.rgb = sqrt(max(cLin, 0.0));
    }
  }
  float3 sourceColor = color.rgb;

  // Passthrough alpha
  o0.w = color.w;

  // Clamp to zero because some VFX create negatives.
  color.xyz = max(float3(0,0,0), color.xyz);

  // Pre-tonemap levels adjustment. Probably some kind of exposure mapping. 
  // Seems to cause problems for our purposes. 
  //color.xyz = cCommonTexParam.yyy * color.xyz; 

  #if USE_Power
    color.xyz = color.xyz * color.xyz;  
  #endif

  // Derive a nice white point from the tonemapping and scene parameters.
  float whitePt = cToneMapParam[1].x + cToneMapParam[1].y; 
  whitePt /= cCommonTexParam.yyy;
  whitePt += 32.0/256.0;

  // Color tinting in HDR, to preserve whites
  #if COLORTONE
    static float colDim = dot(colorToneAmount, 0.333);
    //color.xyz *= 1-colDim;
    //color.xyz *= 1+ colorToneAmount;
    color.xyz *= colorToneAmount + 1-colDim;
  #endif

  #if PSATURATION
  {
      #if (PSATURATION==1)
      //r0.rgb = lerp(r0.www, r0.xyz, saturationAmount);
      float luma = dot(color.xyz, lumaCoef);  
      color.rgb = lerp(luma, color.xyz, saturationAmount);

      #elif (PSATURATION==2)
      float luma = max3(color.r, color.g, color.b);
      color.rgb = lerp(luma, color.xyz, saturationAmount);
      
      #elif (PSATURATION==3)
      float luma = min(min(color.r, color.g), color.b);
      color.rgb = lerp(luma, color.xyz, saturationAmount);
      #endif
  }
  #endif

  #if USE_Power
    color.xyz = sqrt(color.xyz);
  #endif 

  #if TONEMAP_Hejl
    color.rgb = Tonemap_Hejl2015(color.rgb, whitePt);
  #endif

  #if TONEMAP_U2
    {
    float A = 1.00;      // shoulder strength
    float B = 0.30;      // linear strength
    float C = 0.30;      // linear angle
    float D = 0.50;      // toe strength
    float E = 0.02;      // toe numerator
    float F = 0.30;      // toe denominator
      /*
    float A = 1.425;      // shoulder strength
    float B = 0.6;      // linear strength
    float C = 0.08333;      // linear angle
    float D = 0.20;      // toe strength
    float E = 0.02;      // toe numerator
    float F = 0.2455;      // toe denominator
    */
    //float W = 11.2;      // linear white point
    float W = whitePt;     // linear white point
    color.rgb = Tonemap_Filmic(color.rgb, W, A, B, C, D, E, F);
    }
  #endif

  #if TONEMAP_ACES
    color.rgb = ACESFilm(color.rgb, whitePt);
  #endif

  #if TONEMAP_EVILS
    //color.rgb = EVILS(color.rgb*whitePt);

    float contrast = 1.6f;
    float shoulder = 1.0f;
    float midGreyIn = 0.18f;
    float midGreyOut = 0.227f;
    float hdrMax = 64.0f;

    float W = genericTonemap(whitePt, contrast, shoulder, midGreyIn, midGreyOut, hdrMax);
    color.r = genericTonemap(color.r, contrast, shoulder, midGreyIn, midGreyOut, hdrMax);
    color.g = genericTonemap(color.g, contrast, shoulder, midGreyIn, midGreyOut, hdrMax);
    color.b = genericTonemap(color.b, contrast, shoulder, midGreyIn, midGreyOut, hdrMax);

    color /= W;
  #endif

  #if TONEMAP_ACESSP
    color.rgb = RgbAcesSdrSrgb(color.rgb);
    color.rgb = (color*color)/RgbAcesSdrSrgb(whitePt);
  #endif

  #if TONEMAP_Luminance
    color.rgb = Tonemap_Hejl2015L(color, whitePt);
  #endif

    // Experimental based on GPUOpen presentation
  #if TONEMAP_Luminance2
    color.rgb = colourCrosstalkEffect(color.rgb, whitePt);
  #endif

  #if TONEMAP_Xponential
    float L = ( 1.0 - exp( -color.rgb/cCommonTexParam.z ) );
    color.rgb *= L;
  #endif

  {
    float3 contra = float3(ExpContrast(color.r), ExpContrast(color.g), ExpContrast(color.b));
    //float3 contra = color*color;
    //color.xyz = lerp(color, contra, color);
  }

  #if TONEMAP_RUNTIME_CONTROL
    float blend = saturate(IniParams.Load(int2(0, 0)).y) * (TONEMAP_SMSM_PERCENT / 100.0);
    o0.rgb = lerp(GameToneMap(sourceColor), color.rgb, blend);
  #elif TONEMAP_SMSM_PERCENT == 0
    o0.rgb = GameToneMap(sourceColor);
  #elif TONEMAP_SMSM_PERCENT < 100
    o0.rgb = lerp(GameToneMap(sourceColor), color.rgb, TONEMAP_SMSM_PERCENT / 100.0);
  #else
    o0.rgb = color.rgb;
  #endif
  // T1 tone presets. Mode 0 keeps the R10 output computed above unchanged.
  // Ctrl+F8 cycles IniParams[7].x = 0,1,2,3; Ctrl+F7 toggles the label (y).
  float4 smsmControls = IniParams.Load(int2(7,0));
  uint smsmMode = (uint)clamp(smsmControls.x + 0.5f, 0.0f, 3.0f);
  if (smsmMode != 0)
  {
    float3 t1Hdr = max(sourceColor, 0);
    float t1W = genericTonemap(whitePt, 1.6f, 1.0f, 0.18f, 0.227f, 64.0f);
    float3 t1Out;
    if (smsmMode == 1)
    {
      // A: same SMSM curve, applied to the brightest channel so hue and
      // saturation ratios are kept (per-channel curves push skin toward white).
      float t1Peak = max(max(t1Hdr.r, t1Hdr.g), t1Hdr.b);
      float t1Mapped = genericTonemap(t1Peak, 1.6f, 1.0f, 0.18f, 0.227f, 64.0f) / t1W;
      t1Out = t1Peak > 1e-6f ? t1Hdr * (t1Mapped / t1Peak) : float3(0,0,0);
    }
    else if (smsmMode == 2)
    {
      // B: colour from the game's own tone map (keeps the zone LUT grading),
      // brightness from the full SMSM curve (removes the grey haze).
      static const float3 t1Luma = float3(0.2126f, 0.7152f, 0.0722f);
      float3 t1Game = GameToneMap(sourceColor);
      float t1GameL = dot(t1Game, t1Luma);
      float t1SmsmL = dot(color.rgb, t1Luma);
      t1Out = t1Game * clamp(t1SmsmL / max(t1GameL, 1e-4f), 0.0f, 4.0f);
    }
    else
    {
      // C: as A, but near-white highlights roll toward neutral white
      // (lamps and sunlit cloth stop looking neon; mid-tone skin is untouched).
      float t1Peak = max(max(t1Hdr.r, t1Hdr.g), t1Hdr.b);
      float t1Mapped = genericTonemap(t1Peak, 1.6f, 1.0f, 0.18f, 0.227f, 64.0f) / t1W;
      float3 t1Hue = t1Peak > 1e-6f ? t1Hdr * (t1Mapped / t1Peak) : float3(0,0,0);
      float t1Roll = saturate((t1Mapped - 0.7f) / 0.3f);
      t1Out = lerp(t1Hue, t1Mapped.xxx, 0.5f * t1Roll * t1Roll);
    }
    // No output ceiling: like R10, values above 1 pass through to later passes.
    o0.rgb = max(t1Out, 0);
  }

  // T2 dithering, inside tone mapping: the r10 output-copy shader is not on the
  // displayed path with DLSS/FSR, but this pass is. Same centred noise as r10
  // (DitherMode 4): at most one 8-bit step, faded out at exact black/white and
  // above 1, alpha untouched. z7 switches it (Ctrl+F6).
  if (smsmControls.z > 0.5)
  {
    float3 t2Noise = ign3(v0.xy);
    t2Noise.y = ign3(v0.xy + 0.5).x;
    t2Noise = clamp(t2Noise * 2 - 1.0 / 255.0, -1.0 / 255.0, 1.0 / 255.0);
    float3 t2Fade = min(saturate(o0.rgb * 255), saturate((1 - o0.rgb) * 255));
    o0.rgb += t2Noise * t2Fade;
  }

  // Mode label: "R10" in blue for mode 0, a single letter A/B/C otherwise.
  uint2 smsmPixel = (uint2)v0.xy;
  if (smsmControls.y > 0.5f && all(smsmPixel >= uint2(24,24)) && all(smsmPixel < uint2(72,46)))
  {
    uint2 cell = (smsmPixel - uint2(28,28)) / 2;
    bool inText = all(smsmPixel >= uint2(28,28)) && cell.y < 7 && cell.x < 18;
    uint letter = cell.x / 6;
    uint column = cell.x % 6;
    // Glyph rows, five pixels wide: R, 1, 0, A, B, C.
    static const uint glyphs[42] = {
      30,17,17,30,20,18,17,  4,12,4,4,4,4,14,  14,17,19,21,25,17,14,
      14,17,17,31,17,17,17,  30,17,17,30,17,17,30,  14,17,16,16,16,17,14
    };
    uint glyph = smsmMode == 0 ? letter : 2 + smsmMode;
    bool ink = inText && column < 5 && (smsmMode == 0 || letter == 0);
    uint row = glyphs[min(glyph,5u)*7 + min(cell.y,6u)];
    ink = ink && ((row >> (4u-min(column,4u))) & 1u) != 0;
    static const float3 accents[4] = {
      float3(0.2,0.65,1.0), float3(0.3,0.9,0.35), float3(1.0,0.45,0.12), float3(0.75,0.4,1.0)
    };
    o0.rgb = ink ? accents[smsmMode] : float3(0.025,0.025,0.025);
  }
  // "D" beside the tone letter while dithering is on (labels shown with Ctrl+F7).
  if (smsmControls.y > 0.5 && smsmControls.z > 0.5 &&
      all(smsmPixel >= uint2(40, 28)) && all(smsmPixel < uint2(50, 42)))
  {
    static const uint rowsD[7] = {28, 18, 17, 17, 17, 18, 28};
    uint2 cellD = (smsmPixel - uint2(40, 28)) / 2;
    if ((rowsD[cellD.y] >> (4u - cellD.x)) & 1u) o0.rgb = float3(0.95, 0.95, 0.95);
  }
  float s1Level = IniParams.Load(int2(6, 0)).x;
  if (smsmControls.y > 0.5 && s1Level > 0 &&
      all(smsmPixel >= uint2(52, 28)) && all(smsmPixel < uint2(62, 42)))
  {
    static const uint rowsS[7] = {15, 16, 16, 14, 1, 1, 30};
    uint2 cellS = (smsmPixel - uint2(52, 28)) / 2;
    if ((rowsS[cellS.y] >> (4u - cellS.x)) & 1u)
      o0.rgb = s1Level > 2.5 ? float3(1.0, 0.55, 0.15) : s1Level > 1.5 ? float3(0.45, 0.8, 1.0) : float3(0.5, 1.0, 0.45);
  }
  if (smsmControls.y > 0.5 && all(smsmPixel >= uint2(72, 24)) && all(smsmPixel < uint2(78, 46)))
    o0.rgb = float3(0.025, 0.025, 0.025);
  if (smsmControls.y > 0.5 && smsmControls.w > 0.5 &&
      all(smsmPixel >= uint2(64, 28)) && all(smsmPixel < uint2(74, 42)))
  {
    static const uint rowsR[7] = {30, 17, 17, 30, 20, 18, 17};
    uint2 cellR = (smsmPixel - uint2(64, 28)) / 2;
    if ((rowsR[cellR.y] >> (4u - cellR.x)) & 1u) o0.rgb = float3(1.0, 0.85, 0.3);
  }
  float d1Level = IniParams.Load(int2(6, 0)).y;
  if (smsmControls.y > 0.5 && all(smsmPixel >= uint2(78, 24)) && all(smsmPixel < uint2(90, 46)))
    o0.rgb = float3(0.025, 0.025, 0.025);
  if (smsmControls.y > 0.5 && d1Level > 0.5 &&
      all(smsmPixel >= uint2(76, 28)) && all(smsmPixel < uint2(86, 42)))
  {
    static const uint rowsB[7] = {30, 17, 17, 30, 17, 17, 30};
    uint2 cellB = (smsmPixel - uint2(76, 28)) / 2;
    if ((rowsB[cellB.y] >> (4u - cellB.x)) & 1u)
      o0.rgb = d1Level > 1.5 ? float3(1.0, 0.5, 0.3) : float3(1.0, 0.95, 0.6);
  }
  float n1Level = IniParams.Load(int2(5, 0)).x;
  if (smsmControls.y > 0.5 && all(smsmPixel >= uint2(90, 24)) && all(smsmPixel < uint2(102, 46)))
    o0.rgb = float3(0.025, 0.025, 0.025);
  if (smsmControls.y > 0.5 && n1Level > 0.5 &&
      all(smsmPixel >= uint2(88, 28)) && all(smsmPixel < uint2(98, 42)))
  {
    static const uint rowsN[7] = {17, 25, 21, 19, 17, 17, 17};
    uint2 cellN = (smsmPixel - uint2(88, 28)) / 2;
    if ((rowsN[cellN.y] >> (4u - cellN.x)) & 1u) o0.rgb = float3(0.55, 0.85, 1.0);
  }
  // Film Color Grading: all-zeros in b12 is 100% neutral pass-through (fail-safe on title screen/load).
  if (abs(smsmColorTemp) > 0.001 || abs(smsmColorTint) > 0.001 ||
      abs(smsmSaturationDelta) > 0.001 || abs(smsmContrastDelta) > 0.001 ||
      smsmSplitStrength > 0.001 || smsmVignette > 0.001 || smsmFilmGrain > 0.001)
  {
    float3 g = saturate(o0.rgb);
    // White balance (temperature & tint)
    float3 wb = float3(1.0 + smsmColorTemp * 0.14 + smsmColorTint * 0.07,
                       1.0 - smsmColorTint * 0.07,
                       1.0 - smsmColorTemp * 0.14 + smsmColorTint * 0.07);
    g = saturate(g * wb);

    // Split toning (shadows vs highlights)
    if (smsmSplitStrength > 0.001)
    {
      float gl = dot(g, float3(0.2126, 0.7152, 0.0722));
      float3 tintMix = lerp(smsmShadowTint, smsmHighlightTint, smoothstep(0.15, 0.85, gl));
      g = saturate(lerp(g, g * tintMix * 1.15, smsmSplitStrength * 0.55));
    }

    // S-curve contrast around mid-gray
    if (abs(smsmContrastDelta) > 0.001)
      g = saturate((g - 0.5) * (1.0 + smsmContrastDelta) + 0.5);

    // Saturation
    if (abs(smsmSaturationDelta) > 0.001)
    {
      float gl = dot(g, float3(0.2126, 0.7152, 0.0722));
      g = saturate(lerp(gl.xxx, g, 1.0 + smsmSaturationDelta));
    }

    // Optical vignette
    if (smsmVignette > 0.001)
    {
      float2 vigUv = (v1.xy - 0.5) * float2(1.45, 1.0);
      float vig = saturate(1.0 - dot(vigUv, vigUv) * smsmVignette * 0.85);
      g *= (vig * vig);
    }

    // Subtle 35mm organic film grain
    if (smsmFilmGrain > 0.001)
    {
      float gn = frac(sin(dot(v0.xy + smsmFrameSeed * 17.3, float2(12.9898, 78.233))) * 43758.5453);
      g = saturate(g + (gn - 0.5) * smsmFilmGrain);
    }

    o0.rgb = g;
  }

  // 3D .cube LUT Color Grading (hardware trilinear Texture3D sampling, before UI).
  if (smsmLutEnable > 0.5 && smsmLutIntensity > 0.001)
  {
    float3 lutCol = LutTex.SampleLevel(SmsmLinearSampler, saturate(o0.rgb), 0.0).rgb;
    if (!any(isnan(lutCol)) && !any(isinf(lutCol)))
      o0.rgb = lerp(o0.rgb, lutCol, saturate(smsmLutIntensity));
  }

  // Phase 3 SSGI / SSAO / SSR & r14 read-only G-Buffer probe debug visualization
  // (1 = GI, 2 = AO, 3 = SSR, 4..8 = directionallighting G-Buffer t1..t5 bound to t125).
  if (ssgiCtrl.w > 0.5)
  {
    if (ssgiCtrl.w < 1.5)
    {
      float3 dbgGi = max(ssgiSample.rgb, 0.0) * max(ssgiCtrl.y, 0.0);
      o0.rgb = pow(saturate(dbgGi / (1.0 + dbgGi)), 1.0 / 2.2);
    }
    else if (ssgiCtrl.w < 2.5)
    {
      float dbgAo = saturate(1.0 - saturate(ssgiSample.a) * saturate(ssgiCtrl.z));
      o0.rgb = float3(dbgAo, dbgAo, dbgAo);
    }
    else if (ssgiCtrl.w < 3.5)
    {
      float4 dbgSsr = SsrTex.SampleLevel(SmsmLinearSampler, v1.xy, 0.0);
      o0.rgb = sqrt(max(dbgSsr.rgb, 0.0)) * saturate(dbgSsr.a * 2.0) + float3(0.0, dbgSsr.a * 0.25, dbgSsr.a * 0.35);
    }
    else if (ssgiCtrl.w < 4.5)
    {
      // r14 Exact Material Classification Overlay decoded by studio_fx_compute from FF14 t2 ShaderTypeTable + t3 + t4 + Depth:
      // Black/Navy = Sky/Unlit, Pink-Red = True Skin SSS, Violet = Hair, Gold = True Metallic/Smooth SSR, Cyan = Native Wetness, Charcoal = Matte.
      float4 cls = StudioFxTex.SampleLevel(SmsmLinearSampler, v1.xy, 0.0);
      o0.rgb = saturate(cls.rgb);
    }
    else if (ssgiCtrl.w > 9.5)
    {
      // r15 Native Motion Vector visualization (FF14 sVelocity.T bound to t125):
      // Stationary = dark charcoal, X velocity = Red/Cyan, Y velocity = Green/Magenta.
      float2 vel = MaterialProbeTex.SampleLevel(SmsmLinearSampler, v1.xy, 0.0).xy;
      if (any(isnan(vel)) || any(isinf(vel)))
        vel = float2(0.0, 0.0);
      float2 amp = abs(vel) * 65.0;
      float speed = saturate(length(amp));
      float3 velCol = float3(saturate(amp.x), saturate(amp.y), saturate((vel.x < 0.0 ? amp.x : 0.0) * 0.6 + (vel.y < 0.0 ? amp.y : 0.0) * 0.6));
      o0.rgb = lerp(float3(0.06, 0.07, 0.09), velCol, speed);
    }
    else
    {
      float4 probe = MaterialProbeTex.SampleLevel(SmsmLinearSampler, v1.xy, 0.0);
      if (any(isnan(probe)) || any(isinf(probe)))
        probe = float4(0.0, 0.0, 0.0, 0.0);
      if (smsmProbeChannel < 0.5)
        o0.rgb = saturate(probe.rgb);
      else if (smsmProbeChannel < 1.5)
        o0.rgb = saturate(probe.rrr);
      else if (smsmProbeChannel < 2.5)
        o0.rgb = saturate(probe.ggg);
      else if (smsmProbeChannel < 3.5)
        o0.rgb = saturate(probe.bbb);
      else
        o0.rgb = saturate(probe.aaa);
    }
  }

  // Interactive A/B Split-Screen Compare Line (Left = Pure Vanilla FF14, Right = SMSM r12).
  if (smsmSplitCompareX > 0.005)
  {
    if (abs(v1.x - smsmSplitCompareX) < 0.0012)
      o0.rgb = float3(0.45, 0.92, 1.0);
    else if (v1.x < smsmSplitCompareX)
      o0.rgb = GameToneMap(vanillaRawInput);
  }

  // Cinematic 2.39:1 Letterbox Bars (pre-UI so cutscene dialogue/subtitles appear cleanly over the bars).
  if (smsmLetterbox > 0.001)
  {
    float bar = saturate(smsmLetterbox);
    float edge = min(v1.y, 1.0 - v1.y);
    float mask = smoothstep(bar - 0.002, bar + 0.002, edge);
    o0.rgb *= mask;
  }
}

void orig_dec ( 
#endif // TONEMAP_VANILLA
  float4 v0 : SV_POSITION0,
  float2 v1 : TEXCOORD0,
  out float4 o0 : SV_TARGET0)
{
  float4 color,luma,adapt;
  uint4 bitmask, uiDest;
  float4 fDest;

  color = sInput.T.Sample(sInput.S_s, v1.xy);
  float3 vanillaRawInput = color.rgb;
  // Phase 2/3: SMSM Compute Cinema DoF (t122), enabled when IniParams[4].x > 0.5.
  if (IniParams.Load(int2(4, 0)).x > 0.5)
  {
    float4 dofColor = CinemaDofTex.SampleLevel(sInput.S_s, v1.xy, 0.0);
    if (!any(isnan(dofColor)) && !any(isinf(dofColor)))
      color = dofColor;
  }
  o0.w = color.w;

  color.xyz = max(float3(0,0,0), color.xyz);   // Some VFX produce negatives
  color.xyz = cCommonTexParam.yyy * color.xyz; // Auto-exposure
  color.xyz = color.xyz * color.xyz;           // Convert to gamma-space

  // Luminance, in gamma space 
  luma = dot(color.xyz, float3(0.298909992f,0.586610019f,0.114480004f)); 
  luma = saturate(cToneMapParam[0].z * luma);

  adapt.x = luma * (cToneMapParam[1].y + -cToneMapParam[1].x) + cToneMapParam[1].x;
  adapt.y = 0.5;
  adapt.xyz = sToneMap.T.Sample(sToneMap.S_s, adapt.xy).xyz;
  color.xyz = adapt.xyz * color.xyz; 
  
  o0.xyz = sqrt(color.xyz);                    // Convert to linear-space
}

void orig_o (
  float4 v0 : SV_POSITION0,
  float2 v1 : TEXCOORD0,
  out float4 o0 : SV_TARGET0)
{
  float4 r0,r1;
  uint4 bitmask, uiDest;
  float4 fDest;


  r0.xyz = max(float3(0,0,0), r0.xyz);
  o0.w = r0.w;
  r0.xyz = cCommonTexParam.yyy * r0.xyz;
  r0.xyz = r0.xyz * r0.xyz;
  r0.w = dot(r0.xyz, float3(0.298909992,0.586610019,0.114480004));
  r0.w = saturate(cToneMapParam[0].z * r0.w);
  r1.x = cToneMapParam[1].y + -cToneMapParam[1].x;
  r1.x = r0.w * r1.x + cToneMapParam[1].x;
  r1.y = 0.5;
  r1.xyz = sToneMap.T.Sample(sToneMap.S_s, r1.xy).xyz;
  r0.xyz = r1.xyz * r0.xyz; 
  o0.xyz = sqrt(r0.xyz);
}
/*~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~
//
// Generated by Microsoft (R) HLSL Shader Compiler 9.29.952.3111
//
//   using 3Dmigoto v1.2.31 on Wed Mar 02 07:50:27 2016
//
//
// Buffer Definitions: 
//
// cbuffer cCommonTexParam
// {
//
//   float4 cCommonTexParam;            // Offset:    0 Size:    16
//
// }
//
// cbuffer cToneMapParam
// {
//
//   float4 cToneMapParam[2];           // Offset:    0 Size:    32
//
// }
//
//
// Resource Bindings:
//
// Name                                 Type  Format         Dim Slot Elements
// ------------------------------ ---------- ------- ----------- ---- --------
// sInput.S                          sampler      NA          NA    0        1
// sToneMap.S                        sampler      NA          NA    1        1
// sInput.T                          texture  float4          2d    0        1
// sToneMap.T                        texture  float4          2d    1        1
// cCommonTexParam                   cbuffer      NA          NA    0        1
// cToneMapParam                     cbuffer      NA          NA    1        1
//
//
//
// Input signature:
//
// Name                 Index   Mask Register SysValue  Format   Used
// -------------------- ----- ------ -------- -------- ------- ------
// SV_POSITION              0   xyzw        0      POS   float       
// TEXCOORD                 0   xy          1     NONE   float   xy  
//
//
// Output signature:
//
// Name                 Index   Mask Register SysValue  Format   Used
// -------------------- ----- ------ -------- -------- ------- ------
// SV_TARGET                0   xyzw        0   TARGET   float   xyzw
//
ps_5_0
dcl_globalFlags refactoringAllowed
dcl_constantbuffer cb0[1], immediateIndexed
dcl_constantbuffer cb1[2], immediateIndexed
dcl_sampler s0, mode_default
dcl_sampler s1, mode_default
dcl_resource_texture2d (float,float,float,float) t0
dcl_resource_texture2d (float,float,float,float) t1
dcl_input_ps linear v1.xy
dcl_output o0.xyzw
dcl_temps 2
sample_indexable(texture2d)(float,float,float,float) r0.xyzw, v1.xyxx, t0.xyzw, s0
max r0.xyz, r0.xyzx, l(0.000000, 0.000000, 0.000000, 0.000000)
mov o0.w, r0.w
mul r0.xyz, r0.xyzx, cb0[0].yyyy
mul r0.xyz, r0.xyzx, r0.xyzx
dp3 r0.w, r0.xyzx, l(0.298910, 0.586610, 0.114480, 0.000000)
mul_sat r0.w, r0.w, cb1[0].z
add r1.x, -cb1[1].x, cb1[1].y
mad r1.x, r0.w, r1.x, cb1[1].x
mov r1.y, l(0.500000)
sample_indexable(texture2d)(float,float,float,float) r1.xyz, r1.xyxx, t1.xyzw, s1
mul r0.xyz, r0.xyzx, r1.xyzx
sqrt o0.xyz, r0.xyzx
ret 
// Approximately 14 instruction slots used

~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~*/
