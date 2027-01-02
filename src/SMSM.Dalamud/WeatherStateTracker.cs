using System.Numerics;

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
    /// Exotic / cosmic / aetherial storm weathers where normal Eorzea daytime sun/fog presets clash with the zone's art direction.
    /// </summary>
    public static bool IsExoticWeather(byte weatherId) => weatherId is
        17 or  // Gloom (妖雾)
        49 or  // Umbral Wind (灵风)
        50 or  // Umbral Static (灵电)
        66 or  // Dragonstorms
        112 or // Geostorms
        134 or // Umbral Duststorms
        144 or // Firestorms
        148 or // Moon Dust (月尘)
        149 or // Astromagnetic Storms (磁暴 / 磁気嵐)
        194 or // Meteor Showers
        202;   // Glass Storms

    /// <summary>
    /// Cosmic, deep-sea, or otherworldly territories without standard Eorzea solar skyboxes (verified TerritoryType IDs).
    /// </summary>
    public static bool IsExoticTerritory(uint territoryId) => territoryId is
        816 or  // The Tempest (黑风海)
        960 or  // Mare Lamentorum (叹息海 · 月球)
        961 or  // Ultima Thule (天外天垓 · 宇宙尽头)
        1188 or // Heritage Found (遗产之地 · 永雷)
        1189;   // Living Memory (活着的记忆)

    public static bool IsExoticEnvironment(uint territoryId, byte weatherId) =>
        IsExoticTerritory(territoryId) || IsExoticWeather(weatherId);

    /// <summary>
    /// Weather-driven solar transmittance for 3D God Rays (verified against FF14 7.x Weather.exd).
    /// Blocks fake sunbeams in rain/snow/storms/gloom/exotic space while letting soft crepuscular rays peek through clouds/fog.
    /// </summary>
    public static float GetGodRayWeatherFactor(byte weatherId)
    {
        if (IsRainWeather(weatherId) || IsSnowWeather(weatherId) || IsExoticWeather(weatherId))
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

    /// <summary>r18 Roof eave drainage reserve [0..1]: tracks rain with lag and drains at 0.16/s after rain ends.</summary>
    public float LiveEaveDrainage { get; private set; }

    /// <summary>r18 Stage 3 ground puddle water level [0..1]: accumulates during rain and drains over ~14.7s after rain stops.</summary>
    public float LivePuddleLevel { get; private set; }

    /// <summary>r18 Stage 4 porous stone/soil dampness [0..1]: wets quickly, evaporates slowly (~25s), always >= LivePuddleLevel.</summary>
    public float LivePorousDampness { get; private set; }

    /// <summary>r18 Weather-differentiated dynamic rainfall intensity [0..1] (Rain 15-65%, Showers 55-100%, Thunderstorms 35-100%).</summary>
    public float LiveDynamicRainIntensity { get; private set; }

    /// <summary>r18 Smoothed synthetic world-space wind vector XZ (magnitude 0..1) for coherent gust deflection.</summary>
    public Vector2 LiveWindXZ { get; private set; }

    /// <summary>r17 Hardware-masked thin snow coverage [0..1]: builds smoothly in Snow (#15 -> 0.78) / Blizzard (#16 -> 1.0) and melts when snow stops.</summary>
    public float LiveSnowCoverage { get; private set; }

    /// <summary>r17 Weather-aware solar transmittance [0..1] for 3D God Rays (0 in rain/snow/storms, smooth transition on weather change).</summary>
    public float LiveGodRayWeatherFactor { get; private set; } = 1.0f;

    /// <summary>r18 Unified world-space rain trajectory slope (dx/dy, dz/dy) from native VS0 b3 + gusts.</summary>
    public Vector2 LiveRainTiltXZ => _windSim.RainTiltXZ;

    /// <summary>r18 Coherent multi-band gust envelope [0..1].</summary>
    public float LiveGustPulse => _windSim.GustPulse;

    /// <summary>r18 Continuous wind-rain simulation clock in seconds.</summary>
    public float LiveRainClock => _windSim.RainClock;

    /// <summary>r18 Integrated continuous world-space wind transport offset (XZ) for coherent volumetric rain advection.</summary>
    public Vector2 LiveWindTransportOffsetXZ => _windSim.WindTransportOffsetXZ;

    /// <summary>True when wind direction is currently driven by live FF14 native weather.shpk VS0 b3.</summary>
    public bool UsingNativeWind => _windSim.UsingNativeWind;

    /// <summary>Latest normalized 3D trajectory vector decoded from weather.shpk VS0 b3.</summary>
    public Vector3 LastNativeTrajectoryDir => _windSim.LastNativeTrajectoryDir;

    private readonly WindRainSimulation _windSim = new();
    private bool _hasInitialGodRayWeather;
    private double _weatherClock;

    public void Update(byte weatherId, float dt) => Update(weatherId, dt, default, false);

    public void Update(byte weatherId, float dt, in NativeRainGeometrySample nativeSample, bool nativeFresh)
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
        _weatherClock += clampedDt;

        // Active precipitation: rises ~2.0s (0.50/s), drops ~1.39s (0.72/s) when rain stops.
        var targetPrecip = IsRaining ? 1f : 0f;
        var precipRate = IsRaining ? 0.50f : 0.72f;
        var precipStep = Math.Clamp(clampedDt * precipRate, 0f, 0.15f);
        LiveRainPrecipitation = LiveRainPrecipitation < targetPrecip
            ? Math.Min(targetPrecip, LiveRainPrecipitation + precipStep)
            : Math.Max(targetPrecip, LiveRainPrecipitation - precipStep);

        // r18 Dynamic rain cadence & unified wind field (native VS0 b3 when fresh + coherent gust turbulence).
        var dynamicTarget = WindRainPreview.At(weatherId, _weatherClock);
        var dynRainTarget = Math.Clamp(dynamicTarget.Rain, 0f, 1f);
        var dynRainStep = Math.Clamp(clampedDt * (dynRainTarget > LiveDynamicRainIntensity ? 0.50f : 0.72f), 0f, 0.15f);
        LiveDynamicRainIntensity = LiveDynamicRainIntensity < dynRainTarget
            ? Math.Min(dynRainTarget, LiveDynamicRainIntensity + dynRainStep)
            : Math.Max(dynRainTarget, LiveDynamicRainIntensity - dynRainStep);
        _windSim.Update(weatherId, clampedDt, in nativeSample, nativeFresh);
        LiveWindXZ = _windSim.GustWindXZ;

        // Runoff follows the storm with a lag. A dry roof cannot discharge a full tank.
        if (IsRaining)
        {
            var target = LiveDynamicRainIntensity * LiveRainPrecipitation;
            var response = target > LiveEaveDrainage ? 0.95f : 0.48f;
            LiveEaveDrainage += (target - LiveEaveDrainage) * (1f - MathF.Exp(-response * clampedDt));
        }
        else
        {
            LiveEaveDrainage = Math.Max(0f, LiveEaveDrainage - 0.16f * clampedDt);
        }

        // Stage 3: Ground standing puddle depth [0..1] (fills with rain intensity, relaxes gently in lulls, drains ~14.7s after rain).
        if (IsRaining)
        {
            var targetPool = Math.Clamp(0.42f + 0.68f * LiveDynamicRainIntensity, 0f, 1f);
            if (LivePuddleLevel < targetPool)
            {
                var fillRate = (0.048f + 0.088f * LiveDynamicRainIntensity) * LiveRainPrecipitation;
                LivePuddleLevel = Math.Min(targetPool, LivePuddleLevel + fillRate * clampedDt);
            }
            else
            {
                LivePuddleLevel = Math.Max(targetPool, LivePuddleLevel - 0.025f * clampedDt);
            }
        }
        else
        {
            LivePuddleLevel = Math.Max(0f, LivePuddleLevel - 0.068f * clampedDt);
        }

        // Stage 4: Porous stone/cobble dampness [0..1] (wets fast, evaporates slowly over ~25s, never drier than standing puddles).
        if (IsRaining)
        {
            LivePorousDampness = Math.Clamp(Math.Max(LivePorousDampness + 0.32f * LiveRainPrecipitation * clampedDt, LivePuddleLevel), 0f, 1f);
        }
        else
        {
            LivePorousDampness = Math.Max(LivePuddleLevel, Math.Max(0f, LivePorousDampness - 0.040f * clampedDt));
        }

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
        LiveEaveDrainage = 0f;
        LivePuddleLevel = 0f;
        LivePorousDampness = 0f;
        LiveDynamicRainIntensity = 0f;
        LiveWindXZ = Vector2.Zero;
        _windSim.Reset();
        LiveRainWetness = 0f;
        LiveSnowCoverage = 0f;
        LiveGodRayWeatherFactor = 1.0f;
        _hasInitialGodRayWeather = false;
        _weatherClock = 0;
    }
}

