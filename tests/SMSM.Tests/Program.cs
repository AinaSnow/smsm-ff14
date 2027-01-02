using SMSM.Dalamud;

var passed = 0;
var failed = 0;

void Assert(bool condition, string name)
{
    if (condition)
    {
        passed++;
        Console.WriteLine($"  [PASS] {name}");
    }
    else
    {
        failed++;
        Console.WriteLine($"  [FAIL] {name}");
    }
}

Console.WriteLine("=== S01: TemporalHistoryTracker Continuity Tests ===");
R13Regression.History(Assert);
{
    var h = new TemporalHistoryTracker();
    Assert(!h.CanUseHistory(1, 960, 540), "Initial frame rejects history");

    h.RecordHistoryWritten(1, 960, 540);
    h.RecordPrevCameraWritten(1);
    Assert(h.CanUseHistory(2, 960, 540), "Consecutive frame 2 accepts matching history");

    // Disabled SSGI for 1 frame while camera moves (prevCam still updates, history invalidated)
    h.InvalidateHistory();
    h.RecordPrevCameraWritten(2);
    Assert(!h.CanUseHistory(3, 960, 540), "First frame after SSGI re-enable rejects stale history");

    // Re-establish on frame 3
    h.RecordHistoryWritten(3, 960, 540);
    h.RecordPrevCameraWritten(3);
    Assert(h.CanUseHistory(4, 960, 540), "Second valid frame resumes temporal history");

    // Non-consecutive frame jump (dropped frame / PerfGuard pause)
    Assert(!h.CanUseHistory(6, 960, 540), "Non-consecutive frame gap (4 -> 6) rejects history");

    // Resolution change
    Assert(!h.CanUseHistory(4, 640, 360), "Resolution change rejects history");

    // Bypass / hold-compare invalidation
    h.InvalidateAll();
    Assert(!h.CanUseHistory(4, 960, 540), "InvalidateAll rejects history and prevCam");
}

