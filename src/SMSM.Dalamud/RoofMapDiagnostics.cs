using System.Text;

namespace SMSM.Dalamud;

public enum RoofDiagKind
{
    Other = 0,
    RoofTarget = 1,
    RainSample = 2,
}

/// <summary>
/// Read-only observation record of one weather.shpk draw: render targets, viewport, depth, blend and
/// the roof-map SRV bound at the registered roof slot. Pure managed so it is covered by offline tests.
/// </summary>
public readonly record struct RoofDiagSignature(
    int PsIndex,
    int VsIndex,
    int DrawSlot,
    int RtvCount,
    int Rtv0Format,
    int Rtv0Width,
    int Rtv0Height,
    int Rtv0Samples,
    nint Rtv0Resource,
    int ViewportCount,
    int ViewportX,
    int ViewportY,
    int ViewportWidth,
    int ViewportHeight,
    int DsvFormat,
    int SrvFormat,
    int SrvWidth,
    int SrvHeight,
    nint SrvResource,
    int BlendEnabled,
    int SrcBlend,
    int DstBlend,
    int BlendOp,
    int WriteMask,
    int DepthEnabled,
    int DepthWrite)
{
    public bool SameResource => Rtv0Resource != 0 && Rtv0Resource == SrvResource;
}

/// <summary>
/// Read-only record of a draw that targets the native roof-map resource while it is bound as RTV0,
/// regardless of which shader package is active (the producer draw is not a weather.shpk draw).
/// </summary>
public readonly record struct RoofProducerSignature(
    nint PsPtr,
    nint VsPtr,
    nint GsPtr,
    int DrawSlot,
    int RtvCount,
    int Rtv0Format,
    int Rtv0Width,
    int Rtv0Height,
    nint Rtv0Resource,
    int DsvFormat,
    int ViewportCount,
    int ViewportWidth,
    int ViewportHeight,
    int BlendEnabled,
    int SrcBlend,
    int DstBlend,
    int BlendOp,
    int WriteMask,
    int DepthEnabled,
    int DepthWrite,
    string? PsName = null,
    string? VsName = null);

/// <summary>
/// Aggregates roof-map draw signatures and roof-target clears, emits a log line on each new signature
/// (capped), on the first few clears / new clear colors, and on a heartbeat only while activity changed.
/// </summary>
public sealed class RoofMapDiagnostics
{
    public const int MaxLoggedSignatures = 64;
    public const int MaxLoggedClearColors = 8;
    public const int MaxTrackedClearColors = 64;
    public const int MaxLoggedUnclassifiedClears = 16;
    public const int MaxLoggedProducers = 32;
    public const int MaxLoggedProducerBinds = 16;
    public const int MaxLoggedProducerCopies = 16;
    public const int MaxShaderNames = 131072;
    public const int MinSquare = 128;
    public const int MaxSquare = 512;

    private readonly object _gate = new();
    private readonly Dictionary<nint, string> _shaderNames = new();
    private readonly Dictionary<RoofDiagSignature, long> _signatures = new();
    private readonly HashSet<nint> _roofTargetResources = new();
    private readonly HashSet<nint> _roofResources = new();
    private readonly Dictionary<RoofProducerSignature, long> _producerSignatures = new();
    private readonly HashSet<(nint CtxKey, bool Deferred, string Kind)> _producerBinds = new();
    private readonly HashSet<(string Kind, nint Dst, nint Src, int W, int H, int Fmt)> _producerCopies = new();
    private readonly HashSet<(nint CtxKey, int DrawSlot, nint PsPtr)> _producerDeferred = new();
    private readonly HashSet<uint> _clearColors = new();
    private readonly HashSet<(nint Resource, int Width, int Height, int Format)> _unclassifiedClears = new();
    private long _draws, _roofTargetDraws, _rainSampleDraws, _otherDraws, _clears, _unclassifiedClearsTotal, _deferredRoofDraws;
    private long _producerDraws, _producerBindsTotal, _producerCopiesTotal, _producerDeferredTotal;
    private long _redirectBinds, _redirectClears, _redirectFallbackClears, _redirectVpScales, _redirectScissorScales, _redirectSrvSwaps, _redirectActivations;
    private long _loggedSignatures, _loggedProducers, _loggedProducerBinds, _loggedProducerCopies, _loggedProducerDeferred;
    private long _lastHeartbeatMs = -1;
    private long _lastHeartbeatDraws, _lastHeartbeatClears;
    private bool _hasClear;
    private float _clearR, _clearG, _clearB, _clearA;

