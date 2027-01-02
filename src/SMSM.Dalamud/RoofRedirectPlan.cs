namespace SMSM.Dalamud;

using System.Numerics;

/// <summary>Plain viewport rectangle (D3D11 viewport without depth range) used by the roof redirect planner.</summary>
public readonly record struct RoofVpRect(float X, float Y, float Width, float Height);

/// <summary>Plain scissor rectangle in render-target pixels.</summary>
public readonly record struct RoofScissorRect(int Left, int Top, int Right, int Bottom);

/// <summary>
/// Pure decision logic for the r18 Route A native roof-map redirect: whether a native 256x256 roof-map
/// RTV0 bind should be replaced by the self-built 2048x2048 target, how the producer viewport/scissor
/// scale with it, and when the roof-map SRV should be swapped to the high-resolution view.
/// </summary>
public static class RoofRedirectPlan
{
    public const int HiResSize = 2048;
    public const int MinNativeSize = 128;
    public const int MaxNativeSize = 512;
    public const int MaxCaptureSize = 2048;
    /// <summary>r18.7: 16-bit UNORM keeps full 16-bit precision in [0,1] with hardware clamp and halves VRAM vs RGBA16F.</summary>
    public const string HiResFormatName = "R16G16_UNORM";
    /// <summary>DXGI_FORMAT_R16G16_UNORM = 35.</summary>
    public const int HiResDxgiFormat = 35;

    public static bool ShouldRedirect(
        bool enabled,
        bool isImmediateContext,
        bool hasHiResTarget,
        bool rtv0IsRoofResource,
        int nativeWidth,
        int nativeHeight,
        int hiResSize = HiResSize)
    {
        if (!enabled || !isImmediateContext || !hasHiResTarget || !rtv0IsRoofResource)
            return false;
        if (nativeWidth < MinNativeSize || nativeWidth > MaxNativeSize || nativeWidth != nativeHeight)
            return false;
        if (hiResSize <= nativeWidth || hiResSize % nativeWidth != 0)
            return false;
        return true;
    }

    public static float ScaleFactor(int nativeSize, int hiResSize = HiResSize)
        => nativeSize > 0 && hiResSize > nativeSize ? (float)hiResSize / nativeSize : 1f;

    /// <summary>
    /// Scales a viewport only when it lies inside the native roof target (the 256x256 producer pass
    /// viewport). Viewports larger than the native target belong to another pass and pass through.
    /// </summary>
    public static bool TryScaleViewport(
        RoofVpRect vp,
        int nativeWidth,
        int nativeHeight,
        out RoofVpRect scaled,
        int hiResSize = HiResSize)
    {
        scaled = vp;
        if (nativeWidth <= 0 || nativeHeight <= 0 || hiResSize <= nativeWidth || hiResSize <= nativeHeight)
            return false;
        if (!(vp.Width > 0f) || !(vp.Height > 0f))
            return false;
        if (vp.Width > nativeWidth + 0.5f || vp.Height > nativeHeight + 0.5f)
            return false;
        var sx = ScaleFactor(nativeWidth, hiResSize);
        var sy = ScaleFactor(nativeHeight, hiResSize);
        scaled = new RoofVpRect(vp.X * sx, vp.Y * sy, vp.Width * sx, vp.Height * sy);
        return true;
    }

    /// <summary>
    /// Scales a scissor rect only when it is non-empty and lies inside the native roof target.
    /// Empty or out-of-range rects pass through unchanged.
    /// </summary>
    public static bool TryScaleScissor(
        RoofScissorRect r,
        int nativeWidth,
        int nativeHeight,
        out RoofScissorRect scaled,
        int hiResSize = HiResSize)
    {
        scaled = r;
        if (nativeWidth <= 0 || nativeHeight <= 0 || hiResSize <= nativeWidth || hiResSize <= nativeHeight)
            return false;
        if (r.Right <= r.Left || r.Bottom <= r.Top)
            return false;
        if (r.Left < 0 || r.Top < 0 || r.Right > nativeWidth || r.Bottom > nativeHeight)
            return false;
        var sx = ScaleFactor(nativeWidth, hiResSize);
        var sy = ScaleFactor(nativeHeight, hiResSize);
        scaled = new RoofScissorRect(
            (int)MathF.Floor(r.Left * sx),
            (int)MathF.Floor(r.Top * sy),
            (int)MathF.Ceiling(r.Right * sx),
            (int)MathF.Ceiling(r.Bottom * sy));
        return true;
    }

