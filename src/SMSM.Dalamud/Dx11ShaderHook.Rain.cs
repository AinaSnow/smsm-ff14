using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Dalamud.Hooking;
using TerraFX.Interop.DirectX;

namespace SMSM.Dalamud;

public sealed unsafe partial class Dx11ShaderHook
{
    internal RainDrawProbe RainDraws { get; } = new();
    private readonly ConcurrentDictionary<nint, int> _rainPs = new(), _rainVs = new();
    internal bool RainBypass => _bypassAll;
    internal int RainPsCount => _rainPs.Count;
    internal int RainVsCount => _rainVs.Count;
    private readonly ConcurrentDictionary<nint, int> _extraSlots = new();

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void IndirectDraw(ID3D11DeviceContext* context, ID3D11Buffer* args, uint offset);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void AutoDraw(ID3D11DeviceContext* context);

    // Install only on a weather bind during an explicit R0 run. Reuse the normal shutdown fence.
    private bool ObserveExtraSlot(nint address, int slot)
    {
        if (_extraSlots.TryGetValue(address, out var existing)) return existing == slot;
        lock (_hookInstallLock)
        {
            if (_extraSlots.TryGetValue(address, out existing)) return existing == slot;
            if (_shuttingDown || address == 0 || _extraSlots.Count >= 12 || _hookedDrawAddrs.ContainsKey(address)) return false;
            _extraSlots[address] = -1;
            if (slot == VtblDrawAuto)
            {
                Hook<AutoDraw>? hook = null;
                hook = _interop.HookFromAddress<AutoDraw>(address, ctx =>
                {
                    Interlocked.Increment(ref _activeCallbacks);
                    try { ObserveRainDraw(ctx, slot, -1, -1); hook!.Original(ctx); }
                    finally { Interlocked.Decrement(ref _activeCallbacks); }
                });
                _dynamicHooks.Add(hook);
                _dynamicHookDisablers.Add(() => hook.Disable());
                hook.Enable();
            }
            else
            {
                Hook<IndirectDraw>? hook = null;
                hook = _interop.HookFromAddress<IndirectDraw>(address, (ctx, args, offset) =>
                {
                    Interlocked.Increment(ref _activeCallbacks);
                    try { ObserveRainDraw(ctx, slot, -1, -1, offset); hook!.Original(ctx, args, offset); }
                    finally { Interlocked.Decrement(ref _activeCallbacks); }
                });
                _dynamicHooks.Add(hook);
                _dynamicHookDisablers.Add(() => hook.Disable());
                hook.Enable();
            }
            _extraSlots[address] = slot;
            return true;
        }
    }

    private void ObserveRainBind(ID3D11DeviceContext* ctx, ID3D11PixelShader* ps)
    {
        if (_shuttingDown || ctx == null || RainDraws.Active is not { } run) return;
        try
        {
            run.Bind((nint)ctx, -1, 0);
            if (!_rainPs.TryGetValue((nint)ps, out int index)) return;
            if (_bypassAll) EnsureDrawHooksForContext(ctx);
            var table = *(void***)ctx;
            int mask = 0;
            if (_hookedDrawAddrs.ContainsKey((nint)table[12])) mask |= 1;
            if (_hookedDrawAddrs.ContainsKey((nint)table[13])) mask |= 2;
            if (_hookedDrawAddrs.ContainsKey((nint)table[20])) mask |= 4;
            if (_hookedDrawAddrs.ContainsKey((nint)table[21])) mask |= 8;
            for (int i = VtblDrawAuto; i <= VtblDrawInstancedIndirect; i++)
            {
                // A shared stub cannot be attributed to one draw signature safely.
                if (table[i] == null || table[i] == table[12] || table[i] == table[13] ||
                    table[i] == table[20] || table[i] == table[21] ||
                    (i != 38 && table[i] == table[38]) || (i != 39 && table[i] == table[39]) ||
                    (i != 40 && table[i] == table[40])) continue;
                try { if (ObserveExtraSlot((nint)table[i], i)) mask |= 16 << (i - VtblDrawAuto); }
                catch { Interlocked.Increment(ref run.Errors); }
            }
            run.Bind((nint)ctx, index, mask);
        }
        catch { Interlocked.Increment(ref run.Errors); }
    }

