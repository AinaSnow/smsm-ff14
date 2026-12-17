using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dalamud.Plugin.Services;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace SMSM.Dalamud;

[StructLayout(LayoutKind.Sequential)]
public struct SsgiComputeSettings : IEquatable<SsgiComputeSettings>
{
    public bool Enabled;
    public float RadiusPx;
    public float MaxDistance;
    public float BounceIntensity;
    public float AoIntensity;
    public float Thickness;

    public bool Equals(SsgiComputeSettings other) =>
        Enabled == other.Enabled &&
        RadiusPx == other.RadiusPx &&
        MaxDistance == other.MaxDistance &&
        BounceIntensity == other.BounceIntensity &&
        AoIntensity == other.AoIntensity &&
        Thickness == other.Thickness;

    public override bool Equals(object? obj) => obj is SsgiComputeSettings other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Enabled, RadiusPx, MaxDistance, BounceIntensity, AoIntensity, Thickness);
}

[StructLayout(LayoutKind.Sequential)]
public struct CinemaDofComputeSettings
{
    public bool Enabled;
    public bool AutoFocus;
    public float FocusDistance;
    public float ApertureScale;
    public float MaxRadiusPx;
    public float Blades;
    public float RotationRad;
    public float HighlightBoost;
    public float CatsEye;
    public float RimBubble;
    public float ChromaticAb;
}

/// <summary>
/// Phase 3 DX11 Compute Shader pipeline for Half-Resolution 3D View-Space SSGI + Contact SSAO,
/// plus Full-Resolution Physical Cinema Depth of Field (t122).
/// </summary>
public sealed unsafe class SsgiPipeline : IDisposable
{
    private const uint SsgiSrvSlot = 121;
    private const uint CinemaDofSrvSlot = 122;

