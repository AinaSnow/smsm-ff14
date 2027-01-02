using SMSM.Dalamud;

internal static class R18Regression
{
    public static void Run(Action<bool, string> check)
    {
        var native = new RainTrial(RainTrialMode.Native, 7, 500);
        var hidden = new RainTrial(RainTrialMode.Hidden, 8, 500);
        var custom = new RainTrial(RainTrialMode.Custom, 8, 500);
        check(!native.CanHide(501) && hidden.CanHide(501) && !custom.CanHide(501), "R1 cold start passes native until custom ready");
        check(!hidden.Valid(501, 7) && !hidden.Valid(501, 2) && !hidden.CanHide(15500) &&
            !new RainTrial(RainTrialMode.Hidden, 3, 500).CanHide(501), "R1 weather and timeout gates");
        custom.MarkCustom(510);
        check(custom.CanHide(590) && !custom.CanHide(591), "R1 stale custom falls back");
        var trialSettings = new StudioAtmoSettings { RainCurtain = .65f, RainHaze = .9f, EaveDripDebug = true, EaveDripAmount = .8f };
        var local = trialSettings;
        custom.Apply(ref local);
        check(local.RainCurtain == 1 && local.RainHaze == 0 && !local.EaveDripDebug && trialSettings.RainCurtain == .65f, "R1 custom override stays local");
        hidden.Apply(ref local);
        check(local.RainCurtain == 0 && local.EaveDripAmount == 0, "R1 isolation no added streaks or runoff");
        var layered = new RainTrial(RainTrialMode.Layered, 8, 500);
        var lightRain = new RainTrial(RainTrialMode.Layered, 7, 500);
        var windInput = new StudioAtmoSettings { EaveWindXZ = new(.5f, -.2f), LayerRain = .5f };
        var heavy = windInput;
        var light = windInput;
        layered.Apply(ref heavy, 510);
        lightRain.Apply(ref light, 510);
        check(heavy.RainCurtain > light.RainCurtain && light.RainCurtain > 0 && heavy.RainHaze == 0 &&
            heavy.LayerTime > 1 && heavy.LayerOffset == default, "R2 weather density and first frame");
        heavy = windInput;
        layered.Apply(ref heavy, 530);
        check(heavy.LayerOffset.X > 0 && heavy.LayerOffset.Y < 0 && heavy.LayerOffset.Length() < .1f, "R2 continuous wind transport");
        var secondPass = windInput;
        layered.Apply(ref secondPass, 530);
        check(secondPass.LayerOffset == heavy.LayerOffset, "R2 duplicate pass does not advance wind");
        var gustTrial = new RainTrial(RainTrialMode.Layered, 8, 1000);
        float peak = 0;
        for (int ms = 0; ms < 30000; ms += 16)
        {
            var windFrame = new StudioAtmoSettings { EaveWindXZ = new(1, 1) };
            gustTrial.Apply(ref windFrame, 1000 + ms);
            peak = Math.Max(peak, 4 * windFrame.EaveWindXZ.Length());
        }
        check(peak is > 1.35f and <= 1.40001f, "R2.1 gust magnitude capped even for diagonal wind");
        check(!layered.CanHide(530) && layered.Alive(30499) && !layered.Alive(30500), "R2 cold and timeout gates");
        layered.MarkCustom(530);
        check(layered.CanHide(531) && !layered.CanHide(611), "R2 retains stale-frame fallback");
        custom.Apply(ref heavy);
        check(heavy.LayerTime == 0 && heavy.LayerOffset == default && heavy.RainCurtain == 1, "R2 return to C baseline");
        var signature = new RainDrawProbe.State(0,2,1,10,0,45,15,1,5,6,0,0,0,256,87);
        check(RainTrial.Matches(signature) && !RainTrial.Matches(signature with { RtMask = 3 }) &&
            !RainTrial.Matches(signature with { DepthWrite = 1 }) && !RainTrial.Matches(signature with { Stencil = 1 }) &&
            !RainTrial.Matches(signature with { Vs = 1 }) && !RainTrial.Matches(signature with { RoofWidth = 128 }),
            "R1 rejects MRT, depth, stencil, unknown VS and roof mismatch");
        check(RainTrial.CountMatches(1200) && RainTrial.CountMatches(2000) && !RainTrial.CountMatches(1198) &&
            !RainTrial.CountMatches(1201) && !RainTrial.CountMatches(2002), "R1 measured line list range only");
        var r0 = new RainDrawProbe.Session();
        r0.Tick(new(614, 1, 0, 1, -1, false));
        r0.Tick(new(614, 8, 0.125f, 1, 0, false, 9));
        r0.Bind(101, 0, 127);
        r0.Bind(202, 1, 15);
        check(r0.Bound(101, out var binding) && binding.Ps == 0, "R0 context bindings independent");
        r0.Record(binding, true, 12, 6, 1, -1, default, 10);
        check(r0.Bound(101, out var again) && again == binding, "R0 binding survives first draw");
        r0.Record(again, true, 12, 6, 1, -1, default, 10);
        r0.Record(again, true, 39, -1, -1, 32, default, 10);
        r0.Bind(101, -1, 0);
        check(!r0.Bound(101, out _), "R0 unbind clears attribution");
        r0.Bound(202, out var deferred);
        r0.Record(deferred, false, 20, 3, 4, -1, default);
        r0.Close();
        r0.Record(again, true, 12, 6, 1, -1, default);
        check(r0.Calls == 4 && r0.Candidates == 3, "R0 excludes deferred hints and late callbacks");
        using var output = new StringWriter();
        r0.WriteCsv(output);
        var csvRows = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Split(',')).ToArray();
        check(csvRows.All(x => x.Length == 39) && csvRows.Any(x => x[2] == "1" && x[7] == "sample"),
            "R0 fixed CSV schema and dry weather sample");
        check(csvRows.Any(x => x[7] == "record_hint" && x[10] == "-1") &&
            csvRows.Any(x => x[11] == "39" && x[12] == "-1" && x[14] == "32" && x[37] == "1"),
            "R0 unknown VS and indirect arguments remain unknown");
        check(csvRows.Skip(1).Sum(x => int.Parse(x[31])) == 2, "R0 repeated draws counted across draw types");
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
        check(wt.LiveRainPrecipitation > 0.99f && wt.LiveEaveDrainage is > 0.55f and < 1f && wt.LiveRainWetness > 0.99f,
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

        foreach (byte weather in new byte[] { 7, 8, 10 })
        {
            var state = new WeatherStateTracker();
            float low = 2, high = 0, minFlow = 2, maxFlow = 0;
            for (int i = 0; i < 305 * 60; ++i)
            {
                state.Update(weather, 1f / 60);
                if (i < 300 || i % 6 != 0) continue;
                IniParamsBuffer.FromConfiguration(cfg, SceneMode.Normal, state.LiveRainWetness, null,
                    out _, out _, out _, out var settings, out _, out _, out _,
                    liveRainPrecipitation: state.LiveRainPrecipitation, liveEaveDrainage: state.LiveEaveDrainage,
                    liveDynamicRain: state.LiveDynamicRainIntensity, liveWindXZ: state.LiveWindXZ);
                low = Math.Min(low, settings.EaveDripAmount);
                high = Math.Max(high, settings.EaveDripAmount);
                minFlow = Math.Min(minFlow, settings.EaveStreamRatio);
                maxFlow = Math.Max(maxFlow, settings.EaveStreamRatio);
            }
            check(high - low > 0.2f && low >= 0 && high <= 1, $"r18 weather {weather} output {low:F3}..{high:F3}");
            check(maxFlow - minFlow > 0.2f, $"r18 weather {weather} stream {minFlow:F3}..{maxFlow:F3}");
        }

        var haze = new Configuration { Enabled = true, SsrManualWetness = 1f };
        float HazeAmount(float air, float rain, SceneMode mode = SceneMode.Normal)
        {
            IniParamsBuffer.FromConfiguration(haze, mode, 1, null, out _, out _, out _, out var studio,
                out _, out _, out _, liveRainPrecipitation: air, liveDynamicRain: rain);
            return studio.RainHaze;
        }
        check(HazeAmount(1, 1) == 0, "r18 rain haze requires opt-in");
        haze.RainHazeEnabled = true;
        check(HazeAmount(0, 0) == 0 && HazeAmount(0, 1) == 0, "r18 manual wetness and dry air cannot cause haze");
        check(HazeAmount(1, .2f) < HazeAmount(1, .9f) && HazeAmount(1, .2f) > 0,
            "r18 rain haze responds without eave FX");
        check(new StudioAtmoSettings { RainHaze = .1f }.AnyActive, "r18 haze alone requests Studio");
        haze.EnableAutoProfiles = true;
        haze.AutoBypassInDuty = false;
        haze.AutoDisableSsgiInDuty = true;
        check(HazeAmount(1, 1, SceneMode.Duty) == 0, "r18 reduced duty disables haze");
        haze.Enabled = false;
        check(HazeAmount(1, 1) == 0, "r18 master disable stops haze");

        float Curtain(float air, float rain, SceneMode mode = SceneMode.Normal)
        {
            IniParamsBuffer.FromConfiguration(haze, mode, 1, null, out _, out _, out _, out var studio,
                out _, out _, out _, liveRainPrecipitation: air, liveDynamicRain: rain);
            return studio.RainCurtain;
        }
        check(Curtain(1, 1) == 0, "r18 master disable stops curtain");
        haze.Enabled = true;
        haze.RainHazeStrength = 0;
        check(Curtain(1, .8f) > 0 && HazeAmount(1, .8f) == 0 && new StudioAtmoSettings { RainCurtain = .5f }.AnyActive,
            "r18 streaks work without haze or eaves");
        check(Curtain(0, 1) == 0 && Curtain(1, 1, SceneMode.Duty) == 0, "r18 dry air and duty disable curtain");
        haze.RainCurtainStrength = 0;
        haze.RainHazeStrength = .75f;
        check(Curtain(1, 1) == 0 && HazeAmount(1, 1) > 0, "r18 fog alone works");
        haze.RainCurtainStrength = 1;
        haze.RainHazeEnabled = false;
        check(Curtain(1, 1) == 0, "r18 curtain requires opt-in");

        var brief = new WeatherStateTracker();
        for (int i = 0; i < 30; i++) brief.Update(7, 1f / 60);
        check(brief.LiveEaveDrainage is > 0 and < 0.10f, "r18 half-second drizzle does not fill the roof");
        for (int i = 0; i < 60; i++) brief.Update(1, 1f / 60);
        check(brief.LiveEaveDrainage == 0, "r18 brief drizzle finishes draining");

        // Conservative wind bound for emitter centres at the near and far DDA limits.
        foreach (float span in new[] { 2f, 5f, 10f, 22f })
        {
            bool contained = true;
            for (int i = 0; i <= 1023; ++i)
            {
                float margin = EaveAnchorPlan.WindMargin(i / 1023f);
                foreach (float wind in new[] { -1f, -0.30f, 0.30f, 1f })
                {
                    float reach = EaveAnchorPlan.WindReach(i / 1023f, i / 1023f, 0f);
                    float shift = Math.Clamp(wind * 0.11f * 2f * (span - 0.03f) / 5.4f, -reach, reach);
                    contained &= Math.Abs(shift) + 0.025f <= margin && shift * wind > 0;
                }
            }
            check(contained, $"r18 wind respects grid margin for {span}m");
        }

        // Reference replay of the shader's fixed per-emitter clock, including overlapping drops.
        foreach (float span in new[] { 2f, 5f, 10f })
        {
            bool ok = true;
            foreach (float emit in new[] { 0.62f, 1.05f, 1.48f })
            foreach (int fps in new[] { 60, 120 })
            {
                const float gravity = 5.4f, phase = 0.35f, cling = 0.36f;
                float flight = MathF.Sqrt(2f * (span - 0.03f) / gravity);
                float birth = (1000 - phase) * emit + cling;
                float last = 0;
                for (int i = 1; i < flight * fps; i++)
                {
                    float now = birth + (float)i / fps;
                    float y = 0.03f + 0.5f * gravity * (now - birth) * (now - birth);
                    float t = MathF.Sqrt(2f * (y - 0.03f) / gravity);
                    float k = MathF.Round((now - t - cling) / emit + phase);
                    ok &= k == 1000 && y > last && y <= span;
                    last = y;
                }
                float hit = MathF.Floor((birth + flight + 0.01f - flight - cling) / emit + phase);
                ok &= hit == 1000;
            }
            check(ok, $"r18 fixed event identity from release to splash {span}m");
        }

        // R2.2: PS1 DoF variant signature & E-mode (Complete porch experience) checks.
        var dofSig = new RainDrawProbe.State(0, 2, 3, 10, 61, 45, 15, 1, 5, 6, 0, 0, 0, 256, 87);
        check(RainTrial.MatchesDof(dofSig) && !RainTrial.Matches(dofSig) &&
            !RainTrial.MatchesDof(dofSig with { Rt1 = 0 }) &&
            !RainTrial.MatchesDof(dofSig with { DepthWrite = 1 }) &&
            !RainTrial.MatchesDof(dofSig with { Stencil = 1 }) &&
            !RainTrial.MatchesDof(dofSig with { Vs = 1 }) &&
            !RainTrial.MatchesDof(dofSig with { RoofWidth = 128 }),
            "R2.2 PS1 DoF variant strict signature check");

        var complete = new RainTrial(RainTrialMode.Complete, 10, 2000);
        check(complete.Label == "E" && complete.UsesCustom && !complete.CanHide(2010) &&
            complete.Alive(46999) && !complete.Alive(47000) && complete.Valid(2100, 10) && !complete.Valid(2100, 8),
            "R2.2 E-mode 45s thunderstorm and cold-start gates");
        var porchCfg = new StudioAtmoSettings { EaveWindXZ = new(0.6f, 0.2f), LayerRain = 0.7f, EaveDripAmount = 0.9f };
        complete.Apply(ref porchCfg, 2020);
        check(porchCfg.LayerTime > 1f && porchCfg.RainCurtain > 0.35f && porchCfg.EaveDripAmount >= 0.9f && porchCfg.RainHaze > 0.08f,
            "R2.2 E-mode combines 3D layered rain, eave drips, and courtyard veil");
        complete.MarkCustom(2020);
        check(complete.CanHide(2090) && !complete.CanHide(2101), "R2.2 E-mode 80ms stale fallback");

        // R2.3: Read-only engine constant buffer probe (weather.shpk VS b0..b5 / PS b0..b2).
        var engine = new EngineDataProbe.Session();
        engine.Tick(new(614, 8, 0.5f, 1f));
        check(engine.Due(0, 0, 0) && engine.Due(0, 5, 0) && engine.Due(1, 2, 0) &&
            !engine.Due(0, 6, 0) && !engine.Due(1, 3, 0) && !engine.Due(2, 0, 0) && !engine.Due(-1, 0, 0),
            "R2.3 engine probe slot bounds");
        var raw = new byte[64];
        BitConverter.TryWriteBytes(raw.AsSpan(0, 4), 1.5f);
        check(!engine.Record(1, 3, 64, raw, 0) && !engine.Record(0, 0, 0, raw, 0) && !engine.Record(0, 0, 64, ReadOnlySpan<byte>.Empty, 0),
            "R2.3 engine probe rejects invalid stage, slot, width and empty data");
        check(engine.Record(0, 0, 64, raw, 0), "R2.3 engine probe records first sample");
        check(!engine.Record(0, 0, 64, raw, 100) && !engine.Due(0, 0, 249), "R2.3 engine probe throttles per stage slot");
        check(engine.Due(0, 1, 0) && engine.Record(0, 1, 16, raw.AsSpan(0, 16), 0), "R2.3 engine probe throttle is per slot");
        check(engine.Record(0, 0, 64, raw, 250), "R2.3 engine probe re-samples after throttle");
        engine.Tick(new(614, 8, 0.5f, 1f));
        check(engine.RowCount == 3 && engine.Samples == 3, "R2.3 engine probe dedupes identical samples within one second");
        engine.Close();
        check(!engine.Record(0, 0, 64, raw, 5000) && !engine.Due(0, 0, 5000), "R2.3 engine probe closed rejects samples");
        using var engineOut = new StringWriter();
        engine.WriteCsv(engineOut);
        var engineRows = engineOut.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Split(',')).ToArray();
        check(engineRows.All(x => x.Length == 10 + EngineDataProbe.FloatCount) && engineRows.Any(x => x[5] == "-1" && x[2] == "8"),
            "R2.3 engine CSV schema and environment row");
        check(engineRows.Any(x => x[5] == "0" && x[6] == "0" && x[7] == "64" && x[9] == "2" && x[10] == "1.5" && x[25] == "0"),
            "R2.3 engine CSV values and repeat count");
        check(engineRows.Any(x => x[5] == "0" && x[6] == "1" && x[7] == "16" && x[9] == "1" && x[11] == "0" && x[13] == "0"),
            "R2.3 engine CSV short buffer pads remaining floats");
        var outer = new EngineDataProbe();
        outer.Start(Path.GetTempPath());
        outer.Tick(new(614, 8, 0.5f, 1f));
        check(outer.Active != null && !outer.Failed, "R2.3 engine probe start begins session");
        outer.Stop();
        check(outer.Active == null && outer.Saving, "R2.3 engine probe stop exports asynchronously");
        for (int i = 0; i < 500 && outer.Saving; i++) Thread.Sleep(10);
        outer.Tick(default);
        check(outer.LastPath != null && File.Exists(outer.LastPath) && outer.Status == "已导出", "R2.3 engine probe writes CSV file");
        if (outer.LastPath != null) File.Delete(outer.LastPath);