    public long Draws { get { lock (_gate) return _draws; } }
    public long RoofTargetDraws { get { lock (_gate) return _roofTargetDraws; } }
    public long RainSampleDraws { get { lock (_gate) return _rainSampleDraws; } }
    public long OtherDraws { get { lock (_gate) return _otherDraws; } }
    public long Clears { get { lock (_gate) return _clears; } }
    public long UnclassifiedClears { get { lock (_gate) return _unclassifiedClearsTotal; } }
    public long DeferredRoofDraws { get { lock (_gate) return _deferredRoofDraws; } }
    public long ProducerDraws { get { lock (_gate) return _producerDraws; } }
    public long ProducerBinds { get { lock (_gate) return _producerBindsTotal; } }
    public long ProducerCopies { get { lock (_gate) return _producerCopiesTotal; } }
    public long ProducerDeferredDraws { get { lock (_gate) return _producerDeferredTotal; } }
    public int LoggedProducerCount { get { lock (_gate) return (int)_loggedProducers; } }
    public long RedirectBinds { get { lock (_gate) return _redirectBinds; } }
    public long RedirectClears { get { lock (_gate) return _redirectClears; } }
    public long RedirectFallbackClears { get { lock (_gate) return _redirectFallbackClears; } }
    public long RedirectViewportScales { get { lock (_gate) return _redirectVpScales; } }
    public long RedirectScissorScales { get { lock (_gate) return _redirectScissorScales; } }
    public long RedirectSrvSwaps { get { lock (_gate) return _redirectSrvSwaps; } }
    public long RedirectActivations { get { lock (_gate) return _redirectActivations; } }

    public void NoteDeferredDraw()
    {
        lock (_gate) _deferredRoofDraws++;
    }
    public int SignatureCount { get { lock (_gate) return _signatures.Count; } }
    public int LoggedSignatureCount { get { lock (_gate) return (int)_loggedSignatures; } }
    public bool HasClear { get { lock (_gate) return _hasClear; } }
    public (float R, float G, float B, float A) LastClearColor { get { lock (_gate) return (_clearR, _clearG, _clearB, _clearA); } }
    public IReadOnlyCollection<nint> RoofTargetResources { get { lock (_gate) return _roofTargetResources.ToArray(); } }

    public static bool IsSmallSquare(int width, int height)
        => width >= MinSquare && width <= MaxSquare && width == height;

    public static RoofDiagKind Classify(in RoofDiagSignature s)
    {
        if (s.RtvCount > 0 && IsSmallSquare(s.Rtv0Width, s.Rtv0Height))
            return RoofDiagKind.RoofTarget;
        if (IsSmallSquare(s.SrvWidth, s.SrvHeight))
            return RoofDiagKind.RainSample;
        return RoofDiagKind.Other;
    }

    public bool IsRoofTargetResource(nint resource)
    {
        if (resource == 0) return false;
        lock (_gate) return _roofTargetResources.Contains(resource) || _roofResources.Contains(resource);
    }

    public bool HasRoofResources { get { lock (_gate) return _roofResources.Count > 0; } }

    /// <summary>Registers a roof-map resource that is not learned from draws (the self-built 2048 redirect target).</summary>
    public void NoteRoofResource(nint resource)
    {
        if (resource == 0) return;
        lock (_gate) _roofResources.Add(resource);
    }