Console.WriteLine("\n=== S02: PresetRuleEvaluator Priority & Restore Tests ===");
R13Regression.Presets(Assert);
{
    var presets = new Dictionary<string, string>
    {
        ["Day"] = "SMSM1:day",
        ["Dusk"] = "SMSM1:dusk",
        ["Night"] = "SMSM1:night",
        ["Rain"] = "SMSM1:rain",
        ["ZoneA"] = "SMSM1:za",
        ["ZoneB"] = "SMSM1:zb",
        ["Cinema"] = "SMSM1:cs",
    };
    var zoneMap = new Dictionary<uint, string>
    {
        [129] = "ZoneA",
        [130] = "ZoneB",
    };

    PresetRuleInputs MakeInput(
        bool csOn = false, bool inCs = false, string csPreset = "Cinema",
        bool zoneOn = false, uint terr = 129,
        bool envOn = false, bool rain = false, float hour = 12f) => new(
        CutsceneCinemaEnabled: csOn,
        IsInCutscene: inCs,
        PresetForCutscene: csPreset,
        EnableZoneAutoPresets: zoneOn,
        TerritoryId: terr,
        ZonePresets: zoneMap,
        EnableEnvAutoPresets: envOn,
        IsRaining: rain,
        EorzeaHour: hour,
        PresetForDay: "Day",
        PresetForDusk: "Dusk",
        PresetForNight: "Night",
        PresetForRain: "Rain",
        SavedPresets: presets);

    // Case 1: Manual -> Cutscene -> Exit restores Manual
    var ev = new PresetRuleEvaluator();
    var d0 = ev.Evaluate(MakeInput(csOn: true, inCs: false));
    Assert(d0.Kind == PresetRuleActionKind.NoChange, "Manual baseline stays NoChange when no rule active");
    var d1 = ev.Evaluate(MakeInput(csOn: true, inCs: true));
    Assert(d1.Kind == PresetRuleActionKind.ApplyPreset && d1.PresetName == "Cinema", "Enter cutscene applies Cinema preset");
    var d2 = ev.Evaluate(MakeInput(csOn: true, inCs: false));
    Assert(d2.Kind == PresetRuleActionKind.RestoreManualBaseline, "Exit cutscene with no other rule restores ManualBaseline");
    var d3 = ev.Evaluate(MakeInput(csOn: true, inCs: false));
    Assert(d3.Kind == PresetRuleActionKind.NoChange, "Subsequent tick after restore is NoChange");

    // Case 2: Zone A -> Cutscene -> Teleport to Zone B during Cutscene -> Exit applies Zone B
    var ev2 = new PresetRuleEvaluator();
    var z1 = ev2.Evaluate(MakeInput(csOn: true, inCs: false, zoneOn: true, terr: 129));
    Assert(z1.Kind == PresetRuleActionKind.ApplyPreset && z1.PresetName == "ZoneA", "Zone A activates ZoneA");
    var z2 = ev2.Evaluate(MakeInput(csOn: true, inCs: true, zoneOn: true, terr: 129));
    Assert(z2.Kind == PresetRuleActionKind.ApplyPreset && z2.PresetName == "Cinema", "Cutscene overrides Zone A");
    var z3 = ev2.Evaluate(MakeInput(csOn: true, inCs: false, zoneOn: true, terr: 130));
    Assert(z3.Kind == PresetRuleActionKind.ApplyPreset && z3.PresetName == "ZoneB", "Exit cutscene in new Zone B applies ZoneB");

    // Case 3: Disabling automation while auto-rule active restores ManualBaseline
    var z4 = ev2.Evaluate(MakeInput(csOn: false, inCs: false, zoneOn: false, terr: 130));
    Assert(z4.Kind == PresetRuleActionKind.RestoreManualBaseline, "Disabling automation restores ManualBaseline");

    // Case 4: Missing/deleted preset gracefully falls through to next rule (Rain > Dusk > Night > Day)
    var ev3 = new PresetRuleEvaluator();
    var m1 = ev3.Evaluate(MakeInput(csOn: true, inCs: true, csPreset: "DeletedPreset", envOn: true, rain: true, hour: 18f));
    Assert(m1.Kind == PresetRuleActionKind.ApplyPreset && m1.PresetName == "Rain", "Deleted cutscene preset falls through to Rain");
    var m2 = ev3.Evaluate(MakeInput(envOn: true, rain: false, hour: 18.5f));
    Assert(m2.Kind == PresetRuleActionKind.ApplyPreset && m2.PresetName == "Dusk", "Dusk (18:30) applies Dusk preset");
    var m3 = ev3.Evaluate(MakeInput(envOn: true, rain: false, hour: 22.0f));
    Assert(m3.Kind == PresetRuleActionKind.ApplyPreset && m3.PresetName == "Night", "Night (22:00) applies Night preset");
}

