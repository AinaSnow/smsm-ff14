using System.Globalization;

namespace SMSM.Dalamud;

public readonly record struct ParsedCubeLut(int Size, float[] RgbaData, string Title);

/// <summary>
/// Parses standard Adobe / DaVinci Resolve / ReShade .cube 3D LUT files (LUT_3D_SIZE N, R-fastest).
/// </summary>
public static class CubeLutLoader
{
    public static bool TryLoad(string filePath, out ParsedCubeLut lut, out string error)
    {
        lut = default;
        error = string.Empty;

        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                error = "LUT 文件不存在";
                return false;
            }

            var size = 0;
            var title = Path.GetFileNameWithoutExtension(filePath);
            var values = new List<float>();

            foreach (var rawLine in File.ReadLines(filePath))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] == '#')
                    continue;

                if (line.StartsWith("TITLE", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = line.Split('"', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2)
                        title = parts[1].Trim();
                    continue;
                }

                if (line.StartsWith("LUT_3D_SIZE", StringComparison.OrdinalIgnoreCase))
                {
                    var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length >= 2 && int.TryParse(tokens[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSize))
                        size = parsedSize;
                    continue;
                }

                if (line.StartsWith("DOMAIN_", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("LUT_1D_", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var cols = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (cols.Length >= 3 &&
                    float.TryParse(cols[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var r) &&
                    float.TryParse(cols[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var g) &&
                    float.TryParse(cols[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var b))
                {
                    values.Add(Math.Clamp(r, 0f, 1f));
                    values.Add(Math.Clamp(g, 0f, 1f));
                    values.Add(Math.Clamp(b, 0f, 1f));
                    values.Add(1f);
                }
            }

            if (size < 2 || size > 65)
            {
                error = $"不支持的 LUT_3D_SIZE: {size}（需 2..65）";
                return false;
            }

            var expectedFloats = size * size * size * 4;
            if (values.Count != expectedFloats)
            {
                error = $"LUT 数据量不匹配：期望 {size * size * size} 条，实际 {values.Count / 4} 条";
                return false;
            }

            lut = new ParsedCubeLut(size, values.ToArray(), title);
            return true;
        }
        catch (Exception ex)
        {
            error = $"解析 .cube 失败：{ex.Message}";
            return false;
        }
    }
}
