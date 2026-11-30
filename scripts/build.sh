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
# 单文件 exe：嵌入 app.ico；framework-dependent 不打包 .NET 运行库 dll。
# -p:EnableWindowsTargeting=true 让 Linux 构建机也能编译 net8.0-windows。
mkdir -p out/package
dotnet publish src/LocalModelPulse.Desktop/LocalModelPulse.Desktop.csproj \
  -c Release -f net8.0-windows -r win-x64 --self-contained false \
  -p:PublishSingleFile=true -p:DebugType=none -p:EnableWindowsTargeting=true \
  -o out/package
# Desktop 引用 Worker 项目复用 Pipeline：publish 会连带生成 Worker 的 apphost + runtimeconfig，
# 但 Worker.dll 已打进 Desktop 单文件，残留的 Worker.exe 单独运行会报「找不到 Worker.dll」。
# 这里只保留桌面单文件 exe（e_sqlite3.dll 是原生库，单文件不会吸收，必须留）。
rm -f out/package/LocalModelPulse.Worker.* out/package/LocalModelPulse.Api.*
# 门禁：必须真的产出桌面 exe，且不能残留会误导用户的次级 apphost
test -f out/package/LocalModelPulse.Desktop.exe
test ! -e out/package/LocalModelPulse.Worker.exe
cp -r config out/package/
[ -f .env.example ] && cp .env.example out/package/

VER=$(tr -d '[:space:]' < VERSION)
ZIP="./out/LocalModelPulse-${VER}.zip"
(cd out/package && zip -r "../LocalModelPulse-${VER}.zip" .)

echo "=== 自动发版 ==="
bash scripts/release.sh "$ZIP"
