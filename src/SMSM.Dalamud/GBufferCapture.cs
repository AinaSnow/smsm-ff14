using System.Diagnostics;
using System.Text;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace SMSM.Dalamud;

public readonly record struct GBufferSlotInfo(
    int Slot,
    uint Width,
    uint Height,
    DXGI_FORMAT Format,
    bool IsBound,
    bool MatchesFullRes);

/// <summary>
/// Captures FF14's per-frame G-Buffer SRVs (Depth t0, Normal t3, r14 read-only t0..t7 probe)
/// and maintains current + previous frame CameraParameter + DirectionalLight constant buffer snapshots.
/// </summary>
internal sealed unsafe class GBufferCapture : IDisposable
{
    public const int ProbeSlotCount = 12;

    private ID3D11Device* _device;
    private ID3D11ShaderResourceView* _depthSrv;
    private ID3D11ShaderResourceView* _normalSrv;
    private readonly ID3D11ShaderResourceView*[] _probeSrvs = new ID3D11ShaderResourceView*[ProbeSlotCount];
    private readonly GBufferSlotInfo[] _probedSlots = new GBufferSlotInfo[ProbeSlotCount];
    private readonly object _probeInfoLock = new();

    private ID3D11Buffer* _cameraSnapshotCb;
    private ID3D11Buffer* _prevCameraSnapshotCb;
    private ID3D11Buffer* _lightSnapshotCb;
    private ID3D11Buffer* _lightDrawSnapshotCb;
    private ID3D11ShaderResourceView* _shaderTypeParamSrv;
    private ID3D11ShaderResourceView* _velocitySrv;
    private ID3D11ShaderResourceView* _prevDepthSrv;
    private ID3D11ShaderResourceView* _roofMapSrv;
    private ID3D11Buffer* _roofMatrixSnapshotCb;
    private ID3D11Buffer* _roofMatParamSnapshotCb;
    // r18 Phase 2: 3-slot non-stalling staging ring for reading weather.shpk VS0 b3 (g_GeometryParam, 64B).
    private const int GeomStagingRingSize = 3;
    private readonly ID3D11Buffer*[] _geomStagingRing = new ID3D11Buffer*[GeomStagingRingSize];
    private readonly bool[] _geomStagingPending = new bool[GeomStagingRingSize];
    private int _geomStagingIndex;
    private long _lastGeomCopyTimestamp;
    private readonly object _nativeWindLock = new();
    private NativeRainGeometrySample _latestNativeWind;
    private long _latestNativeWindTimestamp;
    private ID3D11Texture2D* _preWaterDepthTex;
    private ID3D11ShaderResourceView* _preWaterDepthSrv;
    private uint _preWaterW;
    private uint _preWaterH;
    private DXGI_FORMAT _preWaterTexFmt;
    private readonly PreWaterDepthTracker _preWaterTracker = new();
    private uint _cameraSnapshotSize;
    private uint _lightSnapshotSize;
    private uint _lightDrawSnapshotSize;

    private volatile bool _capturedThisFrame;
    private volatile bool _capturedPriorityThisFrame;
    private volatile bool _hasLightSnapshot;
    private volatile bool _hasLightDrawSnapshot;
    private volatile bool _velocityCapturedThisFrame;
    private volatile bool _roofCapturedThisFrame;
    private RoofCaptureRank _roofCaptureRankThisFrame;
    private RoofCaptureRank _lastValidRoofCaptureRank;
    private RoofCaptureRank _lastToneRoofRank;
    private int _missedFrames;
    private int _velocityMissedFrames;
    private int _roofMissedFrames = 10;
    private uint _captureSeq;