    public void NoteRedirectBind() { lock (_gate) _redirectBinds++; }
    public void NoteRedirectClear() { lock (_gate) _redirectClears++; }
    public void NoteRedirectFallbackClear() { lock (_gate) { _redirectClears++; _redirectFallbackClears++; } }
    public void NoteRedirectViewport() { lock (_gate) _redirectVpScales++; }
    public void NoteRedirectScissor() { lock (_gate) _redirectScissorScales++; }
    public void NoteRedirectSrv() { lock (_gate) _redirectSrvSwaps++; }
    public void NoteRedirectActivation(bool active) { if (active) lock (_gate) _redirectActivations++; }

    private bool IsRoofResourceLocked(nint resource)
        => resource != 0 && (_roofTargetResources.Contains(resource) || _roofResources.Contains(resource));

    public void NoteShaderName(nint ptr, string? name)
    {
        if (ptr == 0 || string.IsNullOrEmpty(name)) return;
        lock (_gate)
        {
            if (_shaderNames.Count < MaxShaderNames || _shaderNames.ContainsKey(ptr))
                _shaderNames[ptr] = name!;
        }
    }

    public bool TryGetShaderName(nint ptr, out string name)
    {
        if (ptr != 0)
        {
            lock (_gate)
            {
                if (_shaderNames.TryGetValue(ptr, out var found)) { name = found; return true; }
            }
        }
        name = string.Empty;
        return false;
    }

    public int ShaderNameCount { get { lock (_gate) return _shaderNames.Count; } }

    public string? Observe(in RoofDiagSignature sig, long nowMs, long heartbeatMs = 5000)
    {
        lock (_gate)
        {
            _draws++;
            var kind = Classify(sig);
            // With the 2048x2048 roof redirect the weather draw samples the high-resolution roof SRV,
            // which is not a small square; classify it as a rain sample by learned roof resource identity.
            if (kind == RoofDiagKind.Other && sig.SrvWidth > 0 && IsRoofResourceLocked(sig.SrvResource))
                kind = RoofDiagKind.RainSample;
            switch (kind)
            {
                case RoofDiagKind.RoofTarget:
                    _roofTargetDraws++;
                    if (sig.Rtv0Resource != 0) { _roofTargetResources.Add(sig.Rtv0Resource); _roofResources.Add(sig.Rtv0Resource); }
                    break;
                case RoofDiagKind.RainSample:
                    _rainSampleDraws++;
                    // The SRV sampled by the rain draw is the native roof map; learn its resource pointer
                    // so clears/binds/draws targeting it are classified even without a weather.shpk producer.
                    if (sig.SrvResource != 0) _roofResources.Add(sig.SrvResource);
                    break;
                default:
                    _otherDraws++;
                    break;
            }

            bool isNew = !_signatures.TryGetValue(sig, out var count);
            _signatures[sig] = count + 1;

            if (isNew && _loggedSignatures < MaxLoggedSignatures)
            {
                _loggedSignatures++;
                return $"[SMSM] RoofDiag new#{_loggedSignatures} {FormatSignature(sig, kind)}";
            }

            if (heartbeatMs > 0)
            {
                if (_lastHeartbeatMs < 0)
                {
                    _lastHeartbeatMs = nowMs;
                    _lastHeartbeatDraws = _draws;
                    _lastHeartbeatClears = _clears;
                }
                else if (nowMs - _lastHeartbeatMs >= heartbeatMs)
                {
                    bool changed = _draws != _lastHeartbeatDraws || _clears != _lastHeartbeatClears;
                    _lastHeartbeatMs = nowMs;
                    _lastHeartbeatDraws = _draws;
                    _lastHeartbeatClears = _clears;
                    if (changed)
                        return $"[SMSM] RoofDiag heartbeat {FormatCountersLocked()}";
                }
            }
            return null;
        }
    }

