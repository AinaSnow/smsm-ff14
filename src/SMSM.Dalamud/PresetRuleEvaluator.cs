namespace SMSM.Dalamud;

public static class CutsceneStateClassifier
{
    /// <summary>
    /// Distinguishes genuine cinematic story cutscenes from scripted movement/flight/transit locks
    /// (such as Cosmic Exploration Cosmo Liner flights, chocobo porters, or dungeon jump pads).
    /// OccupiedInCutSceneEvent fires on many non-cinematic transit events, and any state where
    /// normal exploration HUD (HP/CP bar or minimap) remains visible is NOT a cinematic cutscene.
    /// </summary>
    public static bool IsCinematicCutscene(
        bool watchingCutscene,
        bool watchingCutscene78,
        bool betweenAreas,
        bool gameplayHudVisible)
    {
        if (betweenAreas || gameplayHudVisible)
            return false;
        return watchingCutscene || watchingCutscene78;
    }
}

public enum PresetRuleActionKind
{
    NoChange = 0,
    ApplyPreset = 1,
    RestoreManualBaseline = 2,
}

public readonly record struct PresetRuleDecision(
    PresetRuleActionKind Kind,
    string RuleKey,
    string PresetName);

public readonly record struct PresetRuleInputs(
    bool CutsceneCinemaEnabled,
    bool IsInCutscene,
    string PresetForCutscene,
    bool EnableZoneAutoPresets,
    uint TerritoryId,
    IReadOnlyDictionary<uint, string> ZonePresets,
    bool EnableEnvAutoPresets,
    bool IsRaining,
    float EorzeaHour,
    string PresetForDay,
    string PresetForDusk,
    string PresetForNight,
    string PresetForRain,
    IReadOnlyDictionary<string, string> SavedPresets,
    string PresetForDawn = "",
    bool IsSnowing = false,
    string PresetForSnow = "",
    bool IsFoggy = false,
    string PresetForFog = "",
    bool IsExotic = false,
    string PresetForExotic = "");

/// <summary>
/// Deterministic priority evaluator for Cutscene > Zone > Env (Rain > Dusk > Night > Day) > Manual Baseline (S02).
/// Tracks whether the current visual state comes from an automatic rule so exiting a cutscene, changing zones,
/// removing a preset, fixing an invalid same-name preset, or disabling automation cleanly restores or applies
/// the effective state without overwriting the user's manual baseline.
/// </summary>
public sealed class PresetRuleEvaluator
{
    private string _prevRuleKey = string.Empty;
    private string _prevPresetName = string.Empty;
    private string _prevPresetCode = string.Empty;
    private bool _hasPrevState;

    public string ActiveRuleKey { get; private set; } = string.Empty;
    public string ActivePresetName { get; private set; } = string.Empty;
    public string ActivePresetCode { get; private set; } = string.Empty;
    public bool IsAutoRuleActive => !string.IsNullOrEmpty(ActiveRuleKey);

    public void Reset()
    {
        ActiveRuleKey = string.Empty;
        ActivePresetName = string.Empty;
        ActivePresetCode = string.Empty;
        _hasPrevState = false;
    }

    public void MarkManualOverride()
    {
        ActiveRuleKey = string.Empty;
        ActivePresetName = string.Empty;
        ActivePresetCode = string.Empty;
        _hasPrevState = false;
    }

    /// <summary>
    /// Reverts the state transition made by the most recent Evaluate() call if applying the target preset failed.
    /// Prevents a broken share code from being latched as active and blocking future retries or fallthrough.
    /// </summary>
    public void RevertLastDecision()
    {
        if (!_hasPrevState)
            return;
        ActiveRuleKey = _prevRuleKey;
        ActivePresetName = _prevPresetName;
        ActivePresetCode = _prevPresetCode;
        _hasPrevState = false;
    }

    public PresetRuleDecision Evaluate(in PresetRuleInputs input) =>
        Evaluate(in input, isPresetCodeValid: null);

    public PresetRuleDecision Evaluate(in PresetRuleInputs input, Func<string, bool>? isPresetCodeValid)
    {
        var (desiredKey, desiredPreset, desiredCode) = ResolveDesiredRule(in input, isPresetCodeValid);

        if (desiredKey == ActiveRuleKey &&
            desiredPreset == ActivePresetName &&
            desiredCode == ActivePresetCode)
        {
            return new PresetRuleDecision(PresetRuleActionKind.NoChange, ActiveRuleKey, ActivePresetName);
        }

        _prevRuleKey = ActiveRuleKey;
        _prevPresetName = ActivePresetName;
        _prevPresetCode = ActivePresetCode;
        _hasPrevState = true;

        if (string.IsNullOrEmpty(desiredKey))
        {
            var wasAuto = IsAutoRuleActive;
            ActiveRuleKey = string.Empty;
            ActivePresetName = string.Empty;
            ActivePresetCode = string.Empty;
            return wasAuto
                ? new PresetRuleDecision(PresetRuleActionKind.RestoreManualBaseline, string.Empty, string.Empty)
                : new PresetRuleDecision(PresetRuleActionKind.NoChange, string.Empty, string.Empty);
        }

        ActiveRuleKey = desiredKey;
        ActivePresetName = desiredPreset;
        ActivePresetCode = desiredCode;
        return new PresetRuleDecision(PresetRuleActionKind.ApplyPreset, desiredKey, desiredPreset);
    }

