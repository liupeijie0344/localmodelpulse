namespace LocalModelPulse.Infrastructure;

/// <summary>判断文本里是否含汉字。用来识别 LLM 是否真的返回了中文简述。</summary>
public static class ChineseText
{
    public static bool ContainsChinese(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var c in text)
        {
            // 基本区 + 扩展 A（覆盖绝大多数新闻标题/摘要用到的汉字）
            if (c is >= '\u4e00' and <= '\u9fff' or >= '\u3400' and <= '\u4dbf') return true;
        }
        return false;
    }

    /// <summary>把摘要压到指定长度，UI 列宽有限。</summary>
    public static string Clip(string? text, int max = 120)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var s = text.Trim().Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
        return s.Length <= max ? s : s[..max] + "…";
    }
}
