using System.Text.Json;

namespace LocalModelPulse.Infrastructure;

/// <summary>
/// 直接读 config/appsettings.json，避免依赖 Host 的 ContentRoot 解析
/// （从仓库根或子项目目录运行都能拿到同一份配置）。
/// </summary>
public sealed class AppSettings
{
    public static AppSettings Instance { get; } = new();

    private readonly JsonDocument _doc;

    private AppSettings()
    {
        var path = RepoPaths.Config("appsettings.json");
        _doc = File.Exists(path)
            ? JsonDocument.Parse(File.ReadAllText(path))
            : JsonDocument.Parse("{}");
    }

    public string Get(string section, string key, string fallback)
    {
        if (_doc.RootElement.TryGetProperty(section, out var s) &&
            s.TryGetProperty(key, out var v) &&
            v.ValueKind != JsonValueKind.Null)
            return v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : v.ToString();
        return fallback;
    }

    public int GetInt(string section, string key, int fallback) =>
        int.TryParse(Get(section, key, ""), out var n) ? n : fallback;

    public bool GetBool(string section, string key, bool fallback) =>
        bool.TryParse(Get(section, key, ""), out var b) ? b : fallback;
}
