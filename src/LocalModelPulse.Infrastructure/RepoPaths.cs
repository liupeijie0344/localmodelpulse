namespace LocalModelPulse.Infrastructure;

/// <summary>
/// 从当前工作目录向上找含 config/sources.yaml 的目录，
/// 这样无论从仓库根还是某个子项目目录 dotnet run，配置与 DB 路径都一致。
/// </summary>
public static class RepoPaths
{
    private static readonly Lazy<string> Root = new(() =>
    {
        var baseDir = AppContext.BaseDirectory;
        // 发布包把 config/ 放在 exe 同级：这种情况一律以 exe 目录为准，
        // 避免快捷方式的工作目录指向别的项目时读错配置/数据库。
        // 开发态 dotnet run 时 bin/ 下没有 config/，仍按当前目录向上找仓库根。
        var packaged = File.Exists(Path.Combine(baseDir, "config", "sources.yaml"));
        var starts = packaged
            ? new[] { baseDir, Directory.GetCurrentDirectory() }
            : new[] { Directory.GetCurrentDirectory(), baseDir };

        foreach (var start in starts)
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "config", "sources.yaml")))
                    return dir.FullName;
                dir = dir.Parent;
            }
        }
        return packaged ? baseDir : AppContext.BaseDirectory;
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
