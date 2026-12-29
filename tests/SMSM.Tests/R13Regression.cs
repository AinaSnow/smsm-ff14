using System.Numerics;
using System.Text.Json;
using SMSM.Dalamud;

internal static class R13Regression
{
    public static void History(Action<bool, string> check)
    {
        var tracker = new TemporalHistoryTracker();
        void Write(uint frame, uint seq)
        {
            tracker.RecordHistoryWritten(frame, seq, 960, 540);
            tracker.RecordPrevCameraWritten(frame, seq);
        }

        Write(10, 30);
        check(tracker.CanUseHistory(11, 31, 960, 540, true), "Fresh capture independent of frame counter");
        check(!tracker.CanUseHistory(11, 31, 960, 540, false), "Stale flag overrides consecutive sequence");
        check(!tracker.CanUseHistory(11, 31, 960, 540, true, true), "Cut flag overrides fresh capture");
        foreach (uint seq in new uint[] { 0, 30, 32 })
            check(!tracker.CanUseHistory(11, seq, 960, 540, true), $"Reject invalid capture sequence {seq}");
        tracker.RecordPrevCameraWritten(10, 29);
        check(!tracker.CanUseHistory(11, 31, 960, 540, true), "Reject mismatched camera capture");
        tracker.RecordPrevCameraWritten(9, 30);
        check(!tracker.CanUseHistory(11, 31, 960, 540, true), "Reject mismatched camera frame");

        foreach (uint gap in new uint[] { 1, 2 })
        {
            Write(10, 30);
            var before = tracker.StaleCaptureRejectCount;
            for (var i = 0; i < gap; i++) tracker.RecordStaleCapture();
            check(tracker.StaleCaptureRejectCount == before + gap && !tracker.HasValidPrevCamera &&
                  !tracker.HasValidHistory && !tracker.CanUseHistory(11 + gap, 31, 960, 540, true),
                $"Discard both snapshots after {gap} missed captures");
            Write(11 + gap, 31);
            check(tracker.CanUseHistory(12 + gap, 32, 960, 540, true), $"Resume after {gap} misses and fresh pair");
        }
        tracker.RecordCbWriteFailure();
        check(tracker.CbWriteFailureCount == 1 && !tracker.CanUseHistory(14, 32, 960, 540, true),
            "CB failure blocks otherwise valid history");

        var pose = new CameraPoseSample(Vector3.Zero, Vector3.UnitZ, 129, false);
        var smooth = pose with { Position = new Vector3(6, 0, 0), Forward = Vector3.UnitZ * 2 };
        check(!TemporalHistoryTracker.IsCameraCut(pose, smooth), "Jump at threshold and scaled forward are continuous");
        foreach (var (name, next) in new[]
        {
            ("teleport", pose with { Position = new Vector3(6.1f, 0, 0) }),
            ("rotation", pose with { Forward = Vector3.UnitX }),
            ("territory", pose with { TerritoryId = 130 }),
            ("cutscene", pose with { IsInCutscene = true }),
            ("invalid position", pose with { Position = new Vector3(float.NaN) }),
            ("zero direction", pose with { Forward = Vector3.Zero })
        })
        {
            tracker.ResetCameraPose();
            tracker.EvaluateCameraPose(pose);
            Write(10, 30);
            var before = tracker.CameraCutCount;
            check(tracker.EvaluateCameraPose(next) && tracker.CameraCutCount == before + 1 &&
                  !tracker.CanUseHistory(11, 31, 960, 540, true) && !tracker.HasValidPrevCamera,
                $"Cut detected and invalidated: {name}");
        }
        tracker.ResetCameraPose();
        tracker.EvaluateCameraPose(pose);
        var turned = pose with { Forward = Vector3.UnitX };
        tracker.EvaluateCameraPose(turned);
        Write(11, 31);
        check(!tracker.EvaluateCameraPose(turned) && tracker.CanUseHistory(12, 32, 960, 540, true),
            "Stable frame following cut accepts new history");
    }

