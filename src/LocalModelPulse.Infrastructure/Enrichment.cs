using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LocalModelPulse.Abstractions;
using LocalModelPulse.Domain;
using Microsoft.Extensions.Logging;

namespace LocalModelPulse.Infrastructure;

/// <summary>Ollama 挂了也必须能出数据：所有失败都回退到这里。</summary>
public sealed class RuleBasedEnricher : IEnricher
{
    private static readonly string[] Vocabulary =
    [
        "gguf", "量化", "quantization", "llama.cpp", "ollama", "lm studio", "localai",
        "vllm", "sglang", "open webui", "unsloth", "whisper.cpp", "cuda", "metal",
        "vulkan", "rocm", "benchmark", "评测", "tutorial", "教程", "release", "发布",
        "arxiv", "paper", "edge", "on-device", "context window"
    ];

    public Task<EnrichmentResult> EnrichAsync(Article draft, string plainText, CancellationToken ct)
    {
        var hay = (draft.Title + " " + plainText).ToLowerInvariant();

        var tags = Vocabulary
            .Where(w => hay.Contains(w, StringComparison.Ordinal))
            .Distinct()
            .Take(5)
            .ToArray();

        var kind = ArticleKind.BlogPost;
        if (draft.SourceId.Contains("release", StringComparison.OrdinalIgnoreCase)) kind = ArticleKind.Release;
        else if (draft.SourceId.Contains("arxiv", StringComparison.OrdinalIgnoreCase)) kind = ArticleKind.Paper;
        else if (draft.SourceId.Contains("localllama", StringComparison.OrdinalIgnoreCase)
              || draft.SourceId.Contains("hn-", StringComparison.OrdinalIgnoreCase)) kind = ArticleKind.CommunityPost;

        if (kind == ArticleKind.Release && hay.Contains("gguf")) kind = ArticleKind.ModelRelease;
        if (hay.Contains("benchmark") || hay.Contains("评测")) kind = ArticleKind.Benchmark;
        if (hay.Contains("tutorial") || hay.Contains("教程")) kind = ArticleKind.Tutorial;

        var bonus = draft.SourceId.Contains("release", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
        var score = Math.Clamp(1 + tags.Length + bonus, 1, 5);

        // 规则兜底也不给纯英文原文：至少带上中文类型标签，让用户一眼看懂是什么类别。
        var kindLabel = kind switch
        {
            ArticleKind.Release => "版本发布",
            ArticleKind.ModelRelease => "模型发布",
            ArticleKind.Paper => "论文",
            ArticleKind.Benchmark => "评测",
            ArticleKind.Tutorial => "教程",
            ArticleKind.CommunityPost => "社区讨论",
            _ => "资讯"
        };
        var excerpt = ChineseText.Clip(plainText, 60);
        var summary = $"【{kindLabel}】{ChineseText.Clip(draft.Title, 60)}"
                      + (excerpt.Length > 0 ? $"（原文摘录：{excerpt}）" : "");

        return Task.FromResult(new EnrichmentResult(summary, kind, tags, score, "rule"));
    }
}

/// <summary>直接打本机 Ollama /api/chat，不引额外 SDK，便于离线运行。</summary>
public sealed class OllamaEnricher : IEnricher
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private readonly IHttpClientFactory _http;
    private readonly IEnricher _fallback;
    private readonly ILogger<OllamaEnricher> _log;
    private readonly string _baseUrl;
    private readonly string _model;
    private readonly int _timeoutSeconds;

    public OllamaEnricher(
        IHttpClientFactory http,
        IEnricher fallback,
        ILogger<OllamaEnricher> log,
        string baseUrl,
        string model,
        int timeoutSeconds)
    {
        _http = http;
        _fallback = fallback;
        _log = log;
        _baseUrl = baseUrl.TrimEnd('/');
        _model = model;
        _timeoutSeconds = timeoutSeconds;
    }

    public async Task<EnrichmentResult> EnrichAsync(Article draft, string plainText, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(_timeoutSeconds));

