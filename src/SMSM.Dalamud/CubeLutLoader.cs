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

    public static readonly string[] BuiltInLutNames =
    [
        "自定义本地 .cube 文件",
        "Kodak 2383 青橙电影",
        "Fuji Classic Chrome 富士胶片",
        "日系清透空气感",
        "赛博霓虹暗调",
        "复古暖金胶片",
        "黑白高对比银盐",
    ];

    /// <summary>
    /// Generates a calibrated 16x16x16 3D LUT in memory (R-fastest, matching Texture3D hardware trilinear layout).
    /// </summary>
    public static ParsedCubeLut CreateBuiltInLut(int index)
    {
        const int size = 16;
        var data = new float[size * size * size * 4];
        var title = index >= 1 && index < BuiltInLutNames.Length ? BuiltInLutNames[index] : BuiltInLutNames[1];
        var ptr = 0;

        for (var bz = 0; bz < size; bz++)
        {
            var bIn = bz / (float)(size - 1);
            for (var gy = 0; gy < size; gy++)
            {
                var gIn = gy / (float)(size - 1);
                for (var rx = 0; rx < size; rx++)
                {
                    var rIn = rx / (float)(size - 1);
                    var (r, g, b) = EvalBuiltInLut(index, rIn, gIn, bIn);
                    data[ptr++] = Math.Clamp(r, 0f, 1f);
                    data[ptr++] = Math.Clamp(g, 0f, 1f);
                    data[ptr++] = Math.Clamp(b, 0f, 1f);
                    data[ptr++] = 1f;
                }
            }
        }

        return new ParsedCubeLut(size, data, $"内置·{title}");
    }

    private static (float r, float g, float b) EvalBuiltInLut(int idx, float r, float g, float b)
    {
        var luma = r * 0.2126f + g * 0.7152f + b * 0.0722f;
        var sh = Math.Clamp(1f - luma * 1.6f, 0f, 1f);
        var hi = Math.Clamp((luma - 0.35f) * 1.5f, 0f, 1f);

        static float SCurve(float x, float k)
        {
            var c = Math.Clamp(x, 0f, 1f);
            var s = c * c * (3f - 2f * c);
            return c + (s - c) * k;
        }

        switch (idx)
        {
            case 1: // Kodak 2383 Teal-Orange Cinema
                r = SCurve(r, 0.32f) + hi * 0.045f - sh * 0.030f;
                g = SCurve(g, 0.26f) + sh * 0.015f;
                b = SCurve(b, 0.28f) + sh * 0.055f - hi * 0.040f;
                return (r, g, b);

            case 2: // Fuji Classic Chrome (subdued warm-green shadows, crisp rolled highlights)
                r = SCurve(r, 0.20f) * 0.96f + hi * 0.025f;
                g = SCurve(g, 0.22f) + sh * 0.020f;
                b = SCurve(b, 0.18f) * 0.94f + sh * 0.025f;
                var l2 = r * 0.2126f + g * 0.7152f + b * 0.0722f;
                return (l2 + (r - l2) * 0.88f, l2 + (g - l2) * 0.92f, l2 + (b - l2) * 0.86f);

            case 3: // Japanese Airy Bright (lifted shadows, cool cyan-blue shadow tint, clean whites)
                r = MathF.Pow(r, 0.93f) + 0.015f * sh;
                g = MathF.Pow(g, 0.92f) + 0.022f * sh;
                b = MathF.Pow(b, 0.90f) + 0.038f * sh;
                return (r, g, b);

            case 4: // Cyber Neon Dark (deep blacks, rich magenta/cyan push)
                r = SCurve(r, 0.42f) + hi * 0.03f;
                g = SCurve(g, 0.36f) - sh * 0.015f;
                b = SCurve(b, 0.38f) + sh * 0.045f + hi * 0.035f;
                var l4 = r * 0.2126f + g * 0.7152f + b * 0.0722f;
                return (l4 + (r - l4) * 1.14f, l4 + (g - l4) * 1.08f, l4 + (b - l4) * 1.18f);

            case 5: // Vintage Warm Gold Film (lifted warm blacks, golden highlights)
                r = 0.025f + SCurve(r, 0.25f) * 0.98f + hi * 0.04f;
                g = 0.018f + SCurve(g, 0.22f) * 0.95f + hi * 0.015f;
                b = 0.010f + SCurve(b, 0.20f) * 0.86f;
                return (r, g, b);

            case 6: // B&W High-Contrast Silver Gelatin
                var bw = SCurve(luma, 0.48f);
                return (bw * 1.01f, bw, bw * 0.98f);

            default:
                return (r, g, b);
        }
    }
}
