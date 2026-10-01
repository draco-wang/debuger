#!/usr/bin/env bash
# 从 assets/AppIcon.svg 生成全平台应用程序图标：
#   assets/AppIcon.icns  macOS 应用图标（.app 包用）
#   assets/AppIcon.ico   Windows 可执行文件图标（csproj 的 ApplicationIcon）
#   assets/AppIcon.png   512px PNG（窗口图标 / Linux 应用图标）
#
# 依赖 macOS 自带工具：qlmanage / sips / iconutil，以及 python3。
# 改图标只要改 assets/AppIcon.svg，然后重跑本脚本。
set -euo pipefail
cd "$(dirname "$0")"

SVG="assets/AppIcon.svg"
[ -f "$SVG" ] || { echo "缺少 $SVG"; exit 1; }

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

echo "[1/4] 渲染 $SVG → 1024 PNG …"
qlmanage -t -s 1024 -o "$WORK" "$SVG" >/dev/null 2>&1
MASTER="$WORK/$(basename "$SVG").png"
[ -f "$MASTER" ] || { echo "渲染失败：$SVG"; exit 1; }

echo "[2/4] 生成 .icns …"
ICONSET="$WORK/AppIcon.iconset"
mkdir -p "$ICONSET"
for spec in "16 icon_16x16" "32 icon_16x16@2x" "32 icon_32x32" "64 icon_32x32@2x" \
            "128 icon_128x128" "256 icon_128x128@2x" "256 icon_256x256" "512 icon_256x256@2x" \
            "512 icon_512x512" "1024 icon_512x512@2x"; do
  # shellcheck disable=SC2086
  set -- $spec
  sips -z "$1" "$1" "$MASTER" --out "$ICONSET/$2.png" >/dev/null
done
iconutil -c icns "$ICONSET" -o assets/AppIcon.icns

echo "[3/4] 生成 .ico（16/32/48/64/128/256）…"
python3 - "$MASTER" assets/AppIcon.ico <<'PY'
import os, struct, subprocess, sys, tempfile

master, out = sys.argv[1], sys.argv[2]
sizes = [16, 32, 48, 64, 128, 256]
tmp = tempfile.mkdtemp()
blobs = []
for s in sizes:
    p = os.path.join(tmp, f"{s}.png")
    subprocess.run(["sips", "-z", str(s), str(s), master, "--out", p],
                   check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    with open(p, "rb") as fh:
        blobs.append(fh.read())

header = struct.pack("<HHH", 0, 1, len(sizes))
offset = 6 + 16 * len(sizes)
entries = bytearray()
for s, blob in zip(sizes, blobs):
    dim = 0 if s >= 256 else s          # 256 在 ICO 目录里用 0 表示
    entries += struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(blob), offset)
    offset += len(blob)

with open(out, "wb") as fh:
    fh.write(header + bytes(entries) + b"".join(blobs))
print(f"      {out}: {', '.join(str(s) for s in sizes)}")
PY

echo "[4/4] 生成窗口图标 PNG（512）…"
sips -z 512 512 "$MASTER" --out assets/AppIcon.png >/dev/null

echo "完成：assets/AppIcon.icns / AppIcon.ico / AppIcon.png"
