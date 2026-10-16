#!/usr/bin/env bash
# 打包 macOS 独立应用（自包含发布 + .app 包 + ad-hoc 签名）
#
# 用法：./build.sh [RID] [输出目录]
#   RID     默认 osx-arm64（Apple 芯片）；Intel 机器用 osx-x64
#   输出目录 默认 /Applications（写入需要权限时用 sudo 运行本脚本）
#
# 说明：发布为 self-contained，目标机器无需安装 .NET；
#       配置不写进 .app 包（写包内会导致签名失效），程序首次运行会把包里的
#       appsettings.json 模板复制到 ~/.config/LaunchDeck/。
#       .app 的组装逻辑在 packaging/macos/make-app.sh，GitHub Actions 发布流程复用同一脚本。
set -euo pipefail
cd "$(dirname "$0")"

RID="${1:-osx-arm64}"
OUT_DIR="${2:-/Applications}"
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

echo "[1/2] 发布 $RID …"
dotnet publish LaunchDeck.csproj -c Release -r "$RID" --self-contained true -o "$STAGE/publish" --nologo -v q

echo "[2/2] 组装 .app …"
packaging/macos/make-app.sh "$STAGE/publish" "$OUT_DIR"
