namespace LocalModelPulse.Infrastructure;

/// <summary>
/// 极简 .env 加载器：KEY=VALUE，# 开头是注释，已存在的环境变量不被覆盖。
/// 只从包根 / 当前目录读取，找不到就静默跳过（密钥绝不写进仓库）。
/// </summary>
internal static class DotEnv
{
    private static bool _loaded;

    public static void Load()
    {
        if (_loaded) return;
        _loaded = true;

        var candidates = new[]
        {
            RepoPaths.RepoRoot,
            Directory.GetCurrentDirectory()
        }.Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var dir in candidates)
        {
            var path = Path.Combine(dir, ".env");
            if (!File.Exists(path)) continue;
            try
            {
                foreach (var line in File.ReadAllLines(path))
                {
                    var text = line.Trim();
                    if (text.Length == 0 || text.StartsWith('#')) continue;
                    var eq = text.IndexOf('=');
                    if (eq <= 0) continue;

                    var key = text[..eq].Trim();
                    var value = text[(eq + 1)..].Trim();
                    if (value.Length >= 2 &&
                        ((value[0] == '"' && value[^1] == '"') ||
                         (value[0] == '\'' && value[^1] == '\'')))
                        value = value[1..^1];

                    if (key.Length > 0 && string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
                        Environment.SetEnvironmentVariable(key, value);
                }
            }
            catch
            {
                // .env 读取失败不影响主流程，密钥可用系统环境变量注入
            }
        }
    }
}
