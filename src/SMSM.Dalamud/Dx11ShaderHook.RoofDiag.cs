using System.Runtime.InteropServices;
using Dalamud.Hooking;
using TerraFX.Interop.DirectX;

namespace SMSM.Dalamud;

public sealed unsafe partial class Dx11ShaderHook
{
    internal RoofMapDiagnostics RoofDiagnostics { get; } = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<nint, byte> _roofDeferredLogged = new();
    // Contexts whose current RTV0 is the learned native roof-map resource; consumed by the draw hooks.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<nint, byte> _roofProducerPending = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<nint, byte> _hookedRoofBindAddrs = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<nint, byte> _hookedRoofClearAddrs = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<nint, byte> _hookedRoofCopyAddrs = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<nint, byte> _hookedRoofDrawAddrs = new();
    private Hook<ClearRenderTargetViewDelegate>? _clearRtvHook;
    private Hook<ClearRenderTargetViewDelegate>? _defClearRtvHook;
    private Hook<AutoDraw>? _roofDrawAutoHook;
    private Hook<IndirectDraw>? _roofDrawIdxIndirectHook;
    private Hook<IndirectDraw>? _roofDrawInstIndirectHook;
    private Hook<OMSetRenderTargetsDelegate>? _omSetRtvHook;
    private Hook<OMSetRenderTargetsAndUavDelegate>? _omSetRtvUavHook;
    private Hook<OMSetRenderTargetsDelegate>? _defOmSetRtvHook;
    private Hook<CopyResourceDelegate>? _copyResourceHook;
    private Hook<CopySubresourceRegionDelegate>? _copySubresourceHook;
    private Hook<ResolveSubresourceDelegate>? _resolveSubresourceHook;
    private Hook<CopyResourceDelegate>? _defCopyResourceHook;
    private Hook<CopySubresourceRegionDelegate>? _defCopySubresourceHook;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void ClearRenderTargetViewDelegate(
        ID3D11DeviceContext* context,
        ID3D11RenderTargetView* pRenderTargetView,
        float* colorRGBA);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void OMSetRenderTargetsDelegate(
        ID3D11DeviceContext* context,
        uint numViews,
        ID3D11RenderTargetView** ppRenderTargetViews,
        ID3D11DepthStencilView* pDepthStencilView);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void OMSetRenderTargetsAndUavDelegate(
        ID3D11DeviceContext* context,
        uint numViews,
        ID3D11RenderTargetView** ppRenderTargetViews,
        ID3D11DepthStencilView* pDepthStencilView,
        uint uavStartSlot,
        uint numUavs,
        ID3D11UnorderedAccessView** ppUnorderedAccessViews,
        uint* pUAVInitialCounts);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void CopyResourceDelegate(
        ID3D11DeviceContext* context,
        ID3D11Resource* pDstResource,
        ID3D11Resource* pSrcResource);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void CopySubresourceRegionDelegate(
        ID3D11DeviceContext* context,
        ID3D11Resource* pDstResource,
        uint dstSubresource,
        uint dstX,
        uint dstY,
        uint dstZ,
        ID3D11Resource* pSrcResource,
        uint srcSubresource,
        D3D11_BOX* pSrcBox);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void ResolveSubresourceDelegate(
        ID3D11DeviceContext* context,
        ID3D11Resource* pDstResource,
        uint dstSubresource,
        ID3D11Resource* pSrcResource,
        uint srcSubresource,
        DXGI_FORMAT format);