    public string? ObserveClear(nint rtvResource, float r, float g, float b, float a, long nowMs)
    {
        if (rtvResource == 0) return null;
        lock (_gate)
        {
            if (!_roofTargetResources.Contains(rtvResource) && !_roofResources.Contains(rtvResource))
                return null;
            _clears++;
            _hasClear = true;
            _clearR = r; _clearG = g; _clearB = b; _clearA = a;
            var key = ColorKey(r, g, b, a);
            bool newColor = _clearColors.Count < MaxTrackedClearColors && _clearColors.Add(key);
            bool log = newColor && _clearColors.Count <= MaxLoggedClearColors;
            return log
                ? $"[SMSM] RoofDiag clear#{_clears} res=0x{rtvResource:X} rgba=({r:0.###},{g:0.###},{b:0.###},{a:0.###}) {FormatCountersLocked()}"
                : null;
        }
    }

    public string? ObserveUnclassifiedClear(nint rtvResource, int width, int height, int format, float r, float g, float b, float a)
    {
        if (!IsSmallSquare(width, height)) return null;
        lock (_gate)
        {
            _unclassifiedClearsTotal++;
            var key = (rtvResource, width, height, format);
            if (_unclassifiedClears.Add(key) && _unclassifiedClears.Count <= MaxLoggedUnclassifiedClears)
                return $"[SMSM] RoofDiag smallClear new#{_unclassifiedClears.Count} res=0x{rtvResource:X} {width}x{height} {FormatName(format)} rgba=({r:0.###},{g:0.###},{b:0.###},{a:0.###})";
            return null;
        }
    }

    public string? ObserveProducerBind(nint ctxKey, bool deferred, nint res, int width, int height, int format, nint lastPsPtr, string kind)
    {
        lock (_gate)
        {
            _producerBindsTotal++;
            var key = (ctxKey, deferred, kind);
            if (!_producerBinds.Add(key) || _loggedProducerBinds >= MaxLoggedProducerBinds)
                return null;
            _loggedProducerBinds++;
            return $"[SMSM] RoofDiag bind#{_loggedProducerBinds} kind={kind} ctx=0x{ctxKey:X} deferred={(deferred ? 1 : 0)} res=0x{res:X} {width}x{height} {FormatName(format)} lastPs=0x{lastPsPtr:X}";
        }
    }

    public string? ObserveProducer(in RoofProducerSignature sig)
    {
        lock (_gate)
        {
            _producerDraws++;
            bool isNew = !_producerSignatures.TryGetValue(sig, out var count);
            _producerSignatures[sig] = count + 1;
            if (!isNew || _loggedProducers >= MaxLoggedProducers)
                return null;
            _loggedProducers++;
            return $"[SMSM] RoofDiag producer#{_loggedProducers} {FormatProducerSignature(sig)} {FormatCountersLocked()}";
        }
    }

    public string? ObserveProducerDeferred(nint ctxKey, int drawSlot, nint lastPsPtr)
    {
        lock (_gate)
        {
            _producerDeferredTotal++;
            var key = (ctxKey, drawSlot, lastPsPtr);
            if (!_producerDeferred.Add(key) || _loggedProducerDeferred >= MaxLoggedProducerBinds)
                return null;
            _loggedProducerDeferred++;
            return $"[SMSM] RoofDiag producerDeferred#{_loggedProducerDeferred} ctx=0x{ctxKey:X} draw={DrawSlotName(drawSlot)} lastPs=0x{lastPsPtr:X} {FormatCountersLocked()}";
        }
    }

    public string? ObserveProducerCopy(string kind, nint dstRes, int dstW, int dstH, int dstFmt, nint srcRes, int srcW, int srcH, int srcFmt)
    {
        lock (_gate)
        {
            _producerCopiesTotal++;
            var key = (kind, dstRes, srcRes, srcW, srcH, srcFmt);
            if (!_producerCopies.Add(key) || _loggedProducerCopies >= MaxLoggedProducerCopies)
                return null;
            _loggedProducerCopies++;
            return $"[SMSM] RoofDiag copy#{_loggedProducerCopies} kind={kind} dst=0x{dstRes:X} {dstW}x{dstH} {FormatName(dstFmt)} src=0x{srcRes:X} {srcW}x{srcH} {FormatName(srcFmt)}";
        }
    }