    public static void Presets(Action<bool, string> check)
    {
        PreservedPreferences(check);
        var manual = new Configuration { BloomIntensity = .2f, FogDensity = .1f };
        var automatic = new Configuration { BloomIntensity = .8f, FogDensity = .3f };
        var a = manual.ExportShareCode();
        var b = automatic.ExportShareCode();
        bool Valid(string code) => manual.TryDeserializeShareCode(code, out _);
        bool IsManual(Configuration c) => c.BloomIntensity == .2f && c.FogDensity == .1f;

        foreach (var zone in new[] { true, false })
        foreach (var phase in new[] { "instant", "mid", "complete" })
        {
            var label = $"{(zone ? "zone" : "rain")} {phase}";
            var state = new PresetBaselineCoordinator();
            state.Initialize(a);
            var live = manual.CloneVisualSnapshot();
            live.SavedPresets["B"] = b;
            live.ZonePresets[129] = "B";
            live.EnableZoneAutoPresets = zone;
            live.EnableEnvAutoPresets = !zone;
            live.PresetForRain = "B";
            PresetRuleInputs Inputs() => new(false, false, "", live.EnableZoneAutoPresets, 129,
                live.ZonePresets, live.EnableEnvAutoPresets, true, 12, "", "", "", live.PresetForRain, live.SavedPresets);
            var decision = state.EvaluateAutoRules(Inputs(), Valid);
            check(decision.Kind == PresetRuleActionKind.ApplyPreset && state.Evaluator.ActivePresetCode == b,
                $"{label}: valid automatic selection");
            if (phase != "instant") state.OnCrossfadeStarted(b, true);
            if (phase == "mid")
            {
                // A sampled visual state, without running the framework interpolation loop.
                live.BloomIntensity = .5f;
                live.FogDensity = .2f;
            }
            else
            {
                check(live.TryImportShareCode(b, out _) && live.BloomIntensity == .8f, $"{label}: B applied");
                if (phase == "instant") state.OnAutoPresetAppliedImmediately();
                else check(!state.OnCrossfadeCompleted(live.ExportShareCode()), $"{label}: no automatic persistence");
            }

            live.EnableZoneAutoPresets = live.EnableEnvAutoPresets = false;
            live.EnableHotkeys = !manual.EnableHotkeys;
            var plan = state.PlanUserSave(false, live.ExportShareCode());
            check(plan.UseBaselineVisualForDisk && !plan.CancelAutoCrossfade && !plan.BaselineUpdated &&
                  plan.VisualCodeToPersist == a && state.ManualBaselineCode == a, $"{label}: save targets A");
            var copy = live.CreatePersistenceCopyWithVisualShareCode(plan.VisualCodeToPersist);
            var restored = JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(copy))!;
            check(IsManual(restored) && !restored.EnableZoneAutoPresets && !restored.EnableEnvAutoPresets &&
                  restored.EnableHotkeys == live.EnableHotkeys && restored.ZonePresets[129] == "B" &&
                  restored.SavedPresets["B"] == b, $"{label}: JSON roundtrip keeps A and edited preferences");
            check(!ReferenceEquals(copy.ZonePresets, live.ZonePresets) && !ReferenceEquals(copy.SavedPresets, live.SavedPresets)
                  && live.BloomIntensity == (phase == "mid" ? .5f : .8f), $"{label}: save isolates live configuration");
            check(state.EvaluateAutoRules(Inputs(), Valid).Kind == PresetRuleActionKind.RestoreManualBaseline,
                $"{label}: no remaining rule");
            if (phase != "instant")
            {
                state.OnCrossfadeStarted(state.ManualBaselineCode, true, true);
                var during = state.PlanUserSave(false, live.ExportShareCode());
                check(during.UseBaselineVisualForDisk && during.VisualCodeToPersist == a &&
                      state.CrossfadeTargetCode == a, $"{label}: restore replaces previous target and protects A");
            }
            check(live.TryImportShareCode(state.ManualBaselineCode, out _) && IsManual(live),
                $"{label}: actual visual values restored");
            if (phase == "instant") state.OnAutoPresetAppliedImmediately();
            else check(state.OnCrossfadeCompleted(live.ExportShareCode()), $"{label}: restore requests persistence");
            check(state.EvaluateAutoRules(Inputs(), Valid).Kind == PresetRuleActionKind.NoChange &&
                  !state.IsAutoVisualOverrideActive && state.ManualBaselineCode == a && IsManual(live),
                $"{label}: stable next tick");
        }

