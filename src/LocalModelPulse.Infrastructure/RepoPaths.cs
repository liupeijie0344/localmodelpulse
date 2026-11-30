namespace LocalModelPulse.Infrastructure;

/// <summary>
/// 从当前工作目录向上找含 config/sources.yaml 的目录，
/// 这样无论从仓库根还是某个子项目目录 dotnet run，配置与 DB 路径都一致。
/// </summary>
public static class RepoPaths
{
    private static readonly Lazy<string> Root = new(() =>
    {
        // 双击 exe 启动时工作目录可能是 System32，因此同时从 exe 目录向上找。
        foreach (var start in new[]
                 {
                     Directory.GetCurrentDirectory(),
                     AppContext.BaseDirectory
                 })
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "config", "sources.yaml")))
                    return dir.FullName;
                dir = dir.Parent;
            }
        }
        return AppContext.BaseDirectory;
    });

    public static string RepoRoot => Root.Value;

    public static string Config(string name) => Path.Combine(RepoRoot, "config", name);

    public static string Resolve(string path) =>
        Path.IsPathRooted(path) ? path : Path.Combine(RepoRoot, path);

    public static string EnsureDataFile(string relativePath)
    {
        var full = Resolve(relativePath);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        return full;
    }
}
