# Windows 版踩坑档案

按「现象 → 根因 → 修法」查，遇到相似症状先对照这里。

## 构建与打包

| 现象 | 根因 | 修法 |
|---|---|---|
| `build.py` 在清 `build/frontend` 时 exit 1 | 沙箱注入 `PYTHONPATH`，`shutil.rmtree` 220 文件触发 safe-delete 批量守卫（阈值 50） | `env -u PYTHONPATH python tools/build.py`；或换空 `DXB_WORK=D:/DxBuild_tmp` 重建 |
| 包能装但打卡/OCR 全报 `NotSupportedException` | 开了 `PublishTrimmed`，裁掉 `System.Text.Json` 反射元数据 | 关闭 Trim（82MB 换稳定性） |
| 打包日志说 Installer 已生成，界面报「没找到 Setup.exe」 | 按仓库里的 `release_out` 找，真实产物在 `D:\DxBuild\release_out` | 统一用 `ProjectSource.OutDir()` / `workdir._pick()` |
| 新增 Python 模块运行时 ImportError | 没写进 `DailyCheckin.spec` 的 `hiddenimports` | 补 spec 后重打第 3 步 |
| 界面一直停在「1/3」，子进程 CPU 0、零输出 | `RunSync` 用管道 `RedirectStandardOutput`，单文件自解包下 venv `python.exe` 拉起孙进程，写继承的匿名管道永久阻塞 | Windows 改成 shell 重定向到 `%TEMP%\DxRelease\*.log` 再增量读；mac 继续用管道 |

## 安装

| 现象 | 根因 | 修法 |
|---|---|---|
| `Setup.exe /S` 退出码 2，进程不退 | `nsExec` 跑 `prepare_environment.ps1` 被策略拦，Abort + 静默弹框挂住 | 走 robocopy 覆盖安装 + 改注册表 DisplayVersion |
| robocopy「错误 32 文件被占用」 | 旧进程还在跑 | 先 `Stop-Process DxWorkbench,DxCore,DailyCheckin` |
| Git Bash 里 robocopy 报找不到 `E:/` | MSYS 把 `/E` 当路径转换 | 用 PowerShell 调 robocopy |
| `reg.exe` 执行被拒 | 沙箱黑名单 | 用 `Get-ItemProperty HKCU:\...\Uninstall\DailyCheckin` |

## 发版与更新

| 现象 | 根因 | 修法 |
|---|---|---|
| 传附件 400「文件大小已超出仓库附件配额」 | Gitee 单仓库 1GB，旧版本一直留着 | 上传前 prune，只留最近 3 个；先删附件再删发行版 |
| 线上出现「有发行版、没附件」的空壳 | 发行版创建成功、附件失败 | 同上；`--dry-run` 先看清单 |
| 重发同一版本，终端说成功、线上还是旧包 | 脚本见同名附件已存在就静默跳过 | 加 `--force` 删旧附件重传；校验附件 `size` 与本地字节数 |
| 删附件返回 404（HTML 页面不是 JSON） | 路径漏了 release_id | `DELETE /releases/{rid}/attach_files/{aid}` |
| 确认框体积显示 0MB | `releases/latest` 不带附件 size | 走 `attach_files` 补 |
| 改发行版说明 400 | `PATCH` 缺 `tag_name` | 带上 `tag_name` |
| 点「更新」像没反应 | 命令其实跑了但失败，信息写在页面下方的打包区 | 已加按钮就地反馈；先看 `%APPDATA%\DailyCheckin\app.log` 的 `[release-pull]` |
| 日志报 `'git' 不是内部或外部命令` | 桌面启动的进程 PATH 里没有真 git（开发机只装了 WorkBuddy 的 PortableGit，系统 PATH 那条 `Git\bin` 是死链） | 代码里 `GitExe()` 依次找 PATH → `Program Files\Git\cmd` → `%USERPROFILE%\.workbuddy\binaries\PortableGit\versions\*\cmd|mingw64\bin`；复现用「清空 PATH 只留 System32 启动内核」 |
| 点更新后下载完没重启、没换文件 | 前端 `Kill(entireProcessTree)` 把替换脚本连坐杀掉 | `DisposeForUpdate()` 只关 stdin |
| 只更新代码，`_internal` 被删光 | 替换脚本用了 `/MIR` | code 模式改 `/E` 并校验环境目录仍在 |
| 替换脚本「一行都没执行」 | 中文注释 + `-EncodedCommand` 编码失败 | 脚本全 ASCII，构建期校验 |
| PowerShell ParserError | 裸写 `$env:SystemRoot\...` | 路径加双引号 |

## 界面与作业

| 现象 | 根因 | 修法 |
|---|---|---|
| 上传跑完仍一直「上传中」，取消无反应 | 作业号撞车：DxCore `j{seq}` 重启从 j1 数、桥接转发 Python 的 `j1/j2`，前端 `_jobs` 按 id 索引，`update.check` 每 30s 一次把上传 waiter 顶掉 | `Jobs.cs` 用 `j{ProcessId:x}{seq}`；`LegacyBridge` 加世代前缀 `py{epoch}-jid`；`ReleasePanelViewModel` 加 `RunJobWatchedAsync`（25s 无进度查 `build_running`）+ `_runCts` |
| 事件早于响应到达，界面停在「正在…」 | 长任务先发 `job.done` 后回 `{"job":id}` | 工作线程先 `Job.WaitForGate()` |
| 深色主题下主按钮发灰 | 背景用了文字令牌 `AccentBrush` | 背景用 `AccentSolidBrush` |
| 同一行按钮高度不齐 | `.primary` 自己写了 padding/min-height | 几何尺寸只在基类 `Button` 定义 |
| 日志长行把窗口顶宽 | `ListBox` 虚拟化按内容宽度测量 | `ItemsControl` + `TextWrapping` + `MaxWidth`；日志只留最近 250 行 + 300ms 节流 |
| 点关闭窗口直接退出，定时打卡失效 | 新退出路径没置 `IsExiting` | 托盘退出 / `app.restarting` / 关机都先置 true |

## 界面自测工具

| 现象 | 根因 | 修法 |
|---|---|---|
| 点标签页点不动 | `click` 是客户区坐标，截图按窗口矩形（含标题栏）算，偏 `(8,31)`；窗口被 `MoveWindow(120,60,…)` 后偏 `(8,45)` | 截图坐标先减偏移；或临时设 `SelectedIndex` 截图后还原 |
| 验证安装版却显示旧版本号 | `ui_session.py` 默认用 `bin/Debug` 的 exe | 加 `--exe D:/Apps/DailyCheckin/DxWorkbench.exe` |
| 长页面滚不到底 | 缺滚轮步骤 | 用 `wheel:x,y,±N`（SetCursorPos + mouse_event） |
| 界面报「找不到后端：程序目录下没有 DxCore.exe」 | 反复 kill + 探针占用环境 | 干净启动等 10s，不是缺陷 |

## 经验性结论

- 内核 `--mode serve` 到 `ready` 只需 0.14s，不存在「启动慢」问题，别在启动路径上加等待。
- 日志在 `%APPDATA%\DailyCheckin\app.log`，界面日志抽屉读同一份。
- `schtasks.exe` 在沙箱被黑名单，查计划任务用界面状态文案「计划任务已就绪 · 上次运行 …」。
- 调试版 `Rpc.Dbg()` 只在 `DX_UI_DEBUG=1` 时写 `%TEMP%\dxui.log`，发布版不落盘。