    public static string FormatProducerSignature(in RoofProducerSignature s)
    {
        var sb = new StringBuilder();
        sb.Append("ps=0x").Append(s.PsPtr.ToString("X"));
        if (!string.IsNullOrEmpty(s.PsName)) sb.Append('(').Append(s.PsName).Append(')');
        sb.Append(" vs=0x").Append(s.VsPtr.ToString("X"));
        if (!string.IsNullOrEmpty(s.VsName)) sb.Append('(').Append(s.VsName).Append(')');
        sb.Append(" gs=0x").Append(s.GsPtr.ToString("X"));
        sb.Append(" draw=").Append(DrawSlotName(s.DrawSlot));
        sb.Append(" rtvs=").Append(s.RtvCount);
        if (s.RtvCount > 0)
            sb.Append(" rtv0=").Append(s.Rtv0Width).Append('x').Append(s.Rtv0Height)
              .Append(' ').Append(FormatName(s.Rtv0Format)).Append(" res=0x").Append(s.Rtv0Resource.ToString("X"));
        sb.Append(" vp=").Append(s.ViewportCount).Append(':').Append(s.ViewportWidth).Append('x').Append(s.ViewportHeight);
        sb.Append(" dsv=").Append(s.DsvFormat == 0 ? "none" : FormatName(s.DsvFormat));
        sb.Append(" blend=").Append(s.BlendEnabled != 0
            ? $"{BlendName(s.SrcBlend)}+{BlendName(s.DstBlend)}/{BlendOpName(s.BlendOp)} mask={s.WriteMask}"
            : $"off mask={s.WriteMask}");
        sb.Append(" depth=").Append(s.DepthEnabled == 0 ? "off" : (s.DepthWrite != 0 ? "write" : "test"));
        return sb.ToString();
    }

    public string FormatSummary()
    {
        lock (_gate) return "[SMSM] RoofDiag summary " + FormatCountersLocked();
    }

    private string FormatCountersLocked()
        => $"draws={_draws} (roofTarget={_roofTargetDraws} rainSample={_rainSampleDraws} other={_otherDraws} deferred={_deferredRoofDraws}) sigs={_signatures.Count} clears={_clears} smallClears={_unclassifiedClearsTotal} producer={_producerDraws} binds={_producerBindsTotal} copies={_producerCopiesTotal} producerDeferred={_producerDeferredTotal} redirect=(binds={_redirectBinds} clears={_redirectClears} vp={_redirectVpScales} scissor={_redirectScissorScales} srv={_redirectSrvSwaps} act={_redirectActivations}) fbClears={_redirectFallbackClears} lastClear=({_clearR:0.###},{_clearG:0.###},{_clearB:0.###},{_clearA:0.###})";

    private static uint ColorKey(float r, float g, float b, float a)
    {
        static uint Q(float v) => (uint)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
        return Q(r) | (Q(g) << 8) | (Q(b) << 16) | (Q(a) << 24);
    }

    public static string DrawSlotName(int slot) => slot switch
    {
        12 => "DrawIndexed",
        13 => "Draw",
        20 => "DrawIndexedInstanced",
        21 => "DrawInstanced",
        38 => "DrawAuto",
        39 => "DrawIndexedInstancedIndirect",
        40 => "DrawInstancedIndirect",
        _ => slot.ToString(),
    };

