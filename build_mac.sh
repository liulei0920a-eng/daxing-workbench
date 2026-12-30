#!/usr/bin/env bash
#
# 在 macOS 上构建 DMG 安装包；临时 App 在构建完成后自动清理。
#
#   ./build_mac.sh              # 按本机架构（Apple Silicon 出 arm64，Intel 出 x64）
#   ./build_mac.sh arm64        # 指定架构
#   ./build_mac.sh x64
#
# 首次打开会被 Gatekeeper 拦（下面用的是 ad-hoc 签名，没有 Apple 开发者证书）：
#   右键点 App → 打开 → 再点「打开」，或者在终端跑一次
#   xattr -dr com.apple.quarantine "/Applications/大星网络工作台.app"
#
# 以后买了证书，export MAC_SIGN_IDENTITY="Developer ID Application: 你的名字 (TEAMID)"
# 再跑这个脚本，出来的包就能直接双击打开。
#
set -euo pipefail

cd "$(dirname "$0")"

APP_NAME="大星网络工作台"
BUNDLE_ID="com.daxing.workbench"
EXEC_NAME="DxWorkbench"
MIN_MACOS="12.0"

# ---------------------------------------------------------------- 参数
case "$(uname -m)" in
  arm64)  HOST_ARCH="arm64" ;;
  x86_64) HOST_ARCH="x64" ;;
  *)      HOST_ARCH="arm64" ;;
esac
ARCH="${1:-$HOST_ARCH}"
case "$ARCH" in
  arm64) RID="osx-arm64" ;;
  x64)   RID="osx-x64" ;;
  *) echo "架构只支持 arm64 / x64，收到：$ARCH" >&2; exit 2 ;;
esac

IDENTITY="${MAC_SIGN_IDENTITY:--}"

VERSION="$(python3 -c 'import version; print(version.APP_VERSION)')"
if [ -z "$VERSION" ]; then
  echo "读不出 version.py 里的 APP_VERSION" >&2
  exit 2
fi

OUT_ROOT="${DXB_MAC_OUT:-dist-mac}"
DMG="$OUT_ROOT/DailyCheckin-$VERSION-$ARCH.dmg"

echo "==> 版本 $VERSION  架构 $ARCH  签名 $( [ "$IDENTITY" = "-" ] && echo 'ad-hoc（首次打开要手动放行）' || echo "$IDENTITY" )"

# ---------------------------------------------------------------- 环境检查
# Finder 启动的工作台可能只有系统 PATH。复用开发工具的 SDK 查找逻辑，
# 优先使用已安装的 .NET 10，避免选中 PATH 里的旧运行时。
DOTNET_EXE="$(python3 -c 'from tools.dev import find_dotnet; print(find_dotnet(require_sdk10=True))')" || {
  echo "找不到 .NET 10 SDK。请安装 SDK 或配置 DOTNET_ROOT：https://dot.net/v1/dotnet-install.sh" >&2; exit 2; }
export DOTNET_ROOT="$(dirname "$DOTNET_EXE")"
export PATH="$DOTNET_ROOT:$PATH"
SDK_VERSION="$("$DOTNET_EXE" --version)" || {
  echo "无法启动与 global.json 兼容的 .NET SDK，请检查安装：$DOTNET_EXE" >&2; exit 2; }
case "$SDK_VERSION" in
  10.*) echo "==> .NET SDK $SDK_VERSION ($DOTNET_EXE)" ;;
  *) echo "需要 .NET 10 SDK，当前版本：$SDK_VERSION" >&2; exit 2 ;;
esac
command -v hdiutil >/dev/null 2>&1 || { echo "hdiutil 不可用，这台机器不是 macOS？" >&2; exit 2; }
xcode-select -p >/dev/null 2>&1 || {
  echo "缺 Xcode 命令行工具，先跑：xcode-select --install" >&2; exit 2; }
OCR_MODEL="${DXB_OCR_MODEL:-assets/ddddocr/common_old.onnx}"
[ -s "$OCR_MODEL" ] || { echo "缺少验证码识别模型：$OCR_MODEL。公开源码快照不附带模型，可用 DXB_OCR_MODEL 指定合法来源的模型文件。" >&2; exit 2; }

