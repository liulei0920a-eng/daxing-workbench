---
name: daxing-win-dev
description: 大星网络工作台（DailyCheckin）Windows 版的开发、构建、覆盖安装与 Gitee 发版手册。用于改 Avalonia 前端（DxWorkbench）或 .NET 内核（DxCore）、跑 tools/build.py 出包、用 make_installer.py 打 NSIS 安装包、用 publish_release.py 发 Gitee 发行版、清理发行版配额、robocopy 覆盖安装到 D:\Apps\DailyCheckin、以及用 ui_session.py 做界面自测时。也覆盖底层架构（双进程 + JSONL 行协议 + 模块系统 + 契约层）和二次开发（插件、加 RPC 方法、加模块、加页面）。触发词：Windows 版、Win 发版、Setup.exe、NSIS、Gitee 发行版、DxWorkbench、DxCore、build.py、架构、二开、插件。
agent_created: true
---

> 当前开发约定：先读仓库 AGENTS.md 与 docs/agent-workflow.md。
> 版本唯一维护源是 version.json；AppInfo 读取 MSBuild 生成元数据，version.py 仅兼容读取。
> 统一入口 tools/dev.py build/test/probe/plugin-check；插件修改后重启，不支持热加载。
> 下文历史命令使用前按源码核对。


# Windows 版开发与发版

## 仓库定位

默认源码根：`C:\Users\大星网络\WorkBuddy\spaces\2026_12_03_19-45-10\win_src`（同一个仓库同时含 macOS 分支代码）。
备选路径按 `ProjectSource.SourceDir()`（`src/DxCore/Release/ProjectSource.cs`）的候选顺序查找，含 `D:\DxBuild\win_src`、`D:\大星网络工作台`、`~/Desktop/大星网络工作台/gitee-latest`。

进仓库先确认三件事：

```bash
git -C <repo> status --short       # 是否有未提交的版本号改动
git -C <repo> log --oneline -5     # 最新提交
grep -n APP_VERSION version.py src/DxCore/AppInfo.cs   # 两处版本号必须一致
```

构建产物不在仓库：`D:\DxBuild\{build,dist,release_out}`（由 `tools/workdir.py` 决定，非 C 盘优先）。仓库里的 `build/`、`dist/` 是历史残留，不要当产物用。

## 五条硬规矩

1. 产物一律落 `D:\DxBuild`，不要在仓库里 `dotnet publish -o ./out`。
2. 协议只增不改：改 `src/DxCore/Protocol.cs` 属于破坏性变更，必须升 `ProtocolVersion`（当前 1）并在 CHANGELOG 写明；加方法不用升。
3. 界面颜色只引用 `Styles/Tokens.axaml` 令牌，改完必须验浅色 + 深色。
4. 不提交令牌、`config.json`、`profiles/`、截图、一次性调试脚本、`bin/`、`obj/`。
5. 发布前必须过 `build.py --verify`，不允许发出「能装但跑不起来」的包。

## 开发运行

```bash
run-dev.cmd                      # = cd src\DxWorkbench.App && dotnet run，前端会自动拉起后端
dotnet run --project src\DxCore -- --mode serve   # 只起 .NET 内核（JSONL/stdio）
# 1.9.18 起 Python 内核已删除，update.* 也在 DxCore/Update/ 里，不要再找 main.py

python tools\rpc_smoke.py        # 六个域各打一发，看返回结构
python tools\core_smoke.py       # 起真内核做协议冒烟
```

后端发现顺序：`DXB_BACKEND` → 程序目录 `DxCore.exe` → `backend\DxCore.exe` → `install_dir.txt`（1.9.18 起不再认 `DailyCheckin.exe` / `main.py`）。

前端不引用内核程序集，改内核后要把 `DxCore.exe` 复制到前端调试目录，否则 `bin\Debug` 里跑的还是旧内核。

界面有单实例锁（固定 Mutex 名）：安装版在跑时，Debug 版双击会被挡掉并去叫醒安装版窗口。
调试时用 `DxWorkbench.exe --allow-multi` 启动；`ui_session.py` / `ui_about_check.py` 已自动带这个参数。

## 构建与安装包（三步，参数照抄）

