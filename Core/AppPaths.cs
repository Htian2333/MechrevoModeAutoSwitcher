namespace MechrevoModeSwitcher.Core;

public static class AppPaths
{
    public const string AppName = "MechrevoModeSwitcher";

    public static string DataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);

    public static string ConfigFile => Path.Combine(DataDir, "config.json");

    public static string LogDir => Path.Combine(DataDir, "logs");
}
