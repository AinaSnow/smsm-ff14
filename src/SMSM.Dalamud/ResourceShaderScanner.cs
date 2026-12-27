using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.System.Resource;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;

namespace SMSM.Dalamud;

/// <summary>
/// Summary of a ResourceGraph shader scan (S03).
/// Note: LightingCaptureTriggers counts unique deferred-lighting pixel shader candidate pointers recorded
/// during scanning (inventory only; runtime G-Buffer capture uses replaced "shadows" shaders and universal Draw fallback).
/// </summary>
public readonly record struct ScanSummary(
    int ResourcesVisited,
    int ShcdVisited,
    int ShpkVisited,
    int MatchedShaders,
    int FallbackVerified = 0,
    int FallbackRejected = 0,
    int ExactMatched = 0,
    int FallbackRegistered = 0,
    int LightingCaptureTriggers = 0);

/// <summary>
/// Scans FF14's live ResourceGraph (ResourceCategory.Shader) so that shaders created BEFORE
/// Dalamud loaded our plugin are discovered and registered immediately via their live DirectXObject pointers.
/// </summary>
public sealed unsafe class ResourceShaderScanner
{
    private readonly IDataManager _dataManager;
    private readonly IPluginLog _log;
    private readonly HashSet<ulong> _targetHashes;
    private readonly Dictionary<ulong, DxbcLayoutSignature> _expectedLayouts = new();

    public ScanSummary LastSummary { get; private set; }
    public string LastFallbackNote { get; private set; } = string.Empty;

    public ResourceShaderScanner(IDataManager dataManager, IPluginLog log, string? shaderDirectory = null)
    {
        _dataManager = dataManager;
        _log = log;
        _targetHashes = DxbcInspector.R11Shaders.Select(s => s.TargetHash).ToHashSet();

        if (!string.IsNullOrWhiteSpace(shaderDirectory))
            LoadExpectedReplacementLayouts(shaderDirectory);
    }

    private void LoadExpectedReplacementLayouts(string shaderDirectory)
    {
        foreach (var spec in DxbcInspector.R11Shaders)
        {
            var path = Path.Combine(shaderDirectory, spec.ReplacementFileName);
            if (!File.Exists(path))
                continue;
            try
            {
                var bytes = File.ReadAllBytes(path);
                if (DxbcInspector.TryInspectLayout(bytes, out var layout))
                    _expectedLayouts[spec.TargetHash] = layout;
            }
            catch (Exception ex)
            {
                _log.Warning($"[SMSM] Failed to inspect replacement layout for {spec.ReplacementFileName}: {ex.Message}");
            }
        }
    }

    public ScanSummary ScanLoadedShaders(Dx11ShaderHook hook, bool allowPathFallback = false)
    {
        var visited = 0;
        var shcdCount = 0;
        var shpkCount = 0;
        var accounting = new DxbcInspector.ShaderScanAccounting();
        LastFallbackNote = string.Empty;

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
                            TryMatchShcd((ShaderCodeResourceHandle*)handle, fileName, hook, allowPathFallback, accounting);
                        }
                        else if (fileName.EndsWith(".shpk", StringComparison.OrdinalIgnoreCase))
                        {
                            shpkCount++;
                            TryMatchShpk((ShaderPackageResourceHandle*)handle, fileName, hook, accounting);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[SMSM] Error while scanning ResourceGraph for loaded shaders");
        }