    // Read-only: records RTV0/format/viewport/DSV/blend/SRV of every first draw after a weather roof PS bind.
    private void ObserveRoofDiag(ID3D11DeviceContext* ctx, int psIndex, int vsIndex, int drawSlot, uint roofSrvSlot)
    {
        if (_shuttingDown || _bypassAll || ctx == null) return;
        // Get* state queries are only valid on the immediate context; deferred contexts only record commands.
        if (ctx != _immediateContext) return;
        try
        {
            ID3D11RenderTargetView** rtvs = stackalloc ID3D11RenderTargetView*[8];
            for (int i = 0; i < 8; i++) rtvs[i] = null;
            ID3D11DepthStencilView* dsv = null;
            ID3D11ShaderResourceView* srv = null;
            ID3D11BlendState* blend = null;
            ID3D11DepthStencilState* depth = null;
            D3D11_VIEWPORT* vps = stackalloc D3D11_VIEWPORT[8];
            try
            {
                ctx->OMGetRenderTargets(8, rtvs, &dsv);
                ctx->PSGetShaderResources(roofSrvSlot, 1, &srv);
                ctx->OMGetBlendState(&blend, null, null);
                ctx->OMGetDepthStencilState(&depth, null);
                uint vpCount = 8;
                ctx->RSGetViewports(&vpCount, vps);

                int rtvCount = 0;
                for (int i = 0; i < 8; i++) if (rtvs[i] != null) rtvCount++;

                int rtv0Fmt = 0, rtv0W = 0, rtv0H = 0, rtv0Samples = 0;
                nint rtv0Res = 0;
                if (rtvs[0] != null && GpuTargetSet.TryGetRtvInfo(rtvs[0], out var w0, out var h0, out var f0, out var res0, out var s0))
                {
                    rtv0Fmt = (int)f0; rtv0W = (int)w0; rtv0H = (int)h0; rtv0Res = res0; rtv0Samples = (int)s0;
                }

                int srvFmt = 0, srvW = 0, srvH = 0;
                nint srvRes = 0;
                if (srv != null && GpuTargetSet.TryGetSrvInfo(srv, out var sw, out var sh, out var sf, out var sres))
                {
                    srvFmt = (int)sf; srvW = (int)sw; srvH = (int)sh; srvRes = sres;
                }

                int dsvFmt = 0;
                if (dsv != null)
                {
                    D3D11_DEPTH_STENCIL_VIEW_DESC dd;
                    dsv->GetDesc(&dd);
                    dsvFmt = (int)dd.Format;
                }

                int blendEnabled = 0, srcBlend = 0, dstBlend = 0, blendOp = 0, writeMask = 0;
                if (blend != null)
                {
                    D3D11_BLEND_DESC bd;
                    blend->GetDesc(&bd);
                    var rt = bd.RenderTarget[0];
                    blendEnabled = rt.BlendEnable ? 1 : 0;
                    srcBlend = (int)rt.SrcBlend;
                    dstBlend = (int)rt.DestBlend;
                    blendOp = (int)rt.BlendOp;
                    writeMask = (int)rt.RenderTargetWriteMask;
                }

                int depthEnabled = 0, depthWrite = 0;
                if (depth != null)
                {
                    D3D11_DEPTH_STENCIL_DESC zd;
                    depth->GetDesc(&zd);
                    depthEnabled = zd.DepthEnable ? 1 : 0;
                    depthWrite = (int)zd.DepthWriteMask != 0 ? 1 : 0;
                }

                int vpCountI = (int)Math.Min(vpCount, 8u);
                int vx = 0, vy = 0, vw = 0, vh = 0;
                if (vpCountI > 0)
                {
                    vx = (int)MathF.Round(vps[0].TopLeftX);
                    vy = (int)MathF.Round(vps[0].TopLeftY);
                    vw = (int)MathF.Round(vps[0].Width);
                    vh = (int)MathF.Round(vps[0].Height);
                }

                var sig = new RoofDiagSignature(
                    psIndex, vsIndex, drawSlot, rtvCount, rtv0Fmt, rtv0W, rtv0H, rtv0Samples, rtv0Res,
                    vpCountI, vx, vy, vw, vh, dsvFmt, srvFmt, srvW, srvH, srvRes,
                    blendEnabled, srcBlend, dstBlend, blendOp, writeMask, depthEnabled, depthWrite);
                var line = RoofDiagnostics.Observe(sig, Environment.TickCount64);
                if (line != null) _log.Information(line);
            }
            finally
            {
                if (dsv != null) dsv->Release();
                if (srv != null) srv->Release();
                if (blend != null) blend->Release();
                if (depth != null) depth->Release();
                for (int i = 0; i < 8; i++) if (rtvs[i] != null) rtvs[i]->Release();
            }
        }
        catch { /* diagnostics must never disturb rendering */ }
    }

