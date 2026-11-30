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
    /// <summary>设置文件版本：旧文件缺少此字段（反序列化为 0），用于迁移旧超时默认值。</summary>
    public int SettingsVersion { get; set; } = 2;
    /// <summary>LLM 富化超时（秒）。</summary>
    public int TimeoutSeconds { get; set; } = 90;
    /// <summary>RSS/Atom 抓取超时（秒）。</summary>
    public int FeedTimeoutSeconds { get; set; } = 45;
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