    [StructLayout(LayoutKind.Sequential)]
    private struct CinemaDofParamsCb
    {
        public float InvFullW;
        public float InvFullH;
        public float FocusDistance;
        public float ApertureScale;
        public float MaxRadiusPx;
        public float Blades;
        public float RotationRad;
        public float HighlightBoost;
        public float CatsEye;
        public float RimBubble;
        public float ChromaticAb;
        public float AutoFocus;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SsgiParamsCb
    {
        public float InvHalfW;
        public float InvHalfH;
        public float RadiusPx;
        public float MaxDistance;
        public float BounceIntensity;
        public float AoIntensity;
        public uint FrameIndex;
        public float Thickness;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlurParamsCb
    {
        public float InvHalfW;
        public float InvHalfH;
        public float Pad0;
        public float Pad1;
    }

    private readonly IPluginLog _log;
    private ID3D11Device* _device;

    private ID3D11ComputeShader* _computeCs;
    private ID3D11ComputeShader* _blurCs;
    private ID3D11ComputeShader* _dofCs;
    private ID3D11ComputeShader* _dofTentCs;
    private ID3D11SamplerState* _linearClampSampler;
    private ID3D11Buffer* _ssgiParamsCb;
    private ID3D11Buffer* _blurParamsCb;
    private ID3D11Buffer* _dofParamsCb;
    private ID3D11Buffer* _dofTentCb;

    // 1x1 neutral fallback texture (0 GI, 0 occlusion) when SSGI is off or G-buffer not yet captured.
    private ID3D11Texture2D* _fallbackTex;
    private ID3D11ShaderResourceView* _fallbackSrv;

    // Half-res ping-pong targets (R16G16B16A16_FLOAT) for SSGI.
    private uint _halfWidth;
    private uint _halfHeight;
    private ID3D11Texture2D* _rawTex;
    private ID3D11UnorderedAccessView* _rawUav;
    private ID3D11ShaderResourceView* _rawSrv;
    private ID3D11Texture2D* _blurTex;
    private ID3D11UnorderedAccessView* _blurUav;
    private ID3D11ShaderResourceView* _blurSrv;

    // Full-res ping-pong targets (R16G16B16A16_FLOAT) for Compute Cinema DoF + Tent Post-Filter.
    private uint _dofWidth;
    private uint _dofHeight;
    private ID3D11Texture2D* _dofTex;
    private ID3D11UnorderedAccessView* _dofUav;
    private ID3D11ShaderResourceView* _dofSrv;
    private ID3D11Texture2D* _dofSmoothTex;
    private ID3D11UnorderedAccessView* _dofSmoothUav;
    private ID3D11ShaderResourceView* _dofSmoothSrv;

    // Live per-frame G-Buffer & snapshotted camera buffer captured once per frame.
    private ID3D11ShaderResourceView* _capturedDepthSrv;
    private ID3D11ShaderResourceView* _capturedNormalSrv;
    private ID3D11Buffer* _cameraSnapshotCb;
    private uint _cameraSnapshotSize;
    private volatile bool _capturedThisFrame;

    private readonly object _settingsLock = new();
    private SsgiComputeSettings _settings;
    private CinemaDofComputeSettings _dofSettings;
    private uint _frameIndex;
    private long _dispatchCount;
    private long _dofDispatchCount;

    public bool IsReady { get; private set; }
    public bool IsDofReady => _dofCs != null && _dofParamsCb != null;
    public bool HasCapturedGBuffer => _capturedDepthSrv != null && _capturedNormalSrv != null && _cameraSnapshotCb != null;
    public bool CapturedThisFrame => _capturedThisFrame;
    public uint HalfWidth => _halfWidth;
    public uint HalfHeight => _halfHeight;
    public long DispatchCount => Volatile.Read(ref _dispatchCount);
    public long DofDispatchCount => Volatile.Read(ref _dofDispatchCount);
    public string CaptureInfo { get; private set; } = "尚未捕获";

    public SsgiPipeline(IPluginLog log)
    {
        _log = log;
    }

    public bool Initialize(ID3D11Device* device, string shaderDirectory)
    {
        _device = device;

        var computePath = Path.Combine(shaderDirectory, "ssgi_compute.bin");
        var blurPath = Path.Combine(shaderDirectory, "ssgi_blur.bin");
        if (!File.Exists(computePath) || !File.Exists(blurPath))
        {
            _log.Warning($"[SMSM] SSGI compute shaders not found in {shaderDirectory}; SSGI disabled.");
            return false;
        }

        _computeCs = CreateComputeShader(computePath);
        _blurCs = CreateComputeShader(blurPath);
        if (_computeCs == null || _blurCs == null)
            return false;

        var dofPath = Path.Combine(shaderDirectory, "dof_cinema_compute.bin");
        if (File.Exists(dofPath))
            _dofCs = CreateComputeShader(dofPath);

        var dofTentPath = Path.Combine(shaderDirectory, "dof_cinema_tent.bin");
        if (File.Exists(dofTentPath))
            _dofTentCs = CreateComputeShader(dofTentPath);

        if (!CreateStaticResources())
            return false;

        IsReady = true;
        _log.Information($"[SMSM] Phase 3 Compute SSGI + Bilateral Blur ready (Cinema DoF={IsDofReady}).");
        return true;
    }

    public void UpdateSettings(SsgiComputeSettings settings, CinemaDofComputeSettings dofSettings)
    {
        lock (_settingsLock)
        {
            _settings = settings;
            _dofSettings = dofSettings;
        }
    }

    public void CaptureGBufferOnRenderThread(ID3D11DeviceContext* context)
    {
        if (!IsReady || _capturedThisFrame)
            return;

        ID3D11Buffer* camCb = null;
        context->PSGetConstantBuffers(1, 1, &camCb);
        if (camCb == null)
            return;

        ID3D11ShaderResourceView* depth = null;
        ID3D11ShaderResourceView* normal = null;

        try
        {
            // FF14's g_CameraParameter is 944 bytes in shader reflection, padded in the actual D3D11 buffer (e.g. 960/1024).
            D3D11_BUFFER_DESC cbDesc;
            camCb->GetDesc(&cbDesc);
            if (cbDesc.ByteWidth < 944 || cbDesc.ByteWidth > 4096)
                return;

            context->PSGetShaderResources(0, 1, &depth);
            context->PSGetShaderResources(3, 1, &normal);
            if (depth == null || normal == null)
                return;

            // Validate full-screen G-buffer dimensions and depth/normal formats.
            if (!TryGetSrvInfo(depth, out var dw, out var dh, out var dFmt) ||
                !TryGetSrvInfo(normal, out var nw, out var nh, out var nFmt) ||
                dw < 640 || dh < 360 || dw != nw || dh != nh)
            {
                return;
            }

            if (!IsDepthFormat(dFmt) || IsDepthFormat(nFmt))
                return;

            if (!EnsureCameraSnapshotBuffer(cbDesc.ByteWidth))
                return;

            context->CopyResource((ID3D11Resource*)_cameraSnapshotCb, (ID3D11Resource*)camCb);

            ReleaseCapturedGBuffer();
            depth->AddRef();
            normal->AddRef();
            _capturedDepthSrv = depth;
            _capturedNormalSrv = normal;
            _capturedThisFrame = true;
            CaptureInfo = $"{dw}x{dh} cb={cbDesc.ByteWidth} D={dFmt} N={nFmt}";
        }
        finally
        {
            if (depth != null) depth->Release();
            if (normal != null) normal->Release();
            camCb->Release();
        }
    }

    private static bool IsDepthFormat(DXGI_FORMAT fmt) => fmt is
        DXGI_FORMAT.DXGI_FORMAT_R24_UNORM_X8_TYPELESS or
        DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT or
        DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS or
        DXGI_FORMAT.DXGI_FORMAT_R24G8_TYPELESS or
        DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS or
        DXGI_FORMAT.DXGI_FORMAT_R32G8X24_TYPELESS or
        DXGI_FORMAT.DXGI_FORMAT_R16_FLOAT or
        DXGI_FORMAT.DXGI_FORMAT_R16_UNORM or
        DXGI_FORMAT.DXGI_FORMAT_D24_UNORM_S8_UINT or
        DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT;

    private bool EnsureCameraSnapshotBuffer(uint byteWidth)
    {
        if (_cameraSnapshotCb != null && _cameraSnapshotSize == byteWidth)
            return true;

        if (_cameraSnapshotCb != null)
        {
            _cameraSnapshotCb->Release();
            _cameraSnapshotCb = null;
            _cameraSnapshotSize = 0;
        }

        var desc = new D3D11_BUFFER_DESC
        {
            ByteWidth = byteWidth,
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER,
            CPUAccessFlags = 0,
        };
        ID3D11Buffer* buf = null;
        if (_device->CreateBuffer(&desc, null, &buf).FAILED || buf == null)
            return false;

        _cameraSnapshotCb = buf;
        _cameraSnapshotSize = byteWidth;
        return true;
    }

    public void ExecuteAndBindOnRenderThread(ID3D11DeviceContext* context)
    {
        var freshGBuffer = _capturedThisFrame;
        _capturedThisFrame = false;

        if (!IsReady)
        {
            BindFallback(context);
            return;
        }

        SsgiComputeSettings cfg;
        CinemaDofComputeSettings dofCfg;
        lock (_settingsLock)
        {
            cfg = _settings;
            dofCfg = _dofSettings;
        }

        var runSsgi = cfg.Enabled;
        var runDof = dofCfg.Enabled && IsDofReady;

        // Never run on stale G-buffer pointers from an older frame/zone (prevents indoor flicker).
        if ((!runSsgi && !runDof) || !freshGBuffer || !HasCapturedGBuffer)
        {
            BindFallback(context);
            return;
        }

        ID3D11ShaderResourceView* hdrSrv = null;
        context->PSGetShaderResources(0, 1, &hdrSrv);
        if (hdrSrv == null)
        {
            BindFallback(context);
            return;
        }

        try
        {
            if (!TryGetSrvDimensions(hdrSrv, out var fullW, out var fullH) || fullW < 16 || fullH < 16)
            {
                BindFallback(context);
                return;
            }

            ID3D11UnorderedAccessView* nullUav = null;
            var nullSrvs = stackalloc ID3D11ShaderResourceView*[3] { null, null, null };
            var nullCbs = stackalloc ID3D11Buffer*[2] { null, null };
            var sampler = _linearClampSampler;

            // Optional Pass 0: Full-res Compute Physical Cinema DoF -> t122.
            if (runDof && EnsureDofTarget(fullW, fullH))
            {
                UpdateDofConstantBuffer(context, dofCfg, fullW, fullH);
                var dofGroupsX = (fullW + 7u) / 8u;
                var dofGroupsY = (fullH + 7u) / 8u;
                var dofCbs = stackalloc ID3D11Buffer*[2] { _cameraSnapshotCb, _dofParamsCb };
                var dofSrvs = stackalloc ID3D11ShaderResourceView*[2] { hdrSrv, _capturedDepthSrv };
                var dofUav = _dofUav;

                context->CSSetShader(_dofCs, null, 0);
                context->CSSetSamplers(0, 1, &sampler);
                context->CSSetConstantBuffers(0, 2, dofCbs);
                context->CSSetShaderResources(0, 2, dofSrvs);
                context->CSSetUnorderedAccessViews(0, 1, &dofUav, null);
                context->Dispatch(dofGroupsX, dofGroupsY, 1);

                context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                context->CSSetShaderResources(0, 2, nullSrvs);
                context->CSSetConstantBuffers(0, 2, nullCbs);

                var dofFinalSrv = _dofSrv;
                if (_dofTentCs != null && _dofTentCb != null && _dofSmoothUav != null && _dofSmoothSrv != null)
                {
                    var tentCb = _dofTentCb;
                    var tentSrv = _dofSrv;
                    var tentUav = _dofSmoothUav;

                    context->CSSetShader(_dofTentCs, null, 0);
                    context->CSSetConstantBuffers(0, 1, &tentCb);
                    context->CSSetShaderResources(0, 1, &tentSrv);
                    context->CSSetUnorderedAccessViews(0, 1, &tentUav, null);
                    context->Dispatch(dofGroupsX, dofGroupsY, 1);

                    context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                    context->CSSetShaderResources(0, 1, nullSrvs);
                    context->CSSetConstantBuffers(0, 1, nullCbs);
                    dofFinalSrv = _dofSmoothSrv;
                }

                context->CSSetShader(null, null, 0);
                context->PSSetShaderResources(CinemaDofSrvSlot, 1, &dofFinalSrv);
                Interlocked.Increment(ref _dofDispatchCount);
            }
            else
            {
                // Keep t122 pointing to original HDR scene as safe fallback.
                context->PSSetShaderResources(CinemaDofSrvSlot, 1, &hdrSrv);
            }

            if (!runSsgi)
            {
                BindFallback(context);
                return;
            }

            var targetHalfW = Math.Max(fullW / 2, 1u);
            var targetHalfH = Math.Max(fullH / 2, 1u);
            if (!EnsureHalfResTargets(targetHalfW, targetHalfH))
            {
                BindFallback(context);
                return;
            }

            _frameIndex++;
            UpdateConstantBuffers(context, cfg, targetHalfW, targetHalfH);

            var groupsX = (targetHalfW + 7u) / 8u;
            var groupsY = (targetHalfH + 7u) / 8u;

            // Pass 1: Half-res 3D view-space SSGI + Contact SSAO.
            var cbs = stackalloc ID3D11Buffer*[2] { _cameraSnapshotCb, _ssgiParamsCb };
            var srvs1 = stackalloc ID3D11ShaderResourceView*[3] { hdrSrv, _capturedDepthSrv, _capturedNormalSrv };
            var uav1 = _rawUav;

            context->CSSetShader(_computeCs, null, 0);
            context->CSSetSamplers(0, 1, &sampler);
            context->CSSetConstantBuffers(0, 2, cbs);
            context->CSSetShaderResources(0, 3, srvs1);
            context->CSSetUnorderedAccessViews(0, 1, &uav1, null);
            context->Dispatch(groupsX, groupsY, 1);

            // Unbind UAV before reading _rawSrv in Pass 2.
            context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
            context->CSSetShaderResources(0, 3, nullSrvs);

            // Pass 2: 5x5 Depth & Normal aware bilateral blur.
            var blurCb = _blurParamsCb;
            var srvs2 = stackalloc ID3D11ShaderResourceView*[3] { _rawSrv, _capturedDepthSrv, _capturedNormalSrv };
            var uav2 = _blurUav;

            context->CSSetShader(_blurCs, null, 0);
            context->CSSetConstantBuffers(0, 1, &blurCb);
            context->CSSetShaderResources(0, 3, srvs2);
            context->CSSetUnorderedAccessViews(0, 1, &uav2, null);
            context->Dispatch(groupsX, groupsY, 1);

            // Clean up CS bindings so FF14 never sees stale UAV/SRV hazards.
            context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
            context->CSSetShaderResources(0, 3, nullSrvs);
            context->CSSetConstantBuffers(0, 2, nullCbs);
            context->CSSetShader(null, null, 0);

            var finalSrv = _blurSrv;
            context->PSSetShaderResources(SsgiSrvSlot, 1, &finalSrv);
            Interlocked.Increment(ref _dispatchCount);
        }
        finally
        {
            hdrSrv->Release();
        }
    }

    private void BindFallback(ID3D11DeviceContext* context)
    {
        if (_fallbackSrv != null)
        {
            var srv = _fallbackSrv;
            context->PSSetShaderResources(SsgiSrvSlot, 1, &srv);
        }
    }

    private void UpdateDofConstantBuffer(ID3D11DeviceContext* context, CinemaDofComputeSettings cfg, uint fullW, uint fullH)
    {
        var cb = new CinemaDofParamsCb
        {
            InvFullW = 1f / fullW,
            InvFullH = 1f / fullH,
            FocusDistance = Math.Clamp(cfg.FocusDistance, 0.3f, 80f),
            ApertureScale = Math.Clamp(cfg.ApertureScale, 2f, 80f),
            MaxRadiusPx = Math.Clamp(cfg.MaxRadiusPx, 6f, 48f),
            Blades = cfg.Blades,
            RotationRad = cfg.RotationRad,
            HighlightBoost = Math.Clamp(cfg.HighlightBoost, 0f, 30f),
            CatsEye = Math.Clamp(cfg.CatsEye, 0f, 1f),
            RimBubble = Math.Clamp(cfg.RimBubble, 0f, 1f),
            ChromaticAb = Math.Clamp(cfg.ChromaticAb, 0f, 1f),
            AutoFocus = cfg.AutoFocus ? 1f : 0f,
        };

        D3D11_MAPPED_SUBRESOURCE mapped;
        if (context->Map((ID3D11Resource*)_dofParamsCb, 0, D3D11_MAP.D3D11_MAP_WRITE_DISCARD, 0, &mapped).SUCCEEDED && mapped.pData != null)
        {
            Unsafe.WriteUnaligned(mapped.pData, cb);
            context->Unmap((ID3D11Resource*)_dofParamsCb, 0);
        }

        if (_dofTentCb != null)
        {
            var tentCb = new BlurParamsCb
            {
                InvHalfW = 1f / fullW,
                InvHalfH = 1f / fullH,
            };
            if (context->Map((ID3D11Resource*)_dofTentCb, 0, D3D11_MAP.D3D11_MAP_WRITE_DISCARD, 0, &mapped).SUCCEEDED && mapped.pData != null)
            {
                Unsafe.WriteUnaligned(mapped.pData, tentCb);
                context->Unmap((ID3D11Resource*)_dofTentCb, 0);
            }
        }
    }

    private bool EnsureDofTarget(uint width, uint height)
    {
        if (_dofTex != null && _dofSmoothTex != null && _dofWidth == width && _dofHeight == height)
            return true;

        ReleaseDofTarget();

        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_FLAG.D3D11_BIND_UNORDERED_ACCESS),
        };

