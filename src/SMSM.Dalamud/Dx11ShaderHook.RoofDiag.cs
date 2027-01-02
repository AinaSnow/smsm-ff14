using System.Runtime.InteropServices;
using Dalamud.Hooking;
using TerraFX.Interop.DirectX;

namespace SMSM.Dalamud;

public sealed unsafe partial class Dx11ShaderHook
{
    internal RoofMapDiagnostics RoofDiagnostics { get; } = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<nint, byte> _roofDeferredLogged = new();
    private Hook<ClearRenderTargetViewDelegate>? _clearRtvHook;
    private Hook<ClearRenderTargetViewDelegate>? _defClearRtvHook;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void ClearRenderTargetViewDelegate(
        ID3D11DeviceContext* context,
        ID3D11RenderTargetView* pRenderTargetView,
        float* colorRGBA);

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

    private void ObserveRoofClear(ID3D11RenderTargetView* rtv, float* color)
    {
        if (rtv == null) return;
        try
        {
            float r = 0, g = 0, b = 0, a = 0;
            if (color != null) { r = color[0]; g = color[1]; b = color[2]; a = color[3]; }
            if (!GpuTargetSet.TryGetRtvInfo(rtv, out var w, out var h, out var fmt, out var resPtr, out _))
                return;
            string? line;
            if (RoofDiagnostics.IsRoofTargetResource(resPtr))
                line = RoofDiagnostics.ObserveClear(resPtr, r, g, b, a, Environment.TickCount64);
            else
                line = RoofDiagnostics.ObserveUnclassifiedClear(resPtr, (int)w, (int)h, (int)fmt, r, g, b, a);
            if (line != null) _log.Information(line);
        }
        catch { /* diagnostics must never disturb rendering */ }
    }

    private void InstallRoofClearHook()
    {
        var immAddr = (nint)(*(void***)_immediateContext)[VtblClearRenderTargetView];
        if (immAddr != 0)
        {
            Hook<ClearRenderTargetViewDelegate>? hook = null;
            hook = _interop.HookFromAddress<ClearRenderTargetViewDelegate>(immAddr, (ctx, rtv, color) =>
            {
                Interlocked.Increment(ref _activeCallbacks);
                try
                {
                    if (!_shuttingDown) ObserveRoofClear(rtv, color);
                    hook!.Original(ctx, rtv, color);
                }
                finally { Interlocked.Decrement(ref _activeCallbacks); }
            });
            hook.Enable();
            _clearRtvHook = hook;
        }
    }

    private void InstallRoofClearHookForDeferred(ID3D11DeviceContext* deferredContext)
    {
        var immAddr = (nint)(*(void***)_immediateContext)[VtblClearRenderTargetView];
        var defAddr = (nint)(*(void***)deferredContext)[VtblClearRenderTargetView];
        if (defAddr == 0 || defAddr == immAddr)
            return;
        Hook<ClearRenderTargetViewDelegate>? hook = null;
        hook = _interop.HookFromAddress<ClearRenderTargetViewDelegate>(defAddr, (ctx, rtv, color) =>
        {
            Interlocked.Increment(ref _activeCallbacks);
            try
            {
                if (!_shuttingDown) ObserveRoofClear(rtv, color);
                hook!.Original(ctx, rtv, color);
            }
            finally { Interlocked.Decrement(ref _activeCallbacks); }
        });
        hook.Enable();
        _defClearRtvHook = hook;
    }
}