# ---------------------------------------------------------------- 临时构建目录
# 只在系统临时目录生成一个 App；避免 Spotlight 将工作区里的打包副本当成已安装应用。
mkdir -p "$OUT_ROOT"
STAGE="$(mktemp -d "${TMPDIR:-/tmp}/daxing-build-$ARCH.XXXXXX")"
DMGROOT="$STAGE/dmgroot"
APP="$DMGROOT/$APP_NAME.app"
LSREGISTER="/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister"
unregister_app() {
  if [ -d "$1" ] && [ -x "$LSREGISTER" ]; then
    "$LSREGISTER" -u "$1" >/dev/null 2>&1 || true
  fi
}
cleanup() {
  unregister_app "$APP"
  rm -rf "$STAGE"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

# ---------------------------------------------------------------- 编译

echo "==> 编译界面 [$RID]"
"$DOTNET_EXE" publish src/DxWorkbench.App/DxWorkbench.App.csproj \
  -c Release -r "$RID" --self-contained true \
  -p:PublishSingleFile=false -p:DebugType=none \
  -o "$STAGE/app" -v q --nologo

echo "==> 编译内核 [$RID]"
"$DOTNET_EXE" publish src/DxCore/DxCore.csproj \
  -c Release -r "$RID" --self-contained true \
  -p:PublishSingleFile=false -p:DebugType=none \
  -o "$STAGE/core" -v q --nologo

# ---------------------------------------------------------------- 组装 .app
echo "==> 组装 $APP_NAME.app"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"

# 界面程序放 Contents/MacOS 根下，内核放 backend/ 子目录——
# 前端找后端时会把 backend/<名字> 当成候选路径之一，正好对上。
cp -R "$STAGE/app/." "$APP/Contents/MacOS/"
mkdir -p "$APP/Contents/MacOS/backend"
cp -R "$STAGE/core/." "$APP/Contents/MacOS/backend/"
mkdir -p "$APP/Contents/Resources/models"
cp "$OCR_MODEL" "$APP/Contents/Resources/models/"
mkdir -p "$APP/Contents/MacOS/backend/models"
ln -sf "../../../Resources/models/common_old.onnx" "$APP/Contents/MacOS/backend/models/common_old.onnx"

# Playwright 的驱动必须保留可执行位，否则打卡时会报「driver 无法启动」
chmod +x "$APP/Contents/MacOS/$EXEC_NAME" "$APP/Contents/MacOS/backend/DxCore"
find "$APP" -name "*.dylib" -exec chmod +x {} \; 2>/dev/null || true
find "$APP" -path "*/node" -type f -exec chmod +x {} \; 2>/dev/null || true

# ---------------------------------------------------------------- 图标
if [ ! -f src/DxWorkbench.App/Assets/app.icns ]; then
  echo "==> 生成 app.icns"
  if command -v python3 >/dev/null 2>&1; then
    python3 tools/make_icns.py || echo "    生成失败，先用系统默认图标"
  fi
fi
[ -f src/DxWorkbench.App/Assets/app.icns ] && \
  cp src/DxWorkbench.App/Assets/app.icns "$APP/Contents/Resources/app.icns"

# ---------------------------------------------------------------- Info.plist
cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key><string>$APP_NAME</string>
    <key>CFBundleDisplayName</key><string>$APP_NAME</string>
    <key>CFBundleIdentifier</key><string>$BUNDLE_ID</string>
    <key>CFBundleExecutable</key><string>$EXEC_NAME</string>
    <key>CFBundleIconFile</key><string>app.icns</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleVersion</key><string>$VERSION</string>
    <key>CFBundleShortVersionString</key><string>$VERSION</string>
    <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
    <key>LSMinimumSystemVersion</key><string>$MIN_MACOS</string>
    <key>NSHighResolutionCapable</key><true/>
    <key>LSApplicationCategoryType</key><string>public.app-category.productivity</string>
    <key>NSRequiresAquaSystemAppearance</key><false/>
</dict>
</plist>
PLIST

printf 'APPL????' > "$APP/Contents/PkgInfo"

# ---------------------------------------------------------------- 签名
echo "==> 签名"
# 签名工具会把 MacOS 下的 .playwright 当成嵌套 bundle。
# 前后端都带 Playwright 时：内容一致共享 Resources 下一份；版本不一致则停止打包，避免签错驱动。
PW_APP="$APP/Contents/MacOS/.playwright"
PW_CORE="$APP/Contents/MacOS/backend/.playwright"
PW_RES="$APP/Contents/Resources/.playwright"
if [ -d "$PW_APP" ] && [ -d "$PW_CORE" ]; then
  if ! diff -qr "$PW_APP" "$PW_CORE" >/dev/null 2>&1; then
    echo "前后端 .playwright 资源不一致，停止打包：$PW_APP 与 $PW_CORE" >&2
    exit 2
  fi
  mv "$PW_APP" "$PW_RES"
  rm -rf "$PW_CORE"
  ln -s "../Resources/.playwright" "$PW_APP"
  ln -s "../../Resources/.playwright" "$PW_CORE"
elif [ -d "$PW_APP" ]; then
  mv "$PW_APP" "$PW_RES"
  ln -s "../Resources/.playwright" "$PW_APP"
elif [ -d "$PW_CORE" ]; then
  mv "$PW_CORE" "$PW_RES"
  ln -s "../../Resources/.playwright" "$PW_CORE"
fi
if [ -d "$PW_RES" ]; then
  for node in "$PW_RES"/node/darwin-*/node; do
    [ -f "$node" ] || continue
    chmod +x "$node"
    codesign --force --sign "$IDENTITY" "$node"
    codesign --verify --strict "$node"
  done
fi

codesign --force --deep --sign "$IDENTITY" "$APP"
codesign --verify --deep --strict --verbose=2 "$APP" 2>&1 | tail -3

# 用签名后的实际内核验证模型与原生运行库，避免把缺组件的包打成 DMG。
if [ "$ARCH" = "$HOST_ARCH" ]; then
  printf '%s\n' '{"case":"captcha_available"}' |
    DXB_OCR_MODEL= DXB_DATA_DIR="$STAGE/check-data" DXB_CACHE_DIR="$STAGE/check-cache" \
      DXB_SCHEDULER_TEST=1 "$APP/Contents/MacOS/backend/DxCore" --mode selftest |
    python3 -c 'import json, sys; result = json.load(sys.stdin); sys.exit(0 if result.get("result") is True else "验证码识别组件自检失败")'
fi

if [ "${DXB_APP_ZIP:-0}" = "1" ]; then
  ditto -c -k --sequesterRsrc --keepParent "$APP" "$OUT_ROOT/DailyCheckin-$VERSION-$ARCH-app.zip"
fi

# ---------------------------------------------------------------- 打 dmg
echo "==> 打 dmg"
ln -s /Applications "$DMGROOT/Applications"
DMG_TEMP="$STAGE/DailyCheckin-$VERSION-$ARCH.dmg"
hdiutil create -volname "$APP_NAME" -srcfolder "$DMGROOT" \
  -ov -format UDZO -quiet "$DMG_TEMP"
mv -f "$DMG_TEMP" "$DMG"

# 清单保留实际执行过版本检查的二进制副本，无需保留完整 App。
python3 tools/release_manifest.py --record --dist "$APP/Contents/MacOS" --out "$OUT_ROOT" --platform macos --rid "$RID"

# 清理旧版构建脚本在本仓库留下的临时 App 目录。
for legacy in "$OUT_ROOT/stage-arm64" "$OUT_ROOT/stage-x64"; do
  if [ -d "$legacy" ]; then
    unregister_app "$legacy/$APP_NAME.app"
    unregister_app "$legacy/dmgroot/$APP_NAME.app"
    rm -rf "$legacy"
  fi
done

# ---------------------------------------------------------------- 收尾
SIZE_DMG="$(du -sh "$DMG" | cut -f1)"
echo
echo "完成："
echo "  DMG: $DMG  ($SIZE_DMG)"
echo
echo "装到本机："
echo "  open \"$DMG\""
echo "把应用拖入应用程序并替换已有版本，安装完成后推出安装磁盘。"
echo "首次打开被拦的话："
echo "  xattr -dr com.apple.quarantine \"/Applications/$APP_NAME.app\""