        try
        {
            var prompt = $"""
你是本地大模型生态的中文资讯编辑。只输出一个 JSON 对象，不要任何解释或 Markdown 代码块。
字段：summary、kind、tags、score。
summary：必须用简体中文写一句 30-60 字的中文简述，概括这条资讯讲了什么、对本地部署开发者有什么用；
 严禁照抄英文标题或原文句子，严禁输出英文；如果标题是英文也要翻译成中文再概括。
kind：Release|ModelRelease|BlogPost|CommunityPost|Paper|Benchmark|Tutorial。
tags：从词表选 0-5 个：GGUF/量化/推理引擎/模型发布/硬件适配/评测/教程/社区讨论/上下文/边缘推理。
score：1-5 整数，越值得本地部署开发者关注越高。

标题：{draft.Title}
来源：{draft.SourceId}
正文：{Truncate(plainText, 4000)}
""";

            var payload = new
            {
                model = _model,
                stream = false,
                format = "json",
                options = new { temperature = 0.1 },
                messages = new[] { new { role = "user", content = prompt } }
            };

            var client = _http.CreateClient("ollama");
            using var content = new StringContent(
                JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await client.PostAsync($"{_baseUrl}/api/chat", content, cts.Token);
            resp.EnsureSuccessStatusCode();

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
            var raw = doc.RootElement.GetProperty("message").GetProperty("content").GetString();
            if (string.IsNullOrWhiteSpace(raw)) throw new JsonException("Ollama 返回空内容");

            var dto = JsonSerializer.Deserialize<Dto>(raw, JsonOpts)
                      ?? throw new JsonException("无法反序列化富化结果");

            if (!ChineseText.ContainsChinese(dto.summary))
                throw new JsonException("LLM 简述不是中文");

            Enum.TryParse<ArticleKind>(dto.kind, ignoreCase: true, out var kind);
            return new EnrichmentResult(
                ChineseText.Clip(dto.summary, 120),
                kind,
                dto.tags ?? [],
                Math.Clamp(dto.score, 1, 5),
                _model);
        }
        catch (Exception ex) when (ex is HttpRequestException
                                    or TaskCanceledException
                                    or OperationCanceledException
                                    or JsonException
                                    or KeyNotFoundException
                                    or InvalidOperationException)
        {
            _log.LogWarning(ex, "Ollama 富化不可用，回退规则打分：{Title}", draft.Title);
            return await _fallback.EnrichAsync(draft, plainText, ct);
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    private sealed class Dto
    {
        public string? summary { get; set; }
        public string? kind { get; set; }
        public string[]? tags { get; set; }
        public int score { get; set; }
    }
}

/// <summary>
/// llama.cpp server / vLLM / OpenAI 兼容端点：POST /v1/chat/completions，Bearer 密钥。
/// 与 OllamaEnricher 一样，任何失败都回退规则打分，绝不因富化失败丢数据。
/// </summary>
public sealed class OpenAiCompatibleEnricher : IEnricher
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private readonly IHttpClientFactory _http;
    private readonly IEnricher _fallback;
    private readonly ILogger<OpenAiCompatibleEnricher> _log;
    private readonly string _baseUrl;
    private readonly string _model;
    private readonly string _apiKey;
    private readonly int _timeoutSeconds;

    public OpenAiCompatibleEnricher(
        IHttpClientFactory http,
        IEnricher fallback,
        ILogger<OpenAiCompatibleEnricher> log,
        string baseUrl,
        string model,
        string apiKey,
        int timeoutSeconds)
    {
        _http = http;
        _fallback = fallback;
        _log = log;
        _baseUrl = baseUrl.TrimEnd('/');
        _model = model;
        _apiKey = apiKey.Trim();
        _timeoutSeconds = timeoutSeconds;
    }

    public async Task<EnrichmentResult> EnrichAsync(Article draft, string plainText, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(_timeoutSeconds));

        try
        {
            var prompt = $"""
你是本地大模型生态的中文资讯编辑。只输出一个 JSON 对象，不要任何解释或 Markdown 代码块。
字段：summary、kind、tags、score。
summary：必须用简体中文写一句 30-60 字的中文简述，概括这条资讯讲了什么、对本地部署开发者有什么用；
 严禁照抄英文标题或原文句子，严禁输出英文；如果标题是英文也要翻译成中文再概括。
kind：Release|ModelRelease|BlogPost|CommunityPost|Paper|Benchmark|Tutorial。
tags：从词表选 0-5 个：GGUF/量化/推理引擎/模型发布/硬件适配/评测/教程/社区讨论/上下文/边缘推理。
score：1-5 整数，越值得本地部署开发者关注越高。

标题：{draft.Title}
来源：{draft.SourceId}
正文：{Truncate(plainText, 4000)}
""";

            var payload = new
            {
                model = _model,
                temperature = 0.1,
                stream = false,
                response_format = new { type = "json_object" },
                messages = new[] { new { role = "user", content = prompt } }
            };

            var client = _http.CreateClient("llm");
            if (_apiKey.Length > 0)
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

            using var content = new StringContent(
                JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await client.PostAsync($"{_baseUrl}/v1/chat/completions", content, cts.Token);
            resp.EnsureSuccessStatusCode();

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
            var raw = doc.RootElement.GetProperty("choices")[0]
                .GetProperty("message").GetProperty("content").GetString();
            if (string.IsNullOrWhiteSpace(raw)) throw new JsonException("LLM 返回空内容");

            // 部分模型即使要求 json_object 也会带 ```json 代码块，剥掉再解析
            var json = raw.Trim();
            if (json.StartsWith("```", StringComparison.Ordinal))
            {
                var openEnd = json.IndexOf('\n');
                if (openEnd >= 0) json = json[(openEnd + 1)..];
                var close = json.LastIndexOf("```", StringComparison.Ordinal);
                if (close >= 0) json = json[..close];
                json = json.Trim();
            }

            var dto = JsonSerializer.Deserialize<Dto>(json, JsonOpts)
                      ?? throw new JsonException("无法反序列化富化结果");
            if (!ChineseText.ContainsChinese(dto.summary))
                throw new JsonException("LLM 简述不是中文");

            Enum.TryParse<ArticleKind>(dto.kind, ignoreCase: true, out var kind);
            return new EnrichmentResult(
                ChineseText.Clip(dto.summary, 120),
                kind,
                dto.tags ?? [],
                Math.Clamp(dto.score, 1, 5),
                _model);
        }
        catch (Exception ex) when (ex is HttpRequestException
                                    or TaskCanceledException
                                    or OperationCanceledException
                                    or JsonException
                                    or KeyNotFoundException
                                    or IndexOutOfRangeException
                                    or InvalidOperationException)
        {
            _log.LogWarning(ex, "LLM 富化不可用，回退规则打分：{Title}", draft.Title);
            return await _fallback.EnrichAsync(draft, plainText, ct);
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    private sealed class Dto
    {
        public string? summary { get; set; }
        public string? kind { get; set; }
        public string[]? tags { get; set; }
        public int score { get; set; }
    }
}