        if (!CreatePingPongTarget(&desc, out _dofTex, out _dofUav, out _dofSrv) ||
            !CreatePingPongTarget(&desc, out _dofSmoothTex, out _dofSmoothUav, out _dofSmoothSrv))
        {
            ReleaseDofTarget();
            return false;
        }

        _dofWidth = width;
        _dofHeight = height;
        _log.Information($"[SMSM] Allocated full-res Cinema DoF ping-pong targets: {width}x{height} (R16G16B16A16_FLOAT)");
        return true;
    }

    private void ReleaseDofTarget()
    {
        if (_dofSmoothSrv != null) { _dofSmoothSrv->Release(); _dofSmoothSrv = null; }
        if (_dofSmoothUav != null) { _dofSmoothUav->Release(); _dofSmoothUav = null; }
        if (_dofSmoothTex != null) { _dofSmoothTex->Release(); _dofSmoothTex = null; }
        if (_dofSrv != null) { _dofSrv->Release(); _dofSrv = null; }
        if (_dofUav != null) { _dofUav->Release(); _dofUav = null; }
        if (_dofTex != null) { _dofTex->Release(); _dofTex = null; }
        _dofWidth = 0;
        _dofHeight = 0;
    }

    private void UpdateConstantBuffers(ID3D11DeviceContext* context, SsgiComputeSettings cfg, uint halfW, uint halfH)
    {
        var ssgiCb = new SsgiParamsCb
        {
            InvHalfW = 1f / halfW,
            InvHalfH = 1f / halfH,
            RadiusPx = Math.Clamp(cfg.RadiusPx, 16f, 200f),
            MaxDistance = Math.Clamp(cfg.MaxDistance, 0.5f, 16f),
            BounceIntensity = Math.Clamp(cfg.BounceIntensity, 0f, 4f),
            AoIntensity = Math.Clamp(cfg.AoIntensity, 0f, 2f),
            FrameIndex = _frameIndex,
            Thickness = Math.Clamp(cfg.Thickness, 0.25f, 4f),
        };

        D3D11_MAPPED_SUBRESOURCE mapped;
        if (context->Map((ID3D11Resource*)_ssgiParamsCb, 0, D3D11_MAP.D3D11_MAP_WRITE_DISCARD, 0, &mapped).SUCCEEDED && mapped.pData != null)
        {
            Unsafe.WriteUnaligned(mapped.pData, ssgiCb);
            context->Unmap((ID3D11Resource*)_ssgiParamsCb, 0);
        }

        var blurCb = new BlurParamsCb
        {
            InvHalfW = 1f / halfW,
            InvHalfH = 1f / halfH,
        };
        if (context->Map((ID3D11Resource*)_blurParamsCb, 0, D3D11_MAP.D3D11_MAP_WRITE_DISCARD, 0, &mapped).SUCCEEDED && mapped.pData != null)
        {
            Unsafe.WriteUnaligned(mapped.pData, blurCb);
            context->Unmap((ID3D11Resource*)_blurParamsCb, 0);
        }
    }