    // Registers a pointer -> shader source name (shpk/shcd path + index) for read-only diagnostics.
    public void NoteShaderName(nint ptr, string? name) => RoofDiagnostics.NoteShaderName(ptr, name);

    private static bool TryGetTextureInfo(ID3D11Resource* res, out int w, out int h, out int fmt)
    {
        w = 0; h = 0; fmt = 0;
        if (res == null) return false;
        try
        {
            var iid = typeof(ID3D11Texture2D).GUID;
            ID3D11Texture2D* tex = null;
            if (res->QueryInterface(&iid, (void**)&tex).FAILED || tex == null) return false;
            try
            {
                D3D11_TEXTURE2D_DESC d;
                tex->GetDesc(&d);
                w = (int)d.Width; h = (int)d.Height; fmt = (int)d.Format;
                return true;
            }
            finally { tex->Release(); }
        }
        catch { return false; }
    }

    // Called from OMSetRenderTargets hooks: remember when RTV0 becomes a small-square render target
    // (the native roof map is 256x256; other 256x256/352x352 targets are also recorded so the
    // producer is captured even before a rain draw reveals which resource is the roof map).
    private void OnRoofRtvBind(ID3D11DeviceContext* ctx, ID3D11RenderTargetView* rtv0, string kind)
    {
        if (_shuttingDown || _bypassAll || ctx == null) return;
        var ctxKey = (nint)ctx;
        try
        {
            if (rtv0 == null) return;
            if (!GpuTargetSet.TryGetRtvInfo(rtv0, out var w, out var h, out var fmt, out var res, out _))
                return;
            bool candidate = res != 0 && (RoofDiagnostics.IsRoofTargetResource(res) || RoofMapDiagnostics.IsSmallSquare((int)w, (int)h));
            if (candidate)
            {
                _roofProducerPending[ctxKey] = 1;
                _lastPsPtr.TryGetValue(ctxKey, out var lastPs);
                var line = RoofDiagnostics.ObserveProducerBind(ctxKey, ctx != _immediateContext, res, (int)w, (int)h, (int)fmt, lastPs, kind);
                if (line != null) _log.Information(line);
            }
            else
            {
                _roofProducerPending.TryRemove(ctxKey, out _);
            }
        }
        catch { /* diagnostics must never disturb rendering */ }
    }