    /// <summary>
    /// The native roof SRV is replaced by the 2048 SRV only outside roof-producer passes (redirect
    /// inactive) so a producer that samples the roof map can never alias its own render target.
    /// </summary>
    public static bool ShouldSwapRoofSrv(bool enabled, bool redirectActive, bool srvIsRoofResource, bool srvIsHiRes)
        => enabled && !redirectActive && srvIsRoofResource && !srvIsHiRes;

    /// <summary>
    /// Returns true when a redirected producer draw is about to write (with MIN blend) into the 2048
    /// roof target after a previous frame already consumed it, without an intervening native clear mirror.
    /// </summary>
    public static bool NeedsSelfHealingClear(
        bool redirectEnabled,
        bool redirectActive,
        bool isImmediateContext,
        bool hasHiResTarget,
        bool clearedSinceLastConsume)
        => redirectEnabled && redirectActive && isImmediateContext && hasHiResTarget && !clearedSinceLastConsume;

    /// <summary>Accepted roof-map capture sizes for the studio pipeline (native 256 and redirected 2048).</summary>
    public static bool IsAcceptableRoofCaptureSize(int width, int height)
        => width >= MinNativeSize && width <= MaxCaptureSize && width == height;

    /// <summary>
    /// Accepted roof SRV width/format pairs for RainTrial signature matching: native 256x256 B8G8R8A8_UNORM (87)
    /// or redirected 2048x2048 R16G16_UNORM (35) / R16G16B16A16_FLOAT (10) / R16G16B16A16_UNORM (11).
    /// </summary>
    public static bool IsAcceptableTrialRoof(int width, int format)
        => (width == 256 && format == 87) ||
           (width == HiResSize && (format == HiResDxgiFormat || format == 10 || format == 11));
}

/// <summary>
/// Pure parameters for the r18.6 consumer-side eave anchor refinement. The 2048 float roof map has
/// ~0.027 m texels, so the world anchor grid, probe steps, lip bracket and tolerances are re-scaled
/// from the 0.42 m / 8-bit values. Mirrors studio_fx_compute.hlsl (ProbeEave, UpdateEaveAnchors,
/// ApplyEaveRainDrips); keep both in sync.
/// </summary>
public static class EaveAnchorPlan
{
    public const float Range = 32.0f;
    public const float Cell = 0.18f;
    /// <summary>Ring-buffer side in cells; must be a multiple of the 8x8 compute group.</summary>
    public const int Side = 384;
    /// <summary>Anchor fraction of a cell: [JitterMin, JitterMin + JitterSpan].</summary>
    public const float JitterMin = 0.18f;
    public const float JitterSpan = 0.64f;

    public readonly record struct ProbeSteps(
        float Edge,
        float Mid,
        float Deep,
        float Out1,
        float Out2,
        float ReStep,
        int LipIterations,
        float LipMin,
        float FasciaDrop,
        float FasciaBelowEdge,
        float FasciaBelowMid);

