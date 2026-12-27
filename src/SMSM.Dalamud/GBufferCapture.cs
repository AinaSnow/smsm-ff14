using TerraFX.Interop.DirectX;

namespace SMSM.Dalamud;

/// <summary>
/// Captures FF14's per-frame G-Buffer SRVs (Depth t0, Normal t3, future r14 Material / r15 MotionVector)
/// and maintains current + previous frame CameraParameter constant buffer snapshots for temporal reprojection.
/// </summary>
internal sealed unsafe class GBufferCapture : IDisposable
{
    private ID3D11Device* _device;
    private ID3D11ShaderResourceView* _depthSrv;
    private ID3D11ShaderResourceView* _normalSrv;
    private ID3D11Buffer* _cameraSnapshotCb;
    private ID3D11Buffer* _prevCameraSnapshotCb;
    private ID3D11Buffer* _lightSnapshotCb;
    private uint _cameraSnapshotSize;
    private uint _lightSnapshotSize;

    private volatile bool _capturedThisFrame;
    private volatile bool _capturedPriorityThisFrame;
    private volatile bool _hasLightSnapshot;
    private int _missedFrames;
    private uint _captureSeq;

    public ID3D11ShaderResourceView* DepthSrv => _depthSrv;
    public ID3D11ShaderResourceView* NormalSrv => _normalSrv;
    public ID3D11Buffer* CameraSnapshotCb => _cameraSnapshotCb;
    public ID3D11Buffer* PrevCameraSnapshotCb => _prevCameraSnapshotCb;
    public ID3D11Buffer* LightSnapshotCb => _lightSnapshotCb;

    public bool HasCaptured => _depthSrv != null && _normalSrv != null && _cameraSnapshotCb != null;
    public bool HasLightSnapshot => _hasLightSnapshot && _lightSnapshotCb != null;
    public bool CapturedThisFrame => _capturedThisFrame;
    public bool CapturedPriorityThisFrame => _capturedPriorityThisFrame;
    public uint CaptureSequence => _captureSeq;
    public string CaptureInfo { get; private set; } = "尚未捕获";

    public void Initialize(ID3D11Device* device)
    {
        _device = device;
    }

    public void TryCapture(ID3D11DeviceContext* context, bool isPriorityLighting, TemporalHistoryTracker historyTracker)
    {
        if (_device == null)
            return;
        if (isPriorityLighting && _capturedPriorityThisFrame)
            return;
        if (!isPriorityLighting && _capturedThisFrame)
            return;

        ID3D11Buffer* camCb = null;
        context->PSGetConstantBuffers(1, 1, &camCb);
        if (camCb == null)
            return;

        ID3D11ShaderResourceView* depth = null;
        ID3D11ShaderResourceView* normal = null;

        try
        {
            D3D11_BUFFER_DESC cbDesc;
            camCb->GetDesc(&cbDesc);
            if (cbDesc.ByteWidth < 944 || cbDesc.ByteWidth > 4096)
                return;

            context->PSGetShaderResources(0, 1, &depth);
            context->PSGetShaderResources(3, 1, &normal);
            if (depth == null || normal == null)
                return;

            if (!GpuTargetSet.TryGetSrvInfo(depth, out var dw, out var dh, out var dFmt) ||
                !GpuTargetSet.TryGetSrvInfo(normal, out var nw, out var nh, out var nFmt) ||
                dw < 640 || dh < 360 || dw != nw || dh != nh)
            {
                return;
            }

            if (!GpuTargetSet.IsDepthFormat(dFmt) || GpuTargetSet.IsDepthFormat(nFmt))
                return;

            if (!EnsureCameraSnapshotBuffers(cbDesc.ByteWidth, historyTracker))
                return;

            context->CopyResource((ID3D11Resource*)_cameraSnapshotCb, (ID3D11Resource*)camCb);

            if (isPriorityLighting)
                TryCaptureLightCb(context);

            ReleaseCapturedSrvs();
            depth->AddRef();
            normal->AddRef();
            _depthSrv = depth;
            _normalSrv = normal;
            _capturedThisFrame = true;
            _captureSeq = unchecked(_captureSeq + 1u);
            if (_captureSeq == 0) _captureSeq = 1u;
            if (isPriorityLighting)
                _capturedPriorityThisFrame = true;
            CaptureInfo = $"{dw}x{dh} cb={cbDesc.ByteWidth} D={dFmt} {(isPriorityLighting ? "[DL]" : "[Auto]")}";
        }
        finally
        {
            if (depth != null) depth->Release();
            if (normal != null) normal->Release();
            camCb->Release();
        }
    }