    private ID3D11ComputeShader* CreateComputeShader(string path)
    {
        var bytes = File.ReadAllBytes(path);
        fixed (byte* pBytes = bytes)
        {
            ID3D11ComputeShader* cs = null;
            var hr = _device->CreateComputeShader(pBytes, (nuint)bytes.Length, null, &cs);
            if (hr.FAILED || cs == null)
            {
                _log.Error($"[SMSM] CreateComputeShader failed for {path}: 0x{hr.Value:X8}");
                return null;
            }
            return cs;
        }
    }

    private bool CreateStaticResources()
    {
        var sampDesc = new D3D11_SAMPLER_DESC
        {
            Filter = D3D11_FILTER.D3D11_FILTER_MIN_MAG_MIP_LINEAR,
            AddressU = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressV = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressW = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            ComparisonFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_NEVER,
            MinLOD = 0,
            MaxLOD = float.MaxValue,
        };
        ID3D11SamplerState* samp = null;
        if (_device->CreateSamplerState(&sampDesc, &samp).FAILED || samp == null)
            return false;
        _linearClampSampler = samp;

        _ssgiParamsCb = CreateDynamicConstantBuffer((uint)sizeof(SsgiParamsCb));
        _blurParamsCb = CreateDynamicConstantBuffer((uint)sizeof(BlurParamsCb));
        _dofParamsCb = CreateDynamicConstantBuffer((uint)sizeof(CinemaDofParamsCb));
        _dofTentCb = CreateDynamicConstantBuffer((uint)sizeof(BlurParamsCb));
        if (_ssgiParamsCb == null || _blurParamsCb == null)
            return false;

        // 1x1 neutral fallback texture (0 GI, 0 occlusion).
        var fbDesc = new D3D11_TEXTURE2D_DESC
        {
            Width = 1,
            Height = 1,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_IMMUTABLE,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
        };
        var initPixel = stackalloc float[4] { 0f, 0f, 0f, 0f };
        var initData = new D3D11_SUBRESOURCE_DATA
        {
            pSysMem = initPixel,
            SysMemPitch = 16,
        };
        ID3D11Texture2D* fbTex = null;
        if (_device->CreateTexture2D(&fbDesc, &initData, &fbTex).FAILED || fbTex == null)
            return false;
        _fallbackTex = fbTex;

        ID3D11ShaderResourceView* fbSrv = null;
        if (_device->CreateShaderResourceView((ID3D11Resource*)fbTex, null, &fbSrv).FAILED || fbSrv == null)
            return false;
        _fallbackSrv = fbSrv;

        return true;
    }

