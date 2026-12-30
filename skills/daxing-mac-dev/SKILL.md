---
name: daxing-mac-dev
description: 大星网络工作台（DailyCheckin）macOS 版的打包、签名、安装与 GitHub 发版手册。用于跑 build_mac.sh 出 .app/.dmg、修 codesign/hdiutil/Info.plist 问题、处理 Gatekeeper 拦截、排查 launchd 定时任务与 mac 平台替代实现（AES-GCM 加密、~/.Trash、Edge/Chromium 选择）、以及用 publish_github.py 或 GitHub Actions 发布到 liulei0920a-eng/daxing-workbench。触发词：macOS 版、mac 打包、build_mac.sh、dmg、codesign、launchd、Gatekeeper、GitHub 发行版。
agent_created: true
---

> 工作台开源仓库（main） · [GitHub](https://github.com/liulei0920a-eng/daxing-workbench) · [Gitee](https://gitee.com/ldaxing/daxing-workbench)
> 当前开发约定：先读仓库 AGENTS.md 与 docs/agent-workflow.md。
> 版本唯一维护源是 version.json；AppInfo 读取 MSBuild 生成元数据，version.py 仅兼容读取。
> 统一入口 tools/dev.py build/test/probe/plugin-check；插件修改后重启，不支持热加载。
> 下文历史命令使用前按源码核对。


# macOS 版打包与发版

## 与 Windows 版的关系

同一个仓库、同一套 Avalonia 前端与 DxCore 内核，mac 侧只有三件事不同：打包方式、平台能力替代、更新通道。

- **没有 Python 内核**（Windows 侧 1.9.18 也已删除）：两端都只 `dotnet publish` 前端和 DxCore 两个项目。Windows 的 `update.*` 走 `src/DxCore/Update/`（Gitee API），mac 走 `src/DxCore/MacUpdate/MacUpdateModule.cs`（GitHub releases API）。
- **`MacUpdateModule.Register()` 首行是 `if (!OperatingSystem.IsMacOS()) return;`**，不影响 Windows 分支。
- 发布通道：Windows → Gitee `ldaxing/daxing-workbench`；macOS → GitHub `liulei0920a-eng/daxing-workbench`。

注意：`docs/Mac版说明.md` 与 README 里「mac 自动更新 ✗」已过时，代码已支持在线更新，以 `MacUpdateDomain.cs` 为准。

## 前置

| 需要 | 检查 | 装法 |
|---|---|---|
| Xcode 命令行工具 | `xcode-select -p` | `xcode-select --install` |
| .NET 10 SDK | `dotnet --list-sdks` | `curl -sSL https://dot.net/v1/dotnet-install.sh \| bash -s -- --channel 10.0` |
| bash + hdiutil | — | 系统自带 |
| Microsoft Edge | `/Applications/Microsoft Edge.app` | 建议装，行为与 Windows 一致；不装则回退 Playwright Chromium（需先 `install chromium`） |

## 打包

```bash
chmod +x build_mac.sh          # 只需一次
./build_mac.sh                 # 按本机架构
./build_mac.sh arm64           # osx-arm64
./build_mac.sh x64             # osx-x64
```

产物：

```
dist-mac/
├── stage-arm64/大星网络工作台.app
├── stage-arm64/dmgroot/
└── DailyCheckin-<版本>-arm64.dmg
```

脚本内部顺序（改脚本前先对齐）：

1. 检查 `dotnet` / `hdiutil` / `xcode-select`，从 `version.py` 读 `APP_VERSION`。
2. `dotnet publish` 前端 → `stage/app`，`dotnet publish` DxCore → `stage/core`；都 `PublishSingleFile=false`、`DebugType=none`。
3. 组装 `.app`：前端内容放 `Contents/MacOS/` 根，内核放 `Contents/MacOS/backend/`（前端的后端发现顺序里有 `backend/<名字>`，正好命中）。
4. `chmod +x` 主程序、`backend/DxCore`、所有 `.dylib`、`.playwright/**/node`。漏掉就报「driver 无法启动」。
5. 生成/复制 `app.icns`（`tools/make_icns.py`），写 `Info.plist`（`CFBundleExecutable=DxWorkbench`、`LSMinimumSystemVersion=12.0`、`NSRequiresAquaSystemAppearance=false` 以支持深色）与 `PkgInfo`。
6. 签名：默认 ad-hoc（`IDENTITY="-"`）。**先把 `backend/.playwright` 挪出 app 再 `codesign --deep`**，否则 codesign 把 node/driver 目录当 bundle 组件，报 `bundle format unrecognized`；签完挪回并单独签 `node`。
7. `hdiutil create -volname … -srcfolder dmgroot -ov -format UDZO`，dmgroot 里带 `/Applications` 软链。

正式分发：`export MAC_SIGN_IDENTITY="Developer ID Application: 名字 (TEAMID)"` 再跑；未公证的包首次打开会被 Gatekeeper 拦。

## 安装与数据位置

```bash
cp -R "dist-mac/stage-arm64/大星网络工作台.app" /Applications/
open "/Applications/大星网络工作台.app"
xattr -dr com.apple.quarantine "/Applications/大星网络工作台.app"   # 被拦时
```

| 内容 | 路径 |
|---|---|
| 配置 / 日志 / state | `~/Library/Application Support/DailyCheckin/` |
| 加密主密钥 | 同上 `.secret.key`（0600） |
| 浏览器登录态 | 同上 `profiles/` |
| 定时任务 | `~/Library/LaunchAgents/com.daxing.dailycheckin.plist` |
| 更新缓存 | 同上 `update/<版本>/` |

换数据目录：改 `storage.json` 的 `data_dir` 或设 `DXB_DATA_DIR`。

## 平台替代实现（改代码必看）

| 能力 | Windows | macOS 实现 | 文件 |
|---|---|---|---|
| 配置加密 | DPAPI | AES-256-GCM，密文带 `mac1:` 前缀，密钥 `.secret.key` | `MacPlatform.cs` / `Store.cs` |
| 删除到回收站 | `SHFileOperationW` | 移到 `~/.Trash`，重名加时间戳 | `MacPlatform.MoveToTrash` |
| 复制图片到剪贴板 | `CF_DIB` + `CF_HDROP` | 不支持，返回失败不抛异常 | `ImgUtil.cs` |
| 定时任务 | `schtasks` / `Register-ScheduledTask` | `~/Library/LaunchAgents` plist + `launchctl load -w` | `Checkin/Scheduler.cs` |
| 数据目录 | `%APPDATA%\DailyCheckin` | `~/Library/Application Support/DailyCheckin` | `src/Shared/StoragePaths.cs` |
| 后端文件名 | `DxCore.exe` | `DxCore`（无扩展名） | `BackendClient.cs` |
| 浏览器 | 固定 `msedge` | 有 Edge 用 `msedge`，否则 `null` → Playwright 自带 Chromium | `Browser.cs` |
| 托盘 | 左键恢复窗口 | 菜单栏图标，只有菜单（平台限制） | `App.axaml.cs` |

`mac1:` 前缀是刻意的：拿 Windows 的 DPAPI 密文来解会抛异常，上层 `TryConvert` 兜成空串，等于「重新填一次」，不会崩。跨平台迁移配置时敏感项必须重填。

## 在线更新（GitHub）

`MacUpdateDomain` 与 Python 侧协议同名同结构：

- `update.check` → `GET https://api.github.com/repos/<repo>/releases/latest`，语义版本比较，按 `DailyCheckin-<ver>-<arch>.dmg|zip` 匹配当前架构（`RuntimeInformation.ProcessArchitecture`）。匹配不到要显式报错并列出资产名。
- `update.download` → 下到 `update/<ver>/`，256KB 分块报进度，`.part` 断点续传（`Range` 头），已存在且大小一致直接跳过。
- `update.install` → `hdiutil attach -nobrowse -readonly -plist` 取 `mount-point` → 找 `.app` → `pkill -f DxWorkbench|DxCore` → `rm -rf /Applications/<app>` → `ditto` 复制（保留权限与签名）→ `xattr -dr com.apple.quarantine` → `hdiutil detach` → 发 `app.restarting`。
- zip 绿色版不自动替换，明确提示手动拖入 `/Applications`。
- `update.env*` 全部返回「环境已内置」，mac 不分层。

## 发版到 GitHub

```bash
GH_TOKEN=<token> python tools/publish_github.py --arch arm64 --keep
python tools/publish_github.py --dry-run          # 只列清单
```

- 资产：`DailyCheckin-<ver>-code.zip`（`git archive HEAD`）+ `DailyCheckin-<ver>-<arch>.dmg`。
- 同名附件先 `DELETE /releases/assets/{id}` 再传，否则 GitHub 留两份。
- 上传必须把文件读成 bytes 再 POST：`urllib` 对 file 对象无法确定 `Content-Length`，GitHub 返回 `HTTP 400 Bad Content-Length`。165MB 一次性读入内存可接受。
- tag 统一 `v<version>`；`target_commitish=main`；说明里写清 Gatekeeper 三种放行方式。

### GitHub Actions

`.github/workflows/build-mac.yml`：`macos-14` runner，`workflow_dispatch` 手动或推 `v*` tag 触发。

发布环境需设置 DXB_OCR_MODEL_URL 和 DXB_OCR_MODEL_SHA256，使用经授权且通过校验的模型。

模型漏带的表现：打包成功，用户登录时验证码一直刷新。

## 验收清单

- [ ] 双击能开、无白屏；菜单栏有图标，菜单含「打开主界面」「退出」
- [ ] 点红叉窗口消失但进程仍在；菜单栏能找回窗口
- [ ] 加账号 → 保存 → 立即打卡跑完（验证 Edge 或 Chromium 可用）
- [ ] 设每天 9:00 后 `launchctl list | grep daxing` 有任务
- [ ] 产品图浏览/备注/开始修图正常
- [ ] 退出后活动监视器里 `DxWorkbench` 与 `DxCore` 都没了
- [ ] `xattr -l` 无 `com.apple.quarantine`（自己打的包）

详细脚本逐段说明见 `references/build-mac.md`，平台差异与排错见 `references/platform-parity.md`。
