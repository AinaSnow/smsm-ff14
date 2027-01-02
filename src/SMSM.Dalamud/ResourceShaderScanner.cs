using System.Text;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.System.Resource;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;

namespace SMSM.Dalamud;

public readonly record struct MotionShaderProbeEntry(
    string Path,
    string HashHex,
    string BindingsSummary,
    bool HasVelocitySignal);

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
    public IReadOnlyList<MotionShaderProbeEntry> MotionProbeHits => _motionProbeHits;
    private readonly List<MotionShaderProbeEntry> _motionProbeHits = new();

    public string FormatMotionProbeReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"SMSM r15 Motion Vector / PostEffect Shader Probe (hits={_motionProbeHits.Count})");
        foreach (var hit in _motionProbeHits)
            sb.AppendLine($"  {(hit.HasVelocitySignal ? "[VEL] " : "")}{hit.Path} ({hit.HashHex}) :: {hit.BindingsSummary}");
        return sb.ToString().TrimEnd();
    }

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
        hook.SetRainPair(0, 0);
        var visited = 0;
        var shcdCount = 0;
        var shpkCount = 0;
        var accounting = new DxbcInspector.ShaderScanAccounting();
        LastFallbackNote = string.Empty;
        _motionProbeHits.Clear();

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

        // Read-only diagnostics: the renderer keeps its own fixed table of shader-package handles.
        // Walk it too so packages whose handle is not reachable through the Shader category container
        // still get a name; handles already visited above are skipped.
        var extraNames = 0;
        try
        {
            var renderMgr = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Manager.Instance();
            if (renderMgr != null)
            {
                var smHandles = renderMgr->ShaderManager.ShaderPackageResourceHandles;
                for (var i = 0; i < smHandles.Length; i++)
                {
                    var h = smHandles[i].Value;
                    if (h == null) continue;
                    var fileName = h->FileName.ToString();
                    if (string.IsNullOrWhiteSpace(fileName)) continue;
                    if (!fileName.EndsWith(".shpk", StringComparison.OrdinalIgnoreCase)) continue;
                    extraNames += NameShpkShaders((ShaderPackageResourceHandle*)h, fileName, hook);
                }
            }
        }
        catch (Exception ex)
        {
            _log.Warning($"[SMSM] ShaderManager handle walk failed: {ex.Message}");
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
            $"lightingCandidates={accounting.LightingCaptureTriggers}, shaderNames={hook.RoofDiagnostics.ShaderNameCount} (shaderManagerExtra={extraNames})");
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
        var file = _dataManager.GetFile(fileName);
        var fileData = file != null ? file.Data.AsSpan() : ReadOnlySpan<byte>.Empty;

        // r15 read-only Motion Vector / TAA / FSR / DLSS / PostEffect shader discovery (works for both PS and CS .shcd).
        ProbeMotionCandidate(fileName, fileData);

        if (handle->Shader == null)
            return;

        var ps = (PixelShader*)handle->Shader;
        if (ps->DirectXObject == null)
            return;
        // Read-only diagnostics: remember which source file this shader pointer belongs to.
        // VertexShader stores DirectXObject at a different offset (0x70 vs 0x60), so pick the
        // wrapper layout from the DXBC stage tag instead of assuming a pixel/compute shader.
        if (DxbcInspector.TryExtractFirstDxbc(fileData, out _, out var shcdStage) && shcdStage == "VS")
        {
            var shcdVs = (VertexShader*)handle->Shader;
            if (shcdVs->DirectXObject != null)
                hook.NoteShaderName((nint)shcdVs->DirectXObject, fileName);
        }
        else
        {
            hook.NoteShaderName((nint)ps->DirectXObject, fileName);
        }

        // r15: register native velocity-bearing PixelShaders passively so we can snapshot sVelocity.T & sDepthPrev.T before ToneMapping.
        if (fileName.Equals("shader/sm5/posteffect/GlareSource.shcd", StringComparison.OrdinalIgnoreCase))
            hook.RegisterVelocityShaderPointer((nint)ps->DirectXObject, velSlot: 3, prevDepthSlot: 2, source: "GlareSource");
        else if (fileName.Equals("shader/sm5/posteffect/DepthOfFieldDownScale_Update.shcd", StringComparison.OrdinalIgnoreCase))
            hook.RegisterVelocityShaderPointer((nint)ps->DirectXObject, velSlot: 2, prevDepthSlot: 3, source: "DoFDownScale");
        else if (fileName.Equals("shader/sm5/posteffect/CameraMotionBlur.shcd", StringComparison.OrdinalIgnoreCase))
            hook.RegisterVelocityShaderPointer((nint)ps->DirectXObject, velSlot: 1, prevDepthSlot: -1, source: "CameraMotionBlur");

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

    // Read-only diagnostics: register a pointer -> "path[stage+index]" name for every live shader in an shpk package.
    private static int NameShpkShaders(ShaderPackageResourceHandle* handle, string fileName, Dx11ShaderHook hook)
    {
        var pkg = handle->ShaderPackage;
        if (pkg == null)
            return 0;
        var named = 0;
        var psCount = (int)pkg->PixelShaders.Vector.LongCount;
        for (var i = 0; i < psCount; i++)
        {
            var nps = pkg->PixelShaders.Vector[i].Value;
            if (nps != null && nps->DirectXObject != null)
            {
                hook.NoteShaderName((nint)nps->DirectXObject, $"{fileName}[ps{i}]");
                named++;
            }
        }
        var allVsCount = (int)pkg->VertexShaders.Vector.LongCount;
        for (var v = 0; v < allVsCount; v++)
        {
            var nvs = pkg->VertexShaders.Vector[v].Value;
            if (nvs != null && nvs->DirectXObject != null)
            {
                hook.NoteShaderName((nint)nvs->DirectXObject, $"{fileName}[vs{v}]");
                named++;
            }
        }
        return named;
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

        // Read-only diagnostics: remember which shpk + stage index each live PS/VS pointer belongs to.
        NameShpkShaders(handle, fileName, hook);

        // r16: passively observe FF14's native 3D top-down Roof Map (g_RoofSampler.T + g_RoofMatrix) from weather.shpk!
        if (fileName.Equals("shader/sm5/shpk/weather.shpk", StringComparison.OrdinalIgnoreCase))
        {
            var roofPsCount = 0;
            for (var i = 0; i < psCount; i++)
            {
                var wps = pkg->PixelShaders.Vector[i].Value;
                if (wps == null || wps->DirectXObject == null)
                    continue;
                (uint srvSlot, uint matSlot) = i switch
                {
                    0 or 2 or 4 or 8 => (0u, 1u),
                    1 or 3 or 5 or 9 => (1u, 2u),
                    6 or 10 => (1u, 1u),
                    7 or 11 => (2u, 2u),
                    _ => (0u, 1u),
                };
                if (hook.RegisterWeatherRoofPixelShader((nint)wps->DirectXObject, srvSlot, matSlot, i))
                    roofPsCount++;
            }

            var vsCount = (int)pkg->VertexShaders.Vector.LongCount;
            var roofVsCount = 0;
            for (var v = 0; v < vsCount; v++)
            {
                var wvs = pkg->VertexShaders.Vector[v].Value;
                if (wvs == null || wvs->DirectXObject == null)
                    continue;
                var vsRoofSlot = v switch
                {
                    0 => 2u,
                    1 or 2 or 4 or 5 => 3u,
                    _ => 4u,
                };
                if (hook.RegisterWeatherRoofVertexShader((nint)wvs->DirectXObject, vsRoofSlot, v))
                    roofVsCount++;
            }
            // R1 is opt-in and restricted to the package audited in the Yanxia trace.
            if (psCount == 12 && vsCount == 8 &&
                pkg->PixelShaders.Vector[0].Value != null && pkg->VertexShaders.Vector[0].Value != null)
            {
                try
                {
                    var data = _dataManager.GetFile(fileName)?.Data;
                    if (data != null && Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)) == RainTrial.PackageSha)
                    {
                        var ps1Ptr = pkg->PixelShaders.Vector[1].Value != null
                            ? (nint)pkg->PixelShaders.Vector[1].Value->DirectXObject
                            : 0;
                        hook.SetRainPair((nint)pkg->PixelShaders.Vector[0].Value->DirectXObject,
                            (nint)pkg->VertexShaders.Vector[0].Value->DirectXObject,
                            ps1Ptr);
                    }
                }
                catch (Exception ex)
                {
                    hook.SetRainPair(0, 0);
                    _log.Warning(ex, "[SMSM] R1 package verification failed, retaining native rain.");
                }
            }
            if (roofPsCount > 0 || roofVsCount > 0)
                _log.Information($"[SMSM] Registered r16 native 3D Roof Map observer (weather.shpk: ps={roofPsCount}, vs={roofVsCount})");
            // Fall through so DxbcInspector.ExtractPixelShaders also matches PS0/PS1 takeover replacement slots.
        }

        // Record unique deferred-lighting pixel shader candidate pointers (inventory only; counted separately from replacement matches).
        // Also observe all directionallighting.shpk variants passively for priority G-Buffer / PreWaterDepth capture.
        var isDirLightPkg = fileName.Equals("shader/sm5/shpk/directionallighting.shpk", StringComparison.OrdinalIgnoreCase);
        if (isDirLightPkg ||
            fileName.Contains("lighting", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("pointlight", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("spotlight", StringComparison.OrdinalIgnoreCase))
        {
            for (var i = 0; i < psCount; i++)
            {
                var lps = pkg->PixelShaders.Vector[i].Value;
                if (lps != null && lps->DirectXObject != null)
                {
                    var ptr = (nint)lps->DirectXObject;
                    accounting.RecordLightingCaptureTrigger(hook.RegisterGBufferTriggerPointer(ptr));
                    if (isDirLightPkg)
                        hook.RegisterDirectionalLightingObserver(ptr);
                }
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

    private void ProbeMotionCandidate(string fileName, ReadOnlySpan<byte> fileData)
    {
        var pathMatch =
            fileName.Contains("motion", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("veloc", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("taa", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("tsaa", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("fsr", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("dlss", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("temporal", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("anti", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("jitter", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("reproj", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("posteffect/", StringComparison.OrdinalIgnoreCase);

        if (fileData.IsEmpty || !DxbcInspector.TryExtractFirstDxbc(fileData, out var dxbc, out var stageTag))
        {
            if (pathMatch && !fileName.Contains("posteffect/", StringComparison.OrdinalIgnoreCase))
                _motionProbeHits.Add(new MotionShaderProbeEntry(fileName, "-", "(no DXBC)", false));
            return;
        }

        var bindings = DxbcInspector.ExtractNamedBindings(dxbc);
        var joined = $"[{stageTag}] " + string.Join(", ", bindings);
        var velSignal =
            fileName.Contains("motion", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("veloc", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("taa", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("tsaa", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("fsr", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("dlss", StringComparison.OrdinalIgnoreCase) ||
            joined.Contains("veloc", StringComparison.OrdinalIgnoreCase) ||
            joined.Contains("motion", StringComparison.OrdinalIgnoreCase) ||
            joined.Contains("prev", StringComparison.OrdinalIgnoreCase) ||
            joined.Contains("hist", StringComparison.OrdinalIgnoreCase) ||
            joined.Contains("jitter", StringComparison.OrdinalIgnoreCase);

        if (velSignal || pathMatch)
        {
            var hash = DxbcInspector.ComputeMigotoHash(dxbc);
            _motionProbeHits.Add(new MotionShaderProbeEntry(fileName, $"{hash:x16}", joined, velSignal));
        }
    }
}
