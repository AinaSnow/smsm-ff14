using Dalamud.Hooking;
using TerraFX.Interop.DirectX;

namespace SMSM.Dalamud;

public sealed unsafe partial class Dx11ShaderHook
{
    private sealed record RainPair(nint Ps, nint Vs, nint PsDof = 0);
    private volatile RainPair? _rainPair;
    private volatile bool _rainBound;
    private ID3D11BlendState* _rainSource;
    private ID3D11BlendState* _rainAlphaOnly;
    private ID3D11BlendState* _rainDofSource;
    private ID3D11BlendState* _rainDofMasked;
    internal bool RainPairReady => _rainPair != null;
    internal bool IsRainPsPointer(ID3D11PixelShader* ps) =>
        ps != null && (
            (_rainPair is { } pair && ((nint)ps == pair.Ps || (pair.PsDof != 0 && (nint)ps == pair.PsDof))) ||
            (_slotsByHash.TryGetValue(WeatherRainPs0Hash, out var s0) && (nint)s0.ReplacementShader == (nint)ps) ||
            (_slotsByHash.TryGetValue(WeatherRainPs1Hash, out var s1) && (nint)s1.ReplacementShader == (nint)ps));
    internal void SetRainPair(nint ps, nint vs, nint psDof = 0)
    {
        _rainPair = ps != 0 && vs != 0 ? new RainPair(ps, vs, psDof) : null;
        _rainBound = false;
    }

    // Called only by slot 13, after the existing capture callbacks. No change to other draw types.
    private void DrawRainTrial(Hook<DrawDelegate> hook, ID3D11DeviceContext* ctx, uint count, uint first)
    {
        var trial = Ssgi.Trial;
        if (trial == null || ctx != _immediateContext || !_rainBound || _shuttingDown || _bypassAll ||
            _rainPair is not { } pair || !trial.Alive(Environment.TickCount64))
        {
            hook.Original(ctx, count, first);
            return;
        }

        ID3D11BlendState* original = null;
        float* factors = stackalloc float[4];
        uint samples = 0;
        bool restore = false;
        try
        {
            try
            {
                if (!RainTrial.CountMatches(count) || !CheckRainPair(ctx, pair, out bool isDofPs) ||
                    !(isDofPs ? RainTrial.MatchesDof(ReadRainState(ctx, 1)) : RainTrial.Matches(ReadRainState(ctx, 0))))
                    Interlocked.Increment(ref trial.Rejected);
                else
                {
                    Interlocked.Increment(ref trial.Matched);
                    if (trial.CanHide(Environment.TickCount64) && Ssgi.HasRoofMap && Ssgi.RoofMissedFrames <= 1)
                    {
                        if (IsWeatherRainTakeoverLoaded)
                        {
                            // Shader-level PS0/PS1 takeover discards native rain via IniParams[4].y; no OMSetBlendState needed.
                            Interlocked.Increment(ref trial.Masked);
                        }
                        else
                        {
                            ctx->OMGetBlendState(&original, factors, &samples);
                            ID3D11BlendState* replacement = null;
                            bool ready = original != null && (isDofPs
                                ? PrepareRainDofBlend(original, out replacement)
                                : PrepareRainBlend(original, out replacement));
                            if (ready && replacement != null && Ssgi.Trial == trial &&
                                !_shuttingDown && !_bypassAll && _rainPair == pair && trial.CanHide(Environment.TickCount64))
                            {
                                restore = true;
                                ctx->OMSetBlendState(replacement, factors, samples);
                                Interlocked.Increment(ref trial.Masked);
                            }
                            else Interlocked.Increment(ref trial.Rejected);
                        }
                    }
                }
            }
            catch
            {
                Interlocked.Increment(ref trial.Rejected);
                Ssgi.CancelTrial(trial);
                if (restore) { ctx->OMSetBlendState(original, factors, samples); restore = false; }
            }
            hook.Original(ctx, count, first);
        }
        finally
        {
            if (restore) ctx->OMSetBlendState(original, factors, samples);
            if (original != null) original->Release();
        }
    }

