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
# 门禁：必须真的产出 exe，不能只发出一堆 dll 或空包
test -f out/package/LocalModelPulse.Desktop.exe
cp -r config out/package/
[ -f .env.example ] && cp .env.example out/package/

VER=$(tr -d '[:space:]' < VERSION)
ZIP="./out/LocalModelPulse-${VER}.zip"
(cd out/package && zip -r "../LocalModelPulse-${VER}.zip" .)

echo "=== 自动发版 ==="
bash scripts/release.sh "$ZIP"
