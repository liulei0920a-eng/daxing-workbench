# 平台差异、替代实现与排错

## 1. 功能差异（以代码为准）

| 功能 | Windows | macOS |
|---|---|---|
| 界面 / 图库 / AI | ✓ | ✓ |
| 打卡（Edge + OCR） | ✓ 固定 Edge | ✓ 有 Edge 用 Edge，否则 Playwright Chromium |
| 托盘 | 左键恢复窗口 | 菜单栏图标，只有菜单 |
| 关窗 | 隐藏继续跑 | 同左 |
| 定时打卡 | 计划任务 `schtasks`/PowerShell | `launchd` LaunchAgent |
| 删图 | 回收站，可还原 | 移到 `~/.Trash`，Finder「放回原处」不生效 |
| 复制图片到剪贴板 | ✓ | ✗ 明确提示不支持 |
| 自动更新 | Gitee 分卷 + robocopy 替换 | GitHub release + dmg 覆盖（`MacUpdateDomain`） |
| 环境包 | 分 `code` / `env` 两层 | 全部内置，不分层 |
| 配置加密 | DPAPI | AES-256-GCM + `.secret.key` |
| 后端进程 | 只有 `DxCore.exe`（1.9.18 起无 Python 桥） | 只有 `DxCore` |

`docs/Mac版说明.md`、README 与 SKILLS.md 里仍写「mac 自动更新 ✗」「剪贴板 ✗」等旧结论，前者已过时，后两条仍成立。

## 2. launchd 实现要点

- plist 路径：`~/Library/LaunchAgents/com.daxing.dailycheckin.plist`，label 固定 `com.daxing.dailycheckin`。
- 触发：`StartCalendarInterval{Hour,Minute}` + `RunAtLoad`（勾了「登录后补打卡」才 true）。`RunAtLoad` 只在 launchd 载入 job 时跑一次，语义最接近 Windows 的「登录后 2 分钟」。
- 执行体：`Environment.ProcessPath` + `--mode checkin`。内核跑在 `.app/Contents/MacOS/backend/DxCore` 里，因此 plist 会写死这个绝对路径——把 App 换到别的目录后要重新保存一次设置。
- 注册：写 plist（UTF-8 无 BOM）→ `launchctl load -w <plist>`，非 0 即失败并把 stderr 前 200 字返回界面。
- 删除：`launchctl unload -w` 返回非 0 忽略（本来就没加载也算删除成功），再删文件。
- 状态：`launchctl list <label>` 返回 0 = Ready，否则 Disabled；文件不存在 = MISSING。界面文案与 Windows 共用 `ScheduleText()`。
- 日志：`~/Library/Application Support/DailyCheckin/launchd.log`（StandardOut/Err 都指向它）。
- 改 plist 后先 `plutil -lint`，格式错 launchd 会静默不加载。

## 3. 加密与迁移

- 密文前缀 `mac1:`：12B nonce + 16B tag + ciphertext，Base64。
- 主密钥首次使用时生成 32 字节随机数写 `.secret.key`，尽力设 0600（外置盘/网络盘改不了权限也不影响功能）。
- 解不开（例如 Windows DPAPI 密文）→ 抛 `CryptographicException` → 上层当空串，提示重填。这是设计行为，不要改成「兼容 DPAPI」。
- 配置备份导入时，敏感项必须在目标机重新加密（`fix_paths`/格式 1 逻辑）。

## 4. 其他替代实现

| 位置 | 行为 |
|---|---|
| `MacPlatform.MoveToTrash` | 目标在 `~/.Trash`，重名追加 `yyyyMMdd-HHmmss`；失败聚合错误串返回 |
| `ImgUtil` | `OperatingSystem.IsWindows()` 为假时直接走 `MacPlatform`，Windows 分支零改动 |
| `Browser.PickChannel` | 检查 `/Applications/Microsoft Edge.app` 与 `~/Applications/...`；都没有返回 `null` |
| `Browser` 驱动 | `_internal/playwright/driver/node`（mac 无 `.exe`）；找不到就不设环境变量，让 Playwright 自己找 |
| `BackendClient` | 候选名按平台去掉 `.exe` |
| `StoragePaths` | mac 用 `~/Library/Application Support`；`APPDATA` 兜底只对 Windows 有意义 |

## 5. 排错

| 现象 | 根因 | 修法 |
|---|---|---|
| `./build_mac.sh: Permission denied` | 没有执行位 | `chmod +x build_mac.sh` |
| `codesign` 报 `bundle format unrecognized` | `--deep` 把 `.playwright` 当 bundle | 先 `mv` 出去签壳，再挪回并单签 node |
| 脚本跑到一半莫名失败，日志停在 echo | 脚本里有全角标点（如 `（$RID）`） | bash 脚本内一律半角括号 |
| `dotnet publish` 找不到 SkiaSharp | RID 缓存串了 | `dotnet nuget locals all --clear` 重试 |
| 双击打开一片空白 | DxCore 没起来 / 内核名不对 | 终端直跑 `Contents/MacOS/DxWorkbench` 看 stderr；确认 `backend/DxCore` 存在且可执行 |
| 打卡卡在启动浏览器 | 没装 Edge 且 Chromium 没下载 | 装 Edge；或用 `.playwright/node` + `package/cli.js install chromium` |
| 验证码一直刷新、识别不出 | `common_old.onnx` 没进包 | 检查 `.app/Contents/MacOS/backend/models/`；CI 第 5 步就是查这个 |
| 定时没触发 | plist 未加载 / 格式错 / 路径失效 | `launchctl list \| grep daxing`；`plutil -lint`；重新保存设置 |
| 首次打开被 Gatekeeper 拦 | 未公证 + 隔离属性 | 右键打开 / `xattr -dr com.apple.quarantine` / 隐私与安全性「仍要打开」 |
| 在线更新报 404 | 仓库默认值写错或私有仓库没填 Token | 默认 `liulei0920a-eng/daxing-workbench`；设置里填 GitHub Token（repo 权限） |
| 更新提示「没有 arm64 架构安装包」 | release 资产名不符合 `DailyCheckin-<ver>-arm64.dmg` | 按命名规则重传，或检查 `--arch` |
| `publish_github.py` HTTP 400 `Bad Content-Length` | 用 file 对象上传 | 已修为 `path.read_bytes()`，别改回去 |
| 更新后 App 打不开 | `ditto` 复制中断 / 签名被破坏 | 重新下 dmg 手动拖入 `/Applications` |

## 6. 版本号与发版协同

- `version.py` 是唯一来源，`src/DxCore/AppInfo.cs` 与 `docs/CHANGELOG.md` 同步；mac 的 `Info.plist` 由脚本从 `version.py` 读，不单独维护。
- 双平台发同一版本时，先改版本号、构建两端、再分别发布（Win→Gitee `publish_release.py`，Mac→GitHub `publish_github.py`），最后 `git push` 并打 `v<ver>` tag 触发 CI。
- tag 触发 CI 会重新打包并 `gh release upload --clobber`，本地已用 `publish_github.py` 传过的话会被覆盖成 CI 产物（两者内容应一致）。
- Windows 版细节见技能 `daxing-win-dev`。
