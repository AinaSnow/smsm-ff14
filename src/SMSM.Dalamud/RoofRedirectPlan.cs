namespace SMSM.Dalamud;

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

    /// <summary>Accepted roof-map capture sizes for the studio pipeline (native 256 and redirected 2048).</summary>
    public static bool IsAcceptableRoofCaptureSize(int width, int height)
        => width >= MinNativeSize && width <= MaxCaptureSize && width == height;
}