/// <summary>
/// Non-destructive film grading offsets computed continuously from Eorzea Time (ET) and live weather.
/// Applied only at GPU constant-buffer assembly time so user sliders &amp; saved presets are never mutated.
/// </summary>
public readonly record struct AdaptiveToneResult(
    float TempOffset,
    float TintOffset,
    float SatOffset,
    float ContrastOffset,
    float SplitBoost,
    Vector3 ShadowTint,
    Vector3 HighlightTint,
    Vector3 FogColor,
    float FogDensityScale,
    string MoodLabel);

public static class AdaptiveToneEvaluator
{
    private static float CyclicBell(float hour, float center, float halfWidth)
    {
        var d = MathF.Abs(hour - center);
        if (d > 12f) d = 24f - d;
        var u = Math.Clamp(1f - d / Math.Max(halfWidth, 0.01f), 0f, 1f);
        return u * u * (3f - 2f * u);
    }

    public static AdaptiveToneResult Evaluate(
        float eorzeaHour,
        byte weatherId,
        float liveRainWetness,
        float liveSnowCoverage,
        float strength)
    {
        var h = eorzeaHour % 24f;
        if (h < 0f) h += 24f;

        // Smooth 24-hour cyclic weights (zero sudden jumps at hour boundaries or across 24 -> 0 midnight!)
        var wDawn = CyclicBell(h, 6.0f, 2.2f);
        var wDay = CyclicBell(h, 12.0f, 5.2f);
        var wDusk = CyclicBell(h, 18.0f, 2.4f);
        var wNight = CyclicBell(h, 0.0f, 5.5f);
        var wSum = MathF.Max(wDawn + wDay + wDusk + wNight, 1e-4f);
        wDawn /= wSum;
        wDay /= wSum;
        wDusk /= wSum;
        wNight /= wSum;

        // Base time-of-day cinematic palette (subtle & tasteful)
        var temp = wDawn * 0.06f + wDay * -0.02f + wDusk * 0.16f + wNight * -0.08f;
        var tint = wDawn * 0.02f + wDay * -0.01f + wDusk * 0.02f + wNight * 0.01f;
        var sat = wDawn * 0.03f + wDay * 0.03f + wDusk * 0.05f + wNight * 0.01f;
        var con = wDawn * 0.01f + wDay * 0.02f + wDusk * 0.04f + wNight * 0.05f;
        var split = wDawn * 0.16f + wDay * 0.08f + wDusk * 0.26f + wNight * 0.22f;

        var shadow =
            new Vector3(0.84f, 0.90f, 1.00f) * wDawn +
            new Vector3(0.88f, 0.94f, 1.00f) * wDay +
            new Vector3(0.76f, 0.82f, 0.98f) * wDusk +
            new Vector3(0.72f, 0.82f, 1.00f) * wNight;

        var highlight =
            new Vector3(1.00f, 0.92f, 0.86f) * wDawn +
            new Vector3(1.00f, 0.99f, 0.96f) * wDay +
            new Vector3(1.00f, 0.86f, 0.68f) * wDusk +
            new Vector3(1.00f, 0.94f, 0.84f) * wNight;

        // Sky-matched atmospheric fog color (dusk uses delicate coral-rose instead of murky yellow-olive!)
        var fogColor =
            new Vector3(0.76f, 0.78f, 0.90f) * wDawn +
            new Vector3(0.66f, 0.79f, 0.94f) * wDay +
            new Vector3(0.86f, 0.64f, 0.66f) * wDusk +
            new Vector3(0.14f, 0.22f, 0.38f) * wNight;

        // Weather-aware fog density multiplier: clear skies stay crisp & airy (0.42x), mist/rain/snow add real atmosphere!
        var fogDensityScale = weatherId switch
        {
            1 or 2 => 0.42f,   // Clear / Fair Skies: light translucent aerial perspective only
            3 => 0.82f,        // Clouds
            4 => 1.55f,        // Fog: true thick mist
            5 or 6 or 14 => 0.58f, // Wind / Gales / Heat Waves
            11 or 12 => 1.45f, // Dust / Sandstorms
            17 or 18 or 19 or 20 => 1.15f, // Gloom / Umbral
            _ => 0.70f,
        };
        if (WeatherClassifier.IsRainWeather(weatherId) || weatherId == 9)
            fogDensityScale = MathF.Max(fogDensityScale, 1.18f);
        if (WeatherClassifier.IsSnowWeather(weatherId))
            fogDensityScale = MathF.Max(fogDensityScale, 1.28f);

        var mood = (wDusk >= wDawn && wDusk >= wDay && wDusk >= wNight) ? "黄金日落"
            : (wDawn >= wDay && wDawn >= wNight) ? "清晨朝霞"
            : (wNight >= wDay) ? "星夜微凉"
            : "晴日通透";

        // Smooth weather modulation layered gently over time-of-day
        var rainW = Math.Clamp(liveRainWetness, 0f, 1f);
        var snowW = Math.Clamp(liveSnowCoverage, 0f, 1f);
        var overcastW = (weatherId is 3 or 4) ? 0.55f : (weatherId is 17 or 18 or 19 or 20 ? 0.70f : 0f);
        var heatW = weatherId == 14 ? 0.60f : 0f;

        // Scale weather fog brightness down smoothly at night so nighttime snow/rain/fog stays deep indigo
        // instead of washing bright daytime gray-white haze over starry skies!
        var nightFogLum = 1.0f - wNight * 0.74f;

        if (overcastW > 0.01f)
        {
            temp = temp * (1f - overcastW * 0.65f) - 0.04f * overcastW;
            sat -= 0.04f * overcastW;
            con -= 0.01f * overcastW;
            shadow = Vector3.Lerp(shadow, new Vector3(0.80f, 0.88f, 0.98f), overcastW * 0.55f);
            highlight = Vector3.Lerp(highlight, new Vector3(0.95f, 0.97f, 1.00f), overcastW * 0.55f);
            fogColor = Vector3.Lerp(fogColor, new Vector3(0.70f, 0.76f, 0.84f) * nightFogLum, overcastW * 0.60f);
            if (rainW < 0.25f && snowW < 0.25f)
                mood = weatherId == 4 ? "薄雾柔和" : "阴云微凉";
        }

        if (heatW > 0.01f)
        {
            temp += 0.09f * heatW;
            sat += 0.03f * heatW;
            highlight = Vector3.Lerp(highlight, new Vector3(1.00f, 0.90f, 0.74f), heatW * 0.50f);
            fogColor = Vector3.Lerp(fogColor, new Vector3(0.92f, 0.80f, 0.62f) * nightFogLum, heatW * 0.45f);
            mood = "灼热暖阳";
        }

        if (rainW > 0.01f)
        {
            temp = temp * (1f - rainW * 0.75f) - 0.10f * rainW;
            tint = tint * (1f - rainW * 0.50f) - 0.02f * rainW;
            sat -= 0.06f * rainW;
            con += 0.04f * rainW;
            split = MathF.Max(split, 0.22f * rainW);
            shadow = Vector3.Lerp(shadow, new Vector3(0.72f, 0.85f, 0.98f), rainW * 0.70f);
            highlight = Vector3.Lerp(highlight, new Vector3(0.94f, 0.98f, 1.00f), rainW * 0.65f);
            fogColor = Vector3.Lerp(fogColor, new Vector3(0.42f, 0.52f, 0.64f) * nightFogLum, rainW * 0.75f);
            fogDensityScale = fogDensityScale + (1.18f - fogDensityScale) * rainW * 0.65f;
            if (rainW >= 0.25f)
                mood = "雨幕青灰";
        }

        if (snowW > 0.01f)
        {
            temp = temp * (1f - snowW * 0.70f) - 0.08f * snowW;
            sat -= 0.04f * snowW;
            con += 0.02f * snowW;
            split = MathF.Max(split, 0.18f * snowW);
            shadow = Vector3.Lerp(shadow, new Vector3(0.76f, 0.87f, 1.00f), snowW * 0.65f);
            highlight = Vector3.Lerp(highlight, new Vector3(0.98f, 0.99f, 1.00f), snowW * 0.60f);
            fogColor = Vector3.Lerp(fogColor, new Vector3(0.76f, 0.84f, 0.94f) * nightFogLum, snowW * 0.75f);
            fogDensityScale = fogDensityScale + (1.28f - fogDensityScale) * snowW * 0.65f;
            if (snowW >= 0.25f)
                mood = "雪境清冽";
        }

        var s = Math.Clamp(strength, 0f, 1.5f);
        if (s <= 0.001f)
        {
            return new AdaptiveToneResult(
                0f, 0f, 0f, 0f, 0f,
                new Vector3(0.85f, 0.91f, 1.0f),
                new Vector3(1.0f, 0.96f, 0.90f),
                fogColor,
                fogDensityScale,
                mood);
        }

        return new AdaptiveToneResult(
            TempOffset: Math.Clamp(temp * s, -0.35f, 0.35f),
            TintOffset: Math.Clamp(tint * s, -0.15f, 0.15f),
            SatOffset: Math.Clamp(sat * s, -0.25f, 0.25f),
            ContrastOffset: Math.Clamp(con * s, -0.15f, 0.15f),
            SplitBoost: Math.Clamp(split * s, 0f, 0.45f),
            ShadowTint: shadow,
            HighlightTint: highlight,
            FogColor: fogColor,
            FogDensityScale: fogDensityScale,
            MoodLabel: mood);
    }
}
