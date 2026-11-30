using System.Text.RegularExpressions;
using AngleSharp;
using LocalModelPulse.Abstractions;

namespace LocalModelPulse.Infrastructure;

public sealed class AngleSharpHtmlCleaner : IHtmlCleaner
{
    private static readonly Regex Tag = new("<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex Space = new(@"\s+", RegexOptions.Compiled);

    public string ToPlainText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        try
        {
            var context = BrowsingContext.New(Configuration.Default);
            var doc = context.OpenAsync(req => req.Content(html)).GetAwaiter().GetResult();
            var text = doc.Body?.TextContent ?? doc.DocumentElement?.TextContent ?? "";
            return Space.Replace(text, " ").Trim();
        }
        catch
        {
            // 退路：粗暴去标签，保证任何输入都不会让管道挂掉
            return Space.Replace(Tag.Replace(html, " "), " ").Trim();
        }
    }
}
