using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalModelPulse.Domain;

public static class CanonicalUrl
{
    // arxiv 形如 /abs/2401.00001v3，版本号紧跟论文 ID，不是 /v3
    private static readonly Regex ArxivVersion = new(@"v\d+$", RegexOptions.Compiled);

    private static readonly HashSet<string> DropParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "fbclid", "gclid", "ref", "ref_src", "spm", "utm", "source", "mc_cid", "mc_eid"
    };

    /// <summary>
    /// 去追踪参数、统一 https、去 arxiv 版本号。跨源合并前必须先过这一层。
    /// </summary>
    public static string Normalize(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri)) return raw.Trim();

        var b = new UriBuilder(uri) { Fragment = "" };

        // http -> https，且不要把默认端口 80 带过去
        if (string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase))
        {
            b.Scheme = "https";
            if (uri.IsDefaultPort) b.Port = -1;
        }

        var query = (b.Query ?? "").TrimStart('?');
        var kept = query.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !ShouldDrop(p))
            .ToArray();
        b.Query = kept.Length == 0 ? "" : string.Join("&", kept);

        var path = ArxivVersion.Replace((b.Path ?? "/").TrimEnd('/'), "");
        b.Path = string.IsNullOrEmpty(path) ? "/" : path;

        return b.Uri.AbsoluteUri;
    }

    private static bool ShouldDrop(string pair)
    {
        var eq = pair.IndexOf('=');
        var key = Uri.UnescapeDataString(eq > 0 ? pair[..eq] : pair);
        return key.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) || DropParams.Contains(key);
    }
}

public static class StableHash
{
    /// <summary>标题归一化后的 SHA256，用于第三级去重（大小写、标点不敏感）。</summary>
    public static string OfTitle(string title)
    {
        var normalized = new string((title ?? "")
            .ToLowerInvariant()
            .Where(char.IsLetterOrDigit)
            .ToArray());
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
