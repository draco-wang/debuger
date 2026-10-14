#!/usr/bin/env bash
# 打包 macOS 独立应用（自包含发布 + .app 包 + ad-hoc 签名）
#
# 用法：./build-app.sh [RID] [输出目录]
#   RID     默认 osx-arm64（Apple 芯片）；Intel 机器用 osx-x64
#   输出目录 默认 /Applications（写入需要权限时用 sudo 运行本脚本）
#
# 说明：发布为 self-contained，目标机器无需安装 .NET；
#       配置不写进 .app 包（写包内会导致签名失效），程序首次运行会把包里的
#       appsettings.json 模板复制到 ~/.config/helper/。
set -euo pipefail
cd "$(dirname "$0")"

RID="${1:-osx-arm64}"
OUT_DIR="${2:-/Applications}"
APP_NAME="调试部署助手"
APP="$OUT_DIR/$APP_NAME.app"
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

echo "[1/4] 发布 $RID …"
dotnet publish -c Release -r "$RID" --self-contained true -o "$STAGE/publish" --nologo -v q

echo "[2/4] 组装 $APP …"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$STAGE/publish/." "$APP/Contents/MacOS/"

cat > "$APP/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key><string>Helper</string>
    <key>CFBundleDisplayName</key><string>调试部署助手</string>
    <key>CFBundleIdentifier</key><string>com.draco.devhelper</string>
    <key>CFBundleExecutable</key><string>Helper</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleShortVersionString</key><string>3.1.0</string>
    <key>CFBundleVersion</key><string>3.1.0</string>
    <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
    <key>LSMinimumSystemVersion</key><string>11.0</string>
    <key>NSHighResolutionCapable</key><true/>
    <key>CFBundleIconFile</key><string>AppIcon</string>
</dict>
</plist>
PLIST

echo "[3/4] 图标 …"
if [ -f assets/AppIcon.icns ]; then
    cp assets/AppIcon.icns "$APP/Contents/Resources/AppIcon.icns"
else
    echo "      未找到 assets/AppIcon.icns，使用系统默认图标"
fi

echo "[4/4] 签名（ad-hoc）…"
codesign --force --deep --sign - "$APP" >/dev/null 2>&1 && echo "      已签名" || echo "      签名失败（不影响本机运行）"

echo "完成：$APP"
