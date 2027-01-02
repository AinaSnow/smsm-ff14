using System.Runtime.CompilerServices;
using Dalamud.Plugin.Services;
using TerraFX.Interop.DirectX;

namespace SMSM.Dalamud;

/// <summary>
/// Single reusable DX11 floating-point Texture2D + UAV + SRV compute render target.
/// </summary>
internal unsafe struct GpuRenderTarget
{
    public uint Width;
    public uint Height;
    public ID3D11Texture2D* Tex;
    public ID3D11UnorderedAccessView* Uav;
    public ID3D11ShaderResourceView* Srv;

    public readonly bool IsAllocated => Tex != null && Uav != null && Srv != null;

    private DXGI_FORMAT _format;

    public bool Ensure(ID3D11Device* device, uint width, uint height, DXGI_FORMAT format = DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT)
    {
        if (IsAllocated && Width == width && Height == height && _format == format)
            return true;

        Release();
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_FLAG.D3D11_BIND_UNORDERED_ACCESS),
        };

        ID3D11Texture2D* t = null;
        if (device->CreateTexture2D(&desc, null, &t).FAILED || t == null)
            return false;
        Tex = t;

        ID3D11UnorderedAccessView* u = null;
        if (device->CreateUnorderedAccessView((ID3D11Resource*)t, null, &u).FAILED || u == null)
        {
            Release();
            return false;
        }
        Uav = u;

        ID3D11ShaderResourceView* s = null;
        if (device->CreateShaderResourceView((ID3D11Resource*)t, null, &s).FAILED || s == null)
        {
            Release();
            return false;
        }
        Srv = s;
        _format = format;
        Width = width;
        Height = height;
        return true;
    }

    public void Release()
    {
        if (Srv != null) { Srv->Release(); Srv = null; }
        if (Uav != null) { Uav->Release(); Uav = null; }
        if (Tex != null) { Tex->Release(); Tex = null; }
        Width = 0;
        Height = 0;
    }
}

/// <summary>
/// Owns DX11 compute render targets, neutral fallback SRV, linear clamp sampler, 3D LUT texture,
/// and shared DX11 resource helpers for the SMSM compute pipeline.
/// </summary>
internal sealed unsafe class GpuTargetSet : IDisposable
{
    private ID3D11Device* _device;

    private GpuRenderTarget _studio;
    private GpuRenderTarget _weatherRain;
    private GpuRenderTarget _puddleField;
    private GpuRenderTarget _eaveRead, _eaveWrite;
    // r18.6: 384x384 cells x 0.18 m = 69.12 m ring (half = 34.56 m >= 32 m eave range). Mirrors EaveAnchorPlan.Side / EAVE_SIDE.
    public const uint EaveSide = 384;
    public ID3D11ShaderResourceView* EaveRead => _eaveRead.Srv;
    public ID3D11UnorderedAccessView* EaveWrite => _eaveWrite.Uav;
    public bool EnsureEaves() => _device != null &&
        _eaveRead.Ensure(_device, EaveSide, EaveSide, DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT) &&
        _eaveWrite.Ensure(_device, EaveSide, EaveSide, DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT);

    public void SwapEaves() => (_eaveRead, _eaveWrite) = (_eaveWrite, _eaveRead);

    public void ReleaseEaves()
    {
        _eaveRead.Release();
        _eaveWrite.Release();
    }

    private GpuRenderTarget _dof;
    private GpuRenderTarget _dofSmooth;
    private GpuRenderTarget _ssgiRaw;
    private GpuRenderTarget _ssgiBlur;
    private GpuRenderTarget _bloom;
    private GpuRenderTarget _ssr;
    private GpuRenderTarget _ssrTemporal;
    private GpuRenderTarget _roofTemporal;

    private uint _halfWidth;
    private uint _halfHeight;
    private ID3D11Texture2D* _ssgiHistoryTex;
    private ID3D11ShaderResourceView* _ssgiHistorySrv;