    public ID3D11ShaderResourceView* DepthSrv => _depthSrv;
    public ID3D11ShaderResourceView* NormalSrv => _normalSrv;
    public ID3D11Buffer* CameraSnapshotCb => _cameraSnapshotCb;
    public ID3D11Buffer* PrevCameraSnapshotCb => _prevCameraSnapshotCb;
    public ID3D11Buffer* LightSnapshotCb => _lightSnapshotCb;
    public ID3D11Buffer* LightDrawSnapshotCb => _lightDrawSnapshotCb;
    public ID3D11ShaderResourceView* ShaderTypeParamSrv => _shaderTypeParamSrv;
    public ID3D11ShaderResourceView* VelocitySrv => _velocitySrv;
    public ID3D11ShaderResourceView* PrevDepthSrv => _prevDepthSrv;
    public ID3D11ShaderResourceView* RoofMapSrv => _roofMapSrv;
    public ID3D11Buffer* RoofMatrixSnapshotCb => _roofMatrixSnapshotCb;
    public ID3D11Buffer* RoofMatParamSnapshotCb => _roofMatParamSnapshotCb;
    // Comparing live _depthSrv (post-water at ToneMapping) against _preWaterDepthSrv (snapshotted during directionallighting
    // BEFORE water.shpk writes water depth) isolates 100% of water surfaces without hooking character.shpk.
    public ID3D11ShaderResourceView* WaterCompareDepthSrv => _preWaterDepthSrv;
    public bool HasPreWaterResource => _preWaterDepthTex != null && _preWaterDepthSrv != null;
    public ulong PreWaterCopyCount => _preWaterTracker.CopyCount;
    public bool HasWaterCompareDepthFor(uint captureSeq, bool freshGBuffer, bool canUse3D, bool needSnapshot) =>
        _preWaterDepthSrv != null && _preWaterTracker.IsPairedWith(captureSeq, freshGBuffer, canUse3D, needSnapshot);

    public bool HasCaptured => _depthSrv != null && _normalSrv != null && _cameraSnapshotCb != null;
    public bool HasLightSnapshot => _hasLightSnapshot && _lightSnapshotCb != null;
    public bool HasShaderTypeTable => _shaderTypeParamSrv != null && _hasLightDrawSnapshot && _lightDrawSnapshotCb != null;
    public bool HasVelocityBuffer => _velocitySrv != null && _velocityMissedFrames <= 2;
    public bool HasPrevDepthBuffer => _prevDepthSrv != null && _velocityMissedFrames <= 2;
    public bool HasRoofMap => _roofMapSrv != null && _roofMatrixSnapshotCb != null && _roofMatParamSnapshotCb != null && _roofMissedFrames <= 2;
    public RoofCaptureRank LastToneRoofRank => _lastToneRoofRank;
    public bool LastToneRoofAfterGBuffer => _lastToneRoofRank == RoofCaptureRank.AfterPriorityDL;
    public int RoofMissedFrames => _roofMissedFrames;
    public string VelocityInfo { get; private set; } = "尚未捕获（等待 GlareSource / DoF）";
    public string RoofMapInfo { get; private set; } = "待机（由 weather.shpk 自动激活）";
    public string DepthWithWaterInfo => _preWaterDepthSrv != null && _preWaterTracker.HasSnapshot
        ? $"{_preWaterW}x{_preWaterH} {_preWaterTexFmt.ToString().Replace("DXGI_FORMAT_", "")} [PreWaterSnap seq={_preWaterTracker.SnapshotCaptureSeq}, copies={_preWaterTracker.CopyCount}]"
        : $"按需待机（普通模式 0 拷贝，累计 {_preWaterTracker.CopyCount} 次）";
    public ID3D11ShaderResourceView* MaterialSrv => _probedSlots[4].MatchesFullRes ? _probeSrvs[4] : null;
    public ID3D11ShaderResourceView* AlbedoSrv => _probedSlots[5].MatchesFullRes ? _probeSrvs[5] : null;
    public bool HasMaterialBuffer => MaterialSrv != null;
    public bool HasAlbedoBuffer => AlbedoSrv != null;

    public ID3D11ShaderResourceView* GetProbeSrv(int slotIndex)
    {
        if (slotIndex < 0 || slotIndex >= ProbeSlotCount)
            return null;
        if (slotIndex == 0)
            return _depthSrv;
        if (slotIndex == 3)
            return _normalSrv;
        return _probeSrvs[slotIndex];
    }

    public GBufferSlotInfo[] GetSlotSnapshot()
    {
        lock (_probeInfoLock)
        {
            var copy = new GBufferSlotInfo[ProbeSlotCount];
            Array.Copy(_probedSlots, copy, ProbeSlotCount);
            return copy;
        }
    }