    // Called from the draw hooks whenever the context's RTV0 is the learned roof-map resource.
    private void ObserveRoofProducer(ID3D11DeviceContext* ctx, int drawSlot)
    {
        if (_shuttingDown || _bypassAll || ctx == null) return;
        var ctxKey = (nint)ctx;
        if (ctx != _immediateContext)
        {
            _lastPsPtr.TryGetValue(ctxKey, out var lastPs);
            var line = RoofDiagnostics.ObserveProducerDeferred(ctxKey, drawSlot, lastPs);
            if (line != null) _log.Information(line);
            return;
        }
        try
        {
            ID3D11RenderTargetView* rtv0 = null;
            ID3D11DepthStencilView* dsv = null;
            ID3D11PixelShader* ps = null;
            ID3D11VertexShader* vs = null;
            ID3D11GeometryShader* gs = null;
            ID3D11BlendState* blend = null;
            ID3D11DepthStencilState* depth = null;
            D3D11_VIEWPORT* vps = stackalloc D3D11_VIEWPORT[8];
            try
            {
                ctx->OMGetRenderTargets(1, &rtv0, &dsv);
                ctx->PSGetShader(&ps, null, null);
                ctx->VSGetShader(&vs, null, null);
                ctx->GSGetShader(&gs, null, null);
                ctx->OMGetBlendState(&blend, null, null);
                ctx->OMGetDepthStencilState(&depth, null);
                uint vpCount = 8;
                ctx->RSGetViewports(&vpCount, vps);

                int rtvCount = rtv0 != null ? 1 : 0;
                int rtv0Fmt = 0, rtv0W = 0, rtv0H = 0;
                nint rtv0Res = 0;
                if (rtv0 != null && GpuTargetSet.TryGetRtvInfo(rtv0, out var w0, out var h0, out var f0, out var res0, out _))
                {
                    rtv0Fmt = (int)f0; rtv0W = (int)w0; rtv0H = (int)h0; rtv0Res = res0;
                }

                int dsvFmt = 0;
                if (dsv != null)
                {
                    D3D11_DEPTH_STENCIL_VIEW_DESC dd;
                    dsv->GetDesc(&dd);
                    dsvFmt = (int)dd.Format;
                }

                int blendEnabled = 0, srcBlend = 0, dstBlend = 0, blendOp = 0, writeMask = 0;
                if (blend != null)
                {
                    D3D11_BLEND_DESC bd;
                    blend->GetDesc(&bd);
                    var rt = bd.RenderTarget[0];
                    blendEnabled = rt.BlendEnable ? 1 : 0;
                    srcBlend = (int)rt.SrcBlend;
                    dstBlend = (int)rt.DestBlend;
                    blendOp = (int)rt.BlendOp;
                    writeMask = (int)rt.RenderTargetWriteMask;
                }

                int depthEnabled = 0, depthWrite = 0;
                if (depth != null)
                {
                    D3D11_DEPTH_STENCIL_DESC zd;
                    depth->GetDesc(&zd);
                    depthEnabled = zd.DepthEnable ? 1 : 0;
                    depthWrite = (int)zd.DepthWriteMask != 0 ? 1 : 0;
                }

                int vpCountI = (int)Math.Min(vpCount, 8u);
                int vw = 0, vh = 0;
                if (vpCountI > 0)
                {
                    vw = (int)MathF.Round(vps[0].Width);
                    vh = (int)MathF.Round(vps[0].Height);
                }

                RoofDiagnostics.TryGetShaderName((nint)ps, out var psName);
                RoofDiagnostics.TryGetShaderName((nint)vs, out var vsName);
                var sig = new RoofProducerSignature(
                    (nint)ps, (nint)vs, (nint)gs, drawSlot,
                    rtvCount, rtv0Fmt, rtv0W, rtv0H, rtv0Res,
                    dsvFmt, vpCountI, vw, vh,
                    blendEnabled, srcBlend, dstBlend, blendOp, writeMask, depthEnabled, depthWrite,
                    psName.Length > 0 ? psName : null, vsName.Length > 0 ? vsName : null);
                var line = RoofDiagnostics.ObserveProducer(sig);
                if (line != null) _log.Information(line);
            }
            finally
            {
                if (rtv0 != null) rtv0->Release();
                if (dsv != null) dsv->Release();
                if (ps != null) ps->Release();
                if (vs != null) vs->Release();
                if (gs != null) gs->Release();
                if (blend != null) blend->Release();
                if (depth != null) depth->Release();
            }
        }
        catch { /* diagnostics must never disturb rendering */ }
    }

    private void ObserveRoofCopy(string kind, ID3D11Resource* dst, ID3D11Resource* src)
    {
        if (_shuttingDown || _bypassAll || dst == null) return;
        try
        {
            if (!TryGetTextureInfo(dst, out var dw, out var dh, out var df)) return;
            bool candidate = RoofDiagnostics.IsRoofTargetResource((nint)dst) || RoofMapDiagnostics.IsSmallSquare(dw, dh);
            if (!candidate) return;
            TryGetTextureInfo(src, out var sw, out var sh, out var sf);
            var line = RoofDiagnostics.ObserveProducerCopy(kind, (nint)dst, dw, dh, df, (nint)src, sw, sh, sf);
            if (line != null) _log.Information(line);
        }
        catch { /* diagnostics must never disturb rendering */ }
    }

    private void ObserveRoofClear(ID3D11DeviceContext* ctx, ID3D11RenderTargetView* rtv, float* color)
    {
        if (rtv == null || rtv == _roofHiResRtv) return;
        try
        {
            float r = 0, g = 0, b = 0, a = 0;
            if (color != null) { r = color[0]; g = color[1]; b = color[2]; a = color[3]; }
            if (!GpuTargetSet.TryGetRtvInfo(rtv, out var w, out var h, out var fmt, out var resPtr, out _))
                return;
            string? line;
            if (RoofDiagnostics.IsRoofTargetResource(resPtr))
            {
                // The roof map is cleared every frame; use that beat to make sure the active context
                // vtable's OMSetRenderTargets entry is hooked even if d3d11 swapped the vtable variant.
                EnsureRoofProducerHooksForContext(ctx);
                line = RoofDiagnostics.ObserveClear(resPtr, r, g, b, a, Environment.TickCount64);
            }
            else
                line = RoofDiagnostics.ObserveUnclassifiedClear(resPtr, (int)w, (int)h, (int)fmt, r, g, b, a);
            if (line != null) _log.Information(line);
        }
        catch { /* diagnostics must never disturb rendering */ }
    }

