using System.Diagnostics;
using MechrevoModeSwitcher.Core;

namespace MechrevoModeSwitcher.Automation;

public sealed record ProcessListItem(int Pid, string Name, string Title, string? ExePath)
{
    public string PidText => $"PID {Pid}";
}

public static class ProcessCatalog
{
    private static readonly HashSet<string> IgnoredSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "Memory Compression", "Secure System",
        "smss", "csrss", "wininit", "services", "lsass", "winlogon", "fontdrvhost", "dwm",
        "conhost", "svchost", "spoolsv", "taskhostw", "taskhost", "sihost", "ctfmon",
        "RuntimeBroker", "SearchHost", "SearchIndexer", "SearchProtocolHost", "SearchFilterHost",
        "StartMenuExperienceHost", "ShellExperienceHost", "TextInputHost", "ApplicationFrameHost",
        "Widgets", "WidgetServiceHost", "LockApp", "LogonUI", "WmiPrvSE", "MsMpEng", "NisSrv",
        "SecurityHealthService", "SecurityHealthSystray", "smartscreen", "backgroundTaskHost",
        "dllhost", "CompPkgSrv", "audiodg", "consent", "UserOOBEBroker", "sppsvc", "wisvc",
        "TrustedInstaller", "TiWorker", "MoUsoCoreWorker", "explorer", "ShellHost",
        "SystemSettings", "GameBarPresenceWriter", "GameBarFTServer", "StartMenu"
    };

    /// <summary>
    /// 枚举进程：filterSystem=true 时仅列出有可见窗口的用户应用并屏蔽系统相关进程；
    /// filterSystem=false 时列出全部进程（仍排除 Idle/System 与自身，按进程名去重）。
    /// </summary>
    public static List<ProcessListItem> GetProcesses(bool filterSystem = true)
    {
        var byName = new Dictionary<string, ProcessListItem>(StringComparer.OrdinalIgnoreCase);
        var selfPid = Environment.ProcessId;
        var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var winAppsDir = string.IsNullOrWhiteSpace(programFiles) ? "" : Path.Combine(programFiles, "WindowsApps");

        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id <= 4 || p.Id == selfPid)
                {
                    continue;
                }
                var rawName = p.ProcessName;
                if (string.IsNullOrWhiteSpace(rawName))
                {
                    continue;
                }

                var title = "";
                try
                {
                    title = (p.MainWindowTitle ?? "").Trim();
                }
                catch
                {
                    // ignore
                }
                if (filterSystem && string.IsNullOrWhiteSpace(title))
                {
                    continue;
                }

                var name = ConfigStore.NormalizeProcessName(rawName);
                var bareName = Path.GetFileNameWithoutExtension(name);
                if (string.Equals(bareName, "MechrevoModeSwitcher", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (filterSystem &&
                    (IgnoredSystemProcesses.Contains(rawName) ||
                     IgnoredSystemProcesses.Contains(bareName)))
                {
                    continue;
                }

                // 使用模块快照查询路径，绝不打开目标进程句柄或申请 VM_READ。
                var exePath = SafeProcess.TryGetImagePath(p.Id);

                if (filterSystem && IsSystemPath(exePath, windowsDir, winAppsDir))
                {
                    continue;
                }

                var item = new ProcessListItem(p.Id, name, title, exePath);
                if (!byName.TryGetValue(name, out var existing))
                {
                    byName[name] = item;
                }
                else if (PreferCandidate(item, existing))
                {
                    byName[name] = item;
                }
            }
            catch
            {
                // ignore
            }
            finally
            {
                p.Dispose();
            }
        }

        return byName.Values
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool PreferCandidate(ProcessListItem candidate, ProcessListItem existing)
    {
        var candidateHasTitle = !string.IsNullOrWhiteSpace(candidate.Title);
        var existingHasTitle = !string.IsNullOrWhiteSpace(existing.Title);
        if (candidateHasTitle != existingHasTitle)
        {
            return candidateHasTitle;
        }
        var candidateHasPath = !string.IsNullOrWhiteSpace(candidate.ExePath);
        var existingHasPath = !string.IsNullOrWhiteSpace(existing.ExePath);
        return candidateHasPath && !existingHasPath;
    }

    private static bool IsSystemPath(string? exePath, string windowsDir, string winAppsDir)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return false;
        }
        if (!string.IsNullOrWhiteSpace(windowsDir) &&
            exePath.StartsWith(windowsDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (!string.IsNullOrWhiteSpace(winAppsDir) &&
            exePath.StartsWith(winAppsDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return exePath.Contains(@"\Windows Defender\", StringComparison.OrdinalIgnoreCase) ||
               exePath.Contains(@"\Windows NT\", StringComparison.OrdinalIgnoreCase) ||
               exePath.Contains(@"\ProgramData\Microsoft\Windows\", StringComparison.OrdinalIgnoreCase);
    }
}
