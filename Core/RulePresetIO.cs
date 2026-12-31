using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using MechrevoModeSwitcher.Models;

namespace MechrevoModeSwitcher.Core;

/// <summary>预设规则导入/导出（仅规则与回退档，不涉及其他配置）。</summary>
public static class RulePresetIO
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static RulePreset FromSettings(AppSettings settings)
    {
        var preset = new RulePreset
        {
            Version = 1,
            DefaultMode = settings.DefaultMode,
            DefaultProfileIndex = settings.DefaultProfileIndex,
            DefaultTurboMode = settings.DefaultTurboMode,
            DefaultNoAction = settings.DefaultNoAction
        };
        foreach (var rule in settings.Rules)
        {
            preset.Rules.Add(CloneRule(rule));
        }
        return preset;
    }

    public static string Serialize(RulePreset preset) => JsonSerializer.Serialize(preset, JsonOpts);

    public static RulePreset? Deserialize(string json)
    {
        try
        {
            var preset = JsonSerializer.Deserialize<RulePreset>(json, JsonOpts);
            if (preset == null || preset.Rules == null)
            {
                return null;
            }
            return preset;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>导入时重建规则 Id、规范化进程名并按进程名/路径去重。</summary>
    public static List<SwitchRule> SanitizeRules(IEnumerable<SwitchRule>? rules)
    {
        var result = new List<SwitchRule>();
        if (rules == null)
        {
            return result;
        }
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in rules)
        {
            if (rule == null)
            {
                continue;
            }
            var processName = ConfigStore.NormalizeProcessName(rule.ProcessName);
            if (string.IsNullOrWhiteSpace(processName) || !seenNames.Add(processName))
            {
                continue;
            }
            var exePath = string.IsNullOrWhiteSpace(rule.ExePath) ? null : rule.ExePath.Trim();
            if (exePath != null && !seenPaths.Add(exePath))
            {
                continue;
            }
            var display = string.IsNullOrWhiteSpace(rule.DisplayName)
                ? Path.GetFileNameWithoutExtension(processName)
                : rule.DisplayName.Trim();
            result.Add(new SwitchRule
            {
                Id = Guid.NewGuid().ToString("N"),
                DisplayName = string.IsNullOrWhiteSpace(display) ? processName : display,
                ProcessName = processName,
                ExePath = exePath,
                TargetMode = rule.TargetMode,
                TargetProfileIndex = rule.TargetProfileIndex,
                TargetTurboMode = rule.TargetTurboMode,
                Enabled = rule.Enabled
            });
        }
        return result;
    }

    private static SwitchRule CloneRule(SwitchRule rule) => new()
    {
        Id = rule.Id,
        DisplayName = rule.DisplayName,
        ProcessName = rule.ProcessName,
        ExePath = rule.ExePath,
        TargetMode = rule.TargetMode,
        TargetProfileIndex = rule.TargetProfileIndex,
        TargetTurboMode = rule.TargetTurboMode,
        Enabled = rule.Enabled
    };
}
