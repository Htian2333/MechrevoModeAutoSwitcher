using Microsoft.Win32;
using MechrevoModeSwitcher.Core;

namespace MechrevoModeSwitcher.SystemServices;

/// <summary>开机自启：HKCU Run，带 --tray 参数后台启动（仅托盘，不显示主界面）。</summary>
public static class StartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "MechrevoModeSwitcher";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch (Exception ex)
        {
            Logger.Warn("读取开机自启状态失败: " + ex.Message);
            return false;
        }
    }

    /// <summary>启动时按配置对齐注册表：开启则确保指向当前 exe 且带 --tray，关闭则移除。</summary>
    public static void Ensure(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key == null)
            {
                return;
            }
            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe))
                {
                    return;
                }
                var expected = $"\"{exe}\" --tray";
                if (!string.Equals(key.GetValue(ValueName) as string, expected, StringComparison.Ordinal))
                {
                    key.SetValue(ValueName, expected);
                    Logger.Info("已更新开机自启项（后台托盘启动）");
                }
            }
            else if (key.GetValue(ValueName) != null)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                Logger.Info("已移除开机自启项");
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("同步开机自启状态失败: " + ex.Message);
        }
    }

    public static void SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key == null)
            {
                return;
            }
            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe))
                {
                    return;
                }
                key.SetValue(ValueName, $"\"{exe}\" --tray");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
            Logger.Info($"开机自启已{(enabled ? "开启" : "关闭")}");
        }
        catch (Exception ex)
        {
            Logger.Warn("设置开机自启失败: " + ex.Message);
        }
    }
}
