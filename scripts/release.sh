#!/usr/bin/env bash
# Gitee Go 自动发版脚本（VERSION 驱动，幂等、安全加固）。
# 调用方式：bash scripts/release.sh <zip_path>
# 令牌从环境变量 RELEASE_TOKEN 读取（流水线 ref_variable 声明 + 密文通用变量注入），
# 绝不作为命令行参数传入——那会被 Gitee Go 回显到构建日志造成泄露。
set -uo pipefail

ZIP_PATH="${1:-}"
TOKEN="${RELEASE_TOKEN:-}"

echo "=== 自动发版检查 ==="
echo "[诊断] 当前 HEAD: $(git rev-parse --short HEAD 2>/dev/null || echo 未知)"
echo "[诊断] GITEE_BRANCH=${GITEE_BRANCH:-空} GITEE_PULL_REQUEST_ID=${GITEE_PULL_REQUEST_ID:-空}"

# 门禁 1：PR 构建绝不发版（否则 PR 改 VERSION 会用未合并代码打正式 tag）
if [ -n "${GITEE_PULL_REQUEST_ID:-}" ]; then
  echo "PR 构建（ID=${GITEE_PULL_REQUEST_ID}），跳过发版。"
  exit 0
fi

# 门禁 2：版本文件
if [ ! -f VERSION ]; then echo "找不到 VERSION 文件，跳过发版。" >&2; exit 0; fi
VERSION=$(tr -d '[:space:]' < VERSION)
if [[ ! "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
  echo "VERSION 格式无效：$VERSION（应为 x.y.z），跳过发版。" >&2; exit 0
fi
TAG_NAME="v${VERSION}"
echo "VERSION=${VERSION} -> TAG=${TAG_NAME}"

if [ -z "$TOKEN" ]; then echo "RELEASE_TOKEN 未设置，跳过发版。" >&2; exit 0; fi
if [ ! -f "$ZIP_PATH" ]; then echo "找不到附件：$ZIP_PATH，跳过发版。" >&2; exit 0; fi

OWNER="liupj0302"
REPO="local-model-pulse"
API="https://gitee.com/api/v5/repos/${OWNER}/${REPO}"

# tag 起点用当前提交，避免写死分支名在并发/回滚时打错提交
TARGET_COMMIT="$(git rev-parse HEAD 2>/dev/null || echo main)"
echo "tag 起点 target_commitish=${TARGET_COMMIT}"

# 幂等：复数端点直查，失败回退列表查询（私有仓库都要带 token）
echo "检查 Tag ${TAG_NAME} 是否已有 Release ..."
EXIST=$(curl -fsS "${API}/releases/tags/${TAG_NAME}?access_token=${TOKEN}" 2>/dev/null | grep -o "\"tag_name\":\"${TAG_NAME}\"" | head -n1 || true)
if [ -z "$EXIST" ]; then
  EXIST=$(curl -fsS "${API}/releases?access_token=${TOKEN}&per_page=100" 2>/dev/null | grep -o "\"tag_name\":\"${TAG_NAME}\"" | head -n1 || true)
fi
if [ -n "$EXIST" ]; then
  echo "Tag ${TAG_NAME} 的 Release 已存在，跳过发布。"
  exit 0
fi

# 确保远端 tag 存在
echo "确保远端 tag ${TAG_NAME} 存在 ..."
curl -fsS -X POST "${API}/tags?access_token=${TOKEN}" \
  -H 'Content-Type: application/json' \
  -d "{\"tag_name\":\"${TAG_NAME}\",\"target_commitish\":\"${TARGET_COMMIT}\"}" >/dev/null 2>&1 || echo "  tag 可能已存在，继续。"

# 创建 Release —— 必须带 target_commitish；抓 HTTP 码，失败响应体写临时文件
echo "创建 Release ${TAG_NAME} ..."
RESP_FILE=$(mktemp)
trap 'rm -f "$RESP_FILE"' EXIT
# 用 -sS 不用 -f：保留 HTTP 错误响应体便于诊断，仅靠 http_code 判断成败
HTTP_CODE=$(curl -sS -o "$RESP_FILE" -w '%{http_code}' -X POST "${API}/releases" \
  -H 'Content-Type: application/json' \
  -d "{\"access_token\":\"${TOKEN}\",\"tag_name\":\"${TAG_NAME}\",\"name\":\"${REPO} ${TAG_NAME}\",\"body\":\"LocalModelPulse ${TAG_NAME} 自动构建发布：WinForms 桌面窗体单文件 exe（win-x64，带图标，framework-dependent，不打包运行库 dll）与 config 配置模板。双击 exe 打开窗体，内置抓取管道与可选 API。\",\"prerelease\":false,\"target_commitish\":\"${TARGET_COMMIT}\"}" 2>/dev/null) || HTTP_CODE="000"
CREATE_RESP=$(cat "$RESP_FILE")
if [ "$HTTP_CODE" != "200" ] && [ "$HTTP_CODE" != "201" ]; then
  echo "创建 Release 失败（HTTP ${HTTP_CODE}）：${CREATE_RESP}" >&2; exit 1
fi
RELEASE_ID=$(printf '%s' "$CREATE_RESP" | grep -o '"id":[0-9]*' | head -n1 | cut -d: -f2)
if [ -z "$RELEASE_ID" ]; then echo "创建 Release 失败：响应里没有 id：${CREATE_RESP}" >&2; exit 1; fi

# 上传附件 —— /attach_files，token 放 multipart 表单；必须检查 HTTP 码防止假绿
echo "上传附件 $(basename "$ZIP_PATH") ..."
UPLOAD_CODE=$(curl -sS -o /dev/null -w '%{http_code}' -X POST "${API}/releases/${RELEASE_ID}/attach_files" \
  -F "access_token=${TOKEN}" \
  -F "file=@${ZIP_PATH}" 2>/dev/null) || UPLOAD_CODE="000"
if [ "$UPLOAD_CODE" != "200" ] && [ "$UPLOAD_CODE" != "201" ]; then
  echo "上传附件失败（HTTP ${UPLOAD_CODE}），Release 已建但缺附件：https://gitee.com/${OWNER}/${REPO}/releases/tag/${TAG_NAME}" >&2
  exit 1
fi

echo "发布完成：https://gitee.com/${OWNER}/${REPO}/releases/tag/${TAG_NAME}"