        // R2.4: Self-built world-anchored occlusion map tracker (r18.5).
        var wr = new WorldRoofTracker();
        var wr1 = wr.BeginFrame(100f, 200f);
        check(wr1.Ready && wr1.Clear && wr1.Recentered && wr1.Frame == 1 &&
            wr1.OriginX == 100f - WorldRoofTracker.HalfExtent && wr1.OriginZ == 200f - WorldRoofTracker.HalfExtent,
            "R2.4 world roof first frame recenters and clears");
        var wr2 = wr.BeginFrame(105f, 210f);
        check(!wr2.Clear && !wr2.Recentered && wr2.Frame == 2 && wr2.OriginX == wr1.OriginX && wr2.OriginZ == wr1.OriginZ,
            "R2.4 world roof keeps origin inside recenter distance");
        var farX = 100f + WorldRoofTracker.RecenterDistance + 0.5f;
        var wr3 = wr.BeginFrame(farX, 200f);
        check(wr3.Clear && wr3.Recentered && wr3.OriginX == farX - WorldRoofTracker.HalfExtent &&
            wr3.OriginZ == 200f - WorldRoofTracker.HalfExtent,
            "R2.4 world roof recenters beyond recenter distance");
        var wr4 = wr.BeginFrame(farX, 200f);
        check(!wr4.Clear && !wr4.Recentered && wr4.Frame == 4, "R2.4 world roof no clear after recenter");
        wr.NotifyCameraCut();
        var wr5 = wr.BeginFrame(farX, 200f);
        check(wr5.Clear && wr5.Recentered, "R2.4 world roof camera cut clears and recenters");
        wr.Invalidate();
        check(!wr.HasOrigin, "R2.4 world roof invalidate drops origin");
        var wr6 = wr.BeginFrame(0f, 0f);
        check(wr6.Clear && wr6.Recentered && wr6.OriginX == -WorldRoofTracker.HalfExtent &&
            wr6.OriginZ == -WorldRoofTracker.HalfExtent,
            "R2.4 world roof re-origins after invalidate");
        check(WorldRoofTracker.GridSize == 2048 && Math.Abs(WorldRoofTracker.CellSize - 0.05f) < 1e-6f &&
            Math.Abs(WorldRoofTracker.HalfExtent - 51.2f) < 1e-4f,
            "R2.4 world roof grid constants match shader (2048 x 0.05 m)");

