using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace SMSM.Dalamud;

/// <summary>
/// Non-stalling 3-frame ring DX11 GPU timestamp profiler for the compute pipeline.
/// Timestamp queries are strictly issued and read on the immediate context only.
/// </summary>
internal sealed unsafe class GpuProfiler : IDisposable
{
    private const int QueryRingSize = 3;

    private struct GpuTimerFrame
    {
        public ID3D11Query* Disjoint;
        public ID3D11Query* TsStart;
        public ID3D11Query* TsAfterFroxel;
        public ID3D11Query* TsAfterStudio;
        public ID3D11Query* TsAfterWeather;
        public ID3D11Query* TsAfterDof;
        public ID3D11Query* TsAfterSsgi;
        public ID3D11Query* TsAfterSsr;
        public ID3D11Query* TsAfterBloom;
        public bool Issued;
    }

    private readonly GpuTimerFrame[] _ring = new GpuTimerFrame[QueryRingSize];
    private int _index;
    private bool _activeThisFrame;
    private GpuTimingSnapshot _lastTiming;

    public GpuTimingSnapshot LastTiming => _lastTiming;

    public void Initialize(ID3D11Device* device)
    {
        var disjointDesc = new D3D11_QUERY_DESC { Query = D3D11_QUERY.D3D11_QUERY_TIMESTAMP_DISJOINT };
        var tsDesc = new D3D11_QUERY_DESC { Query = D3D11_QUERY.D3D11_QUERY_TIMESTAMP };

        for (var i = 0; i < QueryRingSize; i++)
        {
            ID3D11Query* d = null, s = null, fx = null, st = null, wr = null, df = null, sg = null, sr = null, bl = null;
            if (device->CreateQuery(&disjointDesc, &d).SUCCEEDED &&
                device->CreateQuery(&tsDesc, &s).SUCCEEDED &&
                device->CreateQuery(&tsDesc, &fx).SUCCEEDED &&
                device->CreateQuery(&tsDesc, &st).SUCCEEDED &&
                device->CreateQuery(&tsDesc, &wr).SUCCEEDED &&
                device->CreateQuery(&tsDesc, &df).SUCCEEDED &&
                device->CreateQuery(&tsDesc, &sg).SUCCEEDED &&
                device->CreateQuery(&tsDesc, &sr).SUCCEEDED &&
                device->CreateQuery(&tsDesc, &bl).SUCCEEDED)
            {
                _ring[i] = new GpuTimerFrame
                {
                    Disjoint = d,
                    TsStart = s,
                    TsAfterFroxel = fx,
                    TsAfterStudio = st,
                    TsAfterWeather = wr,
                    TsAfterDof = df,
                    TsAfterSsgi = sg,
                    TsAfterSsr = sr,
                    TsAfterBloom = bl,
                };
            }
            else
            {
                if (d != null) d->Release();
                if (s != null) s->Release();
                if (fx != null) fx->Release();
                if (st != null) st->Release();
                if (wr != null) wr->Release();
                if (df != null) df->Release();
                if (sg != null) sg->Release();
                if (sr != null) sr->Release();
                if (bl != null) bl->Release();
            }
        }
    }

    public void BeginFrame(ID3D11DeviceContext* context, bool isImmediateContext)
    {
        _activeThisFrame = false;
        if (!isImmediateContext)
            return;

        TryReadOldest(context);
        ref var q = ref _ring[_index];
        if (q.Disjoint == null)
            return;

        context->Begin((ID3D11Asynchronous*)q.Disjoint);
        context->End((ID3D11Asynchronous*)q.TsStart);
        _activeThisFrame = true;
    }

    public void MarkAfterFroxel(ID3D11DeviceContext* context)
    {
        if (_activeThisFrame)
            context->End((ID3D11Asynchronous*)_ring[_index].TsAfterFroxel);
    }

    public void MarkAfterStudio(ID3D11DeviceContext* context)
    {
        if (_activeThisFrame)
            context->End((ID3D11Asynchronous*)_ring[_index].TsAfterStudio);
    }

    public void MarkAfterWeather(ID3D11DeviceContext* context)
    {
        if (_activeThisFrame)
            context->End((ID3D11Asynchronous*)_ring[_index].TsAfterWeather);
    }

    public void MarkAfterDof(ID3D11DeviceContext* context)
    {
        if (_activeThisFrame)
            context->End((ID3D11Asynchronous*)_ring[_index].TsAfterDof);
    }

    public void MarkAfterSsgi(ID3D11DeviceContext* context)
    {
        if (_activeThisFrame)
            context->End((ID3D11Asynchronous*)_ring[_index].TsAfterSsgi);
    }

    public void MarkAfterSsr(ID3D11DeviceContext* context)
    {
        if (_activeThisFrame)
            context->End((ID3D11Asynchronous*)_ring[_index].TsAfterSsr);
    }

    public void EndFrame(ID3D11DeviceContext* context)
    {
        if (!_activeThisFrame)
            return;

        ref var q = ref _ring[_index];
        context->End((ID3D11Asynchronous*)q.TsAfterBloom);
        context->End((ID3D11Asynchronous*)q.Disjoint);
        q.Issued = true;
        _index = (_index + 1) % QueryRingSize;
        _activeThisFrame = false;
    }