    private void ObserveRainDraw(ID3D11DeviceContext* ctx, int slot, long count, long instances, long offset = -1)
    {
        if (_shuttingDown || ctx == null) return;
        var run = RainDraws.Active;
        var engine = EngineData.Active;
        if (run == null && engine == null) return;
        try
        {
            if (ctx != _immediateContext)
            {
                // Recording is not execution. Never use Get* on a deferred context here.
                if (run != null && run.Bound((nint)ctx, out var deferredBind))
                    run.Record(deferredBind, false, slot, count, instances, offset, default);
                return;
            }
            ID3D11PixelShader* ps = null;
            ctx->PSGetShader(&ps, null, null);
            if (ps == null) { if (run != null) Interlocked.Increment(ref run.Mismatches); return; }
            try
            {
                bool isRain = _rainPs.TryGetValue((nint)ps, out int index);
                if (isRain && engine != null)
                {
                    try { SampleEngineBuffers(ctx, EngineData); }
                    catch { Interlocked.Increment(ref engine.Errors); }
                }
                if (run == null || !run.Bound((nint)ctx, out var bind)) return;
                if (!isRain || index != bind.Ps || !_weatherRoofPsMap.TryGetValue((nint)ps, out var info))
                {
                    Interlocked.Increment(ref run.Mismatches);
                    return;
                }
                run.Record(bind, true, slot, count, instances, offset, ReadRainState(ctx, info.RoofSrvSlot), ToneExecImmCount);
            }
            finally { ps->Release(); }
        }
        catch { if (run != null) Interlocked.Increment(ref run.Errors); }
    }

    private RainDrawProbe.State ReadRainState(ID3D11DeviceContext* ctx, uint roofSlot)
    {
        ID3D11VertexShader* vs = null;
        ID3D11BlendState* blend = null;
        ID3D11DepthStencilState* depth = null;
        ID3D11DepthStencilView* dsv = null;
        ID3D11ShaderResourceView* roof = null;
        ID3D11RenderTargetView** targets = stackalloc ID3D11RenderTargetView*[8];
        for (int i = 0; i < 8; i++) targets[i] = null;
        try
        {
            ctx->VSGetShader(&vs, null, null);
            D3D_PRIMITIVE_TOPOLOGY topology;
            ctx->IAGetPrimitiveTopology(&topology);
            ctx->OMGetRenderTargets(8, targets, &dsv);
            ctx->OMGetBlendState(&blend, null, null);
            ctx->OMGetDepthStencilState(&depth, null);
            ctx->PSGetShaderResources(roofSlot, 1, &roof);
            int mask = 0;
            for (int i = 0; i < 8; i++) if (targets[i] != null) mask |= 1 << i;
            D3D11_RENDER_TARGET_VIEW_DESC first = default, second = default;
            D3D11_DEPTH_STENCIL_VIEW_DESC ds = default;
            D3D11_BLEND_DESC b = default;
            D3D11_DEPTH_STENCIL_DESC z = default;
            if (targets[0] != null) targets[0]->GetDesc(&first);
            if (targets[1] != null) targets[1]->GetDesc(&second);
            if (dsv != null) dsv->GetDesc(&ds);
            if (blend != null) blend->GetDesc(&b);
            if (depth != null) depth->GetDesc(&z);
            var rt = b.RenderTarget[0];
            uint width = 0;
            DXGI_FORMAT format = default;
            if (roof != null) GpuTargetSet.TryGetSrvInfo(roof, out width, out _, out format);
            return new(_rainVs.TryGetValue((nint)vs, out int v) ? v : -1, (int)topology, mask,
                (int)first.Format, (int)second.Format, (int)ds.Format, blend == null ? 15 : rt.RenderTargetWriteMask,
                rt.BlendEnable ? 1 : 0, (int)rt.SrcBlend, (int)rt.DestBlend, b.IndependentBlendEnable ? 1 : 0,
                depth == null || (z.DepthEnable && (int)z.DepthWriteMask != 0) ? 1 : 0,
                z.StencilEnable ? 1 : 0, (int)width, (int)format);
        }
        finally
        {
            if (vs != null) vs->Release();
            if (blend != null) blend->Release();
            if (depth != null) depth->Release();
            if (dsv != null) dsv->Release();
            if (roof != null) roof->Release();
            for (int i = 0; i < 8; i++) if (targets[i] != null) targets[i]->Release();
        }
    }
}
