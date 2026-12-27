using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.System.Resource;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;

namespace SMSM.Dalamud;

public readonly record struct ScanSummary(int ResourcesVisited, int ShcdVisited, int ShpkVisited, int MatchedShaders);

/// <summary>
/// Scans FF14's live ResourceGraph (ResourceCategory.Shader) so that shaders created BEFORE
/// Dalamud loaded our plugin are discovered and registered immediately via their live DirectXObject pointers.
/// </summary>
public sealed unsafe class ResourceShaderScanner
{
    private readonly IDataManager _dataManager;
    private readonly IPluginLog _log;
    private readonly HashSet<ulong> _targetHashes;

    public ScanSummary LastSummary { get; private set; }

    public ResourceShaderScanner(IDataManager dataManager, IPluginLog log)
    {
        _dataManager = dataManager;
        _log = log;
        _targetHashes = DxbcInspector.R11Shaders.Select(s => s.TargetHash).ToHashSet();
    }

    public ScanSummary ScanLoadedShaders(Dx11ShaderHook hook, bool allowPathFallback = false)
    {
        var visited = 0;
        var shcdCount = 0;
        var shpkCount = 0;
        var matched = 0;

        try
        {
            var rm = ResourceManager.Instance();
            if (rm == null || rm->ResourceGraph == null)
            {
                _log.Warning("[SMSM] ResourceManager or ResourceGraph is null; skipping initial scan.");
                LastSummary = default;
                return LastSummary;
            }

            ref var container = ref rm->ResourceGraph->GetContainer(ResourceCategory.Shader);
            for (var mapIdx = 0; mapIdx < 20; mapIdx++)
            {
                var outerMap = container[mapIdx];
                if (outerMap == null || outerMap->Count == 0)
                    continue;

                foreach (var outerPair in *outerMap)
                {
                    var innerMap = outerPair.Item2.Value;
                    if (innerMap == null || innerMap->Count == 0)
                        continue;

                    foreach (var innerPair in *innerMap)
                    {
                        var handle = innerPair.Item2.Value;
                        if (handle == null)
                            continue;

                        visited++;
                        var fileName = handle->FileName.ToString();
                        if (string.IsNullOrWhiteSpace(fileName))
                            continue;

                        if (fileName.EndsWith(".shcd", StringComparison.OrdinalIgnoreCase))
                        {
                            shcdCount++;
                            matched += TryMatchShcd((ShaderCodeResourceHandle*)handle, fileName, hook, allowPathFallback);
                        }
                        else if (fileName.EndsWith(".shpk", StringComparison.OrdinalIgnoreCase))
                        {
                            shpkCount++;
                            matched += TryMatchShpk((ShaderPackageResourceHandle*)handle, fileName, hook);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[SMSM] Error while scanning ResourceGraph for loaded shaders");
        }

        LastSummary = new ScanSummary(visited, shcdCount, shpkCount, matched);
        _log.Information($"[SMSM] ResourceGraph scan complete: visited={visited} (shcd={shcdCount}, shpk={shpkCount}), matched={matched}");
        return LastSummary;
    }

    private static readonly Dictionary<string, ulong> ShcdPathFallbackMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["shader/sm5/posteffect/ToneMapping.shcd"] = 0x72a656dfd52149adUL,
        ["shader/sm5/posteffect/Vignetting.shcd"] = 0x782e995758bf001dUL,
        ["shader/sm5/posteffect/RadialBlur.shcd"] = 0x91f970e6bbe57d99UL,
        ["shader/sm5/posteffect/DepthOfFieldDiscBlur_Update.shcd"] = 0x00f2b6068017c6c6UL,
    };

    private int TryMatchShcd(ShaderCodeResourceHandle* handle, string fileName, Dx11ShaderHook hook, bool allowPathFallback)
    {
        if (handle->Shader == null)
            return 0;

        var ps = (PixelShader*)handle->Shader;
        if (ps->DirectXObject == null)
            return 0;

        var file = _dataManager.GetFile(fileName);
        if (file != null && file.Data.Length >= 32)
        {
            var entries = DxbcInspector.ExtractPixelShaders(file.Data);
            if (entries.Count > 0 && _targetHashes.Contains(entries[0].Hash))
            {
                return hook.TryRegisterOriginalShader(entries[0].Hash, (nint)ps->DirectXObject, $"ResourceGraph:{fileName}") ? 1 : 0;
            }
        }

        // Optional patch-resilience fallback: if FF14 updated the shader bytecode hash, match by exact ResourceGraph path.
        if (allowPathFallback && ShcdPathFallbackMap.TryGetValue(fileName, out var fallbackHash))
        {
            _log.Warning($"[SMSM] Hash mismatch on {fileName}; registering via Path-Signature Fallback.");
            return hook.TryRegisterOriginalShader(fallbackHash, (nint)ps->DirectXObject, $"PathFallback:{fileName}") ? 1 : 0;
        }

        return 0;
    }

    private int TryMatchShpk(ShaderPackageResourceHandle* handle, string fileName, Dx11ShaderHook hook)
    {
        var pkg = handle->ShaderPackage;
        if (pkg == null)
            return 0;

        var psCount = (int)pkg->PixelShaders.Vector.LongCount;
        if (psCount <= 0)
            return 0;

        // Register deferred lighting packages (including indoor point/spot/ambient lights) as capture-only G-Buffer triggers.
        if (fileName.Contains("lighting", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("pointlight", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("spotlight", StringComparison.OrdinalIgnoreCase))
        {
            for (var i = 0; i < psCount; i++)
            {
                var lps = pkg->PixelShaders.Vector[i].Value;
                if (lps != null && lps->DirectXObject != null)
                    hook.RegisterGBufferTriggerPointer((nint)lps->DirectXObject);
            }
        }

        var file = _dataManager.GetFile(fileName);
        if (file == null || file.Data.Length < 32)
            return 0;

        var entries = DxbcInspector.ExtractPixelShaders(file.Data);
        if (entries.Count == 0)
            return 0;

        var matched = 0;
        foreach (var entry in entries)
        {
            if (!_targetHashes.Contains(entry.Hash))
                continue;

            if (entry.PixelShaderIndex < 0 || entry.PixelShaderIndex >= psCount)
                continue;

            var ps = pkg->PixelShaders.Vector[entry.PixelShaderIndex].Value;
            if (ps == null || ps->DirectXObject == null)
                continue;

            if (hook.TryRegisterOriginalShader(entry.Hash, (nint)ps->DirectXObject, $"ResourceGraph:{fileName}[{entry.PixelShaderIndex}]"))
                matched++;
        }

        return matched;
    }
}
