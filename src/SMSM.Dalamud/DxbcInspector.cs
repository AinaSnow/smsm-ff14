using System.Buffers.Binary;
using System.Text;

namespace SMSM.Dalamud;

public sealed record ShaderSpec(
    ulong TargetHash,
    string HashHex,
    string ReplacementFileName,
    string DisplayName,
    string EffectGroup);

public readonly record struct DxbcPixelShaderEntry(int PixelShaderIndex, ulong Hash, int Offset, int Length);

public readonly record struct DxbcResourceBinding(int Type, uint BindPoint, uint BindCount, uint ByteSize);

public readonly record struct DxbcSignatureElement(string SemanticName, uint SemanticIndex, uint Register, byte Mask);

public sealed record DxbcLayoutSignature(
    bool HasReflection,
    IReadOnlyList<DxbcResourceBinding> ConstantBuffers,
    IReadOnlyList<DxbcResourceBinding> Textures,
    IReadOnlyList<DxbcResourceBinding> Samplers,
    IReadOnlyList<DxbcSignatureElement> Inputs,
    IReadOnlyList<DxbcSignatureElement> Outputs);

public static class DxbcInspector
{
    public const ulong Fnv1Prime64 = 0x100000001b3UL;

    // Game-owned slot cutoffs (SMSM custom slots live at b12+, t120+, s15).
    public const uint GameMaxCbSlot = 12;
    public const uint GameMaxSrvSlot = 120;
    public const uint GameMaxSamplerSlot = 15;

    public static readonly IReadOnlyList<ShaderSpec> R11Shaders =
    [
        new(0x72a656dfd52149adUL, "72a656dfd52149ad", "72a656dfd52149ad-ps_replace.bin", "色调映射 + 抖动 + 锐化", "tone"),
        new(0x782e995758bf001dUL, "782e995758bf001d", "782e995758bf001d-ps_replace.bin", "暗角去色带抖动", "dithering"),
        new(0x91f970e6bbe57d99UL, "91f970e6bbe57d99", "91f970e6bbe57d99-ps_replace.bin", "太阳光束 / 径向模糊", "radial"),
        new(0x00f2b6068017c6c6UL, "00f2b6068017c6c6", "00f2b6068017c6c6-ps_replace.bin", "GPose 景深散景", "dof"),
        new(0x8b384acd7a03c836UL, "8b384acd7a03c836", "8b384acd7a03c836-ps.bin", "太阳法线细节阴影 (标准)", "shadows"),
        new(0xe9f57e0834b642f5UL, "e9f57e0834b642f5", "e9f57e0834b642f5-ps.bin", "太阳法线细节阴影 (高光)", "shadows"),
        new(0x572601c84b1b517fUL, "572601c84b1b517f", "572601c84b1b517f-ps_replace.bin", "原生雨丝接管 (标准 PS0)", "weather_rain"),
        new(0xb1b9156e8b1607b6UL, "b1b9156e8b1607b6", "b1b9156e8b1607b6-ps_replace.bin", "原生雨丝接管 (景深 PS1)", "weather_rain"),
    ];

    /// <summary>
    /// Computes the traditional 3DMigoto unseeded 64-bit FNV-1 hash (multiply then XOR, seed = 0).
    /// </summary>
    public static ulong ComputeMigotoHash(ReadOnlySpan<byte> data)
    {
        ulong hash = 0;
        for (var i = 0; i < data.Length; i++)
            hash = unchecked(hash * Fnv1Prime64) ^ data[i];
        return hash;
    }

    public static unsafe ulong ComputeMigotoHash(void* ptr, nuint length)
    {
        if (ptr == null || length == 0 || length > int.MaxValue)
            return 0;
        return ComputeMigotoHash(new ReadOnlySpan<byte>(ptr, (int)length));
    }