    private void TryHookRoofClearSlot(void** vtbl, bool isDeferred = false)
    {
        if (vtbl == null) return;
        var addr = (nint)vtbl[VtblClearRenderTargetView];
        if (addr == 0 || _hookedRoofClearAddrs.ContainsKey(addr) || _hookedRoofClearAddrs.Count >= 16)
            return;
        lock (_hookInstallLock)
        {
            if (_hookedRoofClearAddrs.ContainsKey(addr) || !_hookedRoofClearAddrs.TryAdd(addr, 1))
                return;
            Hook<ClearRenderTargetViewDelegate>? hook = null;
            hook = _interop.HookFromAddress<ClearRenderTargetViewDelegate>(addr, (ctx, rtv, color) =>
            {
                Interlocked.Increment(ref _activeCallbacks);
                try
                {
                    if (!_shuttingDown)
                    {
                        ObserveRoofClear(ctx, rtv, color);
                        MirrorRoofClearToHiRes(hook!.Original, ctx, rtv, color);
                    }
                    hook!.Original(ctx, rtv, color);
                }
                finally { Interlocked.Decrement(ref _activeCallbacks); }
            });
            hook.Enable();
            if (!isDeferred && _clearRtvHook == null)
            {
                _clearRtvHook = hook;
            }
            else if (isDeferred && _defClearRtvHook == null)
            {
                _defClearRtvHook = hook;
            }
            else
            {
                _dynamicHookDisablers.Add(() => hook.Disable());
                _dynamicHooks.Add(hook);
                _log.Information($"[SMSM] Dynamically hooked swapped DX11 ClearRenderTargetView variant at 0x{addr:X}");
            }
        }
    }

    private void InstallRoofClearHook()
    {
        TryHookRoofClearSlot(*(void***)_immediateContext, isDeferred: false);
    }

    private void InstallRoofClearHookForDeferred(ID3D11DeviceContext* deferredContext)
    {
        if (deferredContext == null) return;
        TryHookRoofClearSlot(*(void***)deferredContext, isDeferred: true);
    }