    private uint _ssrHistWidth;
    private uint _ssrHistHeight;
    private ID3D11Texture2D* _ssrHistoryTex;
    private ID3D11ShaderResourceView* _ssrHistorySrv;

    private uint _roofHistWidth;
    private uint _roofHistHeight;
    private ID3D11Texture2D* _roofHistoryTex;
    private ID3D11ShaderResourceView* _roofHistorySrv;

    // r18.5 Self-built world-anchored top-down occlusion map (2048x2048 R32: height + freshness frame).
    public const uint WorldRoofGrid = 2048;
    private ID3D11Texture2D* _worldRoofHeightTex;
    private ID3D11UnorderedAccessView* _worldRoofHeightUav;
    private ID3D11ShaderResourceView* _worldRoofHeightSrv;
    private ID3D11Texture2D* _worldRoofFrameTex;
    private ID3D11UnorderedAccessView* _worldRoofFrameUav;
    private ID3D11ShaderResourceView* _worldRoofFrameSrv;

    private ID3D11SamplerState* _linearClampSampler;
    private ID3D11Texture2D* _fallbackTex;
    private ID3D11ShaderResourceView* _fallbackSrv;

    private readonly object _lutLock = new();
    private ID3D11Texture3D* _lutTex;
    private ID3D11ShaderResourceView* _lutSrv;

    // r16 160x90x64 3D Froxel Volumetric Fog Texture3D (lazily allocated ONLY when Froxel Fog is enabled).
    public const uint FroxelW = 160;
    public const uint FroxelH = 90;
    public const uint FroxelD = 64;
    private ID3D11Texture3D* _froxelTex;
    private ID3D11UnorderedAccessView* _froxelUav;
    private ID3D11ShaderResourceView* _froxelSrv;

    public ref readonly GpuRenderTarget Studio => ref _studio;
    public ref readonly GpuRenderTarget WeatherRain => ref _weatherRain;
    public ref readonly GpuRenderTarget PuddleField => ref _puddleField;
    public ref readonly GpuRenderTarget Dof => ref _dof;
    public ref readonly GpuRenderTarget DofSmooth => ref _dofSmooth;
    public ref readonly GpuRenderTarget SsgiRaw => ref _ssgiRaw;
    public ref readonly GpuRenderTarget SsgiBlur => ref _ssgiBlur;
    public ref readonly GpuRenderTarget Bloom => ref _bloom;
    public ref readonly GpuRenderTarget Ssr => ref _ssr;
    public ref readonly GpuRenderTarget SsrTemporal => ref _ssrTemporal;
    public ref readonly GpuRenderTarget RoofTemporal => ref _roofTemporal;

    public uint HalfWidth => _halfWidth;
    public uint HalfHeight => _halfHeight;
    public ID3D11Texture2D* SsgiHistoryTex => _ssgiHistoryTex;
    public ID3D11ShaderResourceView* SsgiHistorySrv => _ssgiHistorySrv;
    public ID3D11Texture2D* SsrHistoryTex => _ssrHistoryTex;
    public ID3D11ShaderResourceView* SsrHistorySrv => _ssrHistorySrv;
    public ID3D11Texture2D* RoofHistoryTex => _roofHistoryTex;
    public ID3D11ShaderResourceView* RoofHistorySrv => _roofHistorySrv;
    public bool HasRoofTemporalTarget => _roofTemporal.IsAllocated || _roofHistoryTex != null || _roofHistorySrv != null;
    public bool HasWorldRoofTarget => _worldRoofHeightTex != null && _worldRoofHeightUav != null && _worldRoofHeightSrv != null &&
                                      _worldRoofFrameTex != null && _worldRoofFrameUav != null && _worldRoofFrameSrv != null;
    public ID3D11ShaderResourceView* WorldRoofHeightSrv => _worldRoofHeightSrv;
    public ID3D11ShaderResourceView* WorldRoofFrameSrv => _worldRoofFrameSrv;
    public ID3D11UnorderedAccessView* WorldRoofHeightUav => _worldRoofHeightUav;
    public ID3D11UnorderedAccessView* WorldRoofFrameUav => _worldRoofFrameUav;
    public ID3D11SamplerState* LinearClampSampler => _linearClampSampler;
    public ID3D11ShaderResourceView* FallbackSrv => _fallbackSrv;
    public ID3D11UnorderedAccessView* FroxelUav => _froxelUav;
    public ID3D11ShaderResourceView* FroxelSrv => _froxelSrv;
    public bool HasFroxelTarget => _froxelTex != null && _froxelUav != null && _froxelSrv != null;

