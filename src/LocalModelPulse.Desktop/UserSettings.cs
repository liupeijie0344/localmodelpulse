using System.Text.Json;

namespace LocalModelPulse.Desktop;

/// <summary>
/// 用户级设置，保存在 %APPDATA%/LocalModelPulse/settings.json。
/// 密钥只存这里，永远不进仓库、不进发布包。
/// </summary>
public sealed class UserSettings
{
    public string Provider { get; set; } = "openai";
    public string BaseUrl { get; set; } = "http://192.168.24.32:8080";
    public string Model { get; set; } = "dsv4";
    public string ApiKey { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 40;
    public int IntervalHours { get; set; } = 6;
    public int ApiPort { get; set; } = 5000;

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LocalModelPulse", "settings.json");

    public static UserSettings? Load()
    {
        try
        {
            return File.Exists(SettingsPath)
                ? JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(SettingsPath), JsonOpts)
                : null;
        }
        catch
        {
            return null;
        }
    }

    public void Save()
    {
        var dir = Path.GetDirectoryName(SettingsPath)!;
        Directory.CreateDirectory(dir);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, JsonOpts));
    }
}
