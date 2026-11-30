#!/usr/bin/env bash
# Gitee Go 构建入口：失败即停，避免前面步骤失败后仍继续打包/发版。
set -euo pipefail

echo "=== 构建 LocalModelPulse ==="
dotnet build LocalModelPulse.sln --configuration Release

echo "=== 运行单元测试 ==="
# 不带 --no-build：构建失败时不会出现 vstest 收到无效 dll 参数的误导性报错。
# Gitee Go 只装了 .NET 9 运行时，net8.0 的 testhost 需要 Major roll-forward 才能启动。
DOTNET_ROLL_FORWARD=Major dotnet test LocalModelPulse.sln --configuration Release

echo "=== 发布 WinForms 桌面程序并打包 ==="
# 普通 framework-dependent 发布（不做单文件）：exe 不含 dll，依赖 dll 作为独立文件放在同目录。
# -r win-x64 决定 apphost 平台；ApplicationIcon 把图标嵌入 exe；运行库由目标机 .NET 8 Desktop Runtime 提供。
# -p:EnableWindowsTargeting=true 让 Linux 构建机也能编译 net8.0-windows。
mkdir -p out/package
dotnet publish src/LocalModelPulse.Desktop/LocalModelPulse.Desktop.csproj \
  -c Release -f net8.0-windows -r win-x64 --self-contained false \
  -p:DebugType=none -p:EnableWindowsTargeting=true \
  -o out/package
# Desktop 引用 Worker 项目复用 Pipeline：publish 会连带生成 Worker 的 apphost + runtimeconfig，
# 残留的 Worker.exe 单独运行会报「找不到 Worker.dll」。只删 apphost 与 runtimeconfig，
# 保留 LocalModelPulse.Worker.dll —— 它是 Desktop 的必需依赖（Pipeline 类型在那里）。
rm -f out/package/LocalModelPulse.Worker.exe out/package/LocalModelPulse.Worker.runtimeconfig.json
rm -f out/package/LocalModelPulse.Api.exe out/package/LocalModelPulse.Api.runtimeconfig.json
# 门禁：桌面 exe 与其 dll 都必须在，且不能残留会误导用户的次级 apphost
test -f out/package/LocalModelPulse.Desktop.exe
test -f out/package/LocalModelPulse.Desktop.dll
test -f out/package/LocalModelPulse.Worker.dll
test ! -e out/package/LocalModelPulse.Worker.exe
cp -r config out/package/
[ -f .env.example ] && cp .env.example out/package/
# 门禁：桌面程序依赖包内 config，缺失会导致信源列表/抓取全空
test -f out/package/config/sources.yaml
test -f out/package/config/appsettings.json

VER=$(tr -d '[:space:]' < VERSION)
ZIP="./out/LocalModelPulse-${VER}.zip"
(cd out/package && zip -r "../LocalModelPulse-${VER}.zip" .)

echo "=== 自动发版 ==="
bash scripts/release.sh "$ZIP"
