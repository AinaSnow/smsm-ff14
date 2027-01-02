using TerraFX.Interop.DirectX;

namespace SMSM.Dalamud;

public sealed unsafe partial class Dx11ShaderHook
{
    internal EngineDataProbe EngineData { get; } = new();
    private ID3D11Buffer* _engineStaging;

    private ID3D11Buffer* EnsureEngineStaging()
    {
        if (_engineStaging != null) return _engineStaging;
        if (_device == null) return null;
        var desc = new D3D11_BUFFER_DESC
        {
            ByteWidth = EngineDataProbe.MaxBytes,
            Usage = D3D11_USAGE.D3D11_USAGE_STAGING,
            BindFlags = 0,
            CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ,
            MiscFlags = 0,
        };
        ID3D11Buffer* buf = null;
        if (_device->CreateBuffer(&desc, null, &buf).FAILED || buf == null) return null;
        _engineStaging = buf;
        return buf;
    }

    // Called from the draw hooks only while a registered weather.shpk pixel shader is current on the immediate context.
    // Copies the first 64 bytes of each bound constant buffer into a small staging buffer and records it (throttled).
    private void SampleEngineBuffers(ID3D11DeviceContext* ctx, EngineDataProbe probe)
    {
        if (ctx == null || probe.Active is not { } session) return;
        var staging = EnsureEngineStaging();
        if (staging == null) return;
        long now = session.NowMs;
        if (!session.AnyDue(now)) return;
        SampleEngineStage(ctx, session, staging, now, pixel: false);
        SampleEngineStage(ctx, session, staging, now, pixel: true);
    }

    private void SampleEngineStage(ID3D11DeviceContext* ctx, EngineDataProbe.Session session, ID3D11Buffer* staging, long now, bool pixel)
    {
        int count = pixel ? EngineDataProbe.PsSlotCount : EngineDataProbe.VsSlotCount;
        ID3D11Buffer** bufs = stackalloc ID3D11Buffer*[count];
        for (int i = 0; i < count; i++) bufs[i] = null;
        if (pixel) ctx->PSGetConstantBuffers(0, (uint)count, bufs);
        else ctx->VSGetConstantBuffers(0, (uint)count, bufs);
        int stage = pixel ? 1 : 0;
        for (int slot = 0; slot < count; slot++)
        {
            var cb = bufs[slot];
            if (cb == null) continue;
            try
            {
                if (!session.Due(stage, slot, now)) continue;
                D3D11_BUFFER_DESC desc;
                cb->GetDesc(&desc);
                if (desc.ByteWidth == 0) continue;
                uint bytes = Math.Min(desc.ByteWidth, (uint)EngineDataProbe.MaxBytes);
                var box = new D3D11_BOX { left = 0, top = 0, front = 0, right = bytes, bottom = 1, back = 1 };
                ctx->CopySubresourceRegion((ID3D11Resource*)(void*)staging, 0, 0, 0, 0, (ID3D11Resource*)(void*)cb, 0, &box);
                D3D11_MAPPED_SUBRESOURCE mapped;
                if (ctx->Map((ID3D11Resource*)(void*)staging, 0, D3D11_MAP.D3D11_MAP_READ, 0, &mapped).FAILED || mapped.pData == null)
                    continue;
                try
                {
                    session.Record(stage, slot, (int)desc.ByteWidth, new ReadOnlySpan<byte>(mapped.pData, (int)bytes), now);
                }
                finally
                {
                    ctx->Unmap((ID3D11Resource*)(void*)staging, 0);
                }
            }
            finally
            {
                cb->Release();
            }
        }
    }

    private void ReleaseEngineData()
    {
        EngineData.Stop();
        if (_engineStaging != null)
        {
            _engineStaging->Release();
            _engineStaging = null;
        }
    }
}