    /// <summary>
    /// Probe distances in metres for a roof map with the given texel size. Floors are sized for the
    /// 0.18 m anchor cell: Edge &gt;= Cell so the lip bracket [0, Edge] contains any lip inside the cell,
    /// Mid / sqrt(2) &gt;= Cell so the 8-direction cliff probe has no axis-aligned dead zone.
    /// </summary>
    public static ProbeSteps Steps(float texelMeters)
    {
        var t = float.IsFinite(texelMeters) && texelMeters > 0f ? texelMeters : 0f;
        var edge = MathF.Max(0.20f, t * 1.50f);
        var mid = MathF.Max(0.27f, t * 2.30f);
        var deep = mid + MathF.Max(0.36f, t * 1.15f);
        var out1 = MathF.Max(0.13f, t * 1.25f);
        var out2 = MathF.Max(0.28f, t * 2.45f);
        var reStep = MathF.Max(0.15f, t * 1.45f);
        return new ProbeSteps(edge, mid, deep, out1, out2, reStep, 4, 0.05f, 0.12f, 0.18f, 0.06f);
    }

    /// <summary>Tangent linear-fit residual tolerance (metres). Lower floor than the 8-bit 0.15 m floor.</summary>
    public static float TangentTolerance(float texelMeters)
    {
        var t = float.IsFinite(texelMeters) && texelMeters > 0f ? texelMeters : 0f;
        return Math.Clamp(0.06f + t * 0.50f, 0.08f, 0.22f);
    }

    /// <summary>Anchor persistence match tolerances (eave height, ground height) in metres.</summary>
    public const float MatchEave = 0.30f;
    public const float MatchGround = 0.25f;

    /// <summary>True when the ring buffer covers the full eave ray range on both sides of the camera.</summary>
    public static bool CoversRange(int side = Side, float cell = Cell, float range = Range)
        => side > 0 && side % 8 == 0 && cell > 0f && (side / 2) * cell >= range;

    /// <summary>Anchor position inside its cell, matching EavePoint in the shader.</summary>
    public static float AnchorFraction(uint hash10)
        => JitterMin + JitterSpan * (hash10 / 1023f);

    /// <summary>Distance from the anchor to the nearest cell edge in metres (DDA containment margin).</summary>
    public static float WindMargin(float r)
        => Cell * (0.5f - MathF.Abs((r - 0.5f) * 0.64f));

    /// <summary>Maximum lateral wind deflection allowed before the drop would leave its DDA cell.</summary>
    public static float WindReach(float r0, float r1, float pxWorld)
        => Math.Clamp(MathF.Min(WindMargin(r0), WindMargin(r1)) - MathF.Max(0.026f, 1.7f * pxWorld), 0f, 0.18f);

    /// <summary>r18 Phase 4: unclamped cross-cell parabolic wind deflection cap in metres.</summary>
    public const float MaxCrossCellWindDeflection = 0.62f;

    /// <summary>r18 Phase 4: maximum upwind cells checked along -windDir during eave DDA traversal.</summary>
    public const int MaxUpwindLookbackCells = 4;

    /// <summary>
    /// Computes the horizontal XZ wind deflection (metres) of a falling eave water parcel after
    /// <paramref name="fallSeconds"/> of gravity fall, capped at <see cref="MaxCrossCellWindDeflection"/>.
    /// Mirrors RoofCommon.hlsli EaveWindOffsetXZ exactly.
    /// </summary>
    public static Vector2 ComputeWindDeflectionXZ(Vector2 windXZ, float fallSeconds)
    {
        if (fallSeconds <= 0f || !float.IsFinite(fallSeconds) ||
            !float.IsFinite(windXZ.X) || !float.IsFinite(windXZ.Y))
            return Vector2.Zero;

        var off = windXZ * (0.14f * fallSeconds * fallSeconds + 0.08f * fallSeconds);
        var len = off.Length();
        if (len > MaxCrossCellWindDeflection)
            off *= MaxCrossCellWindDeflection / len;
        return off;
    }

    /// <summary>
    /// Per-cell emitter probability scale that keeps the world-space drip/stream density of the old
    /// 0.42 m grid when the anchor cell shrinks.
    /// </summary>
    public const float DensityScale = Cell / 0.42f;
}
