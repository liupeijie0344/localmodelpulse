# LocalModelPulse · 本地模型脉搏

> 本地部署大模型生态的增量资讯雷达：抓框架 Release、官方博客、模型上架与社区讨论，去重后用**本机 Ollama**做摘要/分类/打分，输出每日 Digest 与 Minimal API。

整套链路自洽：**用本地部署的模型，整理本地部署模型的资讯**。抓取端是 .NET 8，富化端跑在 `localhost:11434`，不依赖任何云端 LLM。

---

## 1. 它抓什么

| 层 | 源 | 接入 |
|---|---|---|
| 框架发布（信噪比最高） | Ollama、llama.cpp、vLLM、LocalAI、SGLang、Unsloth、whisper.cpp、Open WebUI | GitHub `releases.atom` |
| 官方 / 技术博客 | Hugging Face Blog、Qwen Blog、Meta Engineering、Google Research、Microsoft Research、NVIDIA Tech Blog、Simon Willison | RSS / Atom + 关键词过滤 |
| 社区讨论 | r/LocalLLaMA、Hacker News（Algolia） | RSS / JSON |
| 模型上架 | Hugging Face Models API（P1） | REST JSON |

源清单全部在 `config/sources.yaml`，**加源不改代码**。RSS 地址可能因站点改版失效，抓取器对单源失败做隔离：连续失败 3 次降为 `Degraded`，不影响其他源。

## 2. 设计要点

- **三级去重**：规范化 URL（去 utm/fbclid/ref、arxiv 版本号）→ `(SourceId, ExternalId)` → 标题稳定哈希。DB 上 `CanonicalUrl` 唯一索引兜底并发。
- **增量**：每源持久化 `ETag` / `Last-Modified` / `LastSeenPublishedAt`，带条件请求，`304` 直接跳过。
- **富化必须可降级**：Ollama 未启动、超时或返回非 JSON 时，自动回退到关键词规则打分，**绝不因富化失败丢数据**。
- **克制抓取**：显式 User-Agent、每源限流、只存标题/摘要/原文链接/时间，不存全文、不转载正文。

## 3. 目录

```
config/sources.yaml                  # 信源清单（改这里就能加源）
config/appsettings.json              # 间隔、DB 路径、Ollama 地址
src/LocalModelPulse.Domain/          # 实体、枚举、URL 归一化、稳定哈希
src/LocalModelPulse.Abstractions/    # IFeedSource / IEnricher / IArticleStore
src/LocalModelPulse.Infrastructure/  # Syndication 抓取、AngleSharp 清洗、EF Core SQLite、Ollama 富化
src/LocalModelPulse.Worker/          # 定时管道（BackgroundService + PeriodicTimer）
src/LocalModelPulse.Api/             # Minimal API：/articles、/sources/health
tests/LocalModelPulse.Tests/         # URL 归一化单测
```

## 4. 本机跑起来

前置：.NET 8 SDK；Ollama 可选（不装也能跑，自动走规则降级）。

```bash
cd local-model-pulse
dotnet restore
dotnet build -c Release

# 手动跑一次（会创建 data/pulse.db）
dotnet run --project src/LocalModelPulse.Worker -- --once

# 常驻，默认每 6 小时一轮
dotnet run --project src/LocalModelPulse.Worker

# 查询接口（端口以启动时的控制台输出为准）
dotnet run --project src/LocalModelPulse.Api
# curl "http://localhost:5000/articles?take=20"
# curl  http://localhost:5000/sources/health
```

想让富化真正生效：

```bash
ollama pull qwen3:8b
ollama serve
# config/appsettings.json 里 Enrichment:Enabled = true
```

## 5. 推到 GitHub

仓库：`liupeijie0344/localmodelpulse`，默认分支 `main`。**推荐用 SSH，别把令牌写进 remote URL**（写进去会明文留在 `.git/config`）：

```bash
git init -b main
git add .
git commit -m "chore: init LocalModelPulse skeleton"
git remote add origin git@github.com:liupeijie0344/localmodelpulse.git
git push -u origin main
```

HTTPS + 细粒度 PAT（Fine-grained personal access token，只勾这一个仓库的 `Contents: Read & Write`）：

```bash
git remote add origin https://github.com/liupeijie0344/localmodelpulse.git
git config --global credential.helper 'cache --timeout=3600'
git push -u origin main   # 用户名填 GitHub 用户名，密码栏粘贴 PAT
```

Windows 可用 Git Credential Manager 替代 `cache`。任何情况下都不要把令牌提交进仓库、写进脚本或贴在聊天里。

## 6. 路线图

- **P0**（本骨架已覆盖）：多源 RSS/Atom 抓取 → 清洗 → 三级去重 → SQLite → 规则/Ollama 富化 → Minimal API。
- **P1**：Hugging Face Models API、Hacker News Algolia、Quartz.NET 替换 PeriodicTimer、Markdown 日报生成、Markdown→RSS 二次输出、`Microsoft.Extensions.Http.Resilience` 重试退避、EF Core Migrations。
- **P2**：Webhook 推送、源健康看板、周度趋势（哪个引擎 / 量化格式在升温）。

## 7. 备注

- 目标框架 `net8.0`（LTS），可整体改 `Directory.Build.props` 里的 `TargetFramework` 升到 `net10.0`。
- 原型期用 `EnsureCreatedAsync` 建库，上生产前换 Migrations。
- 本骨架在生成环境未做 `dotnet build` 验证；首次 restore 后若有包版本告警，把报错贴回来即可。

License: MIT