    /// <summary>
    /// Scans an FF14 ShCd or ShPk binary blob and extracts all DXBC pixel shader entries in exact order.
    /// In ShPk files, pixel shader order matches <c>ShaderPackage.PixelShaders[index]</c>.
    /// </summary>
    public static List<DxbcPixelShaderEntry> ExtractPixelShaders(ReadOnlySpan<byte> fileData)
    {
        var result = new List<DxbcPixelShaderEntry>();
        var psIndex = 0;

        for (var offset = 0; offset <= fileData.Length - 32; offset++)
        {
            if (fileData[offset] != (byte)'D' ||
                fileData[offset + 1] != (byte)'X' ||
                fileData[offset + 2] != (byte)'B' ||
                fileData[offset + 3] != (byte)'C')
            {
                continue;
            }

            var length = BinaryPrimitives.ReadUInt32LittleEndian(fileData.Slice(offset + 24, 4));
            var chunkCount = BinaryPrimitives.ReadUInt32LittleEndian(fileData.Slice(offset + 28, 4));
            if (length < 32 || length > (uint)(fileData.Length - offset) || chunkCount > (length - 32) / 4)
                continue;

            var stage = -1;
            var valid = true;
            for (var i = 0; i < chunkCount; i++)
            {
                var chunkOffset = BinaryPrimitives.ReadUInt32LittleEndian(fileData.Slice(offset + 32 + i * 4, 4));
                if (chunkOffset > length - 8)
                {
                    valid = false;
                    break;
                }

                var start = offset + (int)chunkOffset;
                var size = BinaryPrimitives.ReadUInt32LittleEndian(fileData.Slice(start + 4, 4));
                if (size > length - chunkOffset - 8)
                {
                    valid = false;
                    break;
                }

                var isShdrOrShex =
                    fileData[start] == (byte)'S' &&
                    fileData[start + 1] == (byte)'H' &&
                    ((fileData[start + 2] == (byte)'D' && fileData[start + 3] == (byte)'R') ||
                     (fileData[start + 2] == (byte)'E' && fileData[start + 3] == (byte)'X'));

                if (!isShdrOrShex || size < 8)
                    continue;

                var versionToken = BinaryPrimitives.ReadUInt32LittleEndian(fileData.Slice(start + 8, 4));
                stage = (int)(versionToken >> 16);
                break;
            }

            if (!valid || stage < 0)
                continue;

            if (stage == 0) // Pixel Shader (ps_*)
            {
                var blob = fileData.Slice(offset, (int)length);
                var hash = ComputeMigotoHash(blob);
                result.Add(new DxbcPixelShaderEntry(psIndex, hash, offset, (int)length));
                psIndex++;
            }

            offset += (int)length - 1;
        }

        return result;
    }

    /// <summary>
    /// Extracts DXBC RDEF resource bindings and ISGN/OSGN signatures for layout compatibility checks (S03).
    /// Returns false if the blob is not valid DXBC or lacks RDEF/ISGN/OSGN chunks.
    /// </summary>
    public static bool TryInspectLayout(ReadOnlySpan<byte> dxbc, out DxbcLayoutSignature layout)
    {
        layout = new DxbcLayoutSignature(false, [], [], [], [], []);
        if (dxbc.Length < 32 ||
            dxbc[0] != (byte)'D' || dxbc[1] != (byte)'X' || dxbc[2] != (byte)'B' || dxbc[3] != (byte)'C')
        {
            return false;
        }

        var totalLen = BinaryPrimitives.ReadUInt32LittleEndian(dxbc.Slice(24, 4));
        var chunkCount = BinaryPrimitives.ReadUInt32LittleEndian(dxbc.Slice(28, 4));
        if (totalLen < 32 || totalLen > (uint)dxbc.Length || chunkCount > (totalLen - 32) / 4)
            return false;

        var cbs = new List<DxbcResourceBinding>();
        var srvs = new List<DxbcResourceBinding>();
        var samplers = new List<DxbcResourceBinding>();
        var inputs = new List<DxbcSignatureElement>();
        var outputs = new List<DxbcSignatureElement>();
        var hasRdef = false;
        var hasIsgn = false;
        var hasOsgn = false;

        for (var i = 0; i < chunkCount; i++)
        {
            var chunkOff = BinaryPrimitives.ReadUInt32LittleEndian(dxbc.Slice(32 + i * 4, 4));
            if (chunkOff > totalLen - 8)
                return false;

            var start = (int)chunkOff;
            var size = BinaryPrimitives.ReadUInt32LittleEndian(dxbc.Slice(start + 4, 4));
            if (size > totalLen - chunkOff - 8)
                return false;

            var tag = Encoding.ASCII.GetString(dxbc.Slice(start, 4));
            var chunk = dxbc.Slice(start + 8, (int)size);

            if (tag == "RDEF" && chunk.Length >= 28)
            {
                hasRdef = ParseRdef(chunk, cbs, srvs, samplers);
            }
            else if (tag is "ISGN" or "ISG1" && chunk.Length >= 8)
            {
                hasIsgn = ParseSignature(chunk, tag == "ISG1", inputs);
            }
            else if (tag is "OSGN" or "OSG1" && chunk.Length >= 8)
            {
                hasOsgn = ParseSignature(chunk, tag == "OSG1", outputs);
            }
        }

        if (!hasRdef || !hasIsgn || !hasOsgn)
            return false;

        layout = new DxbcLayoutSignature(true, cbs, srvs, samplers, inputs, outputs);
        return true;
    }