    public string LoadedLutName { get; private set; } = "未加载";
    public bool HasLoadedLut => _lutSrv != null;

    public bool Initialize(ID3D11Device* device)
    {
        _device = device;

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
        var initData = new D3D11_SUBRESOURCE_DATA { pSysMem = initPixel, SysMemPitch = 16 };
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

    public bool EnsureStudio(uint width, uint height) => _device != null && _studio.Ensure(_device, width, height);
    public bool EnsureWeatherRain(uint width, uint height) => _device != null && _weatherRain.Ensure(_device, width, height);
    public void ReleaseWeatherRain() => _weatherRain.Release();
    public bool EnsurePuddleField(uint width, uint height) => _device != null && _puddleField.Ensure(_device, width, height);
    public void ReleasePuddleField() => _puddleField.Release();
    public bool EnsureBloom(uint width, uint height) => _device != null && _bloom.Ensure(_device, width, height);
    public bool EnsureSsr(uint width, uint height) => _device != null && _ssr.Ensure(_device, width, height);

    public bool EnsureSsrTemporal(uint width, uint height, out bool recreated)
    {
        recreated = false;
        if (_device == null)
            return false;
        if (_ssrTemporal.IsAllocated && _ssrHistoryTex != null && _ssrHistorySrv != null &&
            _ssrHistWidth == width && _ssrHistHeight == height)
        {
            return true;
        }

        ReleaseSsrTemporal();
        var histDesc = new D3D11_TEXTURE2D_DESC
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
        };

        ID3D11Texture2D* hTex = null;
        ID3D11ShaderResourceView* hSrv = null;
        if (!_ssrTemporal.Ensure(_device, width, height) ||
            _device->CreateTexture2D(&histDesc, null, &hTex).FAILED || hTex == null ||
            _device->CreateShaderResourceView((ID3D11Resource*)hTex, null, &hSrv).FAILED || hSrv == null)
        {
            if (hSrv != null) hSrv->Release();
            if (hTex != null) hTex->Release();
            ReleaseSsrTemporal();
            return false;
        }

        _ssrHistoryTex = hTex;
        _ssrHistorySrv = hSrv;
        _ssrHistWidth = width;
        _ssrHistHeight = height;
        recreated = true;
        return true;
    }

    public void ReleaseSsrTemporal()
    {
        if (_ssrHistorySrv != null) { _ssrHistorySrv->Release(); _ssrHistorySrv = null; }
        if (_ssrHistoryTex != null) { _ssrHistoryTex->Release(); _ssrHistoryTex = null; }
        _ssrTemporal.Release();
        _ssrHistWidth = 0;
        _ssrHistHeight = 0;
    }

    public bool EnsureRoofTemporal(uint width, uint height, out bool recreated)
    {
        recreated = false;
        if (_device == null)
            return false;
        if (_roofTemporal.IsAllocated && _roofHistoryTex != null && _roofHistorySrv != null &&
            _roofHistWidth == width && _roofHistHeight == height)
        {
            return true;
        }

        ReleaseRoofTemporal();
        var histDesc = new D3D11_TEXTURE2D_DESC
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
        };

        ID3D11Texture2D* hTex = null;
        ID3D11ShaderResourceView* hSrv = null;
        if (!_roofTemporal.Ensure(_device, width, height) ||
            _device->CreateTexture2D(&histDesc, null, &hTex).FAILED || hTex == null ||
            _device->CreateShaderResourceView((ID3D11Resource*)hTex, null, &hSrv).FAILED || hSrv == null)
        {
            if (hSrv != null) hSrv->Release();
            if (hTex != null) hTex->Release();
            ReleaseRoofTemporal();
            return false;
        }

