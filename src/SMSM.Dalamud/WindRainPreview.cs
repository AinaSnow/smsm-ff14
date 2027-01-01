using System.Numerics;

namespace SMSM.Dalamud;

// Stateless design preview. All values are synthetic, independent of native Rain.
internal readonly record struct WindRainPreview(float Rain, Vector2 WindXZ)
{
    public static WindRainPreview At(byte weather, double seconds)
    {
        if (!double.IsFinite(seconds)) return default;
        float Wave(double period) => (float)(0.5 + 0.5 * Math.Sin(seconds / period * Math.Tau));
        float shower = 0.65f * Wave(113) + 0.25f * Wave(29) + 0.10f * Wave(7);
        float rain = weather switch
        {
            8 or 210 => 0.55f + 0.45f * shower,
            10 => 0.35f + 0.65f * shower,
            _ when WeatherClassifier.IsRainWeather(weather) => 0.15f + 0.50f * shower,
            _ => 0
        };
        float baseline = weather switch
        {
            6 => 0.70f,
            8 or 10 or 210 => 0.52f,
            5 => 0.35f,
            _ => 0.12f
        };
        float gust = Wave(19) * Wave(31);
        float speed = baseline * (0.8f + 0.2f * Wave(67)) + (1 - baseline) * gust * gust * 0.65f;
        float angle = (Wave(83) - 0.5f) * 1.2f + 0.25f * gust;
        return new(rain, speed * new Vector2(MathF.Cos(angle), MathF.Sin(angle)));
    }
}
