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

        // 1. Check all game-owned Constant Buffers required by replacement exist at the same slot with >= byte size.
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

        // 4. Verify output target count and input semantic registers match.
        if (candidate.Outputs.Count != expectedReplacement.Outputs.Count)
        {
            reason = $"输出目标数量不匹配（目标 {candidate.Outputs.Count} vs 期望 {expectedReplacement.Outputs.Count}）";
            return false;
        }

        foreach (var expIn in expectedReplacement.Inputs)
        {
            var matchedIn = false;
            foreach (var candIn in candidate.Inputs)
            {
                if (candIn.Register == expIn.Register &&
                    candIn.SemanticIndex == expIn.SemanticIndex &&
                    string.Equals(candIn.SemanticName, expIn.SemanticName, StringComparison.OrdinalIgnoreCase))
                {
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