    private static bool TryGetValidSavedPreset(
        IReadOnlyDictionary<string, string> savedPresets,
        string? name,
        Func<string, bool>? isPresetCodeValid,
        out string validName,
        out string validCode)
    {
        validName = string.Empty;
        validCode = string.Empty;
        if (string.IsNullOrWhiteSpace(name))
            return false;
        if (!savedPresets.TryGetValue(name, out var code) || string.IsNullOrWhiteSpace(code))
            return false;
        if (isPresetCodeValid != null && !isPresetCodeValid(code))
            return false;
        validName = name;
        validCode = code;
        return true;
    }

    private static (string RuleKey, string PresetName, string PresetCode) ResolveDesiredRule(
        in PresetRuleInputs input,
        Func<string, bool>? isPresetCodeValid)
    {
        // Priority 1: Cutscene Cinema Preset
        if (input.CutsceneCinemaEnabled &&
            input.IsInCutscene &&
            TryGetValidSavedPreset(input.SavedPresets, input.PresetForCutscene, isPresetCodeValid, out var csName, out var csCode))
        {
            return ($"cutscene:{csName}", csName, csCode);
        }

        // Priority 2: Zone-Aware Preset
        if (input.EnableZoneAutoPresets &&
            input.TerritoryId != 0 &&
            input.ZonePresets.TryGetValue(input.TerritoryId, out var zonePreset) &&
            TryGetValidSavedPreset(input.SavedPresets, zonePreset, isPresetCodeValid, out var zName, out var zCode))
        {
            return ($"zone:{input.TerritoryId}:{zName}", zName, zCode);
        }

        // Priority 3: ET / Weather Auto Preset (Rain > Snow > Exotic > Fog > Dawn > Dusk > Night > Day)
        if (input.EnableEnvAutoPresets && input.SavedPresets.Count > 0)
        {
            string bucket;
            string envPreset;
            if (input.IsRaining && !string.IsNullOrWhiteSpace(input.PresetForRain))
            {
                bucket = "Rain";
                envPreset = input.PresetForRain;
            }
            else if (input.IsSnowing && !string.IsNullOrWhiteSpace(input.PresetForSnow))
            {
                bucket = "Snow";
                envPreset = input.PresetForSnow;
            }
            else if (input.IsExotic && !string.IsNullOrWhiteSpace(input.PresetForExotic))
            {
                bucket = "Exotic";
                envPreset = input.PresetForExotic;
            }
            else if (input.IsFoggy && !string.IsNullOrWhiteSpace(input.PresetForFog))
            {
                bucket = "Fog";
                envPreset = input.PresetForFog;
            }
            else if (input.EorzeaHour >= 5f && input.EorzeaHour < 7.5f && !string.IsNullOrWhiteSpace(input.PresetForDawn))
            {
                bucket = "Dawn";
                envPreset = input.PresetForDawn;
            }
            else if (input.EorzeaHour >= 16.5f && input.EorzeaHour < 19.5f && !string.IsNullOrWhiteSpace(input.PresetForDusk))
            {
                bucket = "Dusk";
                envPreset = input.PresetForDusk;
            }
            else if ((input.EorzeaHour >= 19.5f || input.EorzeaHour < 5f) && !string.IsNullOrWhiteSpace(input.PresetForNight))
            {
                bucket = "Night";
                envPreset = input.PresetForNight;
            }
            else
            {
                bucket = "Day";
                envPreset = input.PresetForDay;
            }

            if (TryGetValidSavedPreset(input.SavedPresets, envPreset, isPresetCodeValid, out var eName, out var eCode))
                return ($"env:{bucket}:{eName}", eName, eCode);
        }

        return (string.Empty, string.Empty, string.Empty);
    }
}

public readonly record struct PresetSavePlan(
    bool CancelAutoCrossfade,
    bool BaselineUpdated,
    bool UseBaselineVisualForDisk,
    string VisualCodeToPersist);