    /// <summary>
    /// Verifies whether a candidate game shader's DXBC layout is strictly compatible with an expected
    /// replacement shader (ignoring SMSM's own custom slots b12+, t120+, s15).
    /// </summary>
    public static bool IsLayoutCompatibleForFallback(
        DxbcLayoutSignature candidate,
        DxbcLayoutSignature expectedReplacement,
        out string reason)
    {
        if (!candidate.HasReflection || !expectedReplacement.HasReflection)
        {
            reason = "缺少 DXBC RDEF/ISGN/OSGN 反射信息，拒绝路径回退";
            return false;
        }

        // 1. Check all game-owned Constant Buffers required by replacement exist at the same slot with >= byte size & bind count.
        foreach (var expCb in expectedReplacement.ConstantBuffers)
        {
            if (expCb.BindPoint >= GameMaxCbSlot)
                continue;

            var found = false;
            foreach (var candCb in candidate.ConstantBuffers)
            {
                if (candCb.BindPoint == expCb.BindPoint)
                {
                    if (candCb.ByteSize < expCb.ByteSize)
                    {
                        reason = $"CB b{expCb.BindPoint} 大小不兼容（目标 {candCb.ByteSize}B < 期望 {expCb.ByteSize}B）";
                        return false;
                    }
                    if (candCb.BindCount < expCb.BindCount)
                    {
                        reason = $"CB b{expCb.BindPoint} 绑定数量不兼容（目标 {candCb.BindCount} < 期望 {expCb.BindCount}）";
                        return false;
                    }
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                reason = $"缺少必需的常量缓冲槽位 b{expCb.BindPoint}";
                return false;
            }
        }

        // 2. Check all game-owned Texture SRVs required by replacement exist at the same bind slot.
        foreach (var expSrv in expectedReplacement.Textures)
        {
            if (expSrv.BindPoint >= GameMaxSrvSlot)
                continue;

            var found = false;
            foreach (var candSrv in candidate.Textures)
            {
                if (candSrv.BindPoint == expSrv.BindPoint)
                {
                    if (candSrv.BindCount < expSrv.BindCount)
                    {
                        reason = $"纹理槽位 t{expSrv.BindPoint} 绑定数量不兼容（目标 {candSrv.BindCount} < 期望 {expSrv.BindCount}）";
                        return false;
                    }
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                reason = $"缺少必需的纹理槽位 t{expSrv.BindPoint}";
                return false;
            }
        }

        // 3. Check all game-owned Samplers required by replacement exist at the same bind slot.
        foreach (var expSamp in expectedReplacement.Samplers)
        {
            if (expSamp.BindPoint >= GameMaxSamplerSlot)
                continue;

            var found = false;
            foreach (var candSamp in candidate.Samplers)
            {
                if (candSamp.BindPoint == expSamp.BindPoint)
                {
                    if (candSamp.BindCount < expSamp.BindCount)
                    {
                        reason = $"采样器槽位 s{expSamp.BindPoint} 绑定数量不兼容（目标 {candSamp.BindCount} < 期望 {expSamp.BindCount}）";
                        return false;
                    }
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                reason = $"缺少必需的采样器槽位 s{expSamp.BindPoint}";
                return false;
            }
        }

        // 4. Verify output target count, semantics, registers, and channel write masks strictly match (S03).
        if (expectedReplacement.Outputs.Count == 0 || candidate.Outputs.Count == 0)
        {
            reason = "输出签名缺失，拒绝路径回退";
            return false;
        }

        if (candidate.Outputs.Count != expectedReplacement.Outputs.Count)
        {
            reason = $"输出目标数量不匹配（目标 {candidate.Outputs.Count} vs 期望 {expectedReplacement.Outputs.Count}）";
            return false;
        }

        foreach (var candOut in candidate.Outputs)
        {
            if (string.IsNullOrWhiteSpace(candOut.SemanticName))
            {
                reason = $"输出目标 o{candOut.Register} 语义未知，拒绝路径回退";
                return false;
            }
        }

        var matchedCandidateOutputs = new bool[candidate.Outputs.Count];
        foreach (var expOut in expectedReplacement.Outputs)
        {
            if (string.IsNullOrWhiteSpace(expOut.SemanticName))
            {
                reason = $"期望输出目标 o{expOut.Register} 语义未知，拒绝路径回退";
                return false;
            }

            var matchedIdx = -1;
            for (var i = 0; i < candidate.Outputs.Count; i++)
            {
                if (matchedCandidateOutputs[i])
                    continue;

                var candOut = candidate.Outputs[i];
                if (candOut.Register == expOut.Register &&
                    candOut.SemanticIndex == expOut.SemanticIndex &&
                    string.Equals(candOut.SemanticName, expOut.SemanticName, StringComparison.OrdinalIgnoreCase))
                {
                    if ((candOut.Mask & expOut.Mask) != expOut.Mask)
                    {
                        reason = $"输出签名掩码不兼容（{expOut.SemanticName}{expOut.SemanticIndex} @ o{expOut.Register}：目标 0x{candOut.Mask:X} 未覆盖期望 0x{expOut.Mask:X}）";
                        return false;
                    }
                    matchedIdx = i;
                    break;
                }
            }

            if (matchedIdx < 0)
            {
                reason = $"输出签名语义不匹配（期望 {expOut.SemanticName}{expOut.SemanticIndex} @ o{expOut.Register}）";
                return false;
            }
            matchedCandidateOutputs[matchedIdx] = true;
        }

        // 5. Verify input semantic registers, names, and component masks match.
        foreach (var expIn in expectedReplacement.Inputs)
        {
            if (string.IsNullOrWhiteSpace(expIn.SemanticName))
            {
                reason = $"期望输入 v{expIn.Register} 语义未知，拒绝路径回退";
                return false;
            }

            var matchedIn = false;
            foreach (var candIn in candidate.Inputs)
            {
                if (candIn.Register == expIn.Register &&
                    candIn.SemanticIndex == expIn.SemanticIndex &&
                    string.Equals(candIn.SemanticName, expIn.SemanticName, StringComparison.OrdinalIgnoreCase))
                {
                    if ((candIn.Mask & expIn.Mask) != expIn.Mask)
                    {
                        reason = $"输入签名掩码不兼容（{expIn.SemanticName}{expIn.SemanticIndex} @ v{expIn.Register}：目标 0x{candIn.Mask:X} 未覆盖期望 0x{expIn.Mask:X}）";
                        return false;
                    }
                    matchedIn = true;
                    break;
                }
            }
            if (!matchedIn)
            {
                reason = $"输入签名不匹配（期望 {expIn.SemanticName}{expIn.SemanticIndex} @ v{expIn.Register}）";
                return false;
            }
        }

        reason = "DXBC 布局与签名校验通过";
        return true;
    }

    public enum ShcdMatchKind
    {
        NoMatch = 0,
        ExactHash = 1,
        VerifiedFallback = 2,
        RejectedFallback = 3,
    }

    public readonly record struct ShcdCandidateDecision(
        ShcdMatchKind Kind,
        ulong TargetHash,
        string Reason);

    /// <summary>
    /// Pure-logic S03 candidate evaluator shared by ResourceShaderScanner and offline tests.
    /// Separates exact hash match, verified fallback candidate, and rejected fallback with reason.
    /// </summary>
    public static ShcdCandidateDecision EvaluateShcdCandidate(
        ReadOnlySpan<byte> fileData,
        string fileName,
        bool allowPathFallback,
        IReadOnlySet<ulong> targetHashes,
        IReadOnlyDictionary<string, ulong> pathFallbackMap,
        IReadOnlyDictionary<ulong, DxbcLayoutSignature> expectedLayouts)
    {
        List<DxbcPixelShaderEntry>? entries = null;
        if (fileData.Length >= 32)
        {
            entries = ExtractPixelShaders(fileData);
            if (entries.Count > 0 && targetHashes.Contains(entries[0].Hash))
                return new ShcdCandidateDecision(ShcdMatchKind.ExactHash, entries[0].Hash, "精确哈希命中");
        }

        if (!allowPathFallback || !pathFallbackMap.TryGetValue(fileName, out var fallbackHash))
            return new ShcdCandidateDecision(ShcdMatchKind.NoMatch, 0, string.Empty);

        if (fileData.Length < 32 || entries == null || entries.Count == 0)
            return new ShcdCandidateDecision(ShcdMatchKind.RejectedFallback, fallbackHash, $"拒绝 {fileName}：无法读取 DXBC 字节码");

        if (!expectedLayouts.TryGetValue(fallbackHash, out var expectedLayout))
            return new ShcdCandidateDecision(ShcdMatchKind.RejectedFallback, fallbackHash, $"拒绝 {fileName}：缺少替换着色器布局基线");

        var candidateBlob = fileData.Slice(entries[0].Offset, entries[0].Length);
        if (!TryInspectLayout(candidateBlob, out var candidateLayout))
            return new ShcdCandidateDecision(ShcdMatchKind.RejectedFallback, fallbackHash, $"拒绝 {fileName}：缺少 DXBC RDEF/ISGN/OSGN 反射信息");

        if (!IsLayoutCompatibleForFallback(candidateLayout, expectedLayout, out var reason))
            return new ShcdCandidateDecision(ShcdMatchKind.RejectedFallback, fallbackHash, $"拒绝 {fileName}：{reason}");

        return new ShcdCandidateDecision(ShcdMatchKind.VerifiedFallback, fallbackHash, reason);
    }

    public enum PointerRegistrationOutcome
    {
        RejectedInvalid = 0,
        RegisteredNew = 1,
        AlreadyRegisteredSameSlot = 2,
        RejectedConflict = 3,
    }

    /// <summary>
    /// Pure-logic pointer-to-slot registry mirroring Dx11ShaderHook.TryRegisterOriginalShader semantics (S03):
    /// rejects null/unknown/self pointers, rejects same-pointer different-slot conflicts without overwriting,
    /// and treats same-pointer same-slot repeat registrations as idempotent without overwriting original metadata.
    /// </summary>
    public sealed class PointerSlotRegistry
    {
        private readonly Dictionary<ulong, nint> _replacementByHash;
        private readonly Dictionary<nint, (ulong Hash, string Source)> _pointerMap = new();

        public int RegisteredPointerCount => _pointerMap.Count;

        public PointerSlotRegistry(IReadOnlyDictionary<ulong, nint> replacementPointersByHash)
        {
            _replacementByHash = new Dictionary<ulong, nint>(replacementPointersByHash);
        }

        public PointerRegistrationOutcome Register(ulong targetHash, nint originalPointer, string source, out ulong conflictingHash)
        {
            conflictingHash = 0;
            if (originalPointer == 0)
                return PointerRegistrationOutcome.RejectedInvalid;
            if (!_replacementByHash.TryGetValue(targetHash, out var replacementPtr) || replacementPtr == 0)
                return PointerRegistrationOutcome.RejectedInvalid;
            if (originalPointer == replacementPtr)
                return PointerRegistrationOutcome.RejectedInvalid;

            if (_pointerMap.TryGetValue(originalPointer, out var existing))
            {
                if (existing.Hash == targetHash)
                    return PointerRegistrationOutcome.AlreadyRegisteredSameSlot;

                conflictingHash = existing.Hash;
                return PointerRegistrationOutcome.RejectedConflict;
            }

            _pointerMap[originalPointer] = (targetHash, source);
            return PointerRegistrationOutcome.RegisteredNew;
        }

        public bool TryRegister(ulong targetHash, nint originalPointer, string source)
        {
            var outcome = Register(targetHash, originalPointer, source, out _);
            return outcome is PointerRegistrationOutcome.RegisteredNew or PointerRegistrationOutcome.AlreadyRegisteredSameSlot;
        }

        public bool TryGetBinding(nint originalPointer, out ulong targetHash, out string source)
        {
            if (_pointerMap.TryGetValue(originalPointer, out var entry))
            {
                targetHash = entry.Hash;
                source = entry.Source;
                return true;
            }
            targetHash = 0;
            source = string.Empty;
            return false;
        }
    }

    /// <summary>
    /// Pure-logic S03 scan accounting helper ensuring exact matches, fallback layout verifications,
    /// actual fallback registrations, fallback rejections, duplicate scan skips, and unique lighting
    /// candidate registrations are counted separately.
    /// </summary>
    public sealed class ShaderScanAccounting
    {
        private readonly HashSet<(ulong Hash, nint Pointer)> _seenReplacementBindings = new();

        public int ExactMatched { get; private set; }
        public int FallbackVerified { get; private set; }
        public int FallbackRegistered { get; private set; }
        public int FallbackRejected { get; private set; }
        public int DuplicateSkipped { get; private set; }
        public int LightingCaptureTriggers { get; private set; }
        public int MatchedShaders => ExactMatched + FallbackRegistered;
        public string LastFallbackNote { get; private set; } = string.Empty;

        public bool RecordShcdOutcome(in ShcdCandidateDecision decision, Func<ulong, string, bool> tryRegister, string fileName) =>
            RecordShcdOutcome(in decision, shaderPointer: 0, tryRegister, fileName);

        public bool RecordShcdOutcome(
            in ShcdCandidateDecision decision,
            nint shaderPointer,
            Func<ulong, string, bool> tryRegister,
            string fileName)
        {
            switch (decision.Kind)
            {
                case ShcdMatchKind.ExactHash:
                    if (shaderPointer != 0 && _seenReplacementBindings.Contains((decision.TargetHash, shaderPointer)))
                    {
                        DuplicateSkipped++;
                        return false;
                    }
                    if (tryRegister(decision.TargetHash, $"ResourceGraph:{fileName}"))
                    {
                        if (shaderPointer != 0)
                            _seenReplacementBindings.Add((decision.TargetHash, shaderPointer));
                        ExactMatched++;
                        return true;
                    }
                    return false;

                case ShcdMatchKind.VerifiedFallback:
                    FallbackVerified++;
                    if (shaderPointer != 0 && _seenReplacementBindings.Contains((decision.TargetHash, shaderPointer)))
                    {
                        DuplicateSkipped++;
                        return false;
                    }
                    if (tryRegister(decision.TargetHash, $"VerifiedPathFallback:{fileName}"))
                    {
                        if (shaderPointer != 0)
                            _seenReplacementBindings.Add((decision.TargetHash, shaderPointer));
                        FallbackRegistered++;
                        return true;
                    }
                    LastFallbackNote = $"已验证 {fileName} 但注册被拒绝（可能存在同指针不同槽位冲突或目标无效）";
                    return false;

                case ShcdMatchKind.RejectedFallback:
                    FallbackRejected++;
                    LastFallbackNote = decision.Reason;
                    return false;

                default:
                    return false;
            }
        }

        public bool RecordExactShpkMatch(ulong targetHash, string source, Func<ulong, string, bool> tryRegister) =>
            RecordExactShpkMatch(targetHash, shaderPointer: 0, source, tryRegister);

        public bool RecordExactShpkMatch(
            ulong targetHash,
            nint shaderPointer,
            string source,
            Func<ulong, string, bool> tryRegister)
        {
            if (shaderPointer != 0 && _seenReplacementBindings.Contains((targetHash, shaderPointer)))
            {
                DuplicateSkipped++;
                return false;
            }
            if (tryRegister(targetHash, source))
            {
                if (shaderPointer != 0)
                    _seenReplacementBindings.Add((targetHash, shaderPointer));
                ExactMatched++;
                return true;
            }
            return false;
        }

        public void RecordLightingCaptureTrigger(bool registered)
        {
            if (registered)
                LightingCaptureTriggers++;
        }
    }

    /// <summary>
    /// Extracts the first valid DXBC container (PS or CS) from an FF14 .shcd file for read-only probing.
    /// </summary>
    public static bool TryExtractFirstDxbc(ReadOnlySpan<byte> fileData, out ReadOnlySpan<byte> dxbc, out string stageTag)
    {
        dxbc = ReadOnlySpan<byte>.Empty;
        stageTag = string.Empty;
        for (var offset = 0; offset <= fileData.Length - 32; offset++)
        {
            if (fileData[offset] != (byte)'D' ||
                fileData[offset + 1] != (byte)'X' ||
                fileData[offset + 2] != (byte)'B' ||
                fileData[offset + 3] != (byte)'C')
            {
                continue;
            }

            var length = BinaryPrimitives.ReadUInt32LittleEndian(fileData.Slice(offset + 24, 4));
            var chunkCount = BinaryPrimitives.ReadUInt32LittleEndian(fileData.Slice(offset + 28, 4));
            if (length < 32 || length > (uint)(fileData.Length - offset) || chunkCount > (length - 32) / 4)
                continue;

            var stage = -1;
            for (var i = 0; i < chunkCount; i++)
            {
                var chunkOffset = BinaryPrimitives.ReadUInt32LittleEndian(fileData.Slice(offset + 32 + i * 4, 4));
                if (chunkOffset > length - 8)
                {
                    stage = -2;
                    break;
                }
                var start = offset + (int)chunkOffset;
                var size = BinaryPrimitives.ReadUInt32LittleEndian(fileData.Slice(start + 4, 4));
                if (size > length - chunkOffset - 8)
                {
                    stage = -2;
                    break;
                }
                var isShdrOrShex =
                    fileData[start] == (byte)'S' &&
                    fileData[start + 1] == (byte)'H' &&
                    ((fileData[start + 2] == (byte)'D' && fileData[start + 3] == (byte)'R') ||
                     (fileData[start + 2] == (byte)'E' && fileData[start + 3] == (byte)'X'));
                if (isShdrOrShex && size >= 8)
                {
                    stage = (int)(BinaryPrimitives.ReadUInt32LittleEndian(fileData.Slice(start + 8, 4)) >> 16);
                    break;
                }
            }

            if (stage < 0)
                continue;

            stageTag = stage switch { 0 => "PS", 1 => "VS", 5 => "CS", _ => $"S{stage}" };
            dxbc = fileData.Slice(offset, (int)length);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Extracts human-readable DXBC RDEF resource binding summaries (e.g. "t0=g_SamplerDepth", "b1=g_CameraParameter")
    /// for read-only shader probing (r15 Motion Vector / TAA / FSR / DLSS discovery).
    /// </summary>
    public static List<string> ExtractNamedBindings(ReadOnlySpan<byte> dxbc)
    {
        var result = new List<string>();
        if (dxbc.Length < 36 ||
            dxbc[0] != (byte)'D' || dxbc[1] != (byte)'X' || dxbc[2] != (byte)'B' || dxbc[3] != (byte)'C')
        {
            return result;
        }

        var chunkCount = BinaryPrimitives.ReadUInt32LittleEndian(dxbc.Slice(28, 4));
        if (chunkCount > 64)
            return result;

        for (uint i = 0; i < chunkCount; i++)
        {
            var offPos = (int)(32 + i * 4);
            if (offPos + 4 > dxbc.Length)
                break;

            var chunkOffset = BinaryPrimitives.ReadUInt32LittleEndian(dxbc.Slice(offPos, 4));
            if (chunkOffset + 8 > (uint)dxbc.Length)
                continue;

            var c = (int)chunkOffset;
            if (dxbc[c] != (byte)'R' || dxbc[c + 1] != (byte)'D' || dxbc[c + 2] != (byte)'E' || dxbc[c + 3] != (byte)'F')
                continue;

            var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(dxbc.Slice(c + 4, 4));
            if (c + 8 + chunkSize > (uint)dxbc.Length || chunkSize < 28)
                break;

            var rdef = dxbc.Slice(c + 8, (int)chunkSize);
            var bindCount = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(8, 4));
            var bindOffset = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(12, 4));
            if (bindCount == 0 || bindOffset >= (uint)rdef.Length)
                break;

            for (uint b = 0; b < bindCount && b < 64; b++)
            {
                var off = (int)(bindOffset + b * 32u);
                if (off + 32 > rdef.Length)
                    break;
                var nameOff = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(off, 4));
                var resType = (int)BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(off + 4, 4));
                var bindPoint = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(off + 20, 4));
                var name = ReadNullTermAscii(rdef, nameOff);
                if (resType == 3) // skip samplers to keep probe output compact
                    continue;
                var prefix = resType switch
                {
                    0 => "b",
                    2 or 5 or 7 => "t",
                    4 or 6 or 8 => "u",
                    _ => "r",
                };
                result.Add($"{prefix}{bindPoint}={name}");
            }
            break;
        }
        return result;
    }

