using System.Text.Json;
using MechrevoModeSwitcher.Models;

namespace MechrevoModeSwitcher.Core;

/// <summary>配置读写（%LOCALAPPDATA%\MechrevoModeSwitcher\config.json），原子保存并广播变更。</summary>
public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();
    private AppSettings _settings = new();

    public event Action? Changed;

    public AppSettings Settings
    {
        get
        {
            lock (_gate)
            {
                return _settings;
            }
        }
    }

    public void Load()
    {
        try
        {
            if (File.Exists(AppPaths.ConfigFile))
            {
                var json = File.ReadAllText(AppPaths.ConfigFile);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts);
                if (loaded != null)
                {
                    // 旧默认回退延迟 5000ms 对退出响应过慢，迁移为 1000ms。
                    if (loaded.RevertDelayMs == 5000)
                    {
                        loaded.RevertDelayMs = 1000;
                    }
                    Normalize(loaded);
                    lock (_gate)
                    {
                        _settings = loaded;
                    }
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("读取配置失败，使用默认配置: " + ex.Message);
        }

        lock (_gate)
        {
            _settings = new AppSettings();
        }
    }

    public void Update(Action<AppSettings> mutate)
    {
        lock (_gate)
        {
            mutate(_settings);
            Normalize(_settings);
            SaveLocked();
        }
        Changed?.Invoke();
    }

    public void Save()
    {
        lock (_gate)
        {
            Normalize(_settings);
            SaveLocked();
        }
        Changed?.Invoke();
    }

    private static void Normalize(AppSettings s)
    {
        s.Rules ??= new List<SwitchRule>();
        if (s.NotificationHoldMs is not (1000 or 1500 or 2000 or 3000 or 5000))
        {
            s.NotificationHoldMs = 1500;
        }
        s.EnterDebounceMs = Math.Clamp(s.EnterDebounceMs, 0, 10_000);
        s.RevertDelayMs = Math.Clamp(s.RevertDelayMs, 0, 120_000);
        s.DefaultProfileIndex = Math.Clamp(s.DefaultProfileIndex, 0, 4);
        s.DefaultTurboMode = Math.Clamp(s.DefaultTurboMode, 0, 1);
        if (s.DefaultMode < 0 || s.DefaultMode > 3)
        {
            s.DefaultMode = (int)OperatingMode.Customize;
        }
        foreach (var rule in s.Rules)
        {
            rule.Id = string.IsNullOrWhiteSpace(rule.Id) ? Guid.NewGuid().ToString("N") : rule.Id;
            rule.ProcessName = NormalizeProcessName(rule.ProcessName);
            rule.TargetProfileIndex = Math.Clamp(rule.TargetProfileIndex, 0, 4);
            rule.TargetTurboMode = Math.Clamp(rule.TargetTurboMode, 0, 1);
            if (rule.TargetMode < 0 || rule.TargetMode > 3)
            {
                rule.TargetMode = (int)OperatingMode.Turbo;
            }
            if (string.IsNullOrWhiteSpace(rule.DisplayName))
            {
                rule.DisplayName = rule.ProcessName;
            }
        }
    }

    public static string NormalizeProcessName(string? name)
    {
        var trimmed = (name ?? "").Trim().Trim('"');
        if (trimmed.Length == 0)
        {
            return "";
        }
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }
        return trimmed + ".exe";
    }

    private void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            var json = JsonSerializer.Serialize(_settings, JsonOpts);
            var tmp = AppPaths.ConfigFile + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, AppPaths.ConfigFile, overwrite: true);
        }
        catch (Exception ex)
        {
            Logger.Warn("保存配置失败: " + ex.Message);
        }
    }
}
