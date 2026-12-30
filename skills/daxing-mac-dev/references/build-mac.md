# build_mac.sh 与产物结构

## 1. 命令与参数

```bash
./build_mac.sh            # 按 uname -m 自动选 arm64 / x64
./build_mac.sh arm64      # osx-arm64
./build_mac.sh x64        # osx-x64
```

环境变量：`MAC_SIGN_IDENTITY`（默认 `-`，即 ad-hoc）。给了 Developer ID 就出可直接双击的包（仍需公证才算完整体验）。

耗时 2~4 分钟，主要花在两次 `dotnet publish`。

## 2. publish 参数

```bash
dotnet publish src/DxWorkbench.App/DxWorkbench.App.csproj \
  -c Release -r osx-arm64 --self-contained true \
  -p:PublishSingleFile=false -p:DebugType=none -o dist-mac/stage-arm64/app

dotnet publish src/DxCore/DxCore.csproj \
  -c Release -r osx-arm64 --self-contained true \
  -p:PublishSingleFile=false -p:DebugType=none -o dist-mac/stage-arm64/core
```

mac 侧**不**用单文件：`--self-contained` 平铺出 dylib，`.app` 里更好签也好替换。Windows 那边 DxCore 用单文件是另一套取舍。

## 3. .app 目录结构

```
大星网络工作台.app/
└── Contents/
    ├── Info.plist
    ├── PkgInfo                     # APPL????
    ├── Resources/app.icns
    └── MacOS/
        ├── DxWorkbench             # 前端主程序（可执行）
        ├── *.dll / *.dylib         # 自包含运行时
        ├── .playwright/            # JS 驱动（package/cli.js + node/darwin-<arch>/node）
        └── backend/
            ├── DxCore              # 内核（可执行，无扩展名）
            ├── models/             # common_old.onnx（CI 单独下载）
            └── *.dll
```

前端找后端的候选顺序里包含 `backend/<name>`，所以内核必须放 `MacOS/backend/DxCore`，且文件名不带 `.exe`。

## 4. 权限

```bash
chmod +x "$APP/Contents/MacOS/DxWorkbench" "$APP/Contents/MacOS/backend/DxCore"
find "$APP" -name "*.dylib" -exec chmod +x {} \;
find "$APP" -path "*/node" -type f -exec chmod +x {} \;
```

漏掉的典型症状：Playwright 报 `driver is not executable`，或打卡时卡在「启动浏览器」。

## 5. 签名

```bash
# 1) 临时移出 .playwright
mv "$APP/Contents/MacOS/backend/.playwright" "$STAGE/.playwright.tmp"
# 2) 签壳（含前端、DxCore、dylib）
codesign --force --deep --sign "$IDENTITY" "$APP"
codesign --verify --deep --strict --verbose=2 "$APP"
# 3) 挪回，单独签 node
codesign --force --sign "$IDENTITY" "$STAGE/.playwright.tmp/node/darwin-arm64/node"
mv "$STAGE/.playwright.tmp" "$APP/Contents/MacOS/backend/.playwright"
```

原因：`codesign --deep` 会把 `.playwright` 下带 `Info.plist`/目录结构的 node、driver 当 bundle 组件去签，报
`bundle format unrecognized`。挪出去再签是最省事且稳定的做法。

已知小缺口：脚本里 node 路径写死 `node/darwin-arm64/node`，出 x64 包时应为 `darwin-x64`。出 Intel 包前把那一行改成按 `$ARCH` 拼，或改成 `find ... -name node`。

## 6. Info.plist 关键键

| 键 | 值 | 说明 |
|---|---|---|
| `CFBundleExecutable` | `DxWorkbench` | 必须与 `MacOS/` 里的可执行文件名一致 |
| `CFBundleIdentifier` | `com.daxing.workbench` | 与 launchd label `com.daxing.dailycheckin` 不同，别混 |
| `CFBundleShortVersionString` / `CFBundleVersion` | 从 `version.py` 读 | 与界面标题、更新检查用同一来源 |
| `LSMinimumSystemVersion` | `12.0` | |
| `NSHighResolutionCapable` | `true` | 不设会糊 |
| `NSRequiresAquaSystemAppearance` | `false` | 设 true 会强制浅色，深色主题失效 |

## 7. dmg

```bash
DMGROOT="$STAGE/dmgroot"
cp -R "$APP" "$DMGROOT/"
ln -s /Applications "$DMGROOT/Applications"
hdiutil create -volname "大星网络工作台" -srcfolder "$DMGROOT" -ov -format UDZO -quiet "$DMG"
```

`-format UDZO` 是压缩只读，体积最小；`-ov` 覆盖同名。

## 8. CI（GitHub Actions）

```yaml
on:
  workflow_dispatch:
  push:
    tags: ['v*']
runs-on: macos-14
permissions: { contents: write }
```

步骤顺序不能换：

1. `actions/checkout@v4`
2. `actions/setup-dotnet@v4` → `10.0.x`
发布环境需设置 DXB_OCR_MODEL_URL 和 DXB_OCR_MODEL_SHA256，使用经授权且通过校验的模型。
4. `chmod +x build_mac.sh && ./build_mac.sh arm64`
5. `ls .app/Contents/MacOS/backend/models/` 确认模型进包
6. zip `.app`（`zip -r -q -y`，`-y` 保留符号链接）
7. `actions/upload-artifact@v4`（`dist-mac/*.dmg`、`dist-mac/*.zip`，`if-no-files-found: error`）
8. tag 触发时 `gh release upload "$GITHUB_REF_NAME" <file> --clobber`，`GH_TOKEN: ${{ github.token }}`

## 9. 本机自测

```bash
# 终端直跑，错误打在终端上（白屏排错第一步）
"/Applications/大星网络工作台.app/Contents/MacOS/DxWorkbench"

# 更新通道验证
curl -s https://api.github.com/repos/liulei0920a-eng/daxing-workbench/releases/latest | head -40

# 定时任务
launchctl list | grep daxing
launchctl print gui/$(id -u)/com.daxing.dailycheckin
plutil -lint ~/Library/LaunchAgents/com.daxing.dailycheckin.plist   # 改 plist 后必跑
```