        _roofHistoryTex = hTex;
        _roofHistorySrv = hSrv;
        _roofHistWidth = width;
        _roofHistHeight = height;
        recreated = true;
        return true;
    }

    public void ReleaseRoofTemporal()
    {
        if (_roofHistorySrv != null) { _roofHistorySrv->Release(); _roofHistorySrv = null; }
        if (_roofHistoryTex != null) { _roofHistoryTex->Release(); _roofHistoryTex = null; }
        _roofTemporal.Release();
        _roofHistWidth = 0;
        _roofHistHeight = 0;
    }

    public bool EnsureWorldRoof()
    {
        if (HasWorldRoofTarget) return true;
        if (_device == null) return false;
        ReleaseWorldRoof();
        if (!CreateTypedR32Target(WorldRoofGrid, WorldRoofGrid, DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT,
                out _worldRoofHeightTex, out _worldRoofHeightUav, out _worldRoofHeightSrv) ||
            !CreateTypedR32Target(WorldRoofGrid, WorldRoofGrid, DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
                out _worldRoofFrameTex, out _worldRoofFrameUav, out _worldRoofFrameSrv))
        {
            ReleaseWorldRoof();
            return false;
        }
        return true;
    }

    // R32_TYPELESS texture with an R32_UINT UAV (InterlockedMax) and a typed SRV (R32_FLOAT or R32_UINT).
    private bool CreateTypedR32Target(uint width, uint height, DXGI_FORMAT srvFormat,
        out ID3D11Texture2D* tex, out ID3D11UnorderedAccessView* uav, out ID3D11ShaderResourceView* srv)
    {
        tex = null;
        uav = null;
        srv = null;
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_FLAG.D3D11_BIND_UNORDERED_ACCESS),
        };
        ID3D11Texture2D* t = null;
        if (_device->CreateTexture2D(&desc, null, &t).FAILED || t == null)
            return false;

        var uavDesc = new D3D11_UNORDERED_ACCESS_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
            ViewDimension = D3D11_UAV_DIMENSION.D3D11_UAV_DIMENSION_TEXTURE2D,
        };
        uavDesc.Anonymous.Texture2D.MipSlice = 0;
        ID3D11UnorderedAccessView* u = null;
        if (_device->CreateUnorderedAccessView((ID3D11Resource*)t, &uavDesc, &u).FAILED || u == null)
        {
            t->Release();
            return false;
        }

        var srvDesc = new D3D11_SHADER_RESOURCE_VIEW_DESC
        {
            Format = srvFormat,
            ViewDimension = D3D_SRV_DIMENSION.D3D_SRV_DIMENSION_TEXTURE2D,
        };
        srvDesc.Anonymous.Texture2D.MostDetailedMip = 0;
        srvDesc.Anonymous.Texture2D.MipLevels = 1;
        ID3D11ShaderResourceView* s = null;
        if (_device->CreateShaderResourceView((ID3D11Resource*)t, &srvDesc, &s).FAILED || s == null)
        {
            u->Release();
            t->Release();
            return false;
        }

        tex = t;
        uav = u;
        srv = s;
        return true;
    }

    public void ClearWorldRoof(ID3D11DeviceContext* context)
    {
        if (context == null || !HasWorldRoofTarget) return;
        uint* zeros = stackalloc uint[4] { 0, 0, 0, 0 };
        context->ClearUnorderedAccessViewUint(_worldRoofHeightUav, zeros);
        context->ClearUnorderedAccessViewUint(_worldRoofFrameUav, zeros);
    }

    public void ReleaseWorldRoof()
    {
        if (_worldRoofHeightSrv != null) { _worldRoofHeightSrv->Release(); _worldRoofHeightSrv = null; }
        if (_worldRoofHeightUav != null) { _worldRoofHeightUav->Release(); _worldRoofHeightUav = null; }
        if (_worldRoofHeightTex != null) { _worldRoofHeightTex->Release(); _worldRoofHeightTex = null; }
        if (_worldRoofFrameSrv != null) { _worldRoofFrameSrv->Release(); _worldRoofFrameSrv = null; }
        if (_worldRoofFrameUav != null) { _worldRoofFrameUav->Release(); _worldRoofFrameUav = null; }
        if (_worldRoofFrameTex != null) { _worldRoofFrameTex->Release(); _worldRoofFrameTex = null; }
    }

    public bool EnsureFroxelVolume()
    {
        if (HasFroxelTarget)
            return true;
        if (_device == null)
            return false;

        ReleaseFroxelVolume();
        var desc = new D3D11_TEXTURE3D_DESC
        {
            Width = FroxelW,
            Height = FroxelH,
            Depth = FroxelD,
            MipLevels = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT,
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_FLAG.D3D11_BIND_UNORDERED_ACCESS),
        };
        ID3D11Texture3D* tex = null;
        if (_device->CreateTexture3D(&desc, null, &tex).FAILED || tex == null)
            return false;
        _froxelTex = tex;

        ID3D11UnorderedAccessView* uav = null;
        if (_device->CreateUnorderedAccessView((ID3D11Resource*)tex, null, &uav).FAILED || uav == null)
        {
            ReleaseFroxelVolume();
            return false;
        }
        _froxelUav = uav;

        ID3D11ShaderResourceView* srv = null;
        if (_device->CreateShaderResourceView((ID3D11Resource*)tex, null, &srv).FAILED || srv == null)
        {
            ReleaseFroxelVolume();
            return false;
        }
        _froxelSrv = srv;
        return true;
    }

    public void ReleaseFroxelVolume()
    {
        if (_froxelSrv != null) { _froxelSrv->Release(); _froxelSrv = null; }
        if (_froxelUav != null) { _froxelUav->Release(); _froxelUav = null; }
        if (_froxelTex != null) { _froxelTex->Release(); _froxelTex = null; }
    }

    public bool EnsureDof(uint width, uint height)
    {
        if (_device == null)
            return false;
        if (_dof.IsAllocated && _dofSmooth.IsAllocated && _dof.Width == width && _dof.Height == height)
            return true;

        if (!_dof.Ensure(_device, width, height) || !_dofSmooth.Ensure(_device, width, height))
        {
            _dof.Release();
            _dofSmooth.Release();
            return false;
        }
        return true;
    }

    public bool EnsureSsgiHalfRes(uint width, uint height, TemporalHistoryTracker historyTracker)
    {
        if (_device == null)
            return false;
        if (_ssgiRaw.IsAllocated && _ssgiBlur.IsAllocated && _ssgiHistoryTex != null && _ssgiHistorySrv != null &&
            _halfWidth == width && _halfHeight == height)
        {
            return true;
        }

        ReleaseSsgiHalfRes(historyTracker);

        var histDesc = new D3D11_TEXTURE2D_DESC
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
        };

        ID3D11Texture2D* hTex = null;
        ID3D11ShaderResourceView* hSrv = null;
        if (!_ssgiRaw.Ensure(_device, width, height) ||
            !_ssgiBlur.Ensure(_device, width, height) ||
            _device->CreateTexture2D(&histDesc, null, &hTex).FAILED || hTex == null ||
            _device->CreateShaderResourceView((ID3D11Resource*)hTex, null, &hSrv).FAILED || hSrv == null)
        {
            if (hSrv != null) hSrv->Release();
            if (hTex != null) hTex->Release();
            ReleaseSsgiHalfRes(historyTracker);
            return false;
        }

        _ssgiHistoryTex = hTex;
        _ssgiHistorySrv = hSrv;
        historyTracker.InvalidateHistory();
        _halfWidth = width;
        _halfHeight = height;
        return true;
    }

    public void ReleaseSsgiHalfRes(TemporalHistoryTracker? historyTracker = null)
    {
        if (_ssgiHistorySrv != null) { _ssgiHistorySrv->Release(); _ssgiHistorySrv = null; }
        if (_ssgiHistoryTex != null) { _ssgiHistoryTex->Release(); _ssgiHistoryTex = null; }
        historyTracker?.InvalidateHistory();
        _ssgiRaw.Release();
        _ssgiBlur.Release();
        _halfWidth = 0;
        _halfHeight = 0;
    }

    public bool LoadCubeLutFromFile(bool pipelineReady, string path, out string statusMessage)
    {
        if (!pipelineReady || _device == null)
        {
            statusMessage = "DX11 设备尚未就绪";
            return false;
        }

        if (!CubeLutLoader.TryLoad(path, out var parsed, out var err))
        {
            statusMessage = err;
            return false;
        }

        return UploadParsedLut(parsed, out statusMessage);
    }

    public bool LoadBuiltInLut(int index, out string statusMessage)
    {
        if (_device == null)
        {
            statusMessage = "DX11 设备尚未就绪";
            return false;
        }

        var parsed = CubeLutLoader.CreateBuiltInLut(index);
        return UploadParsedLut(parsed, out statusMessage);
    }

    public void ClearCubeLut()
    {
        lock (_lutLock)
        {
            if (_lutSrv != null) { _lutSrv->Release(); _lutSrv = null; }
            if (_lutTex != null) { _lutTex->Release(); _lutTex = null; }
            LoadedLutName = "未加载";
        }
    }

    public bool BindLutIfEnabled(ID3D11DeviceContext* context, uint srvSlot, bool enabled)
    {
        if (!enabled)
            return false;

        lock (_lutLock)
        {
            if (_lutSrv == null)
                return false;
            var srv = _lutSrv;
            context->PSSetShaderResources(srvSlot, 1, &srv);
            return true;
        }
    }

    private bool UploadParsedLut(ParsedCubeLut parsed, out string statusMessage)
    {
        var desc = new D3D11_TEXTURE3D_DESC
        {
            Width = (uint)parsed.Size,
            Height = (uint)parsed.Size,
            Depth = (uint)parsed.Size,
            MipLevels = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT,
            Usage = D3D11_USAGE.D3D11_USAGE_IMMUTABLE,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
        };

        fixed (float* pData = parsed.RgbaData)
        {
            var init = new D3D11_SUBRESOURCE_DATA
            {
                pSysMem = pData,
                SysMemPitch = (uint)(parsed.Size * 16),
                SysMemSlicePitch = (uint)(parsed.Size * parsed.Size * 16),
            };

            ID3D11Texture3D* newTex = null;
            var hr = _device->CreateTexture3D(&desc, &init, &newTex);
            if (hr.FAILED || newTex == null)
            {
                statusMessage = $"创建 3D LUT 纹理失败: 0x{hr.Value:X8}";
                return false;
            }

            ID3D11ShaderResourceView* newSrv = null;
            hr = _device->CreateShaderResourceView((ID3D11Resource*)newTex, null, &newSrv);
            if (hr.FAILED || newSrv == null)
            {
                newTex->Release();
                statusMessage = $"创建 3D LUT SRV 失败: 0x{hr.Value:X8}";
                return false;
            }

            lock (_lutLock)
            {
                if (_lutSrv != null) _lutSrv->Release();
                if (_lutTex != null) _lutTex->Release();
                _lutTex = newTex;
                _lutSrv = newSrv;
                LoadedLutName = $"{parsed.Title} ({parsed.Size}³)";
            }
        }

        statusMessage = $"已加载 LUT：{LoadedLutName}";
        return true;
    }

    public static ID3D11Buffer* CreateDynamicConstantBuffer(ID3D11Device* device, uint byteWidth)
    {
        var desc = new D3D11_BUFFER_DESC
        {
            ByteWidth = (byteWidth + 15u) & ~15u,
            Usage = D3D11_USAGE.D3D11_USAGE_DYNAMIC,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER,
            CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_WRITE,
        };
        ID3D11Buffer* cb = null;
        return device->CreateBuffer(&desc, null, &cb).SUCCEEDED ? cb : null;
    }

    public static bool WriteConstantBuffer<T>(ID3D11DeviceContext* context, ID3D11Buffer* cb, T value) where T : unmanaged
    {
        if (cb == null)
            return false;

        D3D11_MAPPED_SUBRESOURCE mapped;
        if (context->Map((ID3D11Resource*)cb, 0, D3D11_MAP.D3D11_MAP_WRITE_DISCARD, 0, &mapped).SUCCEEDED && mapped.pData != null)
        {
            Unsafe.WriteUnaligned(mapped.pData, value);
            context->Unmap((ID3D11Resource*)cb, 0);
            return true;
        }
        return false;
    }

    public static ID3D11ComputeShader* TryLoadComputeShader(ID3D11Device* device, string path, IPluginLog log) =>
        File.Exists(path) ? CreateComputeShader(device, path, log) : null;

    public static ID3D11ComputeShader* CreateComputeShader(ID3D11Device* device, string path, IPluginLog log)
    {
        var bytes = File.ReadAllBytes(path);
        fixed (byte* pBytes = bytes)
        {
            ID3D11ComputeShader* cs = null;
            var hr = device->CreateComputeShader(pBytes, (nuint)bytes.Length, null, &cs);
            if (hr.FAILED || cs == null)
            {
                log.Error($"[SMSM] CreateComputeShader failed for {path}: 0x{hr.Value:X8}");
                return null;
            }
            return cs;
        }
    }

    public static bool IsDepthFormat(DXGI_FORMAT fmt) => fmt is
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

    public static bool TryGetSrvDimensions(ID3D11ShaderResourceView* srv, out uint width, out uint height)
        => TryGetSrvInfo(srv, out width, out height, out _);

    public static bool TryGetSrvInfo(ID3D11ShaderResourceView* srv, out uint width, out uint height, out DXGI_FORMAT format)
        => TryGetSrvInfo(srv, out width, out height, out format, out _);

    public static bool TryGetSrvInfo(ID3D11ShaderResourceView* srv, out uint width, out uint height, out DXGI_FORMAT format, out nint resourcePtr)
    {
        width = 0;
        height = 0;
        format = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;
        resourcePtr = 0;
        if (srv == null)
            return false;
        D3D11_SHADER_RESOURCE_VIEW_DESC srvDesc;
        srv->GetDesc(&srvDesc);
        format = srvDesc.Format;

        ID3D11Resource* res = null;
        srv->GetResource(&res);
        if (res == null)
            return false;
        resourcePtr = (nint)res;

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

    public static bool TryGetRtvInfo(ID3D11RenderTargetView* rtv, out uint width, out uint height, out DXGI_FORMAT format, out nint resourcePtr, out uint sampleCount)
    {
        width = 0;
        height = 0;
        format = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;
        resourcePtr = 0;
        sampleCount = 1;
        if (rtv == null)
            return false;
        D3D11_RENDER_TARGET_VIEW_DESC rtvDesc;
        rtv->GetDesc(&rtvDesc);
        format = rtvDesc.Format;

        ID3D11Resource* res = null;
        rtv->GetResource(&res);
        if (res == null)
            return false;
        resourcePtr = (nint)res;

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
                sampleCount = desc.SampleDesc.Count;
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

    public void Dispose()
    {
        ReleaseSsgiHalfRes();
        ReleaseSsrTemporal();
        ReleaseRoofTemporal();
        ReleaseWorldRoof();
        ReleaseFroxelVolume();
        _dof.Release();
        _dofSmooth.Release();
        ReleaseEaves();
        ReleasePuddleField();
        ReleaseWeatherRain();
        _studio.Release();
        _bloom.Release();
        _ssr.Release();
        ClearCubeLut();

        if (_fallbackSrv != null) { _fallbackSrv->Release(); _fallbackSrv = null; }
        if (_fallbackTex != null) { _fallbackTex->Release(); _fallbackTex = null; }
        if (_linearClampSampler != null) { _linearClampSampler->Release(); _linearClampSampler = null; }
        _device = null;
    }
}