    public string FormatSlotReport()
    {
        var snap = GetSlotSnapshot();
        var sb = new StringBuilder();
        sb.AppendLine($"SMSM r14 G-Buffer Probe ({CaptureInfo})");
        for (var i = 0; i < snap.Length; i++)
        {
            var s = snap[i];
            if (!s.IsBound)
                sb.AppendLine($"  t{i}: (unbound)");
            else
                sb.AppendLine($"  t{i}: {s.Width}x{s.Height} {s.Format}{(s.MatchesFullRes ? " [FullRes]" : "")}");
        }
        return sb.ToString().TrimEnd();
    }
    public bool CapturedThisFrame => _capturedThisFrame;
    public bool CapturedPriorityThisFrame => _capturedPriorityThisFrame;
    public uint CaptureSequence => _captureSeq;
    public string CaptureInfo { get; private set; } = "尚未捕获";

    public void Initialize(ID3D11Device* device)
    {
        _device = device;
    }

    public void TryCapture(ID3D11DeviceContext* context, bool isPriorityLighting, TemporalHistoryTracker historyTracker, bool needPreWaterDepth = false)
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

            if (_depthSrv != null) { _depthSrv->Release(); _depthSrv = null; }
            if (_normalSrv != null) { _normalSrv->Release(); _normalSrv = null; }
            depth->AddRef();
            normal->AddRef();
            _depthSrv = depth;
            _normalSrv = normal;

            var nextSeq = unchecked(_captureSeq + 1u);
            if (nextSeq == 0) nextSeq = 1u;

            var capturedFullMaterial = false;
            if (isPriorityLighting)
            {
                TryCaptureLightCb(context);
                TryCaptureLightDrawCb(context);
                capturedFullMaterial = ProbeMaterialSlots(context, dw, dh);
            }

            // F06 + F07: Only copy pre-water depth when explicitly requested during priority lighting,
            // and strictly stamp it with nextSeq; auto-capture or disabled mode invalidates pairing immediately.
            if (_preWaterTracker.ShouldCopy(needPreWaterDepth, isPriorityLighting))
            {
                if (TrySnapshotPreWaterDepth(context, depth))
                    _preWaterTracker.RecordCopySuccess(nextSeq);
                else
                    _preWaterTracker.Invalidate();
            }
            else
            {
                _preWaterTracker.Invalidate();
            }

            _capturedThisFrame = true;
            _captureSeq = nextSeq;
            // Only lock out later priority lighting draws once a full material + shader-type pass has been captured.
            if (isPriorityLighting && capturedFullMaterial)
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

        if (_velocityCapturedThisFrame)
            _velocityMissedFrames = 0;
        else if (_velocityMissedFrames < 10)
            _velocityMissedFrames++;
        _velocityCapturedThisFrame = false;

        if (_roofCapturedThisFrame)
        {
            _roofMissedFrames = 0;
            _lastValidRoofCaptureRank = _roofCaptureRankThisFrame;
        }
        else if (_roofMissedFrames < 10)
        {
            _roofMissedFrames++;
        }
        _lastToneRoofRank = _roofCapturedThisFrame ? _roofCaptureRankThisFrame : _lastValidRoofCaptureRank;
        _roofCapturedThisFrame = false;
        _roofCaptureRankThisFrame = RoofCaptureRank.None;

