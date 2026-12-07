#!/usr/bin/env bash
# 组装原生 SwiftUI debuger.app
#
# 用法：make-swift-app.sh <debuger 可执行文件> <输出目录> [版本号]
set -euo pipefail
cd "$(dirname "$0")/../.."

BINARY="$1"
OUT_DIR="$2"
VERSION="${3:-4.0.0}"

APP_NAME="debuger"
APP="$OUT_DIR/$APP_NAME.app"

echo "组装 ${APP}（版本 ${VERSION}）…"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$BINARY" "$APP/Contents/MacOS/debuger"
chmod +x "$APP/Contents/MacOS/debuger"

sed "s|__VERSION__|$VERSION|g" packaging/macos/Info.plist > "$APP/Contents/Info.plist"

if [ -f assets/AppIcon.icns ]; then
    cp assets/AppIcon.icns "$APP/Contents/Resources/AppIcon.icns"
fi

codesign --force --deep --sign - "$APP" >/dev/null 2>&1 \
    && echo "      已签名（ad-hoc）" \
    || echo "      签名失败（不影响本机运行）"

echo "完成：$APP"