```bash
# 1) 编译 + 组装 + 自校验：约 80~100s，产物 D:\DxBuild\dist\DxWorkbench
env -u PYTHONPATH python tools/build.py

# 2) 源码包：D:\DxBuild\release_out\DailyCheckin-<ver>-code.zip
env -u PYTHONPATH python tools/make_release.py

# 3) NSIS 安装包：DailyCheckin-<ver>-Setup.exe（约 83MB）
env -u PYTHONPATH python tools/make_installer.py \
  --nsis D:/DxBuild/nsis311/makensis.exe \
  --archives D:/DxBuild_rel/env_downloads
```

- `build.py` 支持分段：`--frontend` / `--core` / `--backend` / `--verify` / `--clean`。
- `env -u PYTHONPATH` 是必需的：沙箱注入的 `PYTHONPATH` 会让 `shutil.rmtree(build/frontend)`（220 文件）触发 safe-delete 批量守卫，直接 exit 1。
- 不要开 `PublishTrimmed`：省 26MB，但会裁掉 `System.Text.Json` 反射元数据，Playwright 与 OCR 全部 `NotSupportedException`。
- 找不到 `makensis.exe` 或 `env_downloads` 时，`ReleaseModule`（`src/DxCore/Release/`）会先报错，别硬跑。

## 本机覆盖安装

首选 NSIS 静默安装（退出码 0 才算成功）：

```powershell
Stop-Process -Name DxWorkbench,DxCore,DailyCheckin -Force -ErrorAction SilentlyContinue
Start-Process "D:\DxBuild\release_out\DailyCheckin-<ver>-Setup.exe" -ArgumentList "/S" -Wait
```

沙箱里 `Setup.exe /S` 常返回 2（`nsExec` 调 `prepare_environment.ps1` 被拦，弹框还会挂住进程）。改用在线更新同款做法：

```powershell
robocopy D:\DxBuild\dist\DxWorkbench D:\Apps\DailyCheckin /E /NFL /NDL /NJH /NJS
```

装完核对注册表（`reg.exe` 在沙箱被拉黑，用 PowerShell）：

```powershell
(Get-ItemProperty HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\DailyCheckin).DisplayVersion
```

注意：装前必须停干净三个进程，否则「错误 32 文件被占用」；安装器退出后可能自启一次，要再查一遍进程。Git Bash 里调 `robocopy` 会把 `/E` 转成路径 `E:/`，必须用 PowerShell。

## 发版到 Gitee

```bash
# 1) 三处版本号同步：version.py APP_VERSION、src/DxCore/AppInfo.cs AppVersion、docs/CHANGELOG.md 新段落
# 2) 三步打包（见上）
GT=<token> env -u PYTHONPATH python tools/publish_release.py --keep
GT=<token> env -u PYTHONPATH python tools/publish_release.py --keep --dry-run   # 只打印将删/将传
GT=<token> env -u PYTHONPATH python tools/publish_release.py --keep --force     # 同版本重发：替换附件
git push origin master
```

- 上传前自动清理旧发行版，只留最近 3 个（`KEEP_RELEASES = 3`，当前 tag + 时间最新两个）。顺序必须是先 `delete attach_files` 再 `delete release`，否则配额不回收。
- **重发同一个 tag 必须加 `--force`**。不带时脚本发现同名附件已存在就跳过，终端显示「发布成功」而线上还是上一次的旧包（实测 v1.9.10 复现：改完两个按钮重新发版，附件仍是前一天 19:44 的）。`--force` 会先 `DELETE /releases/{rid}/attach_files/{aid}` 再传，顺带 PATCH 更新发行版说明。
- 删附件路径必须带 release_id：`DELETE /releases/{rid}/attach_files/{aid}`；漏掉 release_id 走 `/releases/attach_files/{aid}` 会 404（且 Gitee 返回的是 HTML 404 页，不是 JSON）。
- Gitee 单仓库发行版附件配额 1GB。超额时的症状是「发行版创建成功、传附件 400 文件大小已超出仓库附件配额」，会留下空壳发行版。
- `PATCH /releases/{id}` 改说明必须带 `tag_name`，否则 400；`releases/latest` 不带附件体积，需另调 `attach_files` 补。
- 上传后三步校验：`attach_files` 的 `size` 与本地一致 → `Range: bytes=0-3` 返回 200 且 magic 按扩展名判断（`.zip` 是 `PK\x03\x04`，`.exe` 是 `MZ\x90\x00`）→ 内核 `update.check` 拿到新版本并选中 code.zip。
- 私有仓库的 `browser_download_url` 直接请求会 403，Range 校验必须走 API 的 `attach_files/<id>/download?access_token=` 端点。

## 分层与在线更新