        // 2-frame grace window absorbs high-FPS / multi-context frame boundary jitter without flicker.
        canUse3D = (freshGBuffer || _missedFrames <= 2) && HasCaptured;
    }

    private bool TrySnapshotPreWaterDepth(ID3D11DeviceContext* context, ID3D11ShaderResourceView* depthSrv)
    {
        if (_device == null || depthSrv == null)
            return false;

        ID3D11Resource* srcRes = null;
        depthSrv->GetResource(&srcRes);
        if (srcRes == null)
            return false;

        try
        {
            D3D11_SHADER_RESOURCE_VIEW_DESC srvDesc;
            depthSrv->GetDesc(&srvDesc);
            if (srvDesc.ViewDimension != D3D_SRV_DIMENSION.D3D_SRV_DIMENSION_TEXTURE2D)
                return false;

            var srcTex = (ID3D11Texture2D*)srcRes;
            D3D11_TEXTURE2D_DESC texDesc;
            srcTex->GetDesc(&texDesc);
            // F07: Validate exact single-mip, single-array, non-MSAA Texture2D layout before CopyResource.
            if (texDesc.Width < 640 || texDesc.Height < 360 ||
                texDesc.MipLevels != 1 || texDesc.ArraySize != 1 || texDesc.SampleDesc.Count != 1)
                return false;

            if (_preWaterDepthTex == null || _preWaterW != texDesc.Width || _preWaterH != texDesc.Height || _preWaterTexFmt != texDesc.Format)
            {
                ReleasePreWaterDepth();
                var copyDesc = new D3D11_TEXTURE2D_DESC
                {
                    Width = texDesc.Width,
                    Height = texDesc.Height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = texDesc.Format,
                    SampleDesc = texDesc.SampleDesc,
                    Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
                    BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
                };
                ID3D11Texture2D* tex = null;
                ID3D11ShaderResourceView* srv = null;
                if (_device->CreateTexture2D(&copyDesc, null, &tex).FAILED || tex == null)
                    return false;
                var newSrvDesc = new D3D11_SHADER_RESOURCE_VIEW_DESC
                {
                    Format = srvDesc.Format,
                    ViewDimension = D3D_SRV_DIMENSION.D3D_SRV_DIMENSION_TEXTURE2D,
                };
                newSrvDesc.Anonymous.Texture2D.MipLevels = 1;
                if (_device->CreateShaderResourceView((ID3D11Resource*)tex, &newSrvDesc, &srv).FAILED || srv == null)
                {
                    tex->Release();
                    return false;
                }
                _preWaterDepthTex = tex;
                _preWaterDepthSrv = srv;
                _preWaterW = texDesc.Width;
                _preWaterH = texDesc.Height;
                _preWaterTexFmt = texDesc.Format;
            }

            context->CopyResource((ID3D11Resource*)_preWaterDepthTex, srcRes);
            return true;
        }
        finally
        {
            srcRes->Release();
        }
    }

    public void InvalidatePreWaterDepth()
    {
        _preWaterTracker.Invalidate();
    }

    public void ReleasePreWaterDepth()
    {
        _preWaterTracker.Invalidate();
        if (_preWaterDepthSrv != null) { _preWaterDepthSrv->Release(); _preWaterDepthSrv = null; }
        if (_preWaterDepthTex != null) { _preWaterDepthTex->Release(); _preWaterDepthTex = null; }
        _preWaterW = 0;
        _preWaterH = 0;
        _preWaterTexFmt = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;
    }

    public bool TryGetFreshNativeWindSample(out NativeRainGeometrySample sample)
    {
        lock (_nativeWindLock)
        {
            if (_latestNativeWind.Valid && _latestNativeWindTimestamp != 0)
            {
                var ageSec = (Stopwatch.GetTimestamp() - _latestNativeWindTimestamp) / (double)Stopwatch.Frequency;
                if (ageSec >= 0.0 && ageSec <= WindRainSimulation.NativeFreshTimeoutSeconds)
                {
                    sample = _latestNativeWind;
                    return true;
                }
            }
            sample = default;
            return false;
        }
    }

    public void TryCaptureRoofMap(ID3D11DeviceContext* context, uint roofSrvSlot, uint matCbSlot, uint vsRoofMatrixSlot)
    {
        if (_device == null)
            return;
        // F13: 3-tier priority rank (PreGBuffer < AfterAutoGBuffer < AfterPriorityDL) ensures an early
        // Post-Auto weather draw never blocks the true Post-DirectionalLighting main-scene RoofMap!
        var rank = _capturedPriorityThisFrame
            ? RoofCaptureRank.AfterPriorityDL
            : (_capturedThisFrame ? RoofCaptureRank.AfterAutoGBuffer : RoofCaptureRank.PreGBuffer);
        if (rank <= _roofCaptureRankThisFrame)
            return;

        ID3D11ShaderResourceView* roofSrv = null;
        ID3D11Buffer* roofMatCb = null;
        ID3D11Buffer* roofMatParamCb = null;
        context->PSGetShaderResources(roofSrvSlot, 1, &roofSrv);
        context->VSGetConstantBuffers(vsRoofMatrixSlot, 1, &roofMatCb);
        context->PSGetConstantBuffers(matCbSlot, 1, &roofMatParamCb);

        try
        {
            if (roofSrv == null || roofMatCb == null || roofMatParamCb == null)
                return;

            if (!GpuTargetSet.TryGetSrvInfo(roofSrv, out var rw, out var rh, out var rFmt) ||
                !RoofRedirectPlan.IsAcceptableRoofCaptureSize((int)rw, (int)rh) ||
                rFmt is not (DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM or
                             DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM or
                             DXGI_FORMAT.DXGI_FORMAT_R16G16_UNORM or
                             DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT))
            {
                return;
            }

            D3D11_BUFFER_DESC mDesc, pDesc;
            roofMatCb->GetDesc(&mDesc);
            roofMatParamCb->GetDesc(&pDesc);
            if (mDesc.ByteWidth != 64 || pDesc.ByteWidth != 64)
                return;

            if (!EnsureRoofSnapshotBuffers())
                return;

            context->CopyResource((ID3D11Resource*)_roofMatrixSnapshotCb, (ID3D11Resource*)roofMatCb);
            context->CopyResource((ID3D11Resource*)_roofMatParamSnapshotCb, (ID3D11Resource*)roofMatParamCb);

            if (_roofMapSrv != null) { _roofMapSrv->Release(); _roofMapSrv = null; }
            roofSrv->AddRef();
            _roofMapSrv = roofSrv;

            _roofCapturedThisFrame = true;
            _roofCaptureRankThisFrame = rank;
            _lastValidRoofCaptureRank = rank;
            _roofMissedFrames = 0;
            RoofMapInfo = $"{rw}x{rh} {rFmt.ToString().Replace("DXGI_FORMAT_", "")} [weather.shpk t{roofSrvSlot}/cb{vsRoofMatrixSlot} {RoofTemporalTracker.FormatRank(rank)}]";

            // VS0 uniquely binds RoofMatrix at b2 and g_GeometryParam (64B wind/trajectory basis) at b3.
            if (vsRoofMatrixSlot == 2)
                TrySampleNativeWindGeometryCb(context);
        }
        finally
        {
            if (roofSrv != null) roofSrv->Release();
            if (roofMatCb != null) roofMatCb->Release();
            if (roofMatParamCb != null) roofMatParamCb->Release();
        }
    }

    private bool EnsureRoofSnapshotBuffers()
    {
        if (_roofMatrixSnapshotCb != null && _roofMatParamSnapshotCb != null)
            return true;

        var desc = new D3D11_BUFFER_DESC
        {
            ByteWidth = 64,
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER,
        };
        if (_roofMatrixSnapshotCb == null)
        {
            ID3D11Buffer* buf = null;
            if (_device->CreateBuffer(&desc, null, &buf).FAILED || buf == null)
                return false;
            _roofMatrixSnapshotCb = buf;
        }
        if (_roofMatParamSnapshotCb == null)
        {
            ID3D11Buffer* buf = null;
            if (_device->CreateBuffer(&desc, null, &buf).FAILED || buf == null)
                return false;
            _roofMatParamSnapshotCb = buf;
        }
        return true;
    }

    private bool EnsureGeomStagingRing()
    {
        if (_geomStagingRing[0] != null)
            return true;
        if (_device == null)
            return false;

        var desc = new D3D11_BUFFER_DESC
        {
            ByteWidth = 64,
            Usage = D3D11_USAGE.D3D11_USAGE_STAGING,
            BindFlags = 0,
            CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ,
            MiscFlags = 0,
        };
        for (var i = 0; i < GeomStagingRingSize; i++)
        {
            ID3D11Buffer* buf = null;
            if (_device->CreateBuffer(&desc, null, &buf).FAILED || buf == null)
            {
                ReleaseGeomStagingRing();
                return false;
            }
            _geomStagingRing[i] = buf;
            _geomStagingPending[i] = false;
        }
        return true;
    }

    private void TrySampleNativeWindGeometryCb(ID3D11DeviceContext* context)
    {
        var nowTs = Stopwatch.GetTimestamp();
        if (_lastGeomCopyTimestamp != 0 && (nowTs - _lastGeomCopyTimestamp) * 15 < Stopwatch.Frequency)
            return;

        if (!EnsureGeomStagingRing())
            return;

        // 1. Non-stalling read of the oldest ring slot (zero GPU pipeline stall).
        var readIdx = (_geomStagingIndex + 1) % GeomStagingRingSize;
        if (_geomStagingPending[readIdx] && _geomStagingRing[readIdx] != null)
        {
            D3D11_MAPPED_SUBRESOURCE mapped;
            var hr = context->Map(
                (ID3D11Resource*)_geomStagingRing[readIdx],
                0,
                D3D11_MAP.D3D11_MAP_READ,
                (uint)D3D11_MAP_FLAG.D3D11_MAP_FLAG_DO_NOT_WAIT,
                &mapped);
            if (hr == S.S_OK && mapped.pData != null)
            {
                try
                {
                    var span = new ReadOnlySpan<float>(mapped.pData, 16);
                    if (WindRainSimulation.TryDecodeGeometryParam(span, out var decoded))
                    {
                        lock (_nativeWindLock)
                        {
                            _latestNativeWind = decoded;
                            _latestNativeWindTimestamp = nowTs;
                        }
                    }
                }
                finally
                {
                    context->Unmap((ID3D11Resource*)_geomStagingRing[readIdx], 0);
                    _geomStagingPending[readIdx] = false;
                }
            }
        }

        // 2. Copy current VS0 b3 (g_GeometryParam, 64B) into the write slot.
        ID3D11Buffer* geomCb = null;
        context->VSGetConstantBuffers(3, 1, &geomCb);
        if (geomCb == null)
            return;
        try
        {
            D3D11_BUFFER_DESC desc;
            geomCb->GetDesc(&desc);
            if (desc.ByteWidth != 64)
                return;
            context->CopyResource((ID3D11Resource*)_geomStagingRing[_geomStagingIndex], (ID3D11Resource*)geomCb);
            _geomStagingPending[_geomStagingIndex] = true;
            _geomStagingIndex = (_geomStagingIndex + 1) % GeomStagingRingSize;
            _lastGeomCopyTimestamp = nowTs;
        }
        finally
        {
            geomCb->Release();
        }
    }

    private void ReleaseGeomStagingRing()
    {
        for (var i = 0; i < GeomStagingRingSize; i++)
        {
            if (_geomStagingRing[i] != null)
            {
                _geomStagingRing[i]->Release();
                _geomStagingRing[i] = null;
            }
            _geomStagingPending[i] = false;
        }
        _geomStagingIndex = 0;
        _lastGeomCopyTimestamp = 0;
        lock (_nativeWindLock)
        {
            _latestNativeWind = default;
            _latestNativeWindTimestamp = 0;
        }
    }

    private void ReleaseRoofResources()
    {
        if (_roofMapSrv != null) { _roofMapSrv->Release(); _roofMapSrv = null; }
        if (_roofMatrixSnapshotCb != null) { _roofMatrixSnapshotCb->Release(); _roofMatrixSnapshotCb = null; }
        if (_roofMatParamSnapshotCb != null) { _roofMatParamSnapshotCb->Release(); _roofMatParamSnapshotCb = null; }
        ReleaseGeomStagingRing();
    }

    public void InvalidateRoofMap()
    {
        _roofCapturedThisFrame = false;
        _roofCaptureRankThisFrame = RoofCaptureRank.None;
        _lastValidRoofCaptureRank = RoofCaptureRank.None;
        _lastToneRoofRank = RoofCaptureRank.None;
        _roofMissedFrames = 10;
        _preWaterTracker.Invalidate();
        if (_roofMapSrv != null) { _roofMapSrv->Release(); _roofMapSrv = null; }
        RoofMapInfo = "待机（切区重置，等待 weather.shpk）";
    }

    public void TryCaptureVelocity(ID3D11DeviceContext* context, uint velSlot, int prevDepthSlot, string source)
    {
        if (_device == null || _velocityCapturedThisFrame)
            return;

        ID3D11ShaderResourceView* vel = null;
        ID3D11ShaderResourceView* prevDepth = null;
        context->PSGetShaderResources(velSlot, 1, &vel);
        if (vel == null)
            return;

        try
        {
            if (!GpuTargetSet.TryGetSrvInfo(vel, out var vw, out var vh, out var vFmt) || vw < 320 || vh < 180)
                return;

            // Only accept 2-channel / float velocity-compatible textures (typically R16G16_FLOAT).
            if (GpuTargetSet.IsDepthFormat(vFmt))
                return;

            if (prevDepthSlot >= 0)
                context->PSGetShaderResources((uint)prevDepthSlot, 1, &prevDepth);

            ReleaseVelocitySrvs();
            vel->AddRef();
            _velocitySrv = vel;
            if (prevDepth != null && GpuTargetSet.TryGetSrvInfo(prevDepth, out var pdw, out var pdh, out _) && pdw >= 320 && pdh >= 180)
            {
                prevDepth->AddRef();
                _prevDepthSrv = prevDepth;
            }
            _velocityCapturedThisFrame = true;
            _velocityMissedFrames = 0;
            VelocityInfo = $"{vw}x{vh} {vFmt.ToString().Replace("DXGI_FORMAT_", "")} [{source}:t{velSlot}]";
        }
        finally
        {
            vel->Release();
            if (prevDepth != null) prevDepth->Release();
        }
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

    private bool ProbeMaterialSlots(ID3D11DeviceContext* context, uint fullW, uint fullH)
    {
        var raw = stackalloc ID3D11ShaderResourceView*[ProbeSlotCount];
        for (var i = 0; i < ProbeSlotCount; i++)
            raw[i] = null;

        context->PSGetShaderResources(0, ProbeSlotCount, raw);
        try
        {
            // Verify whether this lighting variant actually binds full-res Material (t4) so shadow/ambient-only
            // variants never wipe out valid Material/ShaderTypeTable slots mid-frame!
            var hasFullResMat = raw[4] != null &&
                                GpuTargetSet.TryGetSrvInfo(raw[4], out var mw, out var mh, out _) &&
                                mw == fullW && mh == fullH;
            var hasStt = raw[2] != null && !GpuTargetSet.TryGetSrvInfo(raw[2], out _, out _, out _);

            var hasMatchingExistingMat = HasMaterialBuffer && _probedSlots[4].Width == fullW && _probedSlots[4].Height == fullH;
            if (!hasFullResMat && hasMatchingExistingMat)
                return false;

            if (_shaderTypeParamSrv != null) { _shaderTypeParamSrv->Release(); _shaderTypeParamSrv = null; }
            for (var i = 0; i < ProbeSlotCount; i++)
            {
                if (_probeSrvs[i] != null)
                {
                    _probeSrvs[i]->Release();
                    _probeSrvs[i] = null;
                }
            }

            lock (_probeInfoLock)
            {
                for (var i = 0; i < ProbeSlotCount; i++)
                {
                    var srv = raw[i];
                    if (srv == null)
                    {
                        _probedSlots[i] = new GBufferSlotInfo(i, 0, 0, DXGI_FORMAT.DXGI_FORMAT_UNKNOWN, false, false);
                        continue;
                    }

                    if (GpuTargetSet.TryGetSrvInfo(srv, out var w, out var h, out var fmt))
                    {
                        var matches = w == fullW && h == fullH;
                        _probedSlots[i] = new GBufferSlotInfo(i, w, h, fmt, true, matches);
                        // Retain read-only references for non-depth/non-normal slots (t1, t2, t4, t5, t6, t7) so diagnostics can inspect them.
                        if (i != 0 && i != 3 && w >= 16 && h >= 16)
                        {
                            srv->AddRef();
                            _probeSrvs[i] = srv;
                        }
                    }
                    else
                    {
                        _probedSlots[i] = new GBufferSlotInfo(i, 0, 0, DXGI_FORMAT.DXGI_FORMAT_UNKNOWN, true, false);
                        // t2 is FF14's g_ShaderTypeParameter StructuredBuffer (stride=128B), not a Texture2D.
                        if (i == 2)
                        {
                            srv->AddRef();
                            _shaderTypeParamSrv = srv;
                        }
                    }
                }
            }
            return hasFullResMat && hasStt;
        }
        finally
        {
            for (var i = 0; i < ProbeSlotCount; i++)
            {
                if (raw[i] != null)
                    raw[i]->Release();
            }
        }
    }

    private void TryCaptureLightDrawCb(ID3D11DeviceContext* context)
    {
        ID3D11Buffer* drawCb = null;
        context->PSGetConstantBuffers(3, 1, &drawCb);
        if (drawCb == null)
            return;

        try
        {
            D3D11_BUFFER_DESC desc;
            drawCb->GetDesc(&desc);
            // directionallighting.shpk b3 (g_LightDrawParam) is 16 bytes; cb3[0].x selects t3.a vs t4.r for MaterialID.
            if (desc.ByteWidth < 16 || desc.ByteWidth > 256)
                return;

            if (!EnsureLightDrawSnapshotBuffer(desc.ByteWidth))
                return;

            context->CopyResource((ID3D11Resource*)_lightDrawSnapshotCb, (ID3D11Resource*)drawCb);
            _hasLightDrawSnapshot = true;
        }
        finally
        {
            drawCb->Release();
        }
    }

    private bool EnsureLightDrawSnapshotBuffer(uint byteWidth)
    {
        if (_lightDrawSnapshotCb != null && _lightDrawSnapshotSize == byteWidth)
            return true;

        ReleaseLightDrawBuffer();
        var desc = new D3D11_BUFFER_DESC
        {
            ByteWidth = byteWidth,
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER,
        };
        ID3D11Buffer* buf = null;
        if (_device->CreateBuffer(&desc, null, &buf).FAILED || buf == null)
            return false;

        _lightDrawSnapshotCb = buf;
        _lightDrawSnapshotSize = byteWidth;
        return true;
    }

    private void ReleaseLightDrawBuffer()
    {
        if (_lightDrawSnapshotCb != null) { _lightDrawSnapshotCb->Release(); _lightDrawSnapshotCb = null; }
        _lightDrawSnapshotSize = 0;
        _hasLightDrawSnapshot = false;
    }

    private void ReleaseCapturedSrvs()
    {
        if (_depthSrv != null) { _depthSrv->Release(); _depthSrv = null; }
        if (_normalSrv != null) { _normalSrv->Release(); _normalSrv = null; }
        if (_shaderTypeParamSrv != null) { _shaderTypeParamSrv->Release(); _shaderTypeParamSrv = null; }
        for (var i = 0; i < ProbeSlotCount; i++)
        {
            if (_probeSrvs[i] != null)
            {
                _probeSrvs[i]->Release();
                _probeSrvs[i] = null;
            }
        }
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

    private void ReleaseVelocitySrvs()
    {
        if (_velocitySrv != null) { _velocitySrv->Release(); _velocitySrv = null; }
        if (_prevDepthSrv != null) { _prevDepthSrv->Release(); _prevDepthSrv = null; }
    }

    public void Dispose()
    {
        _capturedThisFrame = false;
        _capturedPriorityThisFrame = false;
        _velocityCapturedThisFrame = false;
        _roofCapturedThisFrame = false;
        _roofCaptureRankThisFrame = RoofCaptureRank.None;
        _lastValidRoofCaptureRank = RoofCaptureRank.None;
        _lastToneRoofRank = RoofCaptureRank.None;
        _missedFrames = 0;
        _velocityMissedFrames = 0;
        _roofMissedFrames = 10;
        ReleaseCapturedSrvs();
        ReleaseVelocitySrvs();
        ReleaseRoofResources();
        ReleasePreWaterDepth();
        ReleaseCameraBuffers();
        ReleaseLightBuffer();
        ReleaseLightDrawBuffer();
        _device = null;
    }
}