    private void TryReadOldest(ID3D11DeviceContext* context)
    {
        var readIdx = (_index + 1) % QueryRingSize;
        ref var q = ref _ring[readIdx];
        if (!q.Issued || q.Disjoint == null)
            return;

        D3D11_QUERY_DATA_TIMESTAMP_DISJOINT disjoint;
        if (context->GetData((ID3D11Asynchronous*)q.Disjoint, &disjoint, (uint)sizeof(D3D11_QUERY_DATA_TIMESTAMP_DISJOINT), (uint)D3D11_ASYNC_GETDATA_FLAG.D3D11_ASYNC_GETDATA_DONOTFLUSH) != S.S_OK)
            return;

        q.Issued = false;
        if (disjoint.Disjoint != 0 || disjoint.Frequency == 0)
            return;

        ulong t0 = 0, tFx = 0, t1 = 0, tWr = 0, t2 = 0, t3 = 0, tSr = 0, t4 = 0;
        if (context->GetData((ID3D11Asynchronous*)q.TsStart, &t0, 8, (uint)D3D11_ASYNC_GETDATA_FLAG.D3D11_ASYNC_GETDATA_DONOTFLUSH) != S.S_OK ||
            context->GetData((ID3D11Asynchronous*)q.TsAfterFroxel, &tFx, 8, (uint)D3D11_ASYNC_GETDATA_FLAG.D3D11_ASYNC_GETDATA_DONOTFLUSH) != S.S_OK ||
            context->GetData((ID3D11Asynchronous*)q.TsAfterStudio, &t1, 8, (uint)D3D11_ASYNC_GETDATA_FLAG.D3D11_ASYNC_GETDATA_DONOTFLUSH) != S.S_OK ||
            context->GetData((ID3D11Asynchronous*)q.TsAfterWeather, &tWr, 8, (uint)D3D11_ASYNC_GETDATA_FLAG.D3D11_ASYNC_GETDATA_DONOTFLUSH) != S.S_OK ||
            context->GetData((ID3D11Asynchronous*)q.TsAfterDof, &t2, 8, (uint)D3D11_ASYNC_GETDATA_FLAG.D3D11_ASYNC_GETDATA_DONOTFLUSH) != S.S_OK ||
            context->GetData((ID3D11Asynchronous*)q.TsAfterSsgi, &t3, 8, (uint)D3D11_ASYNC_GETDATA_FLAG.D3D11_ASYNC_GETDATA_DONOTFLUSH) != S.S_OK ||
            context->GetData((ID3D11Asynchronous*)q.TsAfterSsr, &tSr, 8, (uint)D3D11_ASYNC_GETDATA_FLAG.D3D11_ASYNC_GETDATA_DONOTFLUSH) != S.S_OK ||
            context->GetData((ID3D11Asynchronous*)q.TsAfterBloom, &t4, 8, (uint)D3D11_ASYNC_GETDATA_FLAG.D3D11_ASYNC_GETDATA_DONOTFLUSH) != S.S_OK)
            return;

        var toMs = 1000.0 / disjoint.Frequency;
        var froxelMs = tFx >= t0 ? (tFx - t0) * toMs : 0;
        var studioMs = t1 >= tFx ? (t1 - tFx) * toMs : 0;
        var weatherMs = tWr >= t1 ? (tWr - t1) * toMs : 0;
        var dofMs = t2 >= tWr ? (t2 - tWr) * toMs : 0;
        var ssgiMs = t3 >= t2 ? (t3 - t2) * toMs : 0;
        var ssrMs = tSr >= t3 ? (tSr - t3) * toMs : 0;
        var bloomMs = t4 >= tSr ? (t4 - tSr) * toMs : 0;
        var totalMs = t4 >= t0 ? (t4 - t0) * toMs : 0;

        // Smooth exponential moving average so UI readout stays steady.
        var prev = _lastTiming;
        const double a = 0.15;
        _lastTiming = prev.TotalMs <= 0.0001
            ? new GpuTimingSnapshot(studioMs, dofMs, ssgiMs, bloomMs, totalMs, froxelMs, ssrMs, weatherMs)
            : new GpuTimingSnapshot(
                prev.StudioMs * (1 - a) + studioMs * a,
                prev.DofMs * (1 - a) + dofMs * a,
                prev.SsgiMs * (1 - a) + ssgiMs * a,
                prev.BloomMs * (1 - a) + bloomMs * a,
                prev.TotalMs * (1 - a) + totalMs * a,
                prev.FroxelMs * (1 - a) + froxelMs * a,
                prev.SsrMs * (1 - a) + ssrMs * a,
                prev.WeatherMs * (1 - a) + weatherMs * a);
    }

    public void Dispose()
    {
        _activeThisFrame = false;
        for (var i = 0; i < QueryRingSize; i++)
        {
            ref var q = ref _ring[i];
            if (q.Disjoint != null) { q.Disjoint->Release(); q.Disjoint = null; }
            if (q.TsStart != null) { q.TsStart->Release(); q.TsStart = null; }
            if (q.TsAfterFroxel != null) { q.TsAfterFroxel->Release(); q.TsAfterFroxel = null; }
            if (q.TsAfterStudio != null) { q.TsAfterStudio->Release(); q.TsAfterStudio = null; }
            if (q.TsAfterWeather != null) { q.TsAfterWeather->Release(); q.TsAfterWeather = null; }
            if (q.TsAfterDof != null) { q.TsAfterDof->Release(); q.TsAfterDof = null; }
            if (q.TsAfterSsgi != null) { q.TsAfterSsgi->Release(); q.TsAfterSsgi = null; }
            if (q.TsAfterSsr != null) { q.TsAfterSsr->Release(); q.TsAfterSsr = null; }
            if (q.TsAfterBloom != null) { q.TsAfterBloom->Release(); q.TsAfterBloom = null; }
            q.Issued = false;
        }
    }
}
