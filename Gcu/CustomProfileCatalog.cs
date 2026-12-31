using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using MechrevoModeSwitcher.Core;
using MechrevoModeSwitcher.Models;

namespace MechrevoModeSwitcher.Gcu;

/// <summary>
/// 自定义档目录（只读）：
/// - 别名：CCUWinUI UWP LocalSettings（settings.dat → LocalState\ModeProfile），RegLoadAppKey 读取；
/// - 数值：MyControlCenter\UserPofiles\Mode4_Profile{1..5}.json（不读取风扇曲线）。
/// </summary>
public sealed class CustomProfileCatalog
{
    private readonly object _gate = new();
    private IReadOnlyList<CustomProfileInfo> _profiles = BuildFallback(null);

    public event Action? Changed;

    public IReadOnlyList<CustomProfileInfo> Profiles
    {
        get
        {
            lock (_gate)
            {
                return _profiles;
            }
        }
    }

    public bool HasGcuConfig { get; private set; }

    public CustomProfileCatalog()
    {
        _profiles = BuildFallback(null);
    }

    public void Refresh()
    {
        IReadOnlyList<CustomProfileInfo> list;
        try
        {
            var aliases = ReadCustomAliases();
            var baseDir = FindMyControlCenterDir();
            HasGcuConfig = baseDir != null;
            list = LoadProfiles(baseDir, aliases);
        }
        catch (Exception ex)
        {
            Logger.Warn("读取自定义档目录失败（已降级）: " + ex.Message);
            list = BuildFallback(null);
            HasGcuConfig = false;
        }

        lock (_gate)
        {
            _profiles = list;
        }
        Changed?.Invoke();
    }

    private static IReadOnlyList<CustomProfileInfo> BuildFallback(string?[]? aliases)
    {
        var list = new List<CustomProfileInfo>(5);
        for (var i = 0; i < 5; i++)
        {
            var alias = aliases != null && aliases[i] != null ? aliases[i]! : $"自定义 {i + 1}";
            list.Add(new CustomProfileInfo
            {
                Index = i,
                AliasName = string.IsNullOrWhiteSpace(alias) ? $"自定义 {i + 1}" : alias,
                InternalName = $"Mode4_Profile{i + 1}",
                DataLoaded = false
            });
        }
        return list;
    }