    private static bool ParseRdef(
        ReadOnlySpan<byte> rdef,
        List<DxbcResourceBinding> cbs,
        List<DxbcResourceBinding> srvs,
        List<DxbcResourceBinding> samplers)
    {
        var cbCount = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(0, 4));
        var cbOffset = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(4, 4));
        var bindCount = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(8, 4));
        var bindOffset = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(12, 4));

        var cbSizeByName = new Dictionary<string, uint>(StringComparer.Ordinal);
        if (cbCount > 0 && cbOffset < (uint)rdef.Length)
        {
            for (uint i = 0; i < cbCount; i++)
            {
                var off = (int)(cbOffset + i * 24u);
                if (off + 24 > rdef.Length) return false;
                var nameOff = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(off, 4));
                var byteSize = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(off + 12, 4));
                var name = ReadNullTermAscii(rdef, nameOff);
                if (!string.IsNullOrEmpty(name))
                    cbSizeByName[name] = byteSize;
            }
        }

        if (bindCount > 0 && bindOffset < (uint)rdef.Length)
        {
            for (uint i = 0; i < bindCount; i++)
            {
                var off = (int)(bindOffset + i * 32u);
                if (off + 32 > rdef.Length) return false;
                var nameOff = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(off, 4));
                var resType = (int)BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(off + 4, 4));
                var bindPoint = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(off + 20, 4));
                var bindCountVal = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(off + 24, 4));
                var name = ReadNullTermAscii(rdef, nameOff);

                if (resType == 0) // D3D_SIT_CBUFFER
                {
                    cbSizeByName.TryGetValue(name, out var sz);
                    cbs.Add(new DxbcResourceBinding(resType, bindPoint, bindCountVal, sz));
                }
                else if (resType == 2) // D3D_SIT_TEXTURE
                {
                    srvs.Add(new DxbcResourceBinding(resType, bindPoint, bindCountVal, 0));
                }
                else if (resType == 3) // D3D_SIT_SAMPLER
                {
                    samplers.Add(new DxbcResourceBinding(resType, bindPoint, bindCountVal, 0));
                }
            }
        }

        return true;
    }

    private static bool ParseSignature(ReadOnlySpan<byte> sgn, bool isV1, List<DxbcSignatureElement> dest)
    {
        var count = BinaryPrimitives.ReadUInt32LittleEndian(sgn.Slice(0, 4));
        var stride = isV1 ? 32 : 24;
        var baseOff = 8;
        if (count > 64 || baseOff + (int)count * stride > sgn.Length)
            return false;

        for (uint i = 0; i < count; i++)
        {
            var off = baseOff + (int)i * stride;
            var nameOffPos = isV1 ? off + 4 : off;
            var nameOff = BinaryPrimitives.ReadUInt32LittleEndian(sgn.Slice(nameOffPos, 4));
            var semIdx = BinaryPrimitives.ReadUInt32LittleEndian(sgn.Slice(nameOffPos + 4, 4));
            var reg = BinaryPrimitives.ReadUInt32LittleEndian(sgn.Slice(nameOffPos + 16, 4));
            var mask = sgn[nameOffPos + 20];
            var semName = ReadNullTermAscii(sgn, nameOff);
            dest.Add(new DxbcSignatureElement(semName, semIdx, reg, mask));
        }

        return true;
    }

    private static string ReadNullTermAscii(ReadOnlySpan<byte> buf, uint offset)
    {
        if (offset >= (uint)buf.Length)
            return string.Empty;
        var start = (int)offset;
        var end = start;
        while (end < buf.Length && buf[end] != 0 && end - start < 128)
            end++;
        return Encoding.ASCII.GetString(buf.Slice(start, end - start));
    }
}