        var coordinator = new PresetBaselineCoordinator();
        coordinator.Initialize(a);
        var saved = new Dictionary<string, string> { ["Cinema"] = "invalid", ["Zone"] = b };
        var input = new PresetRuleInputs(true, true, "Cinema", true, 130,
            new Dictionary<uint, string> { [130] = "Zone" }, false, false, 12, "", "", "", "", saved);
        check(coordinator.EvaluateAutoRules(input, Valid).PresetName == "Zone", "Invalid cinema falls through to zone");
        saved["Cinema"] = a;
        check(coordinator.EvaluateAutoRules(input, Valid).PresetName == "Cinema", "Fixed cinema is retried");
        saved["Cinema"] = b;
        check(coordinator.EvaluateAutoRules(input, Valid).Kind == PresetRuleActionKind.ApplyPreset,
            "Changed valid code under same name reapplies");
        coordinator.RevertLastAutoDecision();
        check(coordinator.Evaluator.ActivePresetCode == a &&
              coordinator.EvaluateAutoRules(input, Valid).Kind == PresetRuleActionKind.ApplyPreset,
            "Failed apply can roll back and retry");
        coordinator.OnCrossfadeStarted(b, true);
        var edited = new Configuration { BloomIntensity = .35f }.ExportShareCode();
        var user = coordinator.PlanUserSave(true, edited);
        check(user.CancelAutoCrossfade && user.BaselineUpdated && !coordinator.CrossfadeActive &&
              coordinator.ManualBaselineCode == edited && user.VisualCodeToPersist == edited,
            "Explicit visual edit cancels automatic transition and updates baseline");

