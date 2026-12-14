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
| 模型上架 | Hugging Face Hub Models API（按热度/GGUF 过滤） | REST JSON |

源清单全部在 `config/sources.yaml`，**加源不改代码**。`kind: Rss/Atom/GithubReleaseAtom` 走 RSS/Atom 解析；`kind: HuggingFaceModels` 走 Hub JSON API（支持 `sort=trendingScore`、`filter=gguf` 等参数），并自动过滤 test/debug/示例与 gated 模型。RSS 地址可能因站点改版失效，抓取器对单源失败做隔离：连续失败 3 次降为 `Degraded`，不影响其他源。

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
src/LocalModelPulse.Infrastructure/  # Syndication/HF Hub 抓取、AngleSharp 清洗、EF Core SQLite、LLM 富化
src/LocalModelPulse.Worker/          # 定时管道（BackgroundService + PeriodicTimer）
src/LocalModelPulse.Api/             # Minimal API：/articles、/sources/health
src/LocalModelPulse.Desktop/         # WinForms 桌面程序（托盘 + 主窗口 + 内置 Pipeline/API）
tests/LocalModelPulse.Tests/         # URL 归一化单测
```

## 4. 本机跑起来

前置：.NET 8 SDK（桌面程序需 Windows + .NET 8 Desktop Runtime）；本地 LLM 可选（不装也能跑，自动走规则降级）。

### 桌面程序（推荐，双击即用）

```bash
dotnet run --project src/LocalModelPulse.Desktop
```

 WinForms 窗口含：文章列表 / 信源健康 / 运行日志 / 设置，右下角托盘常驻。
 - **启动即抓取**：打开窗口后自动跑一轮并开启定时；列表无需手动刷新，抓取完成会自动更新
 - **信源健康**：显示 `sources.yaml` 里全部信源，未抓取过的也会列出（最后抓取时间显示 `-`）
- **立即抓取**：手动再跑一轮管道；入库前先判重，重复条目不再浪费 LLM 请求，日志里以「跳过重复 N」统计
- **中文简述**：文章列表带「中文简述」列（LLM 生成，30-60 字）；LLM 不可用时回退为带中文类型标签的原文摘录。点击「补中文简述」可对已有的非中文/空简述文章批量重跑
- **启动/停止定时**：按 `IntervalHours` 周期自动跑
 - **启动/停止 API**：在程序内启用 `http://localhost:5000`，不必再单独开 API 进程
 - **设置**：填 LLM 接口地址、模型名、API 密钥、LLM 超时（默认 90 秒）、抓取超时（默认 45 秒）、抓取间隔、API 端口；保存在 `%APPDATA%/LocalModelPulse/settings.json`，**不进仓库、不进发布包**，重启程序生效

默认接入本机 llama.cpp server 的 OpenAI 兼容接口：`http://192.168.24.32:8080`，模型 `dsv4`。接口类型填 `openai`；若改用 Ollama 原生接口则填 `ollama`。

### 命令行 / 后台服务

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

- 桌面程序：在「设置」页填接口地址、模型名和密钥，重启生效
- 命令行：复制 `.env.example` 为 `.env`，填 `LMP_LLM_APIKEY`（`.env` 已被 gitignore），或设环境变量 `LMP_ENRICHMENT_APIKEY`
- OpenAI 兼容端点（llama.cpp server / vLLM）：`Provider=openai`；Ollama 原生端点：`Provider=ollama`

## 5. 自动发布：GitHub 与 Gitee

### GitHub Actions 自动发布

推送对根目录 `VERSION` 的修改到 `main` 或 `master` 后，GitHub Actions 会运行 `.github/workflows/release.yml`，调用 `scripts/build.sh` 完成构建、测试和打包，并创建或更新对应的 GitHub Release（标签格式为 `v<version>`），上传 `LocalModelPulse-<version>.zip`。也可以在 Actions 页面手动运行工作流。工作流使用仓库自动提供的 `GITHUB_TOKEN`，无需另配个人令牌；仓库 Actions 权限需允许写入 Contents。