    private static IReadOnlyList<CustomProfileInfo> LoadProfiles(string? baseDir, string?[] aliases)
    {
        if (baseDir == null)
        {
            return BuildFallback(aliases);
        }

        var list = new List<CustomProfileInfo>(5);
        for (var i = 0; i < 5; i++)
        {
            var internalName = $"Mode4_Profile{i + 1}";
            var alias = aliases.Length > i ? aliases[i] : null;
            var file = Path.Combine(baseDir, "UserPofiles", internalName + ".json");

            if (!File.Exists(file))
            {
                list.Add(new CustomProfileInfo
                {
                    Index = i,
                    AliasName = string.IsNullOrWhiteSpace(alias) ? $"自定义 {i + 1}" : alias!,
                    InternalName = internalName,
                    DataLoaded = false
                });
                continue;
            }

            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var doc = JsonDocument.Parse(fs);
                var root = doc.RootElement;

                var internalDisplayName = GetStr(root, "CustomizeName");
                if (string.IsNullOrWhiteSpace(alias))
                {
                    alias = !string.IsNullOrWhiteSpace(internalDisplayName) && !int.TryParse(internalDisplayName, out _)
                        ? internalDisplayName
                        : null;
                }

                var cpu = GetObj(root, "CPU");
                var gpu = GetObj(root, "GPU");
                var mem = GetObj(root, "MEM");

                list.Add(new CustomProfileInfo
                {
                    Index = i,
                    AliasName = string.IsNullOrWhiteSpace(alias) ? $"自定义 {i + 1}" : alias!,
                    InternalName = internalName,
                    DataLoaded = true,
                    CpuPl1 = GetInt(cpu, "PL1"),
                    CpuPl2 = GetInt(cpu, "PL2"),
                    CpuPl4 = GetInt(cpu, "PL4"),
                    CpuTccOffsetEnabled = GetBool(cpu, "TccOffsetSwitch"),
                    CpuTccOffset = GetInt(cpu, "TccOffset"),
                    GpuTgp = GetInt(gpu, "ConfigurableTGPTarget"),
                    GpuDynamicBoost = GetInt(gpu, "DynamicBoost"),
                    GpuCoreOffset = GetInt(gpu, "CoreClockOffsetOC"),
                    GpuMemoryOffset = GetInt(gpu, "MemoryClockOffsetOC"),
                    OverClockingEnabled = GetInt(root, "OverClockingEnabled") != 0,
                    MemoryOverClockSwitch = GetInt(mem, "MemoryOverClockSwitch") != 0
                });
            }
            catch (Exception ex)
            {
                Logger.Warn($"解析 {internalName}.json 失败（只读）: {ex.Message}");
                list.Add(new CustomProfileInfo
                {
                    Index = i,
                    AliasName = string.IsNullOrWhiteSpace(alias) ? $"自定义 {i + 1}" : alias!,
                    InternalName = internalName,
                    DataLoaded = false
                });
            }
        }
        return list;
    }

    private static string? FindMyControlCenterDir()
    {
        var candidates = new List<string>
        {
            @"C:\Program Files\OEM\机械革命控制中心\AiStoneService\MyControlCenter"
        };
        try
        {
            var oem = @"C:\Program Files\OEM";
            if (Directory.Exists(oem))
            {
                foreach (var dir in Directory.EnumerateDirectories(oem))
                {
                    candidates.Add(Path.Combine(dir, "AiStoneService", "MyControlCenter"));
                }
            }
        }
        catch
        {
            // ignore
        }
        return candidates.FirstOrDefault(Directory.Exists);
    }

    // ---------- UWP LocalSettings 别名读取（只读） ----------

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegLoadAppKey(string lpFile, out IntPtr phkResult, int samDesired, int dwOptions, int reserved);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegOpenKeyEx(IntPtr hKey, string lpSubKey, int ulOptions, int samDesired, out IntPtr phkResult);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegQueryValueEx(
        IntPtr hKey, string lpValueName, IntPtr lpReserved, out int lpType, [Out] byte[]? lpData, ref int lpcbData);

    [DllImport("advapi32.dll")]
    private static extern int RegCloseKey(IntPtr hKey);

    private const int KeyRead = 0x20019;

    private static string?[] ReadCustomAliases()
    {
        var result = new string?[5];
        try
        {
            var packagesRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
            if (!Directory.Exists(packagesRoot))
            {
                return result;
            }

            var candidates = Directory.EnumerateDirectories(packagesRoot, "CCU.WinUI_*")
                .Select(d => Path.Combine(d, "Settings", "settings.dat"))
                .Where(File.Exists)
                .Select(p => new FileInfo(p))
                .OrderByDescending(fi => fi.LastWriteTimeUtc)
                .ToList();

            foreach (var fi in candidates)
            {
                if (TryReadAliasesFromSettings(fi.FullName, result))
                {
                    return result;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("读取 CCU 别名列表失败（只读）: " + ex.Message);
        }
        return result;
    }

    private static bool TryReadAliasesFromSettings(string path, string?[] aliases)
    {
        var hive = IntPtr.Zero;
        var key = IntPtr.Zero;
        try
        {
            if (RegLoadAppKey(path, out hive, KeyRead, 0, 0) != 0)
            {
                return false;
            }
            if (RegOpenKeyEx(hive, "LocalState", 0, KeyRead, out key) != 0)
            {
                return false;
            }

            var size = 0;
            if (RegQueryValueEx(key, "ModeProfile", IntPtr.Zero, out _, null, ref size) != 0 || size <= 0)
            {
                return false;
            }
            var buffer = new byte[size];
            var got = size;
            if (RegQueryValueEx(key, "ModeProfile", IntPtr.Zero, out _, buffer, ref got) != 0 || got <= 0)
            {
                return false;
            }

            var text = Encoding.Unicode.GetString(buffer, 0, got);
            var start = text.IndexOf('[');
            var end = text.LastIndexOf(']');
            if (start < 0 || end <= start)
            {
                return false;
            }

            using var doc = JsonDocument.Parse(text.Substring(start, end - start + 1));
            var any = false;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (!string.Equals(GetStr(item, "Mode"), "Custom", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!int.TryParse(GetStr(item, "Index"), out var index) || index < 0 || index > 4)
                {
                    continue;
                }
                var alias = GetStr(item, "AliasName");
                if (!string.IsNullOrWhiteSpace(alias))
                {
                    aliases[index] = alias;
                    any = true;
                }
            }
            return any;
        }
        catch (Exception ex)
        {
            Logger.Warn("解析 ModeProfile 失败（只读）: " + ex.Message);
            return false;
        }
        finally
        {
            if (key != IntPtr.Zero)
            {
                RegCloseKey(key);
            }
            if (hive != IntPtr.Zero)
            {
                RegCloseKey(hive);
            }
        }
    }

    private static JsonElement GetObj(JsonElement parent, string name)
    {
        if (parent.ValueKind == JsonValueKind.Object &&
            parent.TryGetProperty(name, out var prop) &&
            prop.ValueKind == JsonValueKind.Object)
        {
            return prop;
        }
        return default;
    }

    private static string GetStr(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var prop))
        {
            return "";
        }
        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString() ?? "",
            JsonValueKind.Number => prop.ToString(),
            _ => ""
        };
    }

    private static int GetInt(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var prop))
        {
            return 0;
        }
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var n))
        {
            return n;
        }
        if (prop.ValueKind == JsonValueKind.String &&
            int.TryParse(prop.GetString(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return 0;
    }

    private static bool GetBool(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var prop))
        {
            return false;
        }
        return prop.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => prop.TryGetInt32(out var n) && n != 0,
            JsonValueKind.String => prop.GetString() is "1" or "true" or "True",
            _ => false
        };
    }
}