    public static string FormatName(int format) => format switch
    {
        0 => "UNKNOWN",
        2 => "R32G32B32A32_FLOAT",
        10 => "R16G16B16A16_FLOAT",
        11 => "R16G16B16A16_UNORM",
        13 => "R16G16B16A16_SNORM",
        16 => "R32G32_FLOAT",
        24 => "R10G10B10A2_UNORM",
        27 => "R8G8B8A8_TYPELESS",
        28 => "R8G8B8A8_UNORM",
        29 => "R8G8B8A8_UNORM_SRGB",
        34 => "R16G16_FLOAT",
        35 => "R16G16_UNORM",
        40 => "D32_FLOAT",
        41 => "R32_FLOAT",
        45 => "R24G8_TYPELESS",
        46 => "D24_UNORM_S8_UINT",
        54 => "R16_TYPELESS",
        56 => "R16_UNORM",
        87 => "B8G8R8A8_UNORM",
        88 => "B8G8R8A8_UNORM_SRGB",
        90 => "B8G8R8X8_UNORM",
        91 => "B8G8R8A8_TYPELESS",
        _ => $"fmt{format}",
    };

    public static string BlendName(int blend) => blend switch
    {
        1 => "ZERO",
        2 => "ONE",
        3 => "SRC_COLOR",
        4 => "INV_SRC_COLOR",
        5 => "SRC_ALPHA",
        6 => "INV_SRC_ALPHA",
        7 => "DEST_ALPHA",
        8 => "INV_DEST_ALPHA",
        9 => "DEST_COLOR",
        10 => "INV_DEST_COLOR",
        11 => "SRC_ALPHA_SAT",
        14 => "BLEND_FACTOR",
        15 => "INV_BLEND_FACTOR",
        _ => blend.ToString(),
    };

    public static string BlendOpName(int op) => op switch
    {
        1 => "ADD",
        2 => "SUBTRACT",
        3 => "REV_SUBTRACT",
        4 => "MIN",
        5 => "MAX",
        _ => op.ToString(),
    };

    public static string FormatSignature(in RoofDiagSignature s, RoofDiagKind kind)
    {
        var sb = new StringBuilder();
        sb.Append("kind=").Append(kind);
        sb.Append(" ps=").Append(s.PsIndex);
        sb.Append(" vs=").Append(s.VsIndex);
        sb.Append(" draw=").Append(DrawSlotName(s.DrawSlot));
        sb.Append(" rtvs=").Append(s.RtvCount);
        if (s.RtvCount > 0)
        {
            sb.Append(" rtv0=").Append(s.Rtv0Width).Append('x').Append(s.Rtv0Height)
              .Append(' ').Append(FormatName(s.Rtv0Format));
            if (s.Rtv0Samples > 1) sb.Append(" msaa").Append(s.Rtv0Samples);
            sb.Append(" res=0x").Append(s.Rtv0Resource.ToString("X"));
        }
        sb.Append(" vp=").Append(s.ViewportCount).Append(':')
          .Append(s.ViewportX).Append(',').Append(s.ViewportY).Append(',')
          .Append(s.ViewportWidth).Append('x').Append(s.ViewportHeight);
        sb.Append(" dsv=").Append(s.DsvFormat == 0 ? "none" : FormatName(s.DsvFormat));
        if (s.SrvWidth > 0)
            sb.Append(" srv=").Append(s.SrvWidth).Append('x').Append(s.SrvHeight)
              .Append(' ').Append(FormatName(s.SrvFormat)).Append(" res=0x").Append(s.SrvResource.ToString("X"));
        else
            sb.Append(" srv=none");
        if (s.SameResource) sb.Append(" SAME_RES");
        sb.Append(" blend=").Append(s.BlendEnabled != 0
            ? $"{BlendName(s.SrcBlend)}+{BlendName(s.DstBlend)}/{BlendOpName(s.BlendOp)} mask={s.WriteMask}"
            : $"off mask={s.WriteMask}");
        sb.Append(" depth=").Append(s.DepthEnabled == 0 ? "off" : (s.DepthWrite != 0 ? "write" : "test"));
        return sb.ToString();
    }
}