var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
Console.WriteLine("\n=== Production method probes ===");
ProductionPaths.Run(repoRoot, Assert);
Console.WriteLine("\n=== S03: DxbcInspector Layout Signature Verification Tests ===");
{
    var shaderDir = Path.Combine(repoRoot, "src", "SMSM.Dalamud", "Shaders");

    var tonePath = Path.Combine(shaderDir, "72a656dfd52149ad-ps_replace.bin");
    var toneBytes = File.ReadAllBytes(tonePath);
    var parsedTone = DxbcInspector.TryInspectLayout(toneBytes, out var toneLayout);
    Assert(parsedTone && toneLayout.HasReflection, "Real ToneMapping replacement .bin parses DXBC RDEF/ISGN/OSGN");
    Assert(toneLayout.ConstantBuffers.Any(c => c.BindPoint == 0) && toneLayout.ConstantBuffers.Any(c => c.BindPoint == 1),
        "ToneMapping layout exposes game CB b0 & b1");
    Assert(toneLayout.Textures.Any(t => t.BindPoint == 0) && toneLayout.Textures.Any(t => t.BindPoint == 1),
        "ToneMapping layout exposes game SRV t0 & t1");

    // Synthetic vanilla ToneMapping candidate (has only game slots b0/b1, t0/t1, s0/s1 — NO SMSM b12/t120/s15)
    var vanillaCandidate = new DxbcLayoutSignature(
        HasReflection: true,
        ConstantBuffers: toneLayout.ConstantBuffers.Where(c => c.BindPoint < DxbcInspector.GameMaxCbSlot).ToList(),
        Textures: toneLayout.Textures.Where(t => t.BindPoint < DxbcInspector.GameMaxSrvSlot).ToList(),
        Samplers: toneLayout.Samplers.Where(s => s.BindPoint < DxbcInspector.GameMaxSamplerSlot).ToList(),
        Inputs: toneLayout.Inputs,
        Outputs: toneLayout.Outputs);
    Assert(DxbcInspector.IsLayoutCompatibleForFallback(vanillaCandidate, toneLayout, out _),
        "Vanilla candidate with matching game slots (without SMSM custom slots) passes fallback verification");
    R13Regression.Outputs(Assert, toneBytes, vanillaCandidate, toneLayout);

    // Synthetic incompatible candidate: missing b1
    var missingCb1 = vanillaCandidate with
    {
        ConstantBuffers = vanillaCandidate.ConstantBuffers.Where(c => c.BindPoint != 1).ToList(),
    };
    Assert(!DxbcInspector.IsLayoutCompatibleForFallback(missingCb1, toneLayout, out var rCb),
        $"Candidate missing CB b1 is REJECTED ({rCb})");

    // Synthetic incompatible candidate: shrunk b1 byte size
    var shrunkCb1 = vanillaCandidate with
    {
        ConstantBuffers = vanillaCandidate.ConstantBuffers
            .Select(c => c.BindPoint == 1 ? c with { ByteSize = 4 } : c)
            .ToList(),
    };
    Assert(!DxbcInspector.IsLayoutCompatibleForFallback(shrunkCb1, toneLayout, out var rSz),
        $"Candidate with shrunk CB b1 size is REJECTED ({rSz})");

    // Synthetic incompatible candidate: missing t0
    var missingT0 = vanillaCandidate with
    {
        Textures = vanillaCandidate.Textures.Where(t => t.BindPoint != 0).ToList(),
    };
    Assert(!DxbcInspector.IsLayoutCompatibleForFallback(missingT0, toneLayout, out var rSrv),
        $"Candidate missing SRV t0 is REJECTED ({rSrv})");

    // Synthetic unknown / unreflected candidate
    var noReflection = new DxbcLayoutSignature(false, [], [], [], [], []);
    Assert(!DxbcInspector.IsLayoutCompatibleForFallback(noReflection, toneLayout, out var rRef),
        $"Candidate without DXBC reflection is REJECTED ({rRef})");

    // Verify all ShCd + weather.shpk PS0/PS1 replacement binaries parse cleanly and match vanilla game-slot ABI.
    foreach (var file in new[] { "782e995758bf001d-ps_replace.bin", "91f970e6bbe57d99-ps_replace.bin", "00f2b6068017c6c6-ps_replace.bin",
                                 "572601c84b1b517f-ps_replace.bin", "b1b9156e8b1607b6-ps_replace.bin" })
    {
        var ok = DxbcInspector.TryInspectLayout(File.ReadAllBytes(Path.Combine(shaderDir, file)), out var lay);
        Assert(ok && lay.HasReflection && DxbcInspector.IsLayoutCompatibleForFallback(lay, lay, out _),
            $"Bundled replacement {file} passes self-layout inspection");
    }

    // Verify weather.shpk PS0 (572601c84b1b517f) and PS1 (b1b9156e8b1607b6) exact ABI against vanilla slots (without t120).
    {
        var ok0 = DxbcInspector.TryInspectLayout(File.ReadAllBytes(Path.Combine(shaderDir, "572601c84b1b517f-ps_replace.bin")), out var ps0Lay);
        var vanillaPs0 = new DxbcLayoutSignature(
            HasReflection: true,
            ConstantBuffers: ps0Lay.ConstantBuffers.Where(c => c.BindPoint < DxbcInspector.GameMaxCbSlot).ToList(),
            Textures: ps0Lay.Textures.Where(t => t.BindPoint < DxbcInspector.GameMaxSrvSlot).ToList(),
            Samplers: ps0Lay.Samplers.Where(s => s.BindPoint < DxbcInspector.GameMaxSamplerSlot).ToList(),
            Inputs: ps0Lay.Inputs,
            Outputs: ps0Lay.Outputs);
        Assert(ok0 && ps0Lay.Outputs.Count == 1 &&
            ps0Lay.ConstantBuffers.Any(c => c.BindPoint == 0 && c.ByteSize == 64) &&
            ps0Lay.ConstantBuffers.Any(c => c.BindPoint == 1 && c.ByteSize == 64) &&
            ps0Lay.Textures.Any(t => t.BindPoint == 0) &&
            ps0Lay.Textures.Any(t => t.BindPoint == 120) &&
            DxbcInspector.IsLayoutCompatibleForFallback(vanillaPs0, ps0Lay, out _),
            "weather.shpk PS0 replacement matches native b0(64B)/b1(64B)/t0/s0/o0 + t120 IniParams");

        var ok1 = DxbcInspector.TryInspectLayout(File.ReadAllBytes(Path.Combine(shaderDir, "b1b9156e8b1607b6-ps_replace.bin")), out var ps1Lay);
        var vanillaPs1 = new DxbcLayoutSignature(
            HasReflection: true,
            ConstantBuffers: ps1Lay.ConstantBuffers.Where(c => c.BindPoint < DxbcInspector.GameMaxCbSlot).ToList(),
            Textures: ps1Lay.Textures.Where(t => t.BindPoint < DxbcInspector.GameMaxSrvSlot).ToList(),
            Samplers: ps1Lay.Samplers.Where(s => s.BindPoint < DxbcInspector.GameMaxSamplerSlot).ToList(),
            Inputs: ps1Lay.Inputs,
            Outputs: ps1Lay.Outputs);
        Assert(ok1 && ps1Lay.Outputs.Count == 2 &&
            ps1Lay.ConstantBuffers.Any(c => c.BindPoint == 0 && c.ByteSize == 64) &&
            ps1Lay.ConstantBuffers.Any(c => c.BindPoint == 1 && c.ByteSize == 16) &&
            ps1Lay.ConstantBuffers.Any(c => c.BindPoint == 2 && c.ByteSize == 64) &&
            ps1Lay.Textures.Any(t => t.BindPoint == 0) &&
            ps1Lay.Textures.Any(t => t.BindPoint == 1) &&
            ps1Lay.Textures.Any(t => t.BindPoint == 120) &&
            DxbcInspector.IsLayoutCompatibleForFallback(vanillaPs1, ps1Lay, out _),
            "weather.shpk PS1 replacement matches native b0(64B)/b1(16B)/b2(64B)/t0/t1/s0/s1/o0+o1 + t120 IniParams");
    }
}

Console.WriteLine("\n=== Built-in 3D LUT Generator Tests ===");
{
    for (var i = 1; i < CubeLutLoader.BuiltInLutNames.Length; i++)
    {
        var lut = CubeLutLoader.CreateBuiltInLut(i);
        var ok = lut.Size == 16 && lut.RgbaData.Length == 16 * 16 * 16 * 4 && lut.RgbaData.All(f => !float.IsNaN(f) && f >= 0f && f <= 1f);
        Assert(ok, $"Built-in LUT #{i} ({lut.Title}) valid 16^3 RGBA data");
    }
}

R16Regression.Run(Assert);
R18Regression.Run(Assert);

Console.WriteLine($"\nSummary: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
