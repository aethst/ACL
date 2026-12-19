using System.IO;
using System.Text.Json;
using ACL.Models;

namespace ACL.Services;

public static class ConfigService
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string ConfigDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ACL");

    public static string ConfigPath { get; } = Path.Combine(ConfigDir, "config.json");

    public static LauncherConfig Config { get; private set; } = new();

    public static event Action? Changed;

    public static void Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                Config = JsonSerializer.Deserialize<LauncherConfig>(json) ?? new LauncherConfig();
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"读取配置失败: {ex.Message}");
            Config = new LauncherConfig();
        }
        Config.Normalize();
    }

    public static void Save()
    {
        try
        {
            lock (Gate)
            {
                Config.Normalize();
                Directory.CreateDirectory(ConfigDir);
                var tmp = ConfigPath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Config, Options));
                File.Move(tmp, ConfigPath, true);
            }
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            LogService.Warn($"保存配置失败: {ex.Message}");
        }
    }
}