    public void BeginToneFrame(out bool freshGBuffer, out uint captureSeq, out bool canUse3D)
    {
        freshGBuffer = _capturedThisFrame;
        captureSeq = _captureSeq;
        _capturedThisFrame = false;
        _capturedPriorityThisFrame = false;

        if (freshGBuffer)
            _missedFrames = 0;
        else if (_missedFrames < 10)
            _missedFrames++;

        // 2-frame grace window absorbs high-FPS / multi-context frame boundary jitter without flicker.
        canUse3D = (freshGBuffer || _missedFrames <= 2) && HasCaptured;
    }

    public void SnapshotPrevCamera(
        ID3D11DeviceContext* context,
        uint frameIndex,
        uint captureSeq,
        bool freshGBuffer,
        bool canUse3D,
        TemporalHistoryTracker historyTracker)
    {
        // Snapshot current camera buffer into previous-frame camera buffer ONLY when this frame had a fresh G-Buffer capture (S01).
        if (freshGBuffer && HasCaptured && _cameraSnapshotCb != null && _prevCameraSnapshotCb != null)
        {
            context->CopyResource((ID3D11Resource*)_prevCameraSnapshotCb, (ID3D11Resource*)_cameraSnapshotCb);
            historyTracker.RecordPrevCameraWritten(frameIndex, captureSeq);
        }
        else if (!freshGBuffer && canUse3D)
        {
            historyTracker.RecordStaleCapture();
        }
        else
        {
            historyTracker.InvalidateAll();
        }
    }

    private bool EnsureCameraSnapshotBuffers(uint byteWidth, TemporalHistoryTracker historyTracker)
    {
        if (_cameraSnapshotCb != null && _prevCameraSnapshotCb != null && _cameraSnapshotSize == byteWidth)
            return true;

        ReleaseCameraBuffers();
        historyTracker.InvalidateAll();

        var desc = new D3D11_BUFFER_DESC
        {
            ByteWidth = byteWidth,
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER,
        };
        ID3D11Buffer* buf = null;
        ID3D11Buffer* prevBuf = null;
        if (_device->CreateBuffer(&desc, null, &buf).FAILED || buf == null)
            return false;
        if (_device->CreateBuffer(&desc, null, &prevBuf).FAILED || prevBuf == null)
        {
            buf->Release();
            return false;
        }

        _cameraSnapshotCb = buf;
        _prevCameraSnapshotCb = prevBuf;
        _cameraSnapshotSize = byteWidth;
        return true;
    }

    private void ReleaseCapturedSrvs()
    {
        if (_depthSrv != null) { _depthSrv->Release(); _depthSrv = null; }
        if (_normalSrv != null) { _normalSrv->Release(); _normalSrv = null; }
    }

    private void TryCaptureLightCb(ID3D11DeviceContext* context)
    {
        ID3D11Buffer* lightCb = null;
        context->PSGetConstantBuffers(2, 1, &lightCb);
        if (lightCb == null)
            return;

        try
        {
            D3D11_BUFFER_DESC desc;
            lightCb->GetDesc(&desc);
            // directionallighting.shpk b2 (Light) holds float4 light[25] (400B); light[1].xyz is view-space direction to Sun/Moon.
            if (desc.ByteWidth < 64 || desc.ByteWidth > 4096)
                return;

            if (!EnsureLightSnapshotBuffer(desc.ByteWidth))
                return;

            context->CopyResource((ID3D11Resource*)_lightSnapshotCb, (ID3D11Resource*)lightCb);
            _hasLightSnapshot = true;
        }
        finally
        {
            lightCb->Release();
        }
    }

    private bool EnsureLightSnapshotBuffer(uint byteWidth)
    {
        if (_lightSnapshotCb != null && _lightSnapshotSize == byteWidth)
            return true;

        ReleaseLightBuffer();
        var desc = new D3D11_BUFFER_DESC
        {
            ByteWidth = byteWidth,
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER,
        };
        ID3D11Buffer* buf = null;
        if (_device->CreateBuffer(&desc, null, &buf).FAILED || buf == null)
            return false;

        _lightSnapshotCb = buf;
        _lightSnapshotSize = byteWidth;
        return true;
    }

    private void ReleaseLightBuffer()
    {
        if (_lightSnapshotCb != null) { _lightSnapshotCb->Release(); _lightSnapshotCb = null; }
        _lightSnapshotSize = 0;
        _hasLightSnapshot = false;
    }

    private void ReleaseCameraBuffers()
    {
        if (_cameraSnapshotCb != null) { _cameraSnapshotCb->Release(); _cameraSnapshotCb = null; }
        if (_prevCameraSnapshotCb != null) { _prevCameraSnapshotCb->Release(); _prevCameraSnapshotCb = null; }
        _cameraSnapshotSize = 0;
    }

    public void Dispose()
    {
        _capturedThisFrame = false;
        _capturedPriorityThisFrame = false;
        _missedFrames = 0;
        ReleaseCapturedSrvs();
        ReleaseCameraBuffers();
        ReleaseLightBuffer();
        _device = null;
    }
}