    // Hooks OMSetRenderTargets / OMSetRenderTargetsAndUnorderedAccessViews on the immediate context vtable.
    private void InstallRoofProducerHooks()
    {
        var vtbl = *(void***)_immediateContext;
        var omAddr = (nint)vtbl[VtblOMSetRenderTargets];
        if (omAddr != 0 && _hookedRoofBindAddrs.TryAdd(omAddr, 1))
        {
            Hook<OMSetRenderTargetsDelegate>? hook = null;
            hook = _interop.HookFromAddress<OMSetRenderTargetsDelegate>(omAddr, (ctx, numViews, ppRtvs, dsv) =>
            {
                Interlocked.Increment(ref _activeCallbacks);
                try
                {
                    HandleRoofOmSetRenderTargets(hook!.Original, ctx, numViews, ppRtvs, dsv, "OMSetRenderTargets");
                }
                finally { Interlocked.Decrement(ref _activeCallbacks); }
            });
            hook.Enable();
            _omSetRtvHook = hook;
        }
        var omUavAddr = (nint)vtbl[VtblOMSetRenderTargetsAndUAV];
        if (omUavAddr != 0 && _hookedRoofBindAddrs.TryAdd(omUavAddr, 1))
        {
            Hook<OMSetRenderTargetsAndUavDelegate>? hook = null;
            hook = _interop.HookFromAddress<OMSetRenderTargetsAndUavDelegate>(omUavAddr, (ctx, numViews, ppRtvs, dsv, uavSlot, numUavs, ppUavs, initCounts) =>
            {
                Interlocked.Increment(ref _activeCallbacks);
                try
                {
                    HandleRoofOmSetRenderTargetsAndUav(hook!.Original, ctx, numViews, ppRtvs, dsv, uavSlot, numUavs, ppUavs, initCounts);
                }
                finally { Interlocked.Decrement(ref _activeCallbacks); }
            });
            hook.Enable();
            _omSetRtvUavHook = hook;
        }
        var copyResAddr = (nint)vtbl[VtblCopyResource];
        if (copyResAddr != 0 && _hookedRoofCopyAddrs.TryAdd(copyResAddr, 1))
        {
            Hook<CopyResourceDelegate>? hook = null;
            hook = _interop.HookFromAddress<CopyResourceDelegate>(copyResAddr, (ctx, dst, src) =>
            {
                Interlocked.Increment(ref _activeCallbacks);
                try
                {
                    if (!_shuttingDown) ObserveRoofCopy("CopyResource", dst, src);
                    hook!.Original(ctx, dst, src);
                }
                finally { Interlocked.Decrement(ref _activeCallbacks); }
            });
            hook.Enable();
            _copyResourceHook = hook;
        }
        var copySubAddr = (nint)vtbl[VtblCopySubresourceRegion];
        if (copySubAddr != 0 && _hookedRoofCopyAddrs.TryAdd(copySubAddr, 1))
        {
            Hook<CopySubresourceRegionDelegate>? hook = null;
            hook = _interop.HookFromAddress<CopySubresourceRegionDelegate>(copySubAddr, (ctx, dst, dstSub, dx, dy, dz, src, srcSub, box) =>
            {
                Interlocked.Increment(ref _activeCallbacks);
                try
                {
                    if (!_shuttingDown) ObserveRoofCopy("CopySubresourceRegion", dst, src);
                    hook!.Original(ctx, dst, dstSub, dx, dy, dz, src, srcSub, box);
                }
                finally { Interlocked.Decrement(ref _activeCallbacks); }
            });
            hook.Enable();
            _copySubresourceHook = hook;
        }
        var resolveAddr = (nint)vtbl[VtblResolveSubresource];
        if (resolveAddr != 0 && _hookedRoofCopyAddrs.TryAdd(resolveAddr, 1))
        {
            Hook<ResolveSubresourceDelegate>? hook = null;
            hook = _interop.HookFromAddress<ResolveSubresourceDelegate>(resolveAddr, (ctx, dst, dstSub, src, srcSub, fmt) =>
            {
                Interlocked.Increment(ref _activeCallbacks);
                try
                {
                    if (!_shuttingDown) ObserveRoofCopy("ResolveSubresource", dst, src);
                    hook!.Original(ctx, dst, dstSub, src, srcSub, fmt);
                }
                finally { Interlocked.Decrement(ref _activeCallbacks); }
            });
            hook.Enable();
            _resolveSubresourceHook = hook;
        }
    }

    // Deferred-context variants (and any runtime-swapped immediate variants): hook unseen addresses.
    private void InstallRoofProducerHooksForDeferred(ID3D11DeviceContext* deferredContext)
    {
        if (deferredContext == null) return;
        var vtbl = *(void***)deferredContext;
        var omAddr = (nint)vtbl[VtblOMSetRenderTargets];
        if (omAddr != 0 && _hookedRoofBindAddrs.TryAdd(omAddr, 1))
        {
            Hook<OMSetRenderTargetsDelegate>? hook = null;
            hook = _interop.HookFromAddress<OMSetRenderTargetsDelegate>(omAddr, (ctx, numViews, ppRtvs, dsv) =>
            {
                Interlocked.Increment(ref _activeCallbacks);
                try
                {
                    HandleRoofOmSetRenderTargets(hook!.Original, ctx, numViews, ppRtvs, dsv, "OMSetRenderTargets");
                }
                finally { Interlocked.Decrement(ref _activeCallbacks); }
            });
            hook.Enable();
            _defOmSetRtvHook = hook;
        }
        var copyResAddr = (nint)vtbl[VtblCopyResource];
        if (copyResAddr != 0 && _hookedRoofCopyAddrs.TryAdd(copyResAddr, 1))
        {
            Hook<CopyResourceDelegate>? hook = null;
            hook = _interop.HookFromAddress<CopyResourceDelegate>(copyResAddr, (ctx, dst, src) =>
            {
                Interlocked.Increment(ref _activeCallbacks);
                try
                {
                    if (!_shuttingDown) ObserveRoofCopy("CopyResource", dst, src);
                    hook!.Original(ctx, dst, src);
                }
                finally { Interlocked.Decrement(ref _activeCallbacks); }
            });
            hook.Enable();
            _defCopyResourceHook = hook;
        }
        var copySubAddr = (nint)vtbl[VtblCopySubresourceRegion];
        if (copySubAddr != 0 && _hookedRoofCopyAddrs.TryAdd(copySubAddr, 1))
        {
            Hook<CopySubresourceRegionDelegate>? hook = null;
            hook = _interop.HookFromAddress<CopySubresourceRegionDelegate>(copySubAddr, (ctx, dst, dstSub, dx, dy, dz, src, srcSub, box) =>
            {
                Interlocked.Increment(ref _activeCallbacks);
                try
                {
                    if (!_shuttingDown) ObserveRoofCopy("CopySubresourceRegion", dst, src);
                    hook!.Original(ctx, dst, dstSub, dx, dy, dz, src, srcSub, box);
                }
                finally { Interlocked.Decrement(ref _activeCallbacks); }
            });
            hook.Enable();
            _defCopySubresourceHook = hook;
        }
    }