        // R2.5: Read-only native roof-map draw diagnostics (Route A experiment).
        var rd = new RoofMapDiagnostics();
        var roofTarget = new RoofDiagSignature(12, 8, 13, 1, 35, 256, 256, 1, 0x1000, 1, 0, 0, 256, 256, 0, 35, 256, 256, 0x2000, 0, 0, 0, 0, 15, 0, 0);
        var rainSample = new RoofDiagSignature(12, 8, 13, 1, 28, 1920, 1080, 1, 0x3000, 1, 0, 0, 1920, 1080, 40, 35, 256, 256, 0x1000, 1, 5, 6, 1, 15, 1, 0);
        var otherSig = new RoofDiagSignature(1, 0, 20, 1, 28, 1920, 1080, 1, 0x3000, 1, 0, 0, 1920, 1080, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        check(RoofMapDiagnostics.Classify(roofTarget) == RoofDiagKind.RoofTarget &&
            RoofMapDiagnostics.Classify(rainSample) == RoofDiagKind.RainSample &&
            RoofMapDiagnostics.Classify(otherSig) == RoofDiagKind.Other &&
            !RoofMapDiagnostics.IsSmallSquare(64, 64) && !RoofMapDiagnostics.IsSmallSquare(256, 128) &&
            RoofMapDiagnostics.IsSmallSquare(128, 128) && RoofMapDiagnostics.IsSmallSquare(512, 512),
            "R2.5 roof diag classifies roof target, rain sample and other draws");
        check(!roofTarget.SameResource &&
            new RoofDiagSignature(12, 8, 13, 1, 35, 256, 256, 1, 0x1000, 1, 0, 0, 256, 256, 0, 35, 256, 256, 0x1000, 0, 0, 0, 0, 15, 0, 0).SameResource,
            "R2.5 roof diag flags same-resource SRV/RTV");

        var rtLine = rd.Observe(roofTarget, 0);
        check(rtLine != null && rtLine.Contains("RoofDiag new#1") && rtLine.Contains("kind=RoofTarget") &&
            rtLine.Contains("ps=12") && rtLine.Contains("vs=8") && rtLine.Contains("draw=Draw") &&
            rtLine.Contains("rtv0=256x256 R16G16_UNORM") && rtLine.Contains("res=0x1000") &&
            rtLine.Contains("vp=1:0,0,256x256") && rtLine.Contains("dsv=none") &&
            rtLine.Contains("srv=256x256 R16G16_UNORM") && rtLine.Contains("blend=off mask=15") && rtLine.Contains("depth=off"),
            "R2.5 roof diag logs new roof-target signature with rtv/viewport/srv state");
        check(rd.Observe(roofTarget, 100) == null && rd.Draws == 2 && rd.RoofTargetDraws == 2 &&
            rd.IsRoofTargetResource(0x1000) && !rd.IsRoofTargetResource(0x2000),
            "R2.5 roof diag counts repeated signature without logging and remembers roof target resource");
        var rsLine = rd.Observe(rainSample, 200);
        check(rsLine != null && rsLine.Contains("new#2") && rsLine.Contains("kind=RainSample") &&
            rsLine.Contains("rtv0=1920x1080 R8G8B8A8_UNORM") && rsLine.Contains("dsv=D32_FLOAT") &&
            rsLine.Contains("blend=SRC_ALPHA+INV_SRC_ALPHA/ADD mask=15") && rsLine.Contains("depth=test"),
            "R2.5 roof diag logs rain-sample signature with blend and depth state");
        check(rd.Observe(otherSig, 300) != null && rd.OtherDraws == 1 && rd.RainSampleDraws == 1 &&
            rd.RoofTargetDraws == 2 && rd.Draws == 4,
            "R2.5 roof diag counts other weather draws");
        var hb = rd.Observe(roofTarget, 5400);
        check(hb != null && hb.Contains("RoofDiag heartbeat") && hb.Contains("draws=5") &&
            hb.Contains("roofTarget=3") && hb.Contains("clears=0"),
            "R2.5 roof diag emits heartbeat after interval while draws continue");
        check(rd.Observe(roofTarget, 5900) == null, "R2.5 roof diag suppresses heartbeat inside interval");

        check(rd.ObserveClear(0x2000, 0, 0, 0, 0, 600) == null && rd.Clears == 0,
            "R2.5 roof diag ignores clears of non-roof-target resources");
        var c1 = rd.ObserveClear(0x1000, 0.5f, 0.25f, 0f, 1f, 700);
        check(c1 != null && c1.Contains("clear#1") && c1.Contains("rgba=(0.5,0.25,0,1)") &&
            rd.Clears == 1 && rd.HasClear && rd.LastClearColor == (0.5f, 0.25f, 0f, 1f),
            "R2.5 roof diag logs roof-target clear color");
        check(rd.ObserveClear(0x1000, 0.5f, 0.25f, 0f, 1f, 800) == null && rd.Clears == 2,
            "R2.5 roof diag dedupes repeated clear color");
        check(rd.ObserveClear(0x1000, 0f, 0f, 0f, 0f, 900) != null && rd.Clears == 3,
            "R2.5 roof diag logs a new clear color");
        for (int i = 0; i < 8; i++)
            rd.ObserveClear(0x1000, i / 16f, 0.5f, 0.75f, 1f, 1000 + i);
        var overColor = rd.ObserveClear(0x1000, 0.99f, 0.01f, 0.02f, 0.03f, 1100);
        check(overColor == null && rd.Clears == 12, "R2.5 roof diag caps distinct clear color logging");
        check(rd.ObserveUnclassifiedClear(0x4000, 256, 256, 34, 0, 0, 0, 0) != null &&
            rd.ObserveUnclassifiedClear(0x4000, 256, 256, 34, 0, 0, 0, 0) == null &&
            rd.ObserveUnclassifiedClear(0x5000, 1024, 1024, 34, 0, 0, 0, 0) == null &&
            rd.UnclassifiedClears == 2,
            "R2.5 roof diag logs unknown small-square clears once and ignores large targets");
        check(rd.FormatSummary().Contains("RoofDiag summary draws=") && rd.FormatSummary().Contains("smallClears=2") &&
            rd.FormatSummary().Contains("deferred=0"),
            "R2.5 roof diag summary reports counters");
        rd.NoteDeferredDraw();
        check(rd.DeferredRoofDraws == 1 && rd.FormatSummary().Contains("deferred=1"),
            "R2.5 roof diag counts deferred-context roof draws");

        var rdCap = new RoofMapDiagnostics();
        int capLogged = 0;
        for (int i = 0; i < RoofMapDiagnostics.MaxLoggedSignatures + 6; i++)
        {
            var sig = otherSig with { PsIndex = i, Rtv0Resource = 0x9000 + i };
            if (rdCap.Observe(sig, i * 10) != null) capLogged++;
        }
        check(capLogged == RoofMapDiagnostics.MaxLoggedSignatures &&
            rdCap.LoggedSignatureCount == RoofMapDiagnostics.MaxLoggedSignatures &&
            rdCap.SignatureCount == RoofMapDiagnostics.MaxLoggedSignatures + 6 && rdCap.Draws == RoofMapDiagnostics.MaxLoggedSignatures + 6,
            "R2.5 roof diag caps new-signature log lines but keeps counting");

        // R2.6: Roof-map producer diagnostics (learned roof resource from rain sample SRV, producer binds/draws/copies).
        var rp = new RoofMapDiagnostics();
        var rainSig = new RoofDiagSignature(12, 8, 13, 1, 28, 1920, 1080, 1, 0x3000, 1, 0, 0, 1920, 1080, 40, 87, 256, 256, 0x7000, 1, 5, 6, 1, 15, 1, 0);
        check(!rp.HasRoofResources && !rp.IsRoofTargetResource(0x7000),
            "R2.6 roof producer diag starts without learned roof resource");
        rp.Observe(rainSig, 0);
        check(rp.HasRoofResources && rp.IsRoofTargetResource(0x7000) && !rp.IsRoofTargetResource(0x3000),
            "R2.6 roof producer diag learns roof resource from rain sample SRV");
        var learnedClear = rp.ObserveClear(0x7000, 1, 1, 1, 1, 100);
        check(learnedClear != null && learnedClear.Contains("clear#1") && learnedClear.Contains("res=0x7000") && rp.Clears == 1,
            "R2.6 roof producer diag classifies clears of learned roof resource");
        var bind1 = rp.ObserveProducerBind(0x1111, false, 0x7000, 256, 256, 87, 0x2222, "OMSetRenderTargets");
        check(bind1 != null && bind1.Contains("bind#1") && bind1.Contains("kind=OMSetRenderTargets") &&
            bind1.Contains("ctx=0x1111") && bind1.Contains("deferred=0") && bind1.Contains("res=0x7000") &&
            bind1.Contains("256x256 B8G8R8A8_UNORM") && bind1.Contains("lastPs=0x2222") && rp.ProducerBinds == 1,
            "R2.6 roof producer diag logs first roof RTV bind");
        check(rp.ObserveProducerBind(0x1111, false, 0x7000, 256, 256, 87, 0x3333, "OMSetRenderTargets") == null && rp.ProducerBinds == 2,
            "R2.6 roof producer diag dedupes repeated bind per context and kind");
        var bindDef = rp.ObserveProducerBind(0x4444, true, 0x7000, 256, 256, 87, 0x5555, "OMSetRenderTargets");
        check(bindDef != null && bindDef.Contains("bind#2") && bindDef.Contains("ctx=0x4444") && bindDef.Contains("deferred=1"),
            "R2.6 roof producer diag logs deferred-context bind separately");
        var prod = new RoofProducerSignature(0xAAAA, 0xBBBB, 0, 12, 1, 87, 256, 256, 0x7000, 0, 1, 256, 256, 0, 0, 0, 0, 15, 0, 0);
        var prodLine = rp.ObserveProducer(prod);
        check(prodLine != null && prodLine.Contains("producer#1") && prodLine.Contains("ps=0xAAAA") && prodLine.Contains("vs=0xBBBB") &&
            prodLine.Contains("draw=DrawIndexed") && prodLine.Contains("rtv0=256x256 B8G8R8A8_UNORM") && prodLine.Contains("res=0x7000") &&
            prodLine.Contains("vp=1:256x256") && prodLine.Contains("dsv=none") && prodLine.Contains("blend=off mask=15") &&
            prodLine.Contains("depth=off") && prodLine.Contains("producer=1"),
            "R2.6 roof producer diag logs producer draw signature");
        check(rp.ObserveProducer(prod) == null && rp.ProducerDraws == 2 && rp.LoggedProducerCount == 1,
            "R2.6 roof producer diag counts repeated producer draw without logging");
        var prodDef = rp.ObserveProducerDeferred(0x4444, 20, 0xCCCC);
        check(prodDef != null && prodDef.Contains("producerDeferred#1") && prodDef.Contains("ctx=0x4444") &&
            prodDef.Contains("draw=DrawIndexedInstanced") && prodDef.Contains("lastPs=0xCCCC") && rp.ProducerDeferredDraws == 1,
            "R2.6 roof producer diag logs deferred producer draw");
        var copyLine = rp.ObserveProducerCopy("CopyResource", 0x7000, 256, 256, 87, 0x8000, 1024, 1024, 87);
        check(copyLine != null && copyLine.Contains("copy#1") && copyLine.Contains("kind=CopyResource") &&
            copyLine.Contains("dst=0x7000 256x256 B8G8R8A8_UNORM") && copyLine.Contains("src=0x8000 1024x1024 B8G8R8A8_UNORM") &&
            rp.ProducerCopies == 1,
            "R2.6 roof producer diag logs copies into roof resource with source size");
        check(rp.ObserveProducerCopy("CopyResource", 0x7000, 256, 256, 87, 0x8000, 1024, 1024, 87) == null && rp.ProducerCopies == 2,
            "R2.6 roof producer diag dedupes repeated copies");
        var rpSummary = rp.FormatSummary();
        check(rpSummary.Contains("producer=2") && rpSummary.Contains("binds=3") && rpSummary.Contains("copies=2") &&
            rpSummary.Contains("producerDeferred=1"),
            "R2.6 roof producer diag summary reports producer counters");
        rp.NoteShaderName(0xAAAA, "shader/sm5/shpk/weather.shpk[ps3]");
        rp.NoteShaderName(0xBBBB, "shader/sm5/shpk/weather.shpk[vs2]");
        check(rp.TryGetShaderName(0xAAAA, out var shName) && shName == "shader/sm5/shpk/weather.shpk[ps3]" &&
            rp.ShaderNameCount == 2 && !rp.TryGetShaderName(0xCCCC, out _) &&
            rp.ObserveProducer(prod with { PsName = shName, VsName = "weather.shpk[vs2]" }) is { } namedLine &&
            namedLine.Contains("ps=0xAAAA(shader/sm5/shpk/weather.shpk[ps3])") && namedLine.Contains("vs=0xBBBB(weather.shpk[vs2])"),
            "R2.6 roof producer diag registers shader names and prints them next to pointers");

        // R2.7: 2048x2048 native roof-map redirect planner + high-resolution roof resource diagnostics.
        check(RoofRedirectPlan.HiResSize == 2048 &&
            RoofRedirectPlan.ShouldRedirect(true, true, true, true, 256, 256) &&
            !RoofRedirectPlan.ShouldRedirect(false, true, true, true, 256, 256) &&
            !RoofRedirectPlan.ShouldRedirect(true, false, true, true, 256, 256) &&
            !RoofRedirectPlan.ShouldRedirect(true, true, false, true, 256, 256) &&
            !RoofRedirectPlan.ShouldRedirect(true, true, true, false, 256, 256) &&
            !RoofRedirectPlan.ShouldRedirect(true, true, true, true, 256, 128) &&
            !RoofRedirectPlan.ShouldRedirect(true, true, true, true, 64, 64) &&
            !RoofRedirectPlan.ShouldRedirect(true, true, true, true, 1024, 1024) &&
            RoofRedirectPlan.ShouldRedirect(true, true, true, true, 512, 512),
            "R2.7 roof redirect decides only for immediate-context native roof RTV0 binds with a divisible 2048 target");
        check(RoofRedirectPlan.TryScaleViewport(new RoofVpRect(0, 0, 256, 256), 256, 256, out var vpFull) &&
            vpFull == new RoofVpRect(0, 0, 2048, 2048) &&
            RoofRedirectPlan.TryScaleViewport(new RoofVpRect(10, 20, 128, 128), 256, 256, out var vpSub) &&
            vpSub == new RoofVpRect(80, 160, 1024, 1024) &&
            !RoofRedirectPlan.TryScaleViewport(new RoofVpRect(0, 0, 1920, 1080), 256, 256, out var vpMain) &&
            vpMain == new RoofVpRect(0, 0, 1920, 1080) &&
            !RoofRedirectPlan.TryScaleViewport(new RoofVpRect(0, 0, 0, 0), 256, 256, out _) &&
            !RoofRedirectPlan.TryScaleViewport(new RoofVpRect(0, 0, 256, 256), 0, 0, out _),
            "R2.7 roof redirect scales only viewports inside the native roof target by 8x");
        check(RoofRedirectPlan.TryScaleScissor(new RoofScissorRect(0, 0, 256, 256), 256, 256, out var scFull) &&
            scFull == new RoofScissorRect(0, 0, 2048, 2048) &&
            RoofRedirectPlan.TryScaleScissor(new RoofScissorRect(16, 16, 64, 64), 256, 256, out var scSub) &&
            scSub == new RoofScissorRect(128, 128, 512, 512) &&
            !RoofRedirectPlan.TryScaleScissor(new RoofScissorRect(0, 0, 0, 0), 256, 256, out _) &&
            !RoofRedirectPlan.TryScaleScissor(new RoofScissorRect(0, 0, 300, 256), 256, 256, out _) &&
            !RoofRedirectPlan.TryScaleScissor(new RoofScissorRect(-1, 0, 10, 10), 256, 256, out _),
            "R2.7 roof redirect scales only non-empty scissor rects inside the native roof target");
        check(RoofRedirectPlan.ShouldSwapRoofSrv(true, false, true, false) &&
            !RoofRedirectPlan.ShouldSwapRoofSrv(false, false, true, false) &&
            !RoofRedirectPlan.ShouldSwapRoofSrv(true, true, true, false) &&
            !RoofRedirectPlan.ShouldSwapRoofSrv(true, false, false, false) &&
            !RoofRedirectPlan.ShouldSwapRoofSrv(true, false, true, true),
            "R2.7 roof redirect swaps the native roof SRV only outside active producer passes");
        check(RoofRedirectPlan.IsAcceptableRoofCaptureSize(256, 256) &&
            RoofRedirectPlan.IsAcceptableRoofCaptureSize(2048, 2048) &&
            RoofRedirectPlan.IsAcceptableRoofCaptureSize(128, 128) &&
            !RoofRedirectPlan.IsAcceptableRoofCaptureSize(2049, 2049) &&
            !RoofRedirectPlan.IsAcceptableRoofCaptureSize(64, 64) &&
            !RoofRedirectPlan.IsAcceptableRoofCaptureSize(256, 128),
            "R2.7 roof capture accepts native 256 and redirected 2048 roof maps only");
        var rr = new RoofMapDiagnostics();
        var hiresRain = new RoofDiagSignature(12, 8, 13, 1, 28, 1920, 1080, 1, 0x3000, 1, 0, 0, 1920, 1080, 40, 87, 2048, 2048, 0x9000, 1, 5, 6, 1, 15, 1, 0);
        var hiresBefore = rr.Observe(hiresRain, 0);
        check(hiresBefore != null && hiresBefore.Contains("kind=Other") && rr.RainSampleDraws == 0,
            "R2.7 roof diag treats an unregistered 2048 SRV draw as Other");
        rr.NoteRoofResource(0x9000);
        var rr2 = new RoofMapDiagnostics();
        rr2.NoteRoofResource(0x9000);
        var hiresAfter = rr2.Observe(hiresRain, 0);
        check(hiresAfter != null && hiresAfter.Contains("kind=RainSample") && hiresAfter.Contains("srv=2048x2048 B8G8R8A8_UNORM res=0x9000") &&
            rr2.RainSampleDraws == 1 && rr2.IsRoofTargetResource(0x9000),
            "R2.7 roof diag classifies 2048 roof SRV draws as rain samples by learned roof resource");
        rr2.NoteRedirectBind(); rr2.NoteRedirectClear(); rr2.NoteRedirectViewport(); rr2.NoteRedirectScissor(); rr2.NoteRedirectSrv(); rr2.NoteRedirectActivation(true);
        var rrSummary = rr2.FormatSummary();
        check(rrSummary.Contains("redirect=(binds=1 clears=1 vp=1 scissor=1 srv=1 act=1)") &&
            rrSummary.Contains("fbClears=0") &&
            rr2.RedirectBinds == 1 && rr2.RedirectClears == 1 && rr2.RedirectFallbackClears == 0 &&
            rr2.RedirectViewportScales == 1 && rr2.RedirectScissorScales == 1 && rr2.RedirectSrvSwaps == 1 && rr2.RedirectActivations == 1,
            "R2.7 roof diag summary reports redirect counters");

        // R2.7b: Self-healing hi-res roof clear guard (protects MIN-blended 2048 target against missed ClearRenderTargetView).
        check(RoofRedirectPlan.NeedsSelfHealingClear(true, true, true, true, clearedSinceLastConsume: false) &&
            !RoofRedirectPlan.NeedsSelfHealingClear(true, true, true, true, clearedSinceLastConsume: true) &&
            !RoofRedirectPlan.NeedsSelfHealingClear(false, true, true, true, clearedSinceLastConsume: false) &&
            !RoofRedirectPlan.NeedsSelfHealingClear(true, false, true, true, clearedSinceLastConsume: false) &&
            !RoofRedirectPlan.NeedsSelfHealingClear(true, true, false, true, clearedSinceLastConsume: false) &&
            !RoofRedirectPlan.NeedsSelfHealingClear(true, true, true, false, clearedSinceLastConsume: false),
            "R2.7b NeedsSelfHealingClear fires only on active immediate-context redirect when not cleared since last consume");

        {
            // Multi-frame lifecycle simulation: create+clear -> producer draws -> consumer SRV swap -> missed native clear -> fallback clear once -> normal native clear.
            bool clearedSinceConsume = true; // EnsureRoofRedirectResources initial clear
            check(!RoofRedirectPlan.NeedsSelfHealingClear(true, true, true, true, clearedSinceConsume),
                "R2.7b Frame 1 initial producer draw needs no fallback clear after resource creation clear");
            // Consumer binds 2048 SRV -> marks map consumed.
            clearedSinceConsume = false;
            // Frame 2: native ClearRenderTargetView missed; first producer draw self-heals, second producer draw does not re-clear.
            bool frame2Draw1NeedsClear = RoofRedirectPlan.NeedsSelfHealingClear(true, true, true, true, clearedSinceConsume);
            if (frame2Draw1NeedsClear) clearedSinceConsume = true;
            bool frame2Draw2NeedsClear = RoofRedirectPlan.NeedsSelfHealingClear(true, true, true, true, clearedSinceConsume);
            // Frame 2 consumer consumes map.
            clearedSinceConsume = false;
            // Frame 3: native ClearRenderTargetView runs and sets clearedSinceConsume=true before producer draw.
            clearedSinceConsume = true;
            bool frame3Draw1NeedsClear = RoofRedirectPlan.NeedsSelfHealingClear(true, true, true, true, clearedSinceConsume);
            check(frame2Draw1NeedsClear && !frame2Draw2NeedsClear && !frame3Draw1NeedsClear,
                "R2.7b multi-frame lifecycle self-heals exactly once on missed native clear and stays silent on normal clears");

            rr2.NoteRedirectFallbackClear();
            var rrAfterFb = rr2.FormatSummary();
            check(rr2.RedirectClears == 2 && rr2.RedirectFallbackClears == 1 &&
                rrAfterFb.Contains("clears=2") && rrAfterFb.Contains("fbClears=1"),
                "R2.7b NoteRedirectFallbackClear increments both RedirectClears and RedirectFallbackClears in diagnostics");
        }

        // R2.8: consumer-side refinement for the 2048 R16G16_UNORM roof map (eave anchor plan).
        check(RoofRedirectPlan.HiResFormatName == "R16G16_UNORM" &&
            RoofRedirectPlan.HiResDxgiFormat == 35 &&
            RoofMapDiagnostics.FormatName(35) == RoofRedirectPlan.HiResFormatName &&
            RoofMapDiagnostics.FormatName(34) == "R16G16_FLOAT",
            "R2.8 hi-res roof target is R16G16_UNORM (fmt 35) and the diagnostics names match");
        check(EaveAnchorPlan.Cell >= 0.15f && EaveAnchorPlan.Cell <= 0.20f && EaveAnchorPlan.Cell == 0.18f &&
            EaveAnchorPlan.Side == 384 && EaveAnchorPlan.Side % 8 == 0 &&
            EaveAnchorPlan.CoversRange() &&
            !EaveAnchorPlan.CoversRange(side: 160, cell: EaveAnchorPlan.Cell) &&
            !EaveAnchorPlan.CoversRange(side: 380) &&
            !EaveAnchorPlan.CoversRange(side: 352, cell: EaveAnchorPlan.Cell),
            "R2.8 eave ring buffer covers the full 32 m range with 0.18 m cells and an 8x8 dispatch multiple");
        var st2048 = EaveAnchorPlan.Steps(0.0273f);
        check(st2048.Edge == 0.20f && st2048.Mid == 0.27f && MathF.Abs(st2048.Deep - 0.63f) < 1e-4f &&
            st2048.Out1 == 0.13f && st2048.Out2 == 0.28f && st2048.ReStep == 0.15f &&
            st2048.LipIterations == 4 && st2048.LipMin == 0.05f &&
            st2048.Edge >= EaveAnchorPlan.Cell && st2048.Mid / MathF.Sqrt(2f) >= EaveAnchorPlan.Cell &&
            st2048.Deep > st2048.Mid && st2048.Out2 > st2048.Out1 && st2048.ReStep < st2048.Mid &&
            st2048.FasciaBelowMid < st2048.FasciaBelowEdge && st2048.FasciaDrop > 0f,
            "R2.8 2048 probe steps shrink to the 0.18 m cell floors and keep edge/mid coverage guarantees");
        var st256 = EaveAnchorPlan.Steps(0.219f);
        check(MathF.Abs(st256.Edge - 0.3285f) < 1e-3f && MathF.Abs(st256.Mid - 0.5037f) < 1e-3f &&
            MathF.Abs(st256.Deep - st256.Mid - 0.36f) < 1e-3f &&
            MathF.Abs(st256.Out1 - 0.27375f) < 1e-3f && MathF.Abs(st256.Out2 - 0.53655f) < 1e-3f &&
            MathF.Abs(st256.ReStep - 0.31755f) < 1e-3f,
            "R2.8 256 texel steps scale with texel size above the floors");
        var stZero = EaveAnchorPlan.Steps(0f);
        var stNaN = EaveAnchorPlan.Steps(float.NaN);
        check(stZero == st2048 && stNaN == st2048 &&
            EaveAnchorPlan.Steps(0.05f).Edge <= EaveAnchorPlan.Steps(0.10f).Edge &&
            EaveAnchorPlan.Steps(0.10f).Mid <= EaveAnchorPlan.Steps(0.30f).Mid,
            "R2.8 probe steps clamp invalid texel sizes to the floors and are monotonic");
        check(MathF.Abs(EaveAnchorPlan.TangentTolerance(0.0273f) - 0.08f) < 1e-5f &&
            MathF.Abs(EaveAnchorPlan.TangentTolerance(0.219f) - 0.1695f) < 1e-4f &&
            EaveAnchorPlan.TangentTolerance(0.44f) == 0.22f &&
            EaveAnchorPlan.TangentTolerance(0f) == 0.08f &&
            EaveAnchorPlan.TangentTolerance(float.NaN) == 0.08f,
            "R2.8 tangent tolerance floor drops to 0.08 m for the float roof map");
        check(EaveAnchorPlan.MatchEave < 0.55f && EaveAnchorPlan.MatchGround < 0.40f &&
            EaveAnchorPlan.MatchEave == 0.30f && EaveAnchorPlan.MatchGround == 0.25f,
            "R2.8 anchor persistence tolerances tighten for float heights");
        check(EaveAnchorPlan.AnchorFraction(0u) == EaveAnchorPlan.JitterMin &&
            MathF.Abs(EaveAnchorPlan.AnchorFraction(1023u) - (EaveAnchorPlan.JitterMin + EaveAnchorPlan.JitterSpan)) < 1e-6f &&
            EaveAnchorPlan.AnchorFraction(1023u) < 1f,
            "R2.8 anchor jitter stays inside the cell");
        check(MathF.Abs(EaveAnchorPlan.DensityScale - EaveAnchorPlan.Cell / 0.42f) < 1e-6f &&
            MathF.Abs((0.18f * EaveAnchorPlan.DensityScale) / EaveAnchorPlan.Cell - 0.18f / 0.42f) < 1e-6f &&
            EaveAnchorPlan.DensityScale > 0.4f && EaveAnchorPlan.DensityScale < 0.45f,
            "R2.8 emitter thresholds keep the world-space drip density of the 0.42 m grid");
        bool reachOk = true, reachPositive = true;
        for (int i = 0; i <= 1023; ++i)
        {
            float r = i / 1023f;
            float reach = EaveAnchorPlan.WindReach(r, 1f - r, 0f);
            reachOk &= reach + 0.025f <= EaveAnchorPlan.WindMargin(r) + 1e-6f;
            reachPositive &= reach > 0f;
        }
        check(reachOk && reachPositive && EaveAnchorPlan.WindReach(0.5f, 0.5f, 1f) < EaveAnchorPlan.WindReach(0.5f, 0.5f, 0f),
            "R2.8 wind reach stays inside the 0.18 m cell margin and shrinks with pixel footprint");

        // R2.9: Phase 1+2 RoofRedirect <-> RainTrial compatibility, PS0/PS1 takeover polarity, native VS0 b3 wind decode, and Studio/Weather split.
        {
            var sig256 = new RainDrawProbe.State(0, 2, 1, 10, 0, 45, 15, 1, 5, 6, 0, 0, 0, 256, 87);
            var sig2048Unorm = sig256 with { RoofWidth = 2048, RoofFormat = 35 };
            var sig2048Float = sig256 with { RoofWidth = 2048, RoofFormat = 10 };
            var sig2048BadFmt = sig256 with { RoofWidth = 2048, RoofFormat = 28 };
            check(RainTrial.Matches(sig256) && RainTrial.Matches(sig2048Unorm) && RainTrial.Matches(sig2048Float) &&
                !RainTrial.Matches(sig2048BadFmt) && !RainTrial.Matches(sig256 with { RoofWidth = 128 }),
                "R2.9 RainTrial.Matches accepts native 256 BGRA8 and redirected 2048 R16G16_UNORM while rejecting bad sizes/formats");

            var dof2048 = new RainDrawProbe.State(0, 2, 3, 10, 10, 45, 15, 1, 5, 6, 1, 0, 0, 2048, 35);
            check(RainTrial.MatchesDof(dof2048) && !RainTrial.MatchesDof(dof2048 with { RoofFormat = 28 }),
                "R2.9 RainTrial.MatchesDof accepts redirected 2048 R16G16_UNORM");

            // Fail-safe NativeRainSuppress polarity in IniParams.Row4.Y (0 = native untouched, 1 = full takeover).
            var r29Cfg = new Configuration
            {
                Enabled = true,
                RainHazeEnabled = true,
                RainCurtainStrength = 0.85f,
                NativeRainTakeoverEnabled = true,
                StudioFillEnabled = false,
                StudioRimEnabled = false,
                FogEnabled = false,
                FroxelFogEnabled = false,
                ContactShadowEnabled = false,
                SsssEnabled = false,
                ObjectMotionBlurEnabled = false,
                AutoSnowAccumulationEnabled = false,
                ManualSnowCoverage = 0f,
                LocalMaskEnabled = false,
            };
            var dryIni = IniParamsBuffer.FromConfiguration(r29Cfg, SceneMode.Normal, 0f, null, out _, out _, out _, out var dryStudio, out _, out _, out _, liveRainPrecipitation: 0f, liveDynamicRain: 0f);
            check(dryIni.Row4.Y == 0f, "R2.9 NativeRainSuppress is 0 when dry (fail-safe)");

            var rainIni = IniParamsBuffer.FromConfiguration(r29Cfg, SceneMode.Normal, 0.8f, null, out _, out _, out _, out var rainStudio, out _, out _, out _, liveRainPrecipitation: 1f, liveDynamicRain: 0.8f, liveRainTiltXZ: new(0.18f, -0.06f), liveGustPulse: 0.72f);
            check(rainIni.Row4.Y > 0.99f && !rainStudio.AnyStudioCoreActive && rainStudio.AnyWeatherRainActive &&
                rainStudio.RainTiltXZ == new System.Numerics.Vector2(0.18f, -0.06f) && MathF.Abs(rainStudio.GustPulse - 0.72f) < 1e-5f,
                "R2.9 active custom rain enables NativeRainSuppress, populates wind tilt/gust, and isolates WeatherRain from StudioCore");

            r29Cfg.NativeRainTakeoverEnabled = false;
            var offTakeoverIni = IniParamsBuffer.FromConfiguration(r29Cfg, SceneMode.Normal, 0.8f, null, out _, out _, out _, out _, out _, out _, out _, liveRainPrecipitation: 1f, liveDynamicRain: 0.8f);
            check(offTakeoverIni.Row4.Y == 0f, "R2.9 disabling NativeRainTakeoverEnabled forces Row4.Y = 0");

            // Native VS0 b3 (g_GeometryParam) decoder & WindRainSimulation integration.
            var dir = System.Numerics.Vector3.Normalize(new System.Numerics.Vector3(0.22f, -0.96f, -0.11f));
            float[] validCb3 =
            [
                dir.X, dir.Y, dir.Z, 0.312f,
                0.97f, 0.22f, 0.0f, 0f,
                0.0f, -0.11f, 0.99f, 0.2f,
                0.04f, 0.08f, 30.0f, 0.65f,
            ];
            check(WindRainSimulation.TryDecodeGeometryParam(validCb3, out var decoded) && decoded.Valid &&
                decoded.TrajectoryDir.Y < -0.9f &&
                MathF.Abs(decoded.TiltXZ.X - dir.X / -dir.Y) < 1e-4f &&
                MathF.Abs(decoded.TiltXZ.Y - dir.Z / -dir.Y) < 1e-4f &&
                decoded.MaxDistance == 30.0f,
                "R2.9 TryDecodeGeometryParam decodes VS0 b3 orthogonal wind/fall basis into downward TrajectoryDir & TiltXZ");

            // Upward-sign input flips cleanly to downward convention; invalid buffers are rejected.
            var flippedCb3 = (float[])validCb3.Clone();
            flippedCb3[0] = -dir.X; flippedCb3[1] = -dir.Y; flippedCb3[2] = -dir.Z;
            check(WindRainSimulation.TryDecodeGeometryParam(flippedCb3, out var flippedDec) &&
                MathF.Abs(flippedDec.TrajectoryDir.Y - dir.Y) < 1e-4f,
                "R2.9 TryDecodeGeometryParam normalizes upward trajectory sign to downward convention");

            var nanCb3 = (float[])validCb3.Clone(); nanCb3[2] = float.NaN;
            var zeroCb3 = new float[16];
            var badDistCb3 = (float[])validCb3.Clone(); badDistCb3[14] = 0.5f;
            check(!WindRainSimulation.TryDecodeGeometryParam(nanCb3, out _) &&
                !WindRainSimulation.TryDecodeGeometryParam(zeroCb3, out _) &&
                !WindRainSimulation.TryDecodeGeometryParam(badDistCb3, out _),
                "R2.9 TryDecodeGeometryParam rejects NaN, zero, and out-of-range VS0 b3 buffers");

            var windSim = new WindRainSimulation();
            for (var step = 0; step < 30; step++)
                windSim.Update(8, 0.05f, in decoded, nativeFresh: true);
            check(windSim.UsingNativeWind && windSim.RainTiltXZ.X > 0.10f && windSim.RainTiltXZ.Y < -0.04f &&
                windSim.GustPulse >= 0f && windSim.GustPulse <= 1f && windSim.GustWindXZ.Length() <= 1.001f,
                "R2.9 WindRainSimulation tracks fresh native VS0 b3 wind tilt with bounded coherent gusts");

            // Timeout drops back cleanly to synthetic wind without NaN.
            for (var step = 0; step < 70; step++)
                windSim.Update(8, 0.05f, default, nativeFresh: false);
            check(!windSim.UsingNativeWind && float.IsFinite(windSim.GustWindXZ.X) && float.IsFinite(windSim.RainTiltXZ.Y),
                "R2.9 WindRainSimulation smoothly falls back to synthetic wind after native timeout");

            windSim.Reset();
            check(!windSim.UsingNativeWind && windSim.GustWindXZ == System.Numerics.Vector2.Zero && windSim.RainTiltXZ == System.Numerics.Vector2.Zero,
                "R2.9 WindRainSimulation.Reset clears state cleanly");
        }

        // R2.10: Phase 3+4 4-stage hydrology, PuddleField + SSR coupling gating, continuous 3-tier rain clock, cross-cell wind deflection, presets.
        {
            var hydro = new WeatherStateTracker();
            var dampGePuddle = true;
            for (var i = 0; i < 360; i++) // 18s of Showers (#8)
            {
                hydro.Update(8, 0.05f);
                dampGePuddle &= hydro.LivePorousDampness + 1e-5f >= hydro.LivePuddleLevel;
            }
            check(dampGePuddle && hydro.LivePuddleLevel > 0.70f && hydro.LivePorousDampness >= 0.99f &&
                hydro.LiveRainClock > 17.5f && hydro.LiveWindTransportOffsetXZ.Length() > 0.1f,
                "R2.10 4-stage hydrology saturates Showers puddles & porous dampness while integrating RainClock and WindTransportOffsetXZ");

            float hPrecipZero = -1f, hDrainZero = -1f, hPuddleZero = -1f, hDampZero = -1f;
            for (var i = 1; i <= 800; i++) // 40s of Clear (#1)
            {
                hydro.Update(1, 0.05f);
                var sec = i * 0.05f;
                dampGePuddle &= hydro.LivePorousDampness + 1e-5f >= hydro.LivePuddleLevel;
                if (hPrecipZero < 0f && hydro.LiveRainPrecipitation <= 0f) hPrecipZero = sec;
                if (hDrainZero < 0f && hydro.LiveEaveDrainage <= 0f) hDrainZero = sec;
                if (hPuddleZero < 0f && hydro.LivePuddleLevel <= 0f) hPuddleZero = sec;
                if (hDampZero < 0f && hydro.LivePorousDampness <= 0f) { hDampZero = sec; break; }
            }
            check(dampGePuddle && hPrecipZero > 0f && hPrecipZero < hDrainZero && hDrainZero < hPuddleZero && hPuddleZero < hDampZero,
                $"R2.10 4-stage drying order holds (precip={hPrecipZero:F1}s < drain={hDrainZero:F1}s < puddle={hPuddleZero:F1}s < damp={hDampZero:F1}s)");

            hydro.Update(8, 0.2f);
            hydro.OnTerritoryChanged();
            check(hydro.LivePuddleLevel == 0f && hydro.LivePorousDampness == 0f && hydro.LiveRainClock == 0f &&
                hydro.LiveWindTransportOffsetXZ == System.Numerics.Vector2.Zero,
                "R2.10 OnTerritoryChanged resets PuddleLevel, PorousDampness, RainClock, and WindTransportOffsetXZ");

            // Continuous gameplay 3-tier rain + PuddleField + PreWaterDepth + SSR coupling gating.
            var r210Cfg = new Configuration();
            r210Cfg.ApplyDefaultPreset();
            r210Cfg.RainHazeEnabled = true;
            r210Cfg.EaveRainDripsEnabled = true;
            r210Cfg.RainPuddlesEnabled = true;
            r210Cfg.SsrEnabled = true;

            IniParamsBuffer.FromConfiguration(
                r210Cfg, SceneMode.Normal, 0f, null,
                out _, out _, out _, out var stDry, out _, out var ssrDry, out _,
                liveRainPrecipitation: 0f, liveSnowCoverage: 0f, liveEaveDrainage: 0f, liveDynamicRain: 0f,
                livePuddleLevel: 0f, livePorousDampness: 0f, liveRainClock: 12f, liveWindTransportXZ: new(2f, -1f));
            check(!stDry.NeedsPreWaterDepth && !ssrDry.UsePuddleField && stDry.LayerTime == 0f && stDry.PuddleAmount == 0f,
                "R2.10 Dry clear weather keeps NeedsPreWaterDepth=false, UsePuddleField=false, and LayerTime=0");

            IniParamsBuffer.FromConfiguration(
                r210Cfg, SceneMode.Normal, 0.9f, null,
                out _, out _, out _, out var stWet, out _, out var ssrWet, out _,
                liveRainPrecipitation: 1f, liveSnowCoverage: 0f, liveEaveDrainage: 0.7f, liveDynamicRain: 0.85f,
                livePuddleLevel: 0.65f, livePorousDampness: 0.92f, liveRainClock: 24.5f, liveWindTransportXZ: new(3.2f, -1.4f));
            check(stWet.NeedsPreWaterDepth && ssrWet.UsePuddleField && stWet.PuddleAmount > 0.4f &&
                stWet.PorousDampAmount > stWet.PuddleAmount && stWet.SkyRippleAmount > 0.5f && stWet.EaveRippleAmount > 0.4f &&
                stWet.LayerTime > 25.0f && stWet.LayerOffset == new System.Numerics.Vector2(3.2f, -1.4f),
                "R2.10 Active rain enables continuous LayerTime/LayerOffset, PuddleField, NeedsPreWaterDepth, and SSR coupling");

            IniParamsBuffer.FromConfiguration(
                r210Cfg, SceneMode.Duty, 0.9f, null,
                out _, out _, out _, out var stDuty, out _, out var ssrDuty, out _,
                liveRainPrecipitation: 1f, liveSnowCoverage: 0f, liveEaveDrainage: 0.7f, liveDynamicRain: 0.85f,
                livePuddleLevel: 0.65f, livePorousDampness: 0.92f, liveRainClock: 24.5f, liveWindTransportXZ: new(3.2f, -1.4f));
            check(!stDuty.NeedsPreWaterDepth && !ssrDuty.UsePuddleField && stDuty.PuddleAmount == 0f && stDuty.LayerTime == 0f,
                "R2.10 Duty mode with AutoDisableSsgiInDuty=true disables PuddleField, PreWaterDepth copy, and 3D rain");

            // Cross-cell parabolic wind deflection math.
            var dZero = EaveAnchorPlan.ComputeWindDeflectionXZ(new(1f, 0f), 0f);
            var dNeg = EaveAnchorPlan.ComputeWindDeflectionXZ(new(1f, 0f), -0.5f);
            var dMid = EaveAnchorPlan.ComputeWindDeflectionXZ(new(1f, 0f), 1.0f);
            var dHigh = EaveAnchorPlan.ComputeWindDeflectionXZ(new(1.2f, 0.9f), 3.0f);
            var dNan = EaveAnchorPlan.ComputeWindDeflectionXZ(new(float.NaN, 0f), 1.0f);
            check(dZero == System.Numerics.Vector2.Zero && dNeg == System.Numerics.Vector2.Zero && dNan == System.Numerics.Vector2.Zero &&
                MathF.Abs(dMid.X - 0.22f) < 1e-4f && MathF.Abs(dMid.Y) < 1e-6f &&
                MathF.Abs(dHigh.Length() - EaveAnchorPlan.MaxCrossCellWindDeflection) < 1e-4f,
                "R2.10 EaveAnchorPlan.ComputeWindDeflectionXZ matches quadratic+linear arc and caps cleanly at 0.62 m");

            // Official rain preset & performance preset alignment.
            var perfCfg = new Configuration();
            perfCfg.ApplyPerformancePreset();
            check(!perfCfg.RainPuddlesEnabled && !perfCfg.RainHazeEnabled && !perfCfg.EaveRainDripsEnabled && !perfCfg.WorldRoofEnabled,
                "R2.10 ApplyPerformancePreset disables RainPuddles, RainHaze, EaveRainDrips, and WorldRoof");

            var envSuite = new Configuration();
            envSuite.InstallOfficialEnvPresetSuite();
            check(envSuite.SavedPresets.TryGetValue("官方·雨夜镜面", out var rCode) &&
                envSuite.TryDeserializeShareCode(rCode!, out var rPreset) && rPreset != null &&
                rPreset.RainPuddlesEnabled && rPreset.RainPuddleStrength >= 0.85f &&
                rPreset.RainHazeEnabled && rPreset.EaveRainDripsEnabled && rPreset.NativeRainTakeoverEnabled &&
                !rPreset.GodRayEnabled && rPreset.FroxelFogEnabled && rPreset.RainRipplesEnabled && rPreset.LensRaindropsEnabled,
                "R2.10 Official Rain preset enables PuddleField, 3D Rain, EaveDrips, and PS0/PS1 takeover while preserving r16 flags");
        }
    }
}
