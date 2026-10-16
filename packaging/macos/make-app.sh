#!/usr/bin/env bash
# 用已发布好的程序目录组装成 macOS .app 包（build.sh 与 GitHub Actions 发布流程共用）。
#
# 用法：packaging/macos/make-app.sh <发布目录> <输出目录> [版本号]
#   <发布目录>  dotnet publish 的 -o 目录（内含 LaunchDeck 可执行文件与依赖）
#   <输出目录>  生成的 .app 放在这里（不存在会自动创建）
#   版本号      写进 Info.plist 的 CFBundleShortVersionString / CFBundleVersion，省略时读 LaunchDeck.csproj
set -euo pipefail
cd "$(dirname "$0")/../.."

PUBLISH_DIR="$1"
OUT_DIR="$2"
VERSION="${3:-}"

if [ -z "$VERSION" ]; then
    VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' LaunchDeck.csproj | head -1)"
fi

APP_NAME="LaunchDeck"
APP="$OUT_DIR/$APP_NAME.app"

echo "组装 ${APP}（版本 ${VERSION}）…"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$PUBLISH_DIR/." "$APP/Contents/MacOS/"

# Info.plist 用 - 分隔替换，避免路径里的斜杠干扰（sed 分隔符用 |）
sed "s|__VERSION__|$VERSION|g" packaging/macos/Info.plist > "$APP/Contents/Info.plist"

if [ -f assets/AppIcon.icns ]; then
    cp assets/AppIcon.icns "$APP/Contents/Resources/AppIcon.icns"
else
    echo "      未找到 assets/AppIcon.icns，使用系统默认图标"
fi

# 配置不写进 .app 包（写包内会导致签名失效），程序首次运行会把包里的
# appsettings.json 模板复制到 ~/.config/launchdeck/。
codesign --force --deep --sign - "$APP" >/dev/null 2>&1 \
    && echo "      已签名（ad-hoc）" \
    || echo "      签名失败（不影响本机运行）"

echo "完成：$APP"