    // Safety net for per-instance swapped context vtables: hook the active Clear/OM/RS/PS entries when unseen.
    private void EnsureRoofProducerHooksForContext(ID3D11DeviceContext* ctx)
    {
        if (ctx == null || _shuttingDown) return;
        try
        {
            var vtbl = *(void***)ctx;
            TryHookRoofClearSlot(vtbl, isDeferred: ctx != _immediateContext);
            var omAddr = (nint)vtbl[VtblOMSetRenderTargets];
            if (omAddr != 0 && !_hookedRoofBindAddrs.ContainsKey(omAddr) && _hookedRoofBindAddrs.Count < 16)
            {
                lock (_hookInstallLock)
                {
                    if (_hookedRoofBindAddrs.TryAdd(omAddr, 1))
                    {
                        Hook<OMSetRenderTargetsDelegate>? hook = null;
                        hook = _interop.HookFromAddress<OMSetRenderTargetsDelegate>(omAddr, (c, numViews, ppRtvs, dsv) =>
                        {
                            Interlocked.Increment(ref _activeCallbacks);
                            try
                            {
                                HandleRoofOmSetRenderTargets(hook!.Original, c, numViews, ppRtvs, dsv, "OMSetRenderTargets");
                            }
                            finally { Interlocked.Decrement(ref _activeCallbacks); }
                        });
                        hook.Enable();
                        _dynamicHookDisablers.Add(() => hook.Disable());
                        _dynamicHooks.Add(hook);
                        _log.Information($"[SMSM] Dynamically hooked swapped DX11 OMSetRenderTargets variant at 0x{omAddr:X}");
                    }
                }
            }
            var omUavAddr = (nint)vtbl[VtblOMSetRenderTargetsAndUAV];
            if (omUavAddr != 0 && !_hookedRoofBindAddrs.ContainsKey(omUavAddr) && _hookedRoofBindAddrs.Count < 16)
            {
                lock (_hookInstallLock)
                {
                    if (_hookedRoofBindAddrs.TryAdd(omUavAddr, 1))
                    {
                        Hook<OMSetRenderTargetsAndUavDelegate>? hook = null;
                        hook = _interop.HookFromAddress<OMSetRenderTargetsAndUavDelegate>(omUavAddr, (c, numViews, ppRtvs, dsv, uavSlot, numUavs, ppUavs, initCounts) =>
                        {
                            Interlocked.Increment(ref _activeCallbacks);
                            try
                            {
                                HandleRoofOmSetRenderTargetsAndUav(hook!.Original, c, numViews, ppRtvs, dsv, uavSlot, numUavs, ppUavs, initCounts);
                            }
                            finally { Interlocked.Decrement(ref _activeCallbacks); }
                        });
                        hook.Enable();
                        _dynamicHookDisablers.Add(() => hook.Disable());
                        _dynamicHooks.Add(hook);
                        _log.Information($"[SMSM] Dynamically hooked swapped DX11 OMSetRenderTargetsAndUAV variant at 0x{omUavAddr:X}");
                    }
                }
            }
            for (int slot = VtblDrawAuto; slot <= VtblDrawInstancedIndirect; slot++)
                TryHookRoofDrawSlot(vtbl, slot);
            // Safety net for swapped vtables: keep the redirect hook slots covered as well.
            TryHookRoofRedirectSlot(vtbl, VtblPSSetShaderResources);
            TryHookRoofRedirectSlot(vtbl, VtblRSSetViewports);
            TryHookRoofRedirectSlot(vtbl, VtblRSSetScissorRects);
        }
        catch { /* diagnostics must never disturb rendering */ }
    }