        LastFallbackNote = accounting.LastFallbackNote;
        LastSummary = new ScanSummary(
            ResourcesVisited: visited,
            ShcdVisited: shcdCount,
            ShpkVisited: shpkCount,
            MatchedShaders: accounting.MatchedShaders,
            FallbackVerified: accounting.FallbackVerified,
            FallbackRejected: accounting.FallbackRejected,
            ExactMatched: accounting.ExactMatched,
            FallbackRegistered: accounting.FallbackRegistered,
            LightingCaptureTriggers: accounting.LightingCaptureTriggers);
        _log.Information(
            $"[SMSM] ResourceGraph scan complete: visited={visited} (shcd={shcdCount}, shpk={shpkCount}), " +
            $"matched={accounting.MatchedShaders} (exact={accounting.ExactMatched}, fallbackVerified={accounting.FallbackVerified}, " +
            $"fallbackRegistered={accounting.FallbackRegistered}, fallbackRejected={accounting.FallbackRejected}, duplicateSkipped={accounting.DuplicateSkipped}), " +
            $"lightingCandidates={accounting.LightingCaptureTriggers}");
        return LastSummary;
    }

    public static readonly IReadOnlyDictionary<string, ulong> ShcdPathFallbackMap = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase)
    {
        ["shader/sm5/posteffect/ToneMapping.shcd"] = 0x72a656dfd52149adUL,
        ["shader/sm5/posteffect/Vignetting.shcd"] = 0x782e995758bf001dUL,
        ["shader/sm5/posteffect/RadialBlur.shcd"] = 0x91f970e6bbe57d99UL,
        ["shader/sm5/posteffect/DepthOfFieldDiscBlur_Update.shcd"] = 0x00f2b6068017c6c6UL,
    };

    private void TryMatchShcd(
        ShaderCodeResourceHandle* handle,
        string fileName,
        Dx11ShaderHook hook,
        bool allowPathFallback,
        DxbcInspector.ShaderScanAccounting accounting)
    {
        if (handle->Shader == null)
            return;

        var ps = (PixelShader*)handle->Shader;
        if (ps->DirectXObject == null)
            return;

        var file = _dataManager.GetFile(fileName);
        var fileData = file != null ? file.Data.AsSpan() : ReadOnlySpan<byte>.Empty;

        // S03 Strict Patch-Resilience Fallback: NEVER blind-replace by path alone.
        // Require verified DXBC RDEF/ISGN/OSGN layout + output semantic compatibility against our replacement shader.
        var decision = DxbcInspector.EvaluateShcdCandidate(
            fileData,
            fileName,
            allowPathFallback,
            _targetHashes,
            ShcdPathFallbackMap,
            _expectedLayouts);

        var ptr = (nint)ps->DirectXObject;
        var registered = accounting.RecordShcdOutcome(
            in decision,
            ptr,
            (hash, source) => hook.TryRegisterOriginalShader(hash, ptr, source),
            fileName);

        if (decision.Kind == DxbcInspector.ShcdMatchKind.RejectedFallback)
        {
            _log.Warning($"[SMSM] Path fallback REJECTED for {fileName}: {decision.Reason}");
        }
        else if (decision.Kind == DxbcInspector.ShcdMatchKind.VerifiedFallback)
        {
            if (registered)
                _log.Warning($"[SMSM] Hash mismatch on {fileName}; DXBC layout verified ({decision.Reason}), registered via VerifiedPathFallback.");
            else
                _log.Warning($"[SMSM] Hash mismatch on {fileName}; DXBC layout verified ({decision.Reason}), but registration was skipped/rejected ({accounting.LastFallbackNote}).");
        }
    }

    private void TryMatchShpk(
        ShaderPackageResourceHandle* handle,
        string fileName,
        Dx11ShaderHook hook,
        DxbcInspector.ShaderScanAccounting accounting)
    {
        var pkg = handle->ShaderPackage;
        if (pkg == null)
            return;

        var psCount = (int)pkg->PixelShaders.Vector.LongCount;
        if (psCount <= 0)
            return;

        // Record unique deferred-lighting pixel shader candidate pointers (inventory only; counted separately from replacement matches).
        // Runtime G-Buffer capture is triggered by replaced "shadows" shaders and the universal OnBeforeDraw fallback.
        if (fileName.Contains("lighting", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("pointlight", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("spotlight", StringComparison.OrdinalIgnoreCase))
        {
            for (var i = 0; i < psCount; i++)
            {
                var lps = pkg->PixelShaders.Vector[i].Value;
                if (lps != null && lps->DirectXObject != null)
                    accounting.RecordLightingCaptureTrigger(hook.RegisterGBufferTriggerPointer((nint)lps->DirectXObject));
            }
        }

        var file = _dataManager.GetFile(fileName);
        if (file == null || file.Data.Length < 32)
            return;

        var entries = DxbcInspector.ExtractPixelShaders(file.Data);
        if (entries.Count == 0)
            return;

        foreach (var entry in entries)
        {
            if (!_targetHashes.Contains(entry.Hash))
                continue;

            if (entry.PixelShaderIndex < 0 || entry.PixelShaderIndex >= psCount)
                continue;

            var ps = pkg->PixelShaders.Vector[entry.PixelShaderIndex].Value;
            if (ps == null || ps->DirectXObject == null)
                continue;

            var ptr = (nint)ps->DirectXObject;
            accounting.RecordExactShpkMatch(
                entry.Hash,
                ptr,
                $"ResourceGraph:{fileName}[{entry.PixelShaderIndex}]",
                (hash, source) => hook.TryRegisterOriginalShader(hash, ptr, source));
        }
    }
}
