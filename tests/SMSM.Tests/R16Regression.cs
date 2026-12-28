using SMSM.Dalamud;

internal static class R16Regression
{
    public static void Run(Action<bool, string> assert)
    {
        Console.WriteLine("\n=== r16: Weather Classification, Precipitation/Wetness Decoupling & Compute Shader Bindings ===");

        // 1. P1-1: Explicit Weather ID whitelist (no false positives on Subterrain, Dust Storms, Meteor Showers, etc.)
        foreach (byte rainId in new byte[] { 7, 8, 10, 62, 64, 210 })
            assert(WeatherClassifier.IsRainWeather(rainId), $"r16 WeatherId {rainId} classified as Rain");

        foreach (byte snowId in new byte[] { 15, 16 })
        {
            assert(WeatherClassifier.IsSnowWeather(snowId), $"r16 WeatherId {snowId} classified as Snow");
            assert(!WeatherClassifier.IsRainWeather(snowId), $"r16 WeatherId {snowId} does NOT trigger Rain");
        }

        // Known false-positive traps from substring matching:
        // 1=Clear, 2=Fair, 9=Thunder, 11=Dust Storms, 12=Sandstorms, 22=Storm Clouds, 66=Dragonstorms,
        // 68=Subterrain ("rain"!), 112=Geostorms, 134=Umbral Duststorms, 137=Starshower, 144=Firestorms,
        // 149=Astromagnetic Storms, 194=Meteor Showers, 202=Glass Storms
        foreach (byte nonRainId in new byte[] { 1, 2, 9, 11, 12, 22, 66, 68, 112, 134, 137, 144, 149, 194, 195, 202 })
            assert(!WeatherClassifier.IsRainWeather(nonRainId), $"r16 WeatherId {nonRainId} does NOT falsely trigger Rain");

        // 2. P2-1: Active precipitation decouples from slow-evaporating surface wetness
        var wt = new WeatherStateTracker();
        for (var i = 0; i < 60; i++)
            wt.Update(7, 0.1f); // 6s of Rain
        assert(wt.IsRaining && wt.LiveRainPrecipitation >= 0.99f && wt.LiveRainWetness >= 0.99f,
            "r16 Rain saturates both LiveRainPrecipitation and LiveRainWetness");

        for (var i = 0; i < 20; i++)
            wt.Update(2, 0.1f); // 2s of Fair skies after rain stops
        assert(!wt.IsRaining && wt.LiveRainPrecipitation <= 0.01f,
            "r16 Rain stopping clears LiveRainPrecipitation within ~2s");
        assert(wt.LiveRainWetness > 0.65f,
            "r16 Surface wetness lingers after rain stops so puddles evaporate gradually");

        wt.OnTerritoryChanged();
        assert(wt.LiveRainPrecipitation == 0f && wt.LiveRainWetness == 0f,
            "r16 Territory change clears stale precipitation and wetness");

        // Sunny manual wetness preview must NOT spawn falling lens raindrops or raindrop splash ripples
        var cfg = new Configuration();
        cfg.ApplyDefaultPreset();
        cfg.SsrEnabled = true;
        cfg.SsrManualWetness = 0.85f;
        cfg.RainRipplesEnabled = true;
        cfg.RainRippleStrength = 1.0f;
        cfg.LensRaindropsEnabled = true;
        cfg.LensRaindropStrength = 1.0f;

        IniParamsBuffer.FromConfiguration(
            cfg,
            SceneMode.Normal,
            liveRainWetness: 0f,
            trackedTargetDistance: null,
            out _,
            out _,
            out _,
            out var studioDryManual,
            out _,
            out var ssrDryManual,
            out _,
            liveRainPrecipitation: 0f);

        assert(ssrDryManual.Wetness >= 0.84f, "r16 Sunny manual wetness still drives wet surface reflections");
        assert(studioDryManual.LensRainAmount == 0f, "r16 Sunny manual wetness does NOT drive falling lens raindrops");
        assert(ssrDryManual.RippleStrength == 0f, "r16 Sunny manual wetness does NOT drive raindrop splash ripples");

        // Post-rain drying puddles (wetness=0.7, precip=0.0): puddles remain reflective, no new falling drops/ripples
        cfg.SsrManualWetness = 0f;
        IniParamsBuffer.FromConfiguration(
            cfg,
            SceneMode.Normal,
            liveRainWetness: 0.70f,
            trackedTargetDistance: null,
            out _,
            out _,
            out _,
            out var studioDrying,
            out _,
            out var ssrDrying,
            out _,
            liveRainPrecipitation: 0f);

        assert(ssrDrying.Wetness >= 0.69f, "r16 Post-rain drying puddles remain reflective");
        assert(studioDrying.LensRainAmount == 0f, "r16 Post-rain drying puddles stop lens raindrops");
        assert(ssrDrying.RippleStrength == 0f, "r16 Post-rain drying puddles stop raindrop ripples");

        // Active rain (wetness=0.8, precip=1.0): enables lens raindrops and splash ripples
        IniParamsBuffer.FromConfiguration(
            cfg,
            SceneMode.Normal,
            liveRainWetness: 0.80f,
            trackedTargetDistance: null,
            out _,
            out _,
            out _,
            out var studioRaining,
            out _,
            out var ssrRaining,
            out _,
            liveRainPrecipitation: 1.0f);

        assert(studioRaining.LensRainAmount >= 0.99f, "r16 Active rain drives lens raindrops");
        assert(ssrRaining.RippleStrength >= 0.99f, "r16 Active rain drives raindrop ripples");

        // 3. P2-2: GpuTimingSnapshot carries dedicated FroxelMs and SsrMs fields
        var timing = new GpuTimingSnapshot(StudioMs: 0.25, DofMs: 0.15, SsgiMs: 0.40, BloomMs: 0.10, TotalMs: 1.20, FroxelMs: 0.12, SsrMs: 0.18);
        assert(Math.Abs(timing.FroxelMs - 0.12) < 1e-6 && Math.Abs(timing.SsrMs - 0.18) < 1e-6,
            "r16 GpuTimingSnapshot tracks FroxelMs and SsrMs separately from StudioMs and BloomMs");

        // 4. P2-4: Compiled r16 Compute Shader DXBC reflection & resource slot verification
        var repoRoot = FindRepoRoot();
        var shaderDir = Path.Combine(repoRoot, "src", "SMSM.Dalamud", "Shaders");

        VerifyComputeShader(assert, Path.Combine(shaderDir, "froxel_fog_compute.bin"), "froxel_fog_compute.bin",
            expectedBindings: ["b0=", "b1=", "u0="]);
        VerifyComputeShader(assert, Path.Combine(shaderDir, "ssr_compute.bin"), "ssr_compute.bin",
            expectedBindings: ["b0=", "b1=", "b2=", "t0=", "t1=", "t2=", "t3=", "t4=", "t5=ShaderTypeTable", "u0="]);
        VerifyComputeShader(assert, Path.Combine(shaderDir, "studio_fx_compute.bin"), "studio_fx_compute.bin",
            expectedBindings: ["b0=", "b1=", "b2=", "b4=RoofMatrixCb", "b5=RoofMatParamCb", "t0=", "t1=", "t2=", "t3=", "t4=", "t5=ShaderTypeTable", "t6=", "t7=FroxelTex", "t8=RoofMapTex", "u0="]);
    }

    private static void VerifyComputeShader(
        Action<bool, string> assert,
        string path,
        string label,
        string[] expectedBindings)
    {
        assert(File.Exists(path), $"r16 compiled shader exists: {label}");
        if (!File.Exists(path))
            return;

        var bytes = File.ReadAllBytes(path);
        var ok = DxbcInspector.TryInspectLayout(bytes, out _);
        assert(ok, $"r16 DXBC RDEF parses cleanly: {label}");
        var named = DxbcInspector.ExtractNamedBindings(bytes);
        foreach (var exp in expectedBindings)
            assert(named.Any(n => n.StartsWith(exp, StringComparison.Ordinal)), $"r16 {label} binds expected {exp.TrimEnd('=')}");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "SMSM.Dalamud", "Shaders")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