    // Hooks DrawAuto / Draw*Indirect so a roof-map producer using them is still observed.
    private void InstallRoofProducerDrawHooks()
    {
        try
        {
            var vtbl = *(void***)_immediateContext;
            for (int slot = VtblDrawAuto; slot <= VtblDrawInstancedIndirect; slot++)
                TryHookRoofDrawSlot(vtbl, slot);
        }
        catch { /* diagnostics must never disturb rendering */ }
    }

    private void TryHookRoofDrawSlot(void** vtbl, int slot)
    {
        var addr = (nint)vtbl[slot];
        if (addr == 0 || _hookedDrawAddrs.ContainsKey(addr) || _extraSlots.ContainsKey(addr))
            return;
        if (_hookedRoofDrawAddrs.ContainsKey(addr) || _hookedRoofDrawAddrs.Count >= 12)
            return;
        lock (_hookInstallLock)
        {
            if (_hookedDrawAddrs.ContainsKey(addr) || _extraSlots.ContainsKey(addr)) return;
            if (!_hookedRoofDrawAddrs.TryAdd(addr, 1)) return;
            if (slot == VtblDrawAuto)
            {
                Hook<AutoDraw>? hook = null;
                hook = _interop.HookFromAddress<AutoDraw>(addr, ctx =>
                {
                    Interlocked.Increment(ref _activeCallbacks);
                    try
                    {
                        EnsureHiResRoofClearedBeforeProducerDraw(ctx);
                        if (!_shuttingDown && !_roofProducerPending.IsEmpty && _roofProducerPending.ContainsKey((nint)ctx))
                            ObserveRoofProducer(ctx, VtblDrawAuto);
                        hook!.Original(ctx);
                    }
                    finally { Interlocked.Decrement(ref _activeCallbacks); }
                });
                hook.Enable();
                if (_roofDrawAutoHook == null) _roofDrawAutoHook = hook;
                else { _dynamicHookDisablers.Add(() => hook.Disable()); _dynamicHooks.Add(hook); }
                _log.Information($"[SMSM] Roof producer diagnostics hooked DrawAuto variant at 0x{addr:X}");
            }
            else
            {
                Hook<IndirectDraw>? hook = null;
                hook = _interop.HookFromAddress<IndirectDraw>(addr, (ctx, args, offset) =>
                {
                    Interlocked.Increment(ref _activeCallbacks);
                    try
                    {
                        EnsureHiResRoofClearedBeforeProducerDraw(ctx);
                        if (!_shuttingDown && !_roofProducerPending.IsEmpty && _roofProducerPending.ContainsKey((nint)ctx))
                            ObserveRoofProducer(ctx, slot);
                        hook!.Original(ctx, args, offset);
                    }
                    finally { Interlocked.Decrement(ref _activeCallbacks); }
                });
                hook.Enable();
                if (slot == VtblDrawIndexedInstancedIndirect && _roofDrawIdxIndirectHook == null) _roofDrawIdxIndirectHook = hook;
                else if (slot == VtblDrawInstancedIndirect && _roofDrawInstIndirectHook == null) _roofDrawInstIndirectHook = hook;
                else { _dynamicHookDisablers.Add(() => hook.Disable()); _dynamicHooks.Add(hook); }
                _log.Information($"[SMSM] Roof producer diagnostics hooked indirect draw slot {slot} at 0x{addr:X}");
            }
        }
    }
}
