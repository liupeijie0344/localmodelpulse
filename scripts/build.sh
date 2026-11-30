#!/usr/bin/env bash
# Gitee Go 构建入口：失败即停，避免前面步骤失败后仍继续打包/发版。
set -euo pipefail

echo "=== 构建 LocalModelPulse ==="
dotnet build LocalModelPulse.sln --configuration Release

echo "=== 运行单元测试 ==="
# 不带 --no-build：构建失败时不会出现 vstest 收到无效 dll 参数的误导性报错。
# Gitee Go 只装了 .NET 9 运行时，net8.0 的 testhost 需要 Major roll-forward 才能启动。
DOTNET_ROLL_FORWARD=Major dotnet test LocalModelPulse.sln --configuration Release

echo "=== 发布 Worker / API 并打包 ==="
mkdir -p out/package/worker out/package/api
dotnet publish src/LocalModelPulse.Worker/LocalModelPulse.Worker.csproj \
  -c Release -f net8.0 -r linux-x64 --self-contained false -o out/package/worker
dotnet publish src/LocalModelPulse.Api/LocalModelPulse.Api.csproj \
  -c Release -f net8.0 -r linux-x64 --self-contained false -o out/package/api
cp -r config out/package/

VER=$(tr -d '[:space:]' < VERSION)
ZIP="./out/LocalModelPulse-${VER}.zip"
(cd out/package && zip -r "../LocalModelPulse-${VER}.zip" .)

echo "=== 自动发版 ==="
bash scripts/release.sh "$ZIP"
