namespace SMSM.Dalamud;

/// <summary>
/// Explicit FF14 7.x Weather ID classifier (verified against Weather.exd).
/// Avoids substring matching bugs such as English "Subterrain" (68, contains "rain"),
/// "Dust Storms" (11), "Sandstorms" (12), or "Meteor Showers" (194).
/// </summary>
public static class WeatherClassifier
{
    public static bool IsRainWeather(byte weatherId) => weatherId is
        7 or   // Rain (雨)
        8 or   // Showers (暴雨)
        10 or  // Thunderstorms (雷雨)
        62 or  // Rain (story/duty variant)
        64 or  // Rain (story/duty variant)
        210;   // Showers (Dawntrail variant)

    public static bool IsSnowWeather(byte weatherId) => weatherId is
        15 or  // Snow (雪)
        16;    // Blizzards (吹雪)

    /// <summary>
    /// Weather-driven solar transmittance for 3D God Rays (verified against FF14 7.x Weather.exd).
    /// Blocks fake sunbeams in rain/snow/storms/gloom while letting soft crepuscular rays peek through clouds/fog.
    /// </summary>
    public static float GetGodRayWeatherFactor(byte weatherId)
    {
        if (IsRainWeather(weatherId) || IsSnowWeather(weatherId))
            return 0f;

        return weatherId switch
        {
            0 => 1.00f,  // Uninitialized / default fallback
            1 => 1.00f,  // Clear Skies (碧空)
            2 => 1.00f,  // Fair Skies (晴朗)
            3 => 0.38f,  // Clouds (阴云)
            4 => 0.32f,  // Fog (薄雾)
            5 => 0.88f,  // Wind (微风)
            6 => 0.78f,  // Gales (强风)
            9 => 0.00f,  // Thunder (打雷)
            11 => 0.00f, // Dust Storms (扬沙)
            12 => 0.00f, // Sandstorms (沙尘暴)
            14 => 0.85f, // Heat Waves (灼热波)
            17 or 18 or 19 or 20 => 0.00f, // Gloom / Umbral heavy overcast skies
            _ => 0.65f,
        };
    }
}

/// <summary>
/// Separates active precipitation (drives falling lens raindrops &amp; raindrop splash ripples)
/// from surface wetness (drives wet ground puddles &amp; evaporates slowly after rain stops).
/// </summary>
public sealed class WeatherStateTracker
{
    public byte CurrentWeatherId { get; private set; }
    public bool IsRaining { get; private set; }
    public bool IsSnowing { get; private set; }

    /// <summary>Active rainfall intensity [0..1]: ramps quickly when raining, stops within ~1.5s when rain ends.</summary>
    public float LiveRainPrecipitation { get; private set; }

    /// <summary>Surface puddle wetness [0..1]: builds over ~4.5s in rain and evaporates slowly over ~9s after rain ends.</summary>
    public float LiveRainWetness { get; private set; }

    /// <summary>r17 Hardware-masked thin snow coverage [0..1]: builds smoothly in Snow (#15 -> 0.78) / Blizzard (#16 -> 1.0) and melts when snow stops.</summary>
    public float LiveSnowCoverage { get; private set; }

    /// <summary>r17 Weather-aware solar transmittance [0..1] for 3D God Rays (0 in rain/snow/storms, smooth transition on weather change).</summary>
    public float LiveGodRayWeatherFactor { get; private set; } = 1.0f;

    private bool _hasInitialGodRayWeather;

    public void Update(byte weatherId, float dt)
    {
        CurrentWeatherId = weatherId;
        IsRaining = WeatherClassifier.IsRainWeather(weatherId);
        IsSnowing = WeatherClassifier.IsSnowWeather(weatherId);

        var targetGodRay = WeatherClassifier.GetGodRayWeatherFactor(weatherId);
        if (!_hasInitialGodRayWeather)
        {
            LiveGodRayWeatherFactor = targetGodRay;
            _hasInitialGodRayWeather = true;
        }

        // R16-F01: Frame-rate independent integration; dt <= 0 updates classification without changing intensities.
        if (dt <= 0f || !float.IsFinite(dt))
            return;

        var clampedDt = Math.Clamp(dt, 0f, 0.25f);

        // Active precipitation: rises ~2.0s (0.50/s), drops ~1.39s (0.72/s) when rain stops.
        var targetPrecip = IsRaining ? 1f : 0f;
        var precipRate = IsRaining ? 0.50f : 0.72f;
        var precipStep = Math.Clamp(clampedDt * precipRate, 0f, 0.15f);
        LiveRainPrecipitation = LiveRainPrecipitation < targetPrecip
            ? Math.Min(targetPrecip, LiveRainPrecipitation + precipStep)
            : Math.Max(targetPrecip, LiveRainPrecipitation - precipStep);

        // Surface wetness: builds ~4.55s (0.22/s), evaporates slowly ~9.09s (0.11/s) after rain stops.
        var targetWet = IsRaining ? 1f : 0f;
        var wetRate = IsRaining ? 0.22f : 0.11f;
        var wetStep = Math.Clamp(clampedDt * wetRate, 0f, 0.08f);
        LiveRainWetness = LiveRainWetness < targetWet
            ? Math.Min(targetWet, LiveRainWetness + wetStep)
            : Math.Max(targetWet, LiveRainWetness - wetStep);

        // r17 Snow accumulation: Snow (#15) settles to 0.78, Blizzard (#16) to 1.0; melts smoothly (~10s) when snow ends.
        var targetSnow = weatherId == 16 ? 1f : (weatherId == 15 ? 0.78f : 0f);
        var snowRate = targetSnow > LiveSnowCoverage ? 0.16f : 0.10f;
        var snowStep = Math.Clamp(clampedDt * snowRate, 0f, 0.08f);
        LiveSnowCoverage = LiveSnowCoverage < targetSnow
            ? Math.Min(targetSnow, LiveSnowCoverage + snowStep)
            : Math.Max(targetSnow, LiveSnowCoverage - snowStep);

        // r17 God-Ray solar transmittance: smoothly fades (~2.5s) across live weather transitions.
        var godRayStep = Math.Clamp(clampedDt * 0.40f, 0f, 0.12f);
        LiveGodRayWeatherFactor = LiveGodRayWeatherFactor < targetGodRay
            ? Math.Min(targetGodRay, LiveGodRayWeatherFactor + godRayStep)
            : Math.Max(targetGodRay, LiveGodRayWeatherFactor - godRayStep);
    }

    public void OnTerritoryChanged()
    {
        // R16-F04: Clear both classification and intensities so previous territory weather never leaks across loads.
        CurrentWeatherId = 0;
        IsRaining = false;
        IsSnowing = false;
        LiveRainPrecipitation = 0f;
        LiveRainWetness = 0f;
        LiveSnowCoverage = 0f;
        LiveGodRayWeatherFactor = 1.0f;
        _hasInitialGodRayWeather = false;
    }
}
