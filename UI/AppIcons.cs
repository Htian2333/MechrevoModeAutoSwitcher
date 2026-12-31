using System.Drawing;
using System.Drawing.Imaging;
using AvaloniaBitmap = Avalonia.Media.Imaging.Bitmap;

namespace MechrevoModeSwitcher.UI;

/// <summary>从 exe 提取应用图标并缓存为 Avalonia Bitmap，失败时返回 null 由界面显示首字母占位。</summary>
public static class AppIcons
{
    private static readonly Dictionary<string, AvaloniaBitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();

    public static AvaloniaBitmap? FromExePath(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return null;
        }
        lock (Gate)
        {
            if (Cache.TryGetValue(exePath, out var cached))
            {
                return cached;
            }
        }

        AvaloniaBitmap? result = null;
        try
        {
            using var icon = Icon.ExtractAssociatedIcon(exePath);
            if (icon != null)
            {
                using var bmp = icon.ToBitmap();
                using var ms = new MemoryStream();
                bmp.Save(ms, ImageFormat.Png);
                ms.Position = 0;
                result = new AvaloniaBitmap(ms);
            }
        }
        catch
        {
            result = null;
        }

        lock (Gate)
        {
            Cache[exePath] = result;
        }
        return result;
    }
}
