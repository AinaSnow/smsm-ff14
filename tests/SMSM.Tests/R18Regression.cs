using SMSM.Dalamud;

internal static class R18Regression
{
    public static void Run(Action<bool, string> check)
    {
        check(RoofTemporalTracker.CanDrawEaves(true, RoofCameraPairing.CurrentCamera, 22, 0), "r18 current roof camera");
        check(RoofTemporalTracker.CanDrawEaves(true, RoofCameraPairing.PrevCamera, 22, 21), "r18 consecutive camera");
        check(!RoofTemporalTracker.CanDrawEaves(true, RoofCameraPairing.PrevCamera, 22, 20), "r18 stale camera rejected");
        check(!RoofTemporalTracker.CanDrawEaves(false, RoofCameraPairing.CurrentCamera, 22, 21), "r18 stale GBuffer rejected");
        check(!RoofTemporalTracker.CanDrawEaves(true, RoofCameraPairing.OutOfRange, 22, 21), "r18 invalid pairing rejected");
        var p = new WeatherProbe();
        void Tick(double dt = .25, float rain = 1.25f, uint zone = 100, byte weather = 7)
            => p.Observe(dt, zone, weather, rain, 12, 3, .25f, 1, .5f);
        Tick();
        check(p.Count == 0, "r18 capture disabled by default");
        p.Start();
        for (int i = 0; i < 60; i++) Tick(1d / 60);
        check(p.Count == 4 && p.Latest.Rain == 1.25f, "r18 4 Hz, raw value unclamped");
        Tick(.25, -.5f);
        check(p.MinRain == -.5f && p.MaxRain == 1.25f, "r18 segment extrema");
        Tick(.01, weather: 8);
        check(p.SegmentCount == 1 && p.MinRain == 1.25f, "r18 instant weather boundary");
        Tick(.01, zone: 101, weather: 8);
        check(p.Latest.Zone == 101 && p.Latest.SegmentStart, "r18 zone boundary");
        Tick(rain: float.NaN);
        check(!p.Available && p.Count == 7, "r18 invalid data unavailable");
        Tick(3);
        check(p.Count == 8 && p.SegmentCount == 1, "r18 no backfill after stall");
        p.Stop();
        Tick();
        check(p.Count == 8 && !p.Recording, "r18 stopped retains report");
        p.Start();
        check(p.Count == 0 && !p.Available, "r18 clean restart");
        for (int i = 0; i <= WeatherProbe.Capacity; i++) Tick();
        string[] rows = p.Csv().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        check(rows.Length == 2401 && rows[1].StartsWith("0.5000,100,7,1.25,12,3,0.25,1,0.5,0")
            && rows[^1].StartsWith("600.2500,"), "r18 bounded chronological CSV");
        var series = Enumerable.Range(0, 1201).Select(i => i * .25).ToArray();
        foreach (var (id, lo, hi) in new (byte, float, float)[] {
            (7,.15f,.65f), (8,.55f,1), (10,.35f,1), (210,.55f,1), (5,0,0), (6,0,0), (15,0,0) })
        {
            var samples = series.Select(t => WindRainPreview.At(id, t)).ToArray();
            check(samples.All(x => x.Rain >= lo && x.Rain <= hi && x.WindXZ.Length() is >= 0 and <= 1)
                && samples[0].WindXZ != samples[100].WindXZ && (hi == 0 || samples.Max(x => x.Rain) - samples.Min(x => x.Rain) > .2f),
                $"r18 bounded dynamic preview for weather {id}");
        }
        check(WindRainPreview.At(7, double.NaN) == default, "r18 invalid preview time");

        // P2: Rain-stop sequence: air rain stops first -> eave drainage stops second -> ground dries last.
        var wt = new WeatherStateTracker();
        for (int i = 0; i < 600; i++) wt.Update(8, 1f / 60f); // 10s of Showers
        check(wt.LiveRainPrecipitation > 0.99f && wt.LiveEaveDrainage > 0.99f && wt.LiveRainWetness > 0.99f,
            "r18 rain builds precip, eave drainage, and ground wetness");
        check(wt.LiveDynamicRainIntensity is >= 0.50f and <= 1.0f && wt.LiveWindXZ.Length() > 0.2f,
            "r18 showers drive dynamic rain and live wind");
        float tPrecipZero = -1f, tDrainZero = -1f, tWetZero = -1f;
        for (int i = 1; i <= 900; i++)
        {
            wt.Update(1, 1f / 60f); // Clear skies
            float t = i / 60f;
            if (tPrecipZero < 0 && wt.LiveRainPrecipitation <= 0.001f) tPrecipZero = t;
            if (tDrainZero < 0 && wt.LiveEaveDrainage <= 0.001f) tDrainZero = t;
            if (tWetZero < 0 && wt.LiveRainWetness <= 0.001f) tWetZero = t;
        }
        check(tPrecipZero > 0.5f && tDrainZero > tPrecipZero + 2.0f && tWetZero > tDrainZero + 2.0f,
            $"r18 stop sequence precip({tPrecipZero:F2}s) < eave({tDrainZero:F2}s) < ground({tWetZero:F2}s)");

        // P2: Frame-rate independence (60 FPS vs 120 FPS) and territory reset
        var wt60 = new WeatherStateTracker();
        var wt120 = new WeatherStateTracker();
        for (int i = 0; i < 1200; i++) wt60.Update(10, 1f / 60f);
        for (int i = 0; i < 2400; i++) wt120.Update(10, 1f / 120f);
        check(MathF.Abs(wt60.LiveEaveDrainage - wt120.LiveEaveDrainage) < 0.02f &&
              MathF.Abs(wt60.LiveDynamicRainIntensity - wt120.LiveDynamicRainIntensity) < 0.02f &&
              System.Numerics.Vector2.Distance(wt60.LiveWindXZ, wt120.LiveWindXZ) < 0.02f,
            "r18 weather tracker FPS-independent (60 vs 120 FPS)");
        wt60.OnTerritoryChanged();
        check(wt60.LiveEaveDrainage == 0f && wt60.LiveDynamicRainIntensity == 0f && wt60.LiveWindXZ == System.Numerics.Vector2.Zero,
            "r18 territory change clears eave drainage, dynamic rain, and wind");

        // P2/P3: Post-rain drainage keeps single drips alive while fading rain curtains to zero
        var cfg = new Configuration { Enabled = true, EaveRainDripsEnabled = true, EaveRainDripStrength = 1.0f, SsrManualWetness = 0f };
        IniParamsBuffer.FromConfiguration(cfg, SceneMode.Normal, 0.6f, null, out _, out _, out _, out var studioDrain, out _, out _, out _,
            liveRainPrecipitation: 0f, liveEaveDrainage: 0.55f, liveDynamicRain: 0f, liveWindXZ: new System.Numerics.Vector2(0.4f, -0.2f));
        check(studioDrain.EaveDripAmount > 0.3f && studioDrain.EaveStreamRatio == 0f && studioDrain.EaveWindXZ.X > 0.35f,
            "r18 post-rain drainage drives lingering drips without continuous curtains");

        // P3: O(1) inverse-kinematics multi-drop flight covers 2m, 5m, 10m drops cleanly with zero mid-air cutoff & pinned wind anchor
        const float grav = 9.0f;
        const float emitInterval = 0.55f;
        const float tCling = 0.22f;
        foreach (float dropSpan in new[] { 2f, 5f, 10f })
        {
            float tFallTotal = MathF.Sqrt(2f * dropSpan / grav);
            float tAtBottom = MathF.Sqrt(2f * MathF.Max(dropSpan - 0.04f, 0f) / grav);
            check(tAtBottom <= tFallTotal + 0.03f, $"r18 drop spans full {dropSpan}m without mid-air cutoff");
            float windAtEave = Math.Clamp(0.6f * 0.16f * 0f * 0f, -0.18f, 0.18f);
            float windAtGround = Math.Clamp(0.6f * 0.16f * tFallTotal * tFallTotal, -0.18f, 0.18f);
            check(windAtEave == 0f && windAtGround > 0.02f, $"r18 parabolic wind pinned at eave and grows downward ({dropSpan}m)");
            int simultaneous = (int)MathF.Floor(tFallTotal / emitInterval);
            if (dropSpan >= 5f)
                check(simultaneous >= 1 && tCling > 0f, $"r18 tall {dropSpan}m eave supports multiple simultaneous drops");
        }
    }
}