        coordinator.Initialize(a);
        var scene = manual.CloneVisualSnapshot();
        saved["Cinema"] = edited;
        var cinema = coordinator.EvaluateAutoRules(input with { TerritoryId = 129 }, Valid);
        coordinator.OnCrossfadeStarted(saved[cinema.PresetName], true);
        scene.BloomIntensity = .275f;
        var zoneAfterCut = coordinator.EvaluateAutoRules(input with { IsInCutscene = false }, Valid);
        coordinator.OnCrossfadeStarted(saved[zoneAfterCut.PresetName], true);
        check(cinema.PresetName == "Cinema" && zoneAfterCut.PresetName == "Zone" &&
              coordinator.CrossfadeTargetCode == b && coordinator.ManualBaselineCode == a,
            "New zone replaces interrupted cinema transition without adopting its midpoint");
        check(scene.TryImportShareCode(coordinator.CrossfadeTargetCode, out _) && scene.BloomIntensity == .8f &&
              !coordinator.OnCrossfadeCompleted(scene.ExportShareCode()), "New zone applies B without saving it");
        var off = input with { IsInCutscene = false, EnableZoneAutoPresets = false };
        check(coordinator.EvaluateAutoRules(off, Valid).Kind == PresetRuleActionKind.RestoreManualBaseline &&
              scene.TryImportShareCode(coordinator.ManualBaselineCode, out _) && IsManual(scene),
            "Leaving replacement zone restores pre-cinema A");
    }

    private static void PreservedPreferences(Action<bool, string> check)
    {
        string[] names = """
            Version Enabled SavedPresets EnableAutoProfiles AutoBypassInDuty AutoDisableShadowsInDuty
            AutoDisableSsgiInDuty AutoBoostInGPose EnableEnvAutoPresets PresetTransitionSeconds
            PresetForDawn PresetForDay PresetForDusk PresetForNight PresetForRain PresetForSnow PresetForFog PresetForExotic ShowCompareLabel DiagnosticBokehPurple
            DiagnosticStripDirectSun SsgiDebugMode SplitCompareEnabled SplitCompareX ComputeDofOnlyInGPose
            ComputeDofTrackTarget StudioOnlyInGPose StudioAnchorMode StudioRimDirMode ShowLightGizmo LutFilePath
            CutsceneCinemaEnabled CutsceneLetterboxHeight PresetForCutscene EnableZoneAutoPresets ZonePresets
            EnableHotkeys EnableDynamicPerfGuard PerfGuardMinFps AllowPathSignatureFallback
            """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        check(names.Length == 40 && Configuration.PreservedPreferencePropertyNames.SetEquals(names),
            "S02 preserved property set matches all 40 expected names");
        var initial = new Configuration();
        var code = initial.ExportShareCode();
        foreach (var name in names)
        {
            var property = typeof(Configuration).GetProperty(name)!;
            var live = new Configuration();
            object value = property.GetValue(live) switch
            {
                bool b => !b, int i => i + 1, float f => f + .01f,
                Dictionary<string, string> => new Dictionary<string, string> { ["fixture"] = "B" },
                Dictionary<uint, string> => new Dictionary<uint, string> { [129] = "B" },
                _ when property.PropertyType == typeof(string) => "fixture",
                _ => throw new InvalidOperationException(name)
            };
            property.SetValue(live, value);
            bool Retained(Configuration c) => JsonSerializer.Serialize(property.GetValue(c)) == JsonSerializer.Serialize(value);
            var onlyPreference = Configuration.AreVisualParametersEqual(initial, live);
            live.BloomIntensity = .91f;
            var copy = live.CreatePersistenceCopyWithVisualShareCode(code);
            check(onlyPreference && !Configuration.AreVisualParametersEqual(initial, live) &&
                  Retained(copy) && copy.BloomIntensity == initial.BloomIntensity &&
                  live.TryImportShareCode(code, out _) && Retained(live) && live.BloomIntensity == initial.BloomIntensity,
                $"S02 preference survives persistence copy and visual import: {name}");
        }
    }

    public static void Outputs(Action<bool, string> check, byte[] bytes, DxbcLayoutSignature candidate,
        DxbcLayoutSignature expected)
    {
        check(candidate.Outputs.Count > 0, "ToneMapping output fixture present");
        if (candidate.Outputs.Count == 0) return;
        var first = candidate.Outputs[0];
        foreach (var (label, replacement) in new[]
        {
            ("semantic", first with { SemanticName = "OTHER" }),
            ("index", first with { SemanticIndex = first.SemanticIndex + 1 }),
            ("register", first with { Register = first.Register + 1 }),
            ("mask", first with { Mask = 0 }),
            ("unknown", first with { SemanticName = "" })
        })
        {
            var outputs = candidate.Outputs.ToArray();
            outputs[0] = replacement;
            var changed = candidate with { Outputs = outputs };
            check(!DxbcInspector.IsLayoutCompatibleForFallback(changed, expected, out var reason) &&
                  reason.Contains("输出"), $"Equal output count rejects {label}: {reason}");
        }

        var hash = DxbcInspector.ExtractPixelShaders(bytes).First().Hash;
        check(!new Configuration().AllowPathSignatureFallback, "Path fallback defaults off");
        var input = candidate.Inputs.First(i => i.Mask != 0);
        var missingChannel = candidate with {
            Inputs = candidate.Inputs.Select(i => i == input ? i with { Mask = 0 } : i).ToArray()
        };
        check(!DxbcInspector.IsLayoutCompatibleForFallback(missingChannel, expected, out var inputReason) &&
              inputReason.Contains("掩码"), "Reject insufficient input mask");
        var narrow = expected with { Outputs = expected.Outputs.Select(o => o with { Mask = 1 }).ToArray() };
        check(DxbcInspector.IsLayoutCompatibleForFallback(candidate, narrow, out _), "Superset output mask accepted");
        foreach (var kind in new[] { "CB", "SRV", "sampler" })
        {
            var source = kind switch {
                "CB" => candidate.ConstantBuffers, "SRV" => candidate.Textures, _ => candidate.Samplers
            };
            var required = source.First();
            var reduced = source.Select(b => b == required ? b with { BindCount = 0 } : b).ToArray();
            var fewer = kind switch {
                "CB" => candidate with { ConstantBuffers = reduced },
                "SRV" => candidate with { Textures = reduced },
                _ => candidate with { Samplers = reduced }
            };
            check(!DxbcInspector.IsLayoutCompatibleForFallback(fewer, expected, out var countReason) &&
                  countReason.Contains("数量"), $"Reject insufficient {kind} binding count");
        }
        var fallback = hash ^ 1UL;
        const string path = "fixture.shcd";
        var paths = new Dictionary<string, ulong> { [path] = fallback };
        var layouts = new Dictionary<ulong, DxbcLayoutSignature> { [fallback] = expected };
        DxbcInspector.ShcdCandidateDecision Match(bool enabled, params ulong[] targets) =>
            DxbcInspector.EvaluateShcdCandidate(bytes, path, enabled, targets.ToHashSet(), paths, layouts);
        check(Match(false).Kind == DxbcInspector.ShcdMatchKind.NoMatch, "Disabled fallback ignores path");
        var verified = Match(true);
        check(verified.Kind == DxbcInspector.ShcdMatchKind.VerifiedFallback, "Unchanged binary verifies");
        var mismatched = expected.Outputs.ToArray();
        mismatched[0] = first with { SemanticName = "OTHER" };
        layouts[fallback] = expected with { Outputs = mismatched };
        var rejected = Match(true);
        check(rejected.Kind == DxbcInspector.ShcdMatchKind.RejectedFallback && rejected.Reason.Contains("输出"),
            "Same path and count with different output semantic rejects fallback");
        check(Match(true, hash).Kind == DxbcInspector.ShcdMatchKind.ExactHash, "Exact hash precedes fallback");
        var accounting = new DxbcInspector.ShaderScanAccounting();
        bool Unexpected(ulong _, string source) => throw new InvalidOperationException(source);
        check(!accounting.RecordShcdOutcome(Match(false), Unexpected, path) &&
              !accounting.RecordShcdOutcome(rejected, Unexpected, path) &&
              accounting.FallbackRejected == 1 && accounting.LastFallbackNote == rejected.Reason,
              "Ignored and rejected candidates never call registration");
        check(!accounting.RecordShcdOutcome(verified, (_, _) => false, path) &&
              accounting.FallbackVerified == 1 && accounting.FallbackRegistered == 0 &&
              accounting.MatchedShaders == 0, "Verification alone does not count as registration");
        check(accounting.RecordShcdOutcome(verified, (h, s) => h == fallback && s == $"VerifiedPathFallback:{path}", path)
              && accounting.FallbackVerified == 2 && accounting.FallbackRegistered == 1,
              "Verified registration counts separately");
        check(accounting.RecordShcdOutcome(Match(true, hash), (h, _) => h == hash, path) &&
              !accounting.RecordExactShpkMatch(hash, path, (_, _) => false) &&
              accounting.RecordExactShpkMatch(hash, path, (_, _) => true) && accounting.ExactMatched == 2,
              "Exact SHCD and SHPK counts require registration success");
        accounting.RecordLightingCaptureTrigger(false);
        accounting.RecordLightingCaptureTrigger(true);
        check(accounting.LightingCaptureTriggers == 1 && accounting.MatchedShaders == 3,
              "Lighting trigger excluded from shader replacement total");
    }
}
