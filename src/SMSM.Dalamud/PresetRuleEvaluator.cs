namespace SMSM.Dalamud;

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
    IReadOnlyDictionary<string, string> SavedPresets);

/// <summary>
/// Deterministic priority evaluator for Cutscene > Zone > Env (Rain > Dusk > Night > Day) > Manual Baseline (S02).
/// Tracks whether the current visual state comes from an automatic rule so exiting a cutscene, changing zones,
/// removing a preset, or disabling automation cleanly restores the user's manual baseline without overwriting it.
/// </summary>
public sealed class PresetRuleEvaluator
{
    public string ActiveRuleKey { get; private set; } = string.Empty;
    public string ActivePresetName { get; private set; } = string.Empty;
    public bool IsAutoRuleActive => !string.IsNullOrEmpty(ActiveRuleKey);

    public void Reset()
    {
        ActiveRuleKey = string.Empty;
        ActivePresetName = string.Empty;
    }

    public void MarkManualOverride()
    {
        ActiveRuleKey = string.Empty;
        ActivePresetName = string.Empty;
    }

    public PresetRuleDecision Evaluate(in PresetRuleInputs input)
    {
        var (desiredKey, desiredPreset) = ResolveDesiredRule(in input);

        if (desiredKey == ActiveRuleKey && desiredPreset == ActivePresetName)
            return new PresetRuleDecision(PresetRuleActionKind.NoChange, ActiveRuleKey, ActivePresetName);

        if (string.IsNullOrEmpty(desiredKey))
        {
            var wasAuto = IsAutoRuleActive;
            ActiveRuleKey = string.Empty;
            ActivePresetName = string.Empty;
            return wasAuto
                ? new PresetRuleDecision(PresetRuleActionKind.RestoreManualBaseline, string.Empty, string.Empty)
                : new PresetRuleDecision(PresetRuleActionKind.NoChange, string.Empty, string.Empty);
        }

        ActiveRuleKey = desiredKey;
        ActivePresetName = desiredPreset;
        return new PresetRuleDecision(PresetRuleActionKind.ApplyPreset, desiredKey, desiredPreset);
    }

    private static (string RuleKey, string PresetName) ResolveDesiredRule(in PresetRuleInputs input)
    {
        // Priority 1: Cutscene Cinema Preset
        if (input.CutsceneCinemaEnabled &&
            input.IsInCutscene &&
            !string.IsNullOrWhiteSpace(input.PresetForCutscene) &&
            input.SavedPresets.ContainsKey(input.PresetForCutscene))
        {
            return ($"cutscene:{input.PresetForCutscene}", input.PresetForCutscene);
        }

        // Priority 2: Zone-Aware Preset
        if (input.EnableZoneAutoPresets &&
            input.TerritoryId != 0 &&
            input.ZonePresets.TryGetValue(input.TerritoryId, out var zonePreset) &&
            !string.IsNullOrWhiteSpace(zonePreset) &&
            input.SavedPresets.ContainsKey(zonePreset))
        {
            return ($"zone:{input.TerritoryId}:{zonePreset}", zonePreset);
        }

        // Priority 3: ET / Weather Auto Preset
        if (input.EnableEnvAutoPresets && input.SavedPresets.Count > 0)
        {
            string bucket;
            string envPreset;
            if (input.IsRaining && !string.IsNullOrWhiteSpace(input.PresetForRain))
            {
                bucket = "Rain";
                envPreset = input.PresetForRain;
            }
            else if (input.EorzeaHour >= 17f && input.EorzeaHour < 20f && !string.IsNullOrWhiteSpace(input.PresetForDusk))
            {
                bucket = "Dusk";
                envPreset = input.PresetForDusk;
            }
            else if ((input.EorzeaHour >= 20f || input.EorzeaHour < 6f) && !string.IsNullOrWhiteSpace(input.PresetForNight))
            {
                bucket = "Night";
                envPreset = input.PresetForNight;
            }
            else
            {
                bucket = "Day";
                envPreset = input.PresetForDay;
            }

            if (!string.IsNullOrWhiteSpace(envPreset) && input.SavedPresets.ContainsKey(envPreset))
                return ($"env:{bucket}:{envPreset}", envPreset);
        }

        return (string.Empty, string.Empty);
    }
}