/// <summary>
/// Pure-logic coordinator protecting the user's manual visual baseline from being overwritten by
/// non-visual preference changes (such as disabling automation or editing bindings) or interrupted
/// automatic preset crossfades (S02).
/// </summary>
public sealed class PresetBaselineCoordinator
{
    public PresetRuleEvaluator Evaluator { get; } = new();
    public string ManualBaselineCode { get; private set; } = string.Empty;
    public bool CrossfadeActive { get; private set; }
    public bool CrossfadeIsAutoRule { get; private set; }
    public bool CrossfadeIsRestoreManualBaseline { get; private set; }
    public string CrossfadeTargetCode { get; private set; } = string.Empty;

    public bool IsAutoRuleActive => Evaluator.IsAutoRuleActive;
    public string ActiveAutoRuleLabel => Evaluator.IsAutoRuleActive ? Evaluator.ActivePresetName : "手动基线";
    public bool IsAutoVisualOverrideActive => Evaluator.IsAutoRuleActive || (CrossfadeActive && CrossfadeIsAutoRule);

    public void Initialize(string initialManualBaselineCode)
    {
        ManualBaselineCode = initialManualBaselineCode ?? string.Empty;
        CrossfadeActive = false;
        CrossfadeIsAutoRule = false;
        CrossfadeIsRestoreManualBaseline = false;
        CrossfadeTargetCode = string.Empty;
        Evaluator.Reset();
    }

    public PresetSavePlan PlanUserSave(bool visualSettingsChanged, string currentVisualCode) =>
        PlanUserSave(visualSettingsChanged, currentVisualCode, visualParametersActuallyChanged: true);

    public PresetSavePlan PlanUserSave(
        bool visualSettingsChanged,
        string currentVisualCode,
        bool visualParametersActuallyChanged)
    {
        if (!visualSettingsChanged || !visualParametersActuallyChanged)
        {
            // Changing automation toggles, preset bindings, hotkeys, diagnostics, or clicking a no-op
            // visual control MUST NEVER overwrite the manual visual baseline or persist temporary
            // auto-rule / mid-crossfade visual values.
            var useBaseline = IsAutoVisualOverrideActive && !string.IsNullOrWhiteSpace(ManualBaselineCode);
            return new PresetSavePlan(
                CancelAutoCrossfade: false,
                BaselineUpdated: false,
                UseBaselineVisualForDisk: useBaseline,
                VisualCodeToPersist: useBaseline ? ManualBaselineCode : currentVisualCode);
        }

        var cancelAuto = CrossfadeActive && CrossfadeIsAutoRule;
        if (cancelAuto)
        {
            CrossfadeActive = false;
            CrossfadeIsAutoRule = false;
            CrossfadeIsRestoreManualBaseline = false;
            CrossfadeTargetCode = string.Empty;
        }

        ManualBaselineCode = currentVisualCode;
        return new PresetSavePlan(
            CancelAutoCrossfade: cancelAuto,
            BaselineUpdated: true,
            UseBaselineVisualForDisk: false,
            VisualCodeToPersist: currentVisualCode);
    }

    public void OnManualPresetAppliedImmediately(string appliedVisualCode)
    {
        CrossfadeActive = false;
        CrossfadeIsAutoRule = false;
        CrossfadeIsRestoreManualBaseline = false;
        CrossfadeTargetCode = string.Empty;
        Evaluator.MarkManualOverride();
        ManualBaselineCode = appliedVisualCode;
    }

    public void OnAutoPresetAppliedImmediately()
    {
        CrossfadeActive = false;
        CrossfadeIsAutoRule = false;
        CrossfadeIsRestoreManualBaseline = false;
        CrossfadeTargetCode = string.Empty;
    }

    public void OnCrossfadeStarted(string targetCode, bool isAutoRule, bool isRestoreManualBaseline = false)
    {
        if (!isAutoRule)
        {
            Evaluator.MarkManualOverride();
            ManualBaselineCode = targetCode;
        }

        CrossfadeActive = true;
        CrossfadeIsAutoRule = isAutoRule;
        CrossfadeIsRestoreManualBaseline = isAutoRule && isRestoreManualBaseline;
        CrossfadeTargetCode = targetCode;
    }

    public bool OnCrossfadeCompleted(string appliedVisualCode)
    {
        var wasAuto = CrossfadeIsAutoRule;
        var wasRestore = CrossfadeIsRestoreManualBaseline;
        CrossfadeActive = false;
        CrossfadeIsAutoRule = false;
        CrossfadeIsRestoreManualBaseline = false;
        CrossfadeTargetCode = string.Empty;

        if (!wasAuto)
        {
            ManualBaselineCode = appliedVisualCode;
            return true;
        }

        return wasRestore;
    }

    public PresetRuleDecision EvaluateAutoRules(in PresetRuleInputs input, Func<string, bool>? isPresetCodeValid = null) =>
        Evaluator.Evaluate(in input, isPresetCodeValid);

    public void RevertLastAutoDecision() => Evaluator.RevertLastDecision();
}