    private bool CheckRainPair(ID3D11DeviceContext* ctx, RainPair pair, out bool isDofPs)
    {
        isDofPs = false;
        ID3D11PixelShader* ps = null;
        ID3D11VertexShader* vs = null;
        try
        {
            ctx->PSGetShader(&ps, null, null);
            ctx->VSGetShader(&vs, null, null);
            if ((nint)vs != pair.Vs || ps == null)
                return false;
            var psPtr = (nint)ps;
            if (psPtr == pair.Ps ||
                (_slotsByHash.TryGetValue(WeatherRainPs0Hash, out var s0) && (nint)s0.ReplacementShader == psPtr))
                return true;
            if ((pair.PsDof != 0 && psPtr == pair.PsDof) ||
                (_slotsByHash.TryGetValue(WeatherRainPs1Hash, out var s1) && (nint)s1.ReplacementShader == psPtr))
            {
                isDofPs = true;
                return true;
            }
            return false;
        }
        finally
        {
            if (ps != null) ps->Release();
            if (vs != null) vs->Release();
        }
    }

    private bool PrepareRainBlend(ID3D11BlendState* original, out ID3D11BlendState* result)
    {
        if (_rainSource == original && _rainAlphaOnly != null)
        {
            result = _rainAlphaOnly;
            return true;
        }
        result = null;
        D3D11_BLEND_DESC desc;
        original->GetDesc(&desc);
        if (desc.AlphaToCoverageEnable || (int)desc.RenderTarget[0].BlendOp != 1) return false;
        desc.RenderTarget[0].RenderTargetWriteMask = 8; // alpha only
        ID3D11BlendState* masked = null;
        if (_device->CreateBlendState(&desc, &masked).FAILED || masked == null) return false;
        if (_rainSource != null) { _rainSource->Release(); _rainSource = null; }
        if (_rainAlphaOnly != null) { _rainAlphaOnly->Release(); _rainAlphaOnly = null; }
        original->AddRef();
        _rainSource = original;
        _rainAlphaOnly = masked;
        result = masked;
        return true;
    }

    private bool PrepareRainDofBlend(ID3D11BlendState* original, out ID3D11BlendState* result)
    {
        if (_rainDofSource == original && _rainDofMasked != null)
        {
            result = _rainDofMasked;
            return true;
        }
        result = null;
        D3D11_BLEND_DESC desc;
        original->GetDesc(&desc);
        if (desc.AlphaToCoverageEnable || (int)desc.RenderTarget[0].BlendOp != 1) return false;
        if (!desc.IndependentBlendEnable)
        {
            desc.IndependentBlendEnable = true;
            for (int i = 1; i < 8; i++)
                desc.RenderTarget[i] = desc.RenderTarget[0];
        }
        desc.RenderTarget[0].RenderTargetWriteMask = 8; // alpha only on color target
        desc.RenderTarget[1].RenderTargetWriteMask = 0; // suppress o1 DoF CoC so hidden rain leaves zero blur ghost
        ID3D11BlendState* masked = null;
        if (_device->CreateBlendState(&desc, &masked).FAILED || masked == null) return false;
        if (_rainDofSource != null) { _rainDofSource->Release(); _rainDofSource = null; }
        if (_rainDofMasked != null) { _rainDofMasked->Release(); _rainDofMasked = null; }
        original->AddRef();
        _rainDofSource = original;
        _rainDofMasked = masked;
        result = masked;
        return true;
    }

    private void ReleaseRainBlend()
    {
        if (_rainSource != null) { _rainSource->Release(); _rainSource = null; }
        if (_rainAlphaOnly != null) { _rainAlphaOnly->Release(); _rainAlphaOnly = null; }
        if (_rainDofSource != null) { _rainDofSource->Release(); _rainDofSource = null; }
        if (_rainDofMasked != null) { _rainDofMasked->Release(); _rainDofMasked = null; }
    }
}
