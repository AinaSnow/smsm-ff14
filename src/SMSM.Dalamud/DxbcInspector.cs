using System.Buffers.Binary;

namespace SMSM.Dalamud;

public sealed record ShaderSpec(
    ulong TargetHash,
    string HashHex,
    string ReplacementFileName,
    string DisplayName,
    string EffectGroup);

public readonly record struct DxbcPixelShaderEntry(int PixelShaderIndex, ulong Hash, int Offset, int Length);

public static class DxbcInspector
{
    public const ulong Fnv1Prime64 = 0x100000001b3UL;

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
}
