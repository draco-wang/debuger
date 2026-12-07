#!/usr/bin/env bash
# 编译并组装原生 SwiftUI debuger.app
#
# 用法：./build.sh [输出目录]
#   默认输出到仓库的 dist/
#   安装到系统应用目录：./build.sh /Applications
set -euo pipefail
cd "$(dirname "$0")"

OUT_DIR="${1:-$PWD/dist}"
BUILD_DIR="${BUILD_DIR:-$PWD/build}"
mkdir -p "$OUT_DIR" "$BUILD_DIR"

SDK=""
if [ -z "$SDK" ]; then
    for candidate in \
        /Library/Developer/CommandLineTools/SDKs/MacOSX26.5.sdk \
        /Library/Developer/CommandLineTools/SDKs/MacOSX26.sdk \
        "$(xcrun --sdk macosx --show-sdk-path 2>/dev/null || true)"
    do
        if [ -n "$candidate" ] && [ -d "$candidate" ]; then
            SDK="$candidate"
            break
        fi
    done
fi

if [ -z "$SDK" ] || [ ! -d "$SDK" ]; then
    echo "找不到可用的 macOS SDK" >&2
    exit 1
fi

VERSION="${BUILD_VERSION:-4.0.0}"
BUILD_ARCHS="${BUILD_ARCHS:-$(uname -m)}"
BINARIES=()
for ARCH in $BUILD_ARCHS; do
    case "$ARCH" in
        arm64) TARGET="arm64-apple-macos14.0" ;;
        x86_64) TARGET="x86_64-apple-macos14.0" ;;
        *) echo "不支持的架构：$ARCH" >&2; exit 1 ;;
    esac
    BINARY="$BUILD_DIR/debuger-$ARCH"
    echo "[1/2] 编译 Swift（${ARCH}，SDK $(basename "$SDK")）…"
    swiftc -swift-version 5 -O -parse-as-library \
        -target "$TARGET" -sdk "$SDK" \
        Sources/debuger/*.swift \
        -o "$BINARY"
    BINARIES+=("$BINARY")
done

if [ "${#BINARIES[@]}" -gt 1 ]; then
    lipo -create "${BINARIES[@]}" -output "$BUILD_DIR/debuger"
else
    cp "${BINARIES[0]}" "$BUILD_DIR/debuger"
fi

echo "[2/2] 组装 .app …"
packaging/macos/make-swift-app.sh "$BUILD_DIR/debuger" "$OUT_DIR" "$VERSION"