    private ID3D11Buffer* CreateDynamicConstantBuffer(uint byteWidth)
    {
        var desc = new D3D11_BUFFER_DESC
        {
            ByteWidth = (byteWidth + 15u) & ~15u,
            Usage = D3D11_USAGE.D3D11_USAGE_DYNAMIC,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER,
            CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_WRITE,
        };
        ID3D11Buffer* cb = null;
        return _device->CreateBuffer(&desc, null, &cb).SUCCEEDED ? cb : null;
    }

    private bool EnsureHalfResTargets(uint width, uint height)
    {
        if (_rawTex != null && _blurTex != null && _halfWidth == width && _halfHeight == height)
            return true;

        ReleaseHalfResTargets();

        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_FLAG.D3D11_BIND_UNORDERED_ACCESS),
        };

        if (!CreatePingPongTarget(&desc, out _rawTex, out _rawUav, out _rawSrv) ||
            !CreatePingPongTarget(&desc, out _blurTex, out _blurUav, out _blurSrv))
        {
            ReleaseHalfResTargets();
            return false;
        }

        _halfWidth = width;
        _halfHeight = height;
        _log.Information($"[SMSM] Allocated half-res SSGI targets: {width}x{height} (R16G16B16A16_FLOAT)");
        return true;
    }

    private bool CreatePingPongTarget(
        D3D11_TEXTURE2D_DESC* desc,
        out ID3D11Texture2D* tex,
        out ID3D11UnorderedAccessView* uav,
        out ID3D11ShaderResourceView* srv)
    {
        tex = null;
        uav = null;
        srv = null;

        ID3D11Texture2D* t = null;
        if (_device->CreateTexture2D(desc, null, &t).FAILED || t == null)
            return false;
        tex = t;

        ID3D11UnorderedAccessView* u = null;
        if (_device->CreateUnorderedAccessView((ID3D11Resource*)t, null, &u).FAILED || u == null)
            return false;
        uav = u;

        ID3D11ShaderResourceView* s = null;
        if (_device->CreateShaderResourceView((ID3D11Resource*)t, null, &s).FAILED || s == null)
            return false;
        srv = s;

        return true;
    }

    private static bool TryGetSrvDimensions(ID3D11ShaderResourceView* srv, out uint width, out uint height)
        => TryGetSrvInfo(srv, out width, out height, out _);

    private static bool TryGetSrvInfo(ID3D11ShaderResourceView* srv, out uint width, out uint height, out DXGI_FORMAT format)
    {
        width = 0;
        height = 0;
        format = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;

        D3D11_SHADER_RESOURCE_VIEW_DESC srvDesc;
        srv->GetDesc(&srvDesc);
        format = srvDesc.Format;

        ID3D11Resource* res = null;
        srv->GetResource(&res);
        if (res == null)
            return false;

        try
        {
            var iid = typeof(ID3D11Texture2D).GUID;
            ID3D11Texture2D* tex2d = null;
            if (res->QueryInterface(&iid, (void**)&tex2d).FAILED || tex2d == null)
                return false;

            try
            {
                D3D11_TEXTURE2D_DESC desc;
                tex2d->GetDesc(&desc);
                width = desc.Width;
                height = desc.Height;
                if (format == DXGI_FORMAT.DXGI_FORMAT_UNKNOWN)
                    format = desc.Format;
                return true;
            }
            finally
            {
                tex2d->Release();
            }
        }
        finally
        {
            res->Release();
        }
    }

    private void ReleaseHalfResTargets()
    {
        if (_rawSrv != null) { _rawSrv->Release(); _rawSrv = null; }
        if (_rawUav != null) { _rawUav->Release(); _rawUav = null; }
        if (_rawTex != null) { _rawTex->Release(); _rawTex = null; }
        if (_blurSrv != null) { _blurSrv->Release(); _blurSrv = null; }
        if (_blurUav != null) { _blurUav->Release(); _blurUav = null; }
        if (_blurTex != null) { _blurTex->Release(); _blurTex = null; }
        _halfWidth = 0;
        _halfHeight = 0;
    }

    private void ReleaseCapturedGBuffer()
    {
        if (_capturedDepthSrv != null) { _capturedDepthSrv->Release(); _capturedDepthSrv = null; }
        if (_capturedNormalSrv != null) { _capturedNormalSrv->Release(); _capturedNormalSrv = null; }
    }

    public void Dispose()
    {
        IsReady = false;
        _capturedThisFrame = false;
        ReleaseCapturedGBuffer();
        if (_cameraSnapshotCb != null) { _cameraSnapshotCb->Release(); _cameraSnapshotCb = null; _cameraSnapshotSize = 0; }
        ReleaseHalfResTargets();
        ReleaseDofTarget();

        if (_fallbackSrv != null) { _fallbackSrv->Release(); _fallbackSrv = null; }
        if (_fallbackTex != null) { _fallbackTex->Release(); _fallbackTex = null; }
        if (_dofTentCb != null) { _dofTentCb->Release(); _dofTentCb = null; }
        if (_dofParamsCb != null) { _dofParamsCb->Release(); _dofParamsCb = null; }
        if (_blurParamsCb != null) { _blurParamsCb->Release(); _blurParamsCb = null; }
        if (_ssgiParamsCb != null) { _ssgiParamsCb->Release(); _ssgiParamsCb = null; }
        if (_linearClampSampler != null) { _linearClampSampler->Release(); _linearClampSampler = null; }
        if (_dofTentCs != null) { _dofTentCs->Release(); _dofTentCs = null; }
        if (_dofCs != null) { _dofCs->Release(); _dofCs = null; }
        if (_blurCs != null) { _blurCs->Release(); _blurCs = null; }
        if (_computeCs != null) { _computeCs->Release(); _computeCs = null; }
    }
}
