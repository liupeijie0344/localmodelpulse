using System.Text.Json;

namespace LocalModelPulse.Infrastructure;

/// <summary>
/// 读 config/appsettings.json + 可选的 .env（不入库）。
/// 环境变量优先级最高：LMP_{SECTION}_{KEY}，例如 LMP_ENRICHMENT_APIKEY。
/// 这样密钥放 .env 或系统环境变量即可，永远不必进仓库。
/// </summary>
public sealed class AppSettings
{
    public static AppSettings Instance { get; } = new();

    private readonly JsonDocument _doc;

    static AppSettings() => DotEnv.Load();

    private AppSettings()
    {
        var path = RepoPaths.Config("appsettings.json");
        _doc = File.Exists(path)
            ? JsonDocument.Parse(File.ReadAllText(path))
            : JsonDocument.Parse("{}");
    }

    public string Get(string section, string key, string fallback)
    {
        // 1) 环境变量覆盖（含 .env 注入）
        var envName = $"LMP_{section.ToUpperInvariant()}_{key.ToUpperInvariant()}";
        var fromEnv = Environment.GetEnvironmentVariable(envName);
        if (!string.IsNullOrWhiteSpace(fromEnv)) return fromEnv;

        // 2) appsettings.json；支持 "${ENV_NAME}" 占位符引用任意环境变量
        if (_doc.RootElement.TryGetProperty(section, out var s) &&
            s.TryGetProperty(key, out var v) &&
            v.ValueKind != JsonValueKind.Null)
        {
            var raw = v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : v.ToString();
            if (raw.StartsWith("${", StringComparison.Ordinal) && raw.EndsWith('}'))
            {
                var refName = raw[2..^1];
                var referenced = Environment.GetEnvironmentVariable(refName);
                if (!string.IsNullOrWhiteSpace(referenced)) return referenced;
                return fallback;
            }
            return raw;
        }
        return fallback;
    }

    public int GetInt(string section, string key, int fallback) =>
        int.TryParse(Get(section, key, ""), out var n) ? n : fallback;

    public bool GetBool(string section, string key, bool fallback) =>
        bool.TryParse(Get(section, key, ""), out var b) ? b : fallback;
}