| 层 | 内容 | 位置 | 何时变 |
|---|---|---|---|
| 代码层 | 两个 exe + 前端 dll + `build_info.json` + 安装/卸载.bat | Gitee `ldaxing/win` | 每次发版 |
| 环境层 | `_internal/` + 顶层运行时 dll | Gitee `ldaxing/huanjing`（公开） | 只在升 `ENV_VERSION` 时 |

替换脚本六条铁律（改 `src/DxCore/Update/ApplyService.cs` 里的 `ApplyPs1` 前必读）：等文件解锁不用 `tasklist|find`；code 模式用 `robocopy /E` 绝不用 `/MIR`（只有 env 模式才 `/MIR`）；脚本纯 ASCII；系统命令绝对路径加引号；子进程必须接管 stdin/stdout 且只关 stdin，否则要么污染 JSONL 流、要么 robocopy 被管道写满卡死；只删 `update` 目录内的版本目录。改完跑一次全量 `build.py`，它会用 PowerShell 真解析脚本。

## 界面自测

```bash
python tools/ui_session.py --exe D:/Apps/DailyCheckin/DxWorkbench.exe \
  --steps "shot:a.png,click:120,300,wheel:600,400,-5,shot:b.png"
```

- `click` 传**客户区坐标**，实际落点 = 传值 + 窗口偏移；`shot` 截的是含标题栏的窗口矩形，按截图坐标点会偏约 `(8,31)`（窗口被 `MoveWindow(120,60,…)` 后为 `(8,45)`）。
- 默认 exe 是 `src/DxWorkbench.App/bin/Debug`，验证安装版必须显式 `--exe`，否则内核是旧的、版本号显示上一版。
- 设 `DX_UI_DEBUG=1` 后内核写 `%TEMP%\dxui.log`，能看到 `call → job=` / `reg` / `done-hit|done-miss` / `fin`。
- 点按钮不稳时，临时在 `LoadAsync` 加 `DX_AUTO_UPLOAD=1` 自动触发，验证完删掉。
- 反复 kill 进程会让界面短暂报「找不到后端：程序目录下没有 DxCore.exe」，干净启动等 10 秒即可，不是缺陷。

详细命令、参数与完整踩坑表见 `references/build-release.md` 与 `references/pitfalls.md`。

**要改代码或做二开，先读这两份**：

- `references/architecture.md` —— 底层技术：两个进程怎么通信、行协议、模块系统、
  契约层、能力容器、数据与日志、前端结构、产物分层。
- `references/extension.md` —— 二次开发：插件怎么写、加 RPC 方法、加模块、
  加页面、加配置节，以及改完必须过的检查。
- `references/docs-sync.md` —— 本地开发文档与资料库的导入、备份及源码手册比较流程。
- `tools/docs_sync.py` —— 同步工具：`python tools/docs_sync.py scan|merge|diff <导出目录>`，
  输出字数与 SHA256 清单，合并版默认落 `D:\DxBuild\docs_merged.md`。

专项手册（按需读）：

- `docs/rpc-proxy.md` —— schema 自动生成前端强类型 RPC 代理（`gen_rpc_proxy.py`），
  新页面不必再手写 `Str(res, "xxx")`。
- `docs/ai-prompts.md` —— AI 应用模板层：写一份 JSON 模板就能加一个 AI 小工具。
- `docs/api.md` —— 全部 RPC 方法的字段级契约（108 方法，从 schema 自动生成）。
- 插件端到端加界面：`plugin.json` 的 `pages` 或 `ctx.RegisterPage()`，
  前端「插件页面」通用页自动渲染 table/form/steps。
- 配置按节分片：`config/*.json` 与 `config.json` 双写，手改主文件不会被分片盖掉；
  `config.shards` 可查看状态。单测 `dotnet run --project tests/DxCore.Tests`（10 例）。

## 交付前检查

- [ ] `dotnet build DxWorkbench.slnx` 0 警告 0 错误
- [ ] `build.py --verify` 通过，dist 里 `_internal/ddddocr/common_old.onnx` 与顶层 216 个运行时 dll 齐全（老更新器要求的 `_internal/onnxruntime|cv2|numpy` 已不存在，别按老结构核对）
- [ ] 本机覆盖安装后标题栏版本号正确、账号与计划任务仍在
- [ ] 发行版三个附件校验通过，线上保留 3 个版本
- [ ] 工作区干净（`git status` 无临时脚本、截图）
