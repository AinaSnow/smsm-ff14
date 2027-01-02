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
        assert(wt.CurrentWeatherId == 0 && !wt.IsRaining && !wt.IsSnowing,
            "R16-F04 Territory change clears stale weather classification (ID/IsRaining/IsSnowing)");

        // R16-F04: Snow zone -> Territory change clears IsSnowing too
        var snowWt = new WeatherStateTracker();
        snowWt.Update(15, 0.1f);
        assert(snowWt.IsSnowing && snowWt.CurrentWeatherId == 15, "R16-F04 Snow zone sets IsSnowing");
        snowWt.OnTerritoryChanged();
        assert(!snowWt.IsSnowing && snowWt.CurrentWeatherId == 0, "R16-F04 Territory change clears IsSnowing");

        // R16-F01 & R16-F02: Frame-rate independent timing across 30/60/120/144/240 FPS + zero/negative dt
        {
            var zeroWt = new WeatherStateTracker();
            zeroWt.Update(7, 0f);
            assert(zeroWt.IsRaining && zeroWt.CurrentWeatherId == 7 && zeroWt.LiveRainPrecipitation == 0f && zeroWt.LiveRainWetness == 0f,
                "R16-F01 dt=0 updates weather classification without changing intensities");

            zeroWt.Update(7, -0.5f);
            assert(zeroWt.LiveRainPrecipitation == 0f && zeroWt.LiveRainWetness == 0f,
                "R16-F01 negative dt leaves intensities unchanged");

            const double expectedWetUp = 1.0 / 0.22;    // ~4.545s
            const double expectedWetDown = 1.0 / 0.11;  // ~9.091s
            const double expectedPrecipUp = 1.0 / 0.50; // 2.000s
            const double expectedPrecipDown = 1.0 / 0.72; // ~1.389s

            foreach (var fps in new[] { 30, 60, 120, 144, 240 })
            {
                var dt = 1f / fps;
                var tol = 2.0 / fps + 0.002;
                var t = new WeatherStateTracker();

                int pUpTicks = 0, wUpTicks = 0;
                for (var step = 1; step <= fps * 15; step++)
                {
                    t.Update(7, dt);
                    if (pUpTicks == 0 && t.LiveRainPrecipitation >= 1f) pUpTicks = step;
                    if (wUpTicks == 0 && t.LiveRainWetness >= 1f) { wUpTicks = step; break; }
                }

                int pDownTicks = 0, wDownTicks = 0;
                for (var step = 1; step <= fps * 15; step++)
                {
                    t.Update(2, dt);
                    if (pDownTicks == 0 && t.LiveRainPrecipitation <= 0f) pDownTicks = step;
                    if (wDownTicks == 0 && t.LiveRainWetness <= 0f) { wDownTicks = step; break; }
                }

                var wUpSec = wUpTicks / (double)fps;
                var wDownSec = wDownTicks / (double)fps;
                var pUpSec = pUpTicks / (double)fps;
                var pDownSec = pDownTicks / (double)fps;

                assert(Math.Abs(wUpSec - expectedWetUp) <= tol,
                    $"R16-F02 {fps} FPS dry->wet {wUpSec:F3}s within 2 frames of {expectedWetUp:F3}s");
                assert(Math.Abs(wDownSec - expectedWetDown) <= tol,
                    $"R16-F02 {fps} FPS wet->dry {wDownSec:F3}s within 2 frames of {expectedWetDown:F3}s");
                assert(Math.Abs(pUpSec - expectedPrecipUp) <= tol,
                    $"R16-F02 {fps} FPS precip rise {pUpSec:F3}s within 2 frames of {expectedPrecipUp:F3}s");
                assert(Math.Abs(pDownSec - expectedPrecipDown) <= tol,
                    $"R16-F02 {fps} FPS precip fall {pDownSec:F3}s within 2 frames of {expectedPrecipDown:F3}s");
            }
        }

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

        // 3.5. F06 / F07 / F09: On-demand PreWaterDepth copy gate & strict fresh-frame capture-sequence pairing
        {
            var pw = new PreWaterDepthTracker();
            // Normal / roof / MatID modes (needSnapshot=false) must NEVER copy depth (F06)
            assert(!pw.ShouldCopy(needSnapshot: false, isPriorityLighting: true),
                "F06 Normal/non-snow-mask priority lighting does NOT request PreWaterDepth copy");
            assert(!pw.ShouldCopy(needSnapshot: false, isPriorityLighting: false),
                "F06 Normal auto capture does NOT request PreWaterDepth copy");
            assert(pw.CopyCount == 0 && !pw.IsPairedWith(1, freshGBuffer: true, canUse3D: true, needSnapshot: false),
                "F06 CopyCount remains 0 and unpaired when PreWaterDepth is not requested");

            // Required F07 regression sequence: Priority (seq=1) -> 3x Auto (seq=2,3,4) -> Priority (seq=5)
            assert(pw.ShouldCopy(needSnapshot: true, isPriorityLighting: true),
                "F07 Priority lighting requests PreWaterDepth copy in snow mask mode");
            pw.RecordCopySuccess(1);
            assert(pw.CopyCount == 1 && pw.IsPairedWith(1, freshGBuffer: true, canUse3D: true, needSnapshot: true),
                "F07 Frame 1 priority capture pairs cleanly with seq=1");

            // Verify canUse3D=false while snapshot is STILL valid (before Invalidate)
            assert(!pw.IsPairedWith(1, freshGBuffer: true, canUse3D: false, needSnapshot: true),
                "F07 canUse3D=false rejects pairing even when snapshot is still valid");

            // Frame 2..4: Auto-capture replaces live depth while camera moves -> must NEVER pair with stale seq=1!
            for (uint autoSeq = 2; autoSeq <= 4; autoSeq++)
            {
                assert(!pw.ShouldCopy(needSnapshot: true, isPriorityLighting: false),
                    $"F07 Frame {autoSeq} auto capture does not copy PreWaterDepth");
                assert(!pw.IsPairedWith(autoSeq, freshGBuffer: true, canUse3D: true, needSnapshot: true),
                    $"F07 Frame {autoSeq} auto capture rejects stale PreWaterDepth snapshot from seq=1");
            }

            // Frame 5: Priority lighting resumes -> new snapshot pairs cleanly
            assert(pw.ShouldCopy(needSnapshot: true, isPriorityLighting: true),
                "F07 Frame 5 resumed priority capture requests PreWaterDepth copy");
            pw.RecordCopySuccess(5);
            assert(pw.CopyCount == 2 && pw.IsPairedWith(5, freshGBuffer: true, canUse3D: true, needSnapshot: true),
                "F07 Frame 5 resumed priority capture pairs cleanly with seq=5");

            // F09 required regression sequence: Priority (seq=7) -> 2 missed capture frames (freshGBuffer=false, canUse3D=true) -> resumed Priority (seq=8)
            pw.RecordCopySuccess(7);
            assert(pw.IsPairedWith(7, freshGBuffer: true, canUse3D: true, needSnapshot: true),
                "F09 Priority capture seq=7 pairs when freshGBuffer=true");
            assert(!pw.IsPairedWith(7, freshGBuffer: false, canUse3D: true, needSnapshot: true),
                "F09 Missed capture frame 1 (within 2-frame general 3D grace) rejects stale PreWaterDepth snapshot");
            assert(!pw.IsPairedWith(7, freshGBuffer: false, canUse3D: true, needSnapshot: true),
                "F09 Missed capture frame 2 (within 2-frame general 3D grace) rejects stale PreWaterDepth snapshot");
            assert(!pw.IsPairedWith(7, freshGBuffer: false, canUse3D: false, needSnapshot: true),
                "F09 Missed capture frame 3 (grace expired) rejects stale PreWaterDepth snapshot");
            pw.RecordCopySuccess(8);
            assert(pw.IsPairedWith(8, freshGBuffer: true, canUse3D: true, needSnapshot: true),
                "F09 Resumed priority capture seq=8 pairs cleanly again");

            // Mode exit / territory change invalidates immediately
            pw.Invalidate();
            assert(!pw.IsPairedWith(8, freshGBuffer: true, canUse3D: true, needSnapshot: true),
                "F07 Invalidate immediately unpairs PreWaterDepth snapshot");
        }

        // 3.6. F10: SnowMaskDiagnosticSnapshot single source of truth & exact shader-color text alignment
        {
            var notReq = new SnowMaskDiagnosticSnapshot(false, false, false, false, false, false);
            assert(notReq.FormatStatusText().Contains("未请求", StringComparison.Ordinal),
                "F10 Probe off reports '未请求' instead of missing water snapshot");
            assert(SnowMaskDiagnosticSnapshot.FromBits(notReq.ToBits()) == notReq,
                "F10 Bitmask round-trip preserves unrequested state");

            var waiting = new SnowMaskDiagnosticSnapshot(true, false, false, false, false, false);
            assert(!waiting.IsComplete && waiting.FormatStatusText().Contains("等待", StringComparison.Ordinal),
                "F10 Requested before 3D dispatch reports waiting state");

            var missingSttOnly = new SnowMaskDiagnosticSnapshot(true, true, HasMaterialBuffer: true, HasShaderTypeTable: false, HasRoofMap: true, HasWaterCompareDepth: true);
            assert(!missingSttOnly.HasValidMaterialClassify && !missingSttOnly.IsComplete,
                "F10 Material present without ShaderTypeTable is NOT complete");
            assert(missingSttOnly.FormatStatusText() == "缺材质分类表(黄)",
                "F10 Missing ShaderTypeTable reports yellow diagnostic matching shader");
            assert(SnowMaskDiagnosticSnapshot.FromBits(missingSttOnly.ToBits()) == missingSttOnly,
                "F10 Bitmask round-trip preserves missing-ShaderTypeTable state");

            var missingWater = new SnowMaskDiagnosticSnapshot(true, true, HasMaterialBuffer: true, HasShaderTypeTable: true, HasRoofMap: true, HasWaterCompareDepth: false);
            assert(!missingWater.IsComplete && missingWater.FormatStatusText() == "缺水面快照(青)",
                "F10 Missing water snapshot reports cyan diagnostic matching shader");

            var allReady = new SnowMaskDiagnosticSnapshot(true, true, HasMaterialBuffer: true, HasShaderTypeTable: true, HasRoofMap: true, HasWaterCompareDepth: true);
            assert(allReady.IsComplete && allReady.FormatStatusText() == "四项齐全",
                "F10 All four dispatched inputs ready reports '四项齐全'");
            assert(SnowMaskDiagnosticSnapshot.FromBits(allReady.ToBits()) == allReady,
                "F10 Bitmask round-trip preserves all-ready state");
        }

        // 3.7. r16 Preset calibration & performance preset isolation
        {
            var perf = new Configuration();
            perf.ApplyPerformancePreset();
            assert(!perf.GodRayEnabled && !perf.FroxelFogEnabled && !perf.RainRipplesEnabled &&
                   !perf.LensRaindropsEnabled && !perf.ObjectMotionBlurEnabled && !perf.ContactShadowEnabled &&
                   !perf.AutoSnowAccumulationEnabled && perf.ManualSnowCoverage == 0f,
                "r16/r17 Performance preset disables all heavy r13-r17 effects");

            var suite = new Configuration();
            suite.InstallOfficialEnvPresetSuite();
            assert(suite.SavedPresets.TryGetValue("官方·晴日通透", out var dayCode) &&
                   suite.TryDeserializeShareCode(dayCode!, out var dayCfg) &&
                   dayCfg != null && dayCfg.GodRayEnabled && dayCfg.FroxelFogEnabled && !dayCfg.LensRaindropsEnabled,
                "r16 Official Day preset enables calibrated GodRays + Froxel and keeps lens raindrops off");
            assert(suite.SavedPresets.TryGetValue("官方·雨夜镜面", out var rainCode) &&
                   suite.TryDeserializeShareCode(rainCode!, out var rainCfg) &&
                   rainCfg != null && !rainCfg.GodRayEnabled && rainCfg.FroxelFogEnabled &&
                   rainCfg.RainRipplesEnabled && rainCfg.LensRaindropsEnabled,
                "r16 Official Rain preset enables Froxel + RainRipples + Roof-Aware LensRaindrops");
        }

        // 3.8. r17 4-Pillar Physical Thin Snow: WeatherStateTracker accumulation/melt + on-demand PreWaterDepth gating
        {
            var wSnow = new WeatherStateTracker();
            // Snow (#15) ramps smoothly toward ~0.78 and stays independent of rain
            for (var i = 0; i < 600; i++)
                wSnow.Update(15, 1f / 60f);
            assert(wSnow.IsSnowing && !wSnow.IsRaining && MathF.Abs(wSnow.LiveSnowCoverage - 0.78f) < 0.02f && wSnow.LiveRainWetness == 0f,
                "r17 Snow (#15) settles cleanly to ~0.78 coverage with zero rain leakage");

            // Blizzard (#16) ramps to full 1.0 coverage
            for (var i = 0; i < 300; i++)
                wSnow.Update(16, 1f / 60f);
            assert(wSnow.IsSnowing && wSnow.LiveSnowCoverage >= 0.99f,
                "r17 Blizzard (#16) ramps cleanly to 1.0 coverage");

            // Clear weather melts snow smoothly back to 0
            for (var i = 0; i < 900; i++)
                wSnow.Update(1, 1f / 60f);
            assert(!wSnow.IsSnowing && wSnow.LiveSnowCoverage <= 0.001f,
                "r17 Clear weather melts LiveSnowCoverage back to 0");

            // Territory change clears snow coverage immediately
            wSnow.Update(16, 0.25f);
            wSnow.OnTerritoryChanged();
            assert(!wSnow.IsSnowing && wSnow.LiveSnowCoverage == 0f,
                "r17 OnTerritoryChanged clears LiveSnowCoverage immediately");

            // On-demand PreWaterDepth gating (F06 preserved!):
            // Sunny weather with AutoSnow=true and ManualSnow=0 -> SnowAccumulationAmount=0 -> NeedsPreWaterDepth=false (0 copies!)
            var snowCfg = new Configuration();
            snowCfg.ApplyDefaultPreset();
            IniParamsBuffer.FromConfiguration(
                snowCfg, SceneMode.Normal, liveRainWetness: 0f, trackedTargetDistance: null,
                out _, out _, out _, out var studioClear, out _, out _, out _,
                liveRainPrecipitation: 0f, liveSnowCoverage: 0f);
            assert(studioClear.SnowAccumulationAmount == 0f && !studioClear.NeedsPreWaterDepth,
                "r17 Clear weather keeps SnowAccumulationAmount=0 and NeedsPreWaterDepth=false (0 depth copies)");

            // Active snow -> NeedsPreWaterDepth=true
            IniParamsBuffer.FromConfiguration(
                snowCfg, SceneMode.Normal, liveRainWetness: 0f, trackedTargetDistance: null,
                out _, out _, out _, out var studioSnowing, out _, out _, out _,
                liveRainPrecipitation: 0f, liveSnowCoverage: 0.78f);
            assert(studioSnowing.SnowAccumulationAmount > 0.45f && studioSnowing.NeedsPreWaterDepth,
                "r17 Active snow drives SnowAccumulationAmount and enables on-demand PreWaterDepth");

            // Duty mode with AutoDisableSsgiInDuty=true disables heavy FX & PreWaterDepth copy for max FPS
            IniParamsBuffer.FromConfiguration(
                snowCfg, SceneMode.Duty, liveRainWetness: 0f, trackedTargetDistance: null,
                out _, out _, out _, out var studioDuty, out _, out _, out _,
                liveRainPrecipitation: 0f, liveSnowCoverage: 1.0f);
            assert(studioDuty.SnowAccumulationAmount == 0f && !studioDuty.NeedsPreWaterDepth,
                "r17 Duty mode suppresses snow accumulation and PreWaterDepth copying when AutoDisableSsgiInDuty=true");

            // Duty/Eureka mode with AutoDisableSsgiInDuty=false MUST respect user choice and keep Snow/SSR/Froxel/SSSS active!
            var eurekaCfg = new Configuration();
            eurekaCfg.ApplyDefaultPreset();
            eurekaCfg.AutoDisableSsgiInDuty = false;
            eurekaCfg.SsrEnabled = true;
            eurekaCfg.FroxelFogEnabled = true;
            IniParamsBuffer.FromConfiguration(
                eurekaCfg, SceneMode.Duty, liveRainWetness: 0f, trackedTargetDistance: null,
                out _, out var ssgiEureka, out _, out var studioEureka, out _, out var ssrEureka, out _,
                liveRainPrecipitation: 0f, liveSnowCoverage: 1.0f);
            assert(ssgiEureka.Enabled && ssrEureka.Enabled && studioEureka.FroxelFogEnabled &&
                   studioEureka.SsssEnabled && studioEureka.SnowAccumulationAmount > 0.5f,
                "r17 Duty/Eureka keeps SSGI, SSR, Froxel, SSSS, and Snow active when user unchecks duty auto-disable");

            // Nighttime snow fog stays deep winter indigo (not bright daytime milky white!)
            var snowNoonFog = AdaptiveToneEvaluator.Evaluate(12f, 15, 0f, 1f, 1f).FogColor;
            var snowNightFog = AdaptiveToneEvaluator.Evaluate(0f, 15, 0f, 1f, 1f).FogColor;
            assert(snowNightFog.Z < snowNoonFog.Z * 0.55f && snowNightFog.X < 0.30f,
                "r17 Nighttime snow fog scales down brightness to deep indigo instead of milky haze");

            // 3.9. r17 Weather-Aware God Rays: rain/snow/storms suppress shafts, clear/clouds scale smoothly
            assert(WeatherClassifier.GetGodRayWeatherFactor(1) == 1.0f && WeatherClassifier.GetGodRayWeatherFactor(2) == 1.0f,
                "r17 Clear/Fair Skies allow full God Rays");
            assert(WeatherClassifier.GetGodRayWeatherFactor(3) > 0.30f && WeatherClassifier.GetGodRayWeatherFactor(3) < 0.50f,
                "r17 Clouds soften God Rays to crepuscular levels");
            assert(WeatherClassifier.GetGodRayWeatherFactor(7) == 0f && WeatherClassifier.GetGodRayWeatherFactor(8) == 0f &&
                   WeatherClassifier.GetGodRayWeatherFactor(15) == 0f && WeatherClassifier.GetGodRayWeatherFactor(16) == 0f &&
                   WeatherClassifier.GetGodRayWeatherFactor(17) == 0f,
                "r17 Rain, Showers, Snow, Blizzard, and Gloom completely suppress fake sun God Rays");

            var wGr = new WeatherStateTracker();
            wGr.Update(7, 1f / 60f); // First update in a rainy zone snaps immediately to 0
            assert(wGr.LiveGodRayWeatherFactor == 0f,
                "r17 Entering a rainy zone snaps LiveGodRayWeatherFactor immediately to 0");
            wGr.Update(1, 0.25f); // Live transition to clear fades smoothly instead of popping to 1.0 in one frame
            assert(wGr.LiveGodRayWeatherFactor > 0.01f && wGr.LiveGodRayWeatherFactor < 0.5f,
                "r17 Weather clearing smoothly ramps LiveGodRayWeatherFactor up");
            for (var i = 0; i < 60; i++)
                wGr.Update(1, 0.1f);
            assert(wGr.LiveGodRayWeatherFactor >= 0.99f,
                "r17 Sustained clear weather settles LiveGodRayWeatherFactor to 1.0");

            IniParamsBuffer.FromConfiguration(
                snowCfg, SceneMode.Normal, liveRainWetness: 1f, trackedTargetDistance: null,
                out _, out _, out _, out _, out var bloomRain, out _, out _,
                liveRainPrecipitation: 1f, liveSnowCoverage: 0f, liveGodRayWeatherFactor: 0f);
            assert(bloomRain.GodRayIntensity == 0f,
                "r17 IniParamsBuffer zeroes GodRayIntensity when liveGodRayWeatherFactor is 0");

            // 3.10. r17 Continuous ET & Weather Adaptive Film Tone
            var toneZero = AdaptiveToneEvaluator.Evaluate(18f, 1, 0f, 0f, 0f);
            assert(toneZero.TempOffset == 0f && toneZero.SplitBoost == 0f,
                "r17 AdaptiveTone strength=0 yields exact zero offsets");

            var toneDusk = AdaptiveToneEvaluator.Evaluate(18f, 1, 0f, 0f, 1f);
            var toneNight = AdaptiveToneEvaluator.Evaluate(0f, 1, 0f, 0f, 1f);
            var toneRain = AdaptiveToneEvaluator.Evaluate(12f, 7, 1f, 0f, 1f);
            var toneSnow = AdaptiveToneEvaluator.Evaluate(12f, 15, 0f, 1f, 1f);
            assert(toneDusk.TempOffset > 0.10f && toneDusk.MoodLabel == "黄金日落",
                "r17 AdaptiveTone warms dusk golden hour");
            assert(toneNight.TempOffset < -0.04f && toneNight.MoodLabel == "星夜微凉",
                "r17 AdaptiveTone cools midnight while preserving warm lamp highlights");
            assert(toneRain.TempOffset < -0.06f && toneRain.SatOffset < 0f && toneRain.MoodLabel == "雨幕青灰",
                "r17 AdaptiveTone shifts rain toward cool slate mood");
            assert(toneSnow.TempOffset < -0.05f && toneSnow.MoodLabel == "雪境清冽",
                "r17 AdaptiveTone shifts snow toward crisp winter air");

            // Midnight 23.99 -> 0.01 wrap continuity
            var beforeMid = AdaptiveToneEvaluator.Evaluate(23.99f, 1, 0f, 0f, 1f);
            var afterMid = AdaptiveToneEvaluator.Evaluate(0.01f, 1, 0f, 0f, 1f);
            assert(MathF.Abs(beforeMid.TempOffset - afterMid.TempOffset) < 0.005f,
                "r17 AdaptiveTone wraps seamlessly across midnight without jumps");

            // Non-destructive application: Configuration sliders remain untouched
            snowCfg.AdaptiveToneEnabled = true;
            snowCfg.AdaptiveToneStrength = 1.0f;
            snowCfg.ColorTemp = 0f;
            IniParamsBuffer.FromConfiguration(
                snowCfg, SceneMode.Normal, liveRainWetness: 0f, trackedTargetDistance: null,
                out _, out _, out _, out _, out _, out _, out var filmDusk,
                liveRainPrecipitation: 0f, liveSnowCoverage: 0f, liveGodRayWeatherFactor: 1f,
                eorzeaHour: 18f, weatherId: 1);
            assert(filmDusk.ColorTemp > 0.10f && snowCfg.ColorTemp == 0f,
                "r17 AdaptiveTone shifts FilmGrading non-destructively without mutating Configuration");

            // 3.11. r17 Adaptive Fog & 6-Scene Official Preset Suite (Dawn / Day / Dusk / Night / Rain / Snow)
            var fogClearDusk = AdaptiveToneEvaluator.Evaluate(17.9f, 1, 0f, 0f, 1f);
            var fogMist = AdaptiveToneEvaluator.Evaluate(12f, 4, 0f, 0f, 1f);
            assert(fogClearDusk.FogDensityScale < 0.50f && fogMist.FogDensityScale > 1.40f,
                "r17 AdaptiveFog keeps clear sunset translucent (<0.5x) while boosting real Fog weather (>1.4x)");
            assert(fogClearDusk.FogColor.X > fogClearDusk.FogColor.Y && fogClearDusk.FogColor.Z >= fogClearDusk.FogColor.Y,
                "r17 AdaptiveFog dusk uses coral-rose sunset tint instead of murky yellow-olive");

            var suite6 = new Configuration();
            suite6.InstallOfficialEnvPresetSuite();
            assert(suite6.SavedPresets.ContainsKey("官方·清晨朝霞") && suite6.SavedPresets.ContainsKey("官方·雪境冬日") &&
                   suite6.SavedPresets.ContainsKey("官方·薄雾幽林") && suite6.SavedPresets.ContainsKey("官方·异界星海") &&
                   suite6.PresetForDawn == "官方·清晨朝霞" && suite6.PresetForSnow == "官方·雪境冬日" &&
                   suite6.PresetForFog == "官方·薄雾幽林" && suite6.PresetForExotic == "官方·异界星海",
                "r17 Official 8-scene suite installs and binds Dawn, Snow, Fog, and Exotic presets alongside Day/Dusk/Night/Rain");

            assert(WeatherClassifier.IsExoticEnvironment(961, 1) && WeatherClassifier.IsExoticEnvironment(960, 2) &&
                   WeatherClassifier.IsExoticEnvironment(129, 149) && WeatherClassifier.GetGodRayWeatherFactor(149) == 0f,
                "r17 Exotic detector recognizes Ultima Thule (961), Mare Lamentorum (960), and Astromagnetic Storms (#149) and zeroes fake sun GodRays");

            // Verify ApplyDefaultPreset cleanly resets LUT, Studio Rig lights, Halation, and ManualSnowCoverage
            var dirtyCfg = new Configuration();
            dirtyCfg.ApplyCinemaPortraitPreset();
            dirtyCfg.LutEnabled = true;
            dirtyCfg.BuiltInLutIndex = 3;
            dirtyCfg.StudioRigEnabled = true;
            dirtyCfg.RigLight0Enabled = true;
            dirtyCfg.ManualSnowCoverage = 0.8f;
            dirtyCfg.ApplyDefaultPreset();
            assert(!dirtyCfg.LutEnabled && dirtyCfg.BuiltInLutIndex == 0 && !dirtyCfg.StudioRigEnabled &&
                   !dirtyCfg.RigLight0Enabled && dirtyCfg.ManualSnowCoverage == 0f && dirtyCfg.BloomEnabled && dirtyCfg.FroxelFogEnabled,
                "r17 ApplyDefaultPreset completely resets LUT/RigLights/ManualSnow and enables crisp airy defaults");

            var freshCfg = new Configuration();
            freshCfg.ApplyFreshAnimePreset();
            assert(freshCfg.ColorTemp < 0f && freshCfg.Saturation > 1.05f && freshCfg.Vignette == 0f && freshCfg.FilmGrain == 0f,
                "r17 ApplyFreshAnimePreset configures clean airy anime look with zero vignette/grain");

            var ev6 = new PresetRuleEvaluator();
            var dDawn = ev6.Evaluate(new PresetRuleInputs(
                false, false, "", false, 0, new Dictionary<uint, string>(),
                true, false, 6.2f, suite6.PresetForDay, suite6.PresetForDusk, suite6.PresetForNight, suite6.PresetForRain,
                suite6.SavedPresets, PresetForDawn: suite6.PresetForDawn, IsSnowing: false, PresetForSnow: suite6.PresetForSnow));
            assert(dDawn.Kind == PresetRuleActionKind.ApplyPreset && dDawn.PresetName == "官方·清晨朝霞",
                "r17 PresetRuleEvaluator selects Dawn preset at ET 06:12");

            var dSnow = ev6.Evaluate(new PresetRuleInputs(
                false, false, "", false, 0, new Dictionary<uint, string>(),
                true, false, 12.0f, suite6.PresetForDay, suite6.PresetForDusk, suite6.PresetForNight, suite6.PresetForRain,
                suite6.SavedPresets, PresetForDawn: suite6.PresetForDawn, IsSnowing: true, PresetForSnow: suite6.PresetForSnow));
            assert(dSnow.Kind == PresetRuleActionKind.ApplyPreset && dSnow.PresetName == "官方·雪境冬日",
                "r17 PresetRuleEvaluator prioritizes Snow preset during snowy weather");

            var dFog = ev6.Evaluate(new PresetRuleInputs(
                false, false, "", false, 0, new Dictionary<uint, string>(),
                true, false, 12.0f, suite6.PresetForDay, suite6.PresetForDusk, suite6.PresetForNight, suite6.PresetForRain,
                suite6.SavedPresets, PresetForDawn: suite6.PresetForDawn, IsSnowing: false, PresetForSnow: suite6.PresetForSnow,
                IsFoggy: true, PresetForFog: suite6.PresetForFog));
            assert(dFog.Kind == PresetRuleActionKind.ApplyPreset && dFog.PresetName == "官方·薄雾幽林",
                "r17 PresetRuleEvaluator selects Fog preset during Fog weather (#4)");

            var dExotic = ev6.Evaluate(new PresetRuleInputs(
                false, false, "", false, 961, new Dictionary<uint, string>(),
                true, false, 7.57f, suite6.PresetForDay, suite6.PresetForDusk, suite6.PresetForNight, suite6.PresetForRain,
                suite6.SavedPresets, PresetForDawn: suite6.PresetForDawn, IsSnowing: false, PresetForSnow: suite6.PresetForSnow,
                IsFoggy: false, PresetForFog: suite6.PresetForFog, IsExotic: true, PresetForExotic: suite6.PresetForExotic));
            assert(dExotic.Kind == PresetRuleActionKind.ApplyPreset && dExotic.PresetName == "官方·异界星海",
                "r17 PresetRuleEvaluator selects Exotic preset in Ultima Thule (ET 07:34) instead of daytime blue-sky preset");

            // Cutscene classifier: genuine cutscenes hide HUD; flight/transit locks with visible HUD or loading screens never trigger letterbox
            assert(CutsceneStateClassifier.IsCinematicCutscene(watchingCutscene: true, watchingCutscene78: false, betweenAreas: false, gameplayHudVisible: false),
                "r17 Standard story cutscene with hidden HUD triggers cinema mode");
            assert(CutsceneStateClassifier.IsCinematicCutscene(watchingCutscene: false, watchingCutscene78: true, betweenAreas: false, gameplayHudVisible: false),
                "r17 WatchingCutscene78 with hidden HUD triggers cinema mode");
            assert(!CutsceneStateClassifier.IsCinematicCutscene(watchingCutscene: false, watchingCutscene78: false, betweenAreas: false, gameplayHudVisible: false),
                "r17 OccupiedInCutSceneEvent alone without WatchingCutscene never triggers cinema mode");
            assert(!CutsceneStateClassifier.IsCinematicCutscene(watchingCutscene: true, watchingCutscene78: true, betweenAreas: false, gameplayHudVisible: true),
                "r17 Flight/transit sequence with visible HP/minimap HUD never triggers cutscene letterbox");
            assert(!CutsceneStateClassifier.IsCinematicCutscene(watchingCutscene: true, watchingCutscene78: false, betweenAreas: true, gameplayHudVisible: false),
                "r17 BetweenAreas loading transition does not trigger cutscene letterbox");

            // 3.12. r17 F11 + F13: RoofTemporalTracker multi-capture-per-frame continuity & 3-tier camera pairing
            {
                // F11: 120 consecutive frames with 2 G-Buffer captures per frame (deltaSeq = +2 each frame) MUST hit 119/120!
                var rt = new RoofTemporalTracker();
                uint prevCamFrame = 0;
                uint prevCamSeq = 0;
                uint seq = 0;
                for (uint f = 1; f <= 120; f++)
                {
                    seq += 2; // Simulates [Auto] + [DL] or partial [DL] + full [DL] within one frame
                    var dec = rt.Evaluate(
                        currentFrame: f,
                        currentCaptureSeq: seq,
                        freshGBuffer: true,
                        hasPrevCamera: prevCamFrame != 0,
                        lastPrevCameraFrame: prevCamFrame,
                        lastPrevCameraCaptureSeq: prevCamSeq,
                        roofAgeFrames: 0,
                        roofRank: RoofCaptureRank.AfterPriorityDL,
                        dtSeconds: 1f / 144f,
                        targetRecreated: false);
                    rt.RecordDispatch(f, seq, in dec, historyCopied: dec.CanWriteHistory);
                    prevCamFrame = f;
                    prevCamSeq = seq;
                }
                assert(rt.TotalDispatches == 120 && rt.HistoryHits == 119 && rt.LastCaptureSeqDelta == 2,
                    $"F11 120 frames with 2 captures/frame hits 119/120 (actual {rt.HistoryHits}/{rt.TotalDispatches})");

                // F11 rejection cases: stale deltaSeq=0, skipped ToneMapping frame, camera cut, target recreated, mismatched prevCamSeq
                var staleSeq = rt.Evaluate(121, seq, freshGBuffer: true, hasPrevCamera: true, prevCamFrame, prevCamSeq, 0, RoofCaptureRank.AfterPriorityDL, 1f / 60f, false);
                assert(!staleSeq.CanUseHistory, "F11 Stale captureSeq (deltaSeq=0) rejects temporal history");

                var skippedFrame = rt.Evaluate(122, seq + 2, freshGBuffer: true, hasPrevCamera: true, prevCamFrame, prevCamSeq, 0, RoofCaptureRank.AfterPriorityDL, 1f / 60f, false);
                assert(!skippedFrame.CanUseHistory, "F11 Skipped ToneMapping frame rejects temporal history");

                var cameraCut = rt.Evaluate(121, seq + 2, freshGBuffer: true, hasPrevCamera: false, prevCamFrame, prevCamSeq, 0, RoofCaptureRank.AfterPriorityDL, 1f / 60f, false);
                assert(!cameraCut.CanUseHistory, "F11 Camera cut (hasPrevCamera=false) rejects temporal history");

                var mismatchedPrev = rt.Evaluate(121, seq + 2, freshGBuffer: true, hasPrevCamera: true, prevCamFrame, prevCamSeq - 1, 0, RoofCaptureRank.AfterPriorityDL, 1f / 60f, false);
                assert(!mismatchedPrev.CanUseHistory, "F11 Mismatched RoofHistory/PrevCamera captureSeq rejects temporal history");

                var missedCapture = rt.Evaluate(121, seq + 2, freshGBuffer: false, hasPrevCamera: true, prevCamFrame, prevCamSeq, 0, RoofCaptureRank.AfterPriorityDL, 1f / 60f, false);
                assert(!missedCapture.CanUseHistory && !missedCapture.CanWriteHistory,
                    "F11 Non-fresh G-Buffer rejects history use and blocks history write");

                // F13: 3-tier RoofCaptureRank & age camera pairing
                assert(RoofTemporalTracker.ResolveCameraPairing(0, RoofCaptureRank.AfterPriorityDL, false) == RoofCameraPairing.CurrentCamera,
                    "F13 age=0 PostDL pairs with CurrentCamera even without PrevCamera");
                assert(RoofTemporalTracker.ResolveCameraPairing(0, RoofCaptureRank.PreGBuffer, true) == RoofCameraPairing.PrevCamera,
                    "F13 age=0 PreDL pairs with PrevCamera");
                assert(RoofTemporalTracker.ResolveCameraPairing(0, RoofCaptureRank.AfterAutoGBuffer, true) == RoofCameraPairing.PrevCamera,
                    "F13 age=0 PostAuto pairs with PrevCamera (does not masquerade as PostDL)");
                assert(RoofTemporalTracker.ResolveCameraPairing(1, RoofCaptureRank.AfterPriorityDL, true) == RoofCameraPairing.PrevCamera,
                    "F13 age=1 PostDL pairs cleanly with PrevCamera");
                assert(RoofTemporalTracker.ResolveCameraPairing(1, RoofCaptureRank.PreGBuffer, true) == RoofCameraPairing.OutOfRange,
                    "F13 age=1 PreDL (2 frames old) is OutOfRange");
                assert(RoofTemporalTracker.ResolveCameraPairing(2, RoofCaptureRank.AfterPriorityDL, true) == RoofCameraPairing.OutOfRange,
                    "F13 age=2 PostDL is OutOfRange and never pollutes history");

                var outOfRange = rt.Evaluate(121, seq + 2, freshGBuffer: true, hasPrevCamera: true, prevCamFrame, prevCamSeq, 2, RoofCaptureRank.AfterPriorityDL, 1f / 60f, false);
                assert(!outOfRange.CanDispatch && !outOfRange.CanWriteHistory && !rt.HasValidHistory,
                    "F13 OutOfRange RoofMap skips temporal dispatch and invalidates history");

                // High-FPS time-constant check (144 FPS & 240 FPS stay near 140ms instead of collapsing at 0.93 cap)
                var b144 = RoofTemporalTracker.ComputeBlend(1f / 144f);
                var b240 = RoofTemporalTracker.ComputeBlend(1f / 240f);
                assert(b144 > 0.945f && b144 < 0.960f && b240 > 0.965f && b240 <= RoofTemporalTracker.MaxBlend,
                    $"r17 High-FPS temporal blend preserves ~140ms window (144fps={b144:F4}, 240fps={b240:F4})");
            }
        }

        // 4. P2-4: Compiled r16 Compute Shader DXBC reflection & resource slot verification
        var repoRoot = FindRepoRoot();
        var shaderDir = Path.Combine(repoRoot, "src", "SMSM.Dalamud", "Shaders");

        VerifyComputeShader(assert, Path.Combine(shaderDir, "froxel_fog_compute.bin"), "froxel_fog_compute.bin",
            expectedBindings: ["b0=", "b1=", "t0=", "t1=", "u0="]);
        VerifyComputeShader(assert, Path.Combine(shaderDir, "ssr_compute.bin"), "ssr_compute.bin",
            expectedBindings: ["b0=", "b1=", "b2=", "b4=RoofMatrixCb", "b5=RoofMatParamCb", "t0=", "t1=", "t2=", "t3=", "t4=", "t5=ShaderTypeTable", "t6=RoofMapTex", "t7=PuddleFieldTex", "u0="]);
        VerifyComputeShader(assert, Path.Combine(shaderDir, "roof_temporal.bin"), "roof_temporal.bin",
            expectedBindings: ["b0=", "b1=", "b2=", "b3=RoofMatrixCb", "b4=RoofMatParamCb", "t0=", "t1=RoofMapTex", "t2=PrevRoofTex", "u0="]);
        VerifyComputeShader(assert, Path.Combine(shaderDir, "studio_fx_compute.bin"), "studio_fx_compute.bin",
            expectedBindings: ["b0=", "b1=", "b2=", "b4=RoofMatrixCb", "b5=RoofMatParamCb", "t0=", "t1=", "t2=", "t3=", "t4=", "t5=ShaderTypeTable", "t6=", "t7=FroxelTex", "t8=RoofMapTex", "t9=DepthWithWaterTex", "t10=StabilizedRoofTex", "u0="]);
        VerifyComputeShader(assert, Path.Combine(shaderDir, "eave_anchors.bin"), "eave_anchors.bin",
            expectedBindings: ["b0=", "b1=", "b2=", "b3=RoofMatrixCb", "b4=RoofMatParamCb", "t0=RoofMapTex", "t1=EaveAtlas", "u0=OutEaveAtlas"]);
        VerifyComputeShader(assert, Path.Combine(shaderDir, "puddle_field_compute.bin"), "puddle_field_compute.bin",
            expectedBindings: ["b0=", "b1=PuddleFieldParams", "b2=", "b4=RoofMatrixCb", "b5=RoofMatParamCb", "b6=WorldRoofParams", "t0=", "t1=", "t2=", "t3=", "t4=ShaderTypeTable", "t5=RoofMapTex", "t6=DepthWithWaterTex", "t7=EaveAtlas", "t8=WorldRoofHeightTex", "t9=WorldRoofFrameTex", "u0=OutPuddle"]);
        VerifyComputeShader(assert, Path.Combine(shaderDir, "weather_rain_compute.bin"), "weather_rain_compute.bin",
            expectedBindings: ["b0=", "b1=", "b2=", "b4=RoofMatrixCb", "b5=RoofMatParamCb", "b6=WorldRoofParams", "t0=", "t1=", "t2=", "t3=", "t4=ShaderTypeTable", "t5=RoofMapTex", "t6=EaveAtlas", "t7=WorldRoofHeightTex", "t8=WorldRoofFrameTex", "t9=PuddleFieldTex", "u0="]);
        VerifyComputeShader(assert, Path.Combine(shaderDir, "world_roof_compute.bin"), "world_roof_compute.bin",
            expectedBindings: ["b0=", "b1=WorldRoofParams", "b2=", "t0=", "t1=", "t2=", "u0=OutHeight", "u1=OutFrame"]);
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