仓库：`https://gitee.com/liupj0302/local-model-pulse.git`（私有），默认分支 `main`。

**别把令牌写进 remote URL**（会明文留在 `.git/config`）。HTTPS + 私人令牌推送时，用临时凭据文件，用完删除：

```bash
git remote add origin https://gitee.com/liupj0302/local-model-pulse.git
printf 'https://<用户名>:<私人令牌>@gitee.com\n' > ../.git-credentials-tmp
git -c credential.helper="store --file=../.git-credentials-tmp" push -u origin main
rm -f ../.git-credentials-tmp
```

任何情况下都不要把令牌提交进仓库、写进脚本或贴在聊天里。

### 发版流程

改版本 + push 即发版，不依赖 tag 触发：

1. 修改根目录 `VERSION`（格式 `x.y.z`，如 `1.0.1`）。
2. `git add VERSION && git commit -m "chore: release v1.0.1" && git push`。
3. Gitee Go 流水线（`build.yml`）调用 `scripts/build.sh`，依次执行 `build` → `test` → `publish` → 打包 `LocalModelPulse-<version>.zip`，再由 `scripts/release.sh` 创建 tag 和 Release 并上传附件；任一步失败即停止，不会打出残缺包。
4. 幂等：同一个 `VERSION` 重复 push 不会重复发版；PR 构建不会发版。

需要在 Gitee Go 里把私人令牌配置为**密文通用变量** `RELEASE_TOKEN`（需有该仓库 Release 与tag的写权限）。流水线通过 `ref_variable` 注入，脚本从环境变量读取，令牌不进命令行参数。

发布包内容：

```
LocalModelPulse-<version>.zip
├─ LocalModelPulse.Desktop.exe   # WinForms 窗体入口，已嵌入应用图标
├─ LocalModelPulse.Desktop.dll   # 主程序集（与 exe 同目录，勿单独移走）
├─ LocalModelPulse.*.dll         # 应用依赖 dll（Pipeline / Infrastructure / EF Core 等）
├─ e_sqlite3.dll                 # SQLite 原生库，必须与 exe 同目录
├─ .env.example                  # 可选：外部配置 LLM 接口/密钥的模板
└─ config/                       # sources.yaml / appsettings.json
```

exe 为 `win-x64` **framework-dependent**（非单文件）：应用 dll 作为独立文件与 exe 同目录，.NET 运行库本身不附带，目标机需安装 [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)（x64）。**请整个压缩包一起解压**，不要只把 exe 拖出来——exe 需要同目录的 dll 才能启动。解压后双击 `LocalModelPulse.Desktop.exe` 即可打开窗体（不是 `LocalModelPulse.Worker.exe`，后者已不随包发布）。程序会从 exe 目录或当前目录向上查找 `config/` 并在包根目录创建 `data/pulse.db`。密钥请在窗体「设置」页填写，保存在本机用户目录。

## 6. 路线图

- **P0**（本骨架已覆盖）：多源 RSS/Atom 抓取 → 清洗 → 三级去重 → SQLite → 规则/Ollama 富化 → Minimal API。
- **P1**：Hugging Face Models API、Hacker News Algolia、Quartz.NET 替换 PeriodicTimer、Markdown 日报生成、Markdown→RSS 二次输出、`Microsoft.Extensions.Http.Resilience` 重试退避、EF Core Migrations。
- **P2**：Webhook 推送、源健康看板、周度趋势（哪个引擎 / 量化格式在升温）。

## 7. 备注

- 目标框架 `net8.0`（桌面项目为 `net8.0-windows`，需 Windows Desktop Runtime），可整体升级。
- 原型期用 `EnsureCreatedAsync` 建库，上生产前换 Migrations。
- 本地 NuGet 若配置了不通的私有源会导致 restore 403；Gitee Go 构建机走 nuget.org 正常。

License: MIT
