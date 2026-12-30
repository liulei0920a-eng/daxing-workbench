# Windows 构建 / 安装 / 发版命令参考

## 1. 环境与路径

| 项 | 值 |
|---|---|
| .NET SDK | 10.0+（没装到 PATH 时找 `%LOCALAPPDATA%\Microsoft\dotnet`） |
| Python | 3.13，venv 由 `tools/bootstrap.py` 建到 `D:\DxBuild\.venv`；只跑构建脚本（1.9.18 起没有 Python 内核） |
| NSIS | `D:\DxBuild\nsis311\makensis.exe` |
| 环境分卷 | `D:\DxBuild\release_out\env`（`make_env.py` 产出） |
| 产物根 | `DXB_WORK` → 第一个可写非 C 盘（`D:\DxBuild`）→ 仓库 `.work/` |
| 本机安装目录 | `D:\Apps\DailyCheckin`（注册表 `HKCU:\...\Uninstall\DailyCheckin`） |

`tools/workdir.py` 是路径唯一事实来源：`BUILD`、`DIST`、`FRONT_OUT`、`CORE_OUT`、`BACK_OUT`、`RELEASE_OUT`。
`tools/clean_build.py [--all|--dry-run|--venv]` 清产物。

## 2. build.py 三步（1.9.18 起）

| 步 | 内容 | 产物 |
|---|---|---|
| 1 | `dotnet publish src/DxWorkbench.App` | `build/frontend/DxWorkbench.exe`（约 102MB） |
| 2 | 同上 + `PublishSingleFile` 编 `src/DxCore` | `build/core/DxCore.exe`（约 82MB 单文件） |
| 3 | 合并 + 铺环境层 + `verify()` | `dist/DxWorkbench/`（568 文件 / 288MB，约 35s） |

环境层只有两个文件，`stage_env_layer()` 负责铺：

- `_internal/playwright/driver/node.exe` ← 从 `~/.nuget/packages/microsoft.playwright/*/.playwright/node/win32_x64/node.exe`
  取最高版本（`find_playwright_node()`），与 `Microsoft.Playwright` 版本天然对齐
- `_internal/ddddocr/common_old.onnx` ← 仓库里的 `assets/ddddocr/common_old.onnx`（13MB）

`verify()` 检查项：两个 exe 存在、上面两个环境文件存在、`build_info.json` 版本、
`DxCore.exe --mode applyscript` 导出的脚本纯 ASCII 且能被 PowerShell 解析。任一失败退出码 1。

新增 .NET 依赖只写 csproj，别重复 `PackageReference`（NU1504）。

## 3. 安装包

```bash
python tools/make_env.py                                  # 环境包 + 写 release/setup/environment-manifest.json
GT=<token> python tools/publish_env.py --keep             # 上传 huanjing 并回填下载地址
python tools/make_installer.py --nsis <makensis.exe> --archives D:\DxBuild\release_out\env [--qa]
```

`make_installer.py` 会校验清单里的 `env` 与 `version.ENV_VERSION` 一致、每个分卷的
size/sha256 与本地文件一致、`url` 非空；任一项不满足直接 `ap.error`，不会打出残废安装器。

- `--qa` 分离注册表/快捷方式/输出目录，用来自测安装器本身。
- 输出 `D:\DxBuild\release_out\DailyCheckin-<ver>-Setup.exe`，约 83MB（代码层约 78MB + 安装器开销）。
- 静默安装：`Setup.exe /S`，默认装到 `%LOCALAPPDATA%\Programs\DailyCheckin`，`/D=<dir>` 指定目录（必须最后且不加引号）。

## 4. 覆盖安装（沙箱可用）

```powershell
# 1. 停进程
Get-Process DxWorkbench,DxCore -ErrorAction SilentlyContinue | Stop-Process -Force
# 2. 覆盖（在线更新同款，保留用户数据）
robocopy D:\DxBuild\dist\DxWorkbench D:\Apps\DailyCheckin /E /NFL /NDL /NJH /NJS
# 3. 版本号
(Get-ItemProperty HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\DailyCheckin).DisplayVersion
# 4. 装后自查：可能被自动拉起
Get-Process DxWorkbench,DxCore -ErrorAction SilentlyContinue
```

沙箱下 `Setup.exe /S` 返回 2 的原因：NSIS `nsExec::ExecToLog` 调 `prepare_environment.ps1` 被策略拦，
非 0 退出触发 Abort，静默模式弹框会把进程挂住。看到退出码 2 不要重试，直接走 robocopy。

## 5. 发版

```bash
GT=<token> python tools/publish_release.py --keep [--dry-run] [--keep-releases 3]
```

内部顺序：

1. `prune_releases(base, token, keep)`：列 `releases?per_page=100`，保留当前 tag + 时间最新两个；
   每个待删版本先 `DELETE /releases/{id}/attach_files/{fid}`，再 `DELETE /releases/{id}`，打印释放字节。
2. 取/建 `releases/tags/v<ver>`。
3. 传 `Setup.exe`（如勾了运行环境再传分卷）。
4. 默认清本地产物，`--keep` 保留。

校验（必须三步）：

```bash
# 附件体积
curl -s "https://gitee.com/api/v5/repos/ldaxing/win/releases/tags/v<ver>?access_token=$GT"
# 真实可下载
curl -s -r 0-3 -o head.bin "https://gitee.com/ldaxing/win/releases/download/v<ver>/<file>"
xxd head.bin   # PK\x03\x04
# 客户端视角（1.9.18 起 updater.py 已删，用内核的只读方法）
python tools\\update_smoke.py            # 默认当前构建/dist 内核，可加 --exe 指定
```

已知 API 行为：`releases/latest` 不返回附件 size（界面会显示 0 B）；`PATCH /releases/{id}` 必须带 `tag_name`；
私有仓库匿名访问附件返回 401/404，更新需令牌。

## 6. 分层

`tools/layers.py` 是分层唯一事实来源。`build_info.json.env` 声明本版需要的环境版本，环境包里的
`env_info.json` 标记自身版本。两者一致 → 只下 code.zip；不一致 → 补下环境包。
完整包也必须带 `env_info.json`，否则老用户升上来会白下整份环境（v2 约 81MB）。

## 7. 在线更新替换脚本

`ApplyService.ApplyPs1` 生成的 PowerShell 脚本要点（`--mode applyscript --out x.ps1` 可导出同一份）：

- 等文件解锁：对 exe 追加写失败即判定仍占用（不用 `tasklist|find`，Git 的 `find.exe` 会污染 PATH，无控制台管道会阻塞）。
- `mode=code` 用 `robocopy /E`；`mode=env` 才用 `/MIR`。
- 脚本纯 ASCII，注释全英文（`-EncodedCommand` 下中文会编码失败）。
- 系统命令绝对路径 + 双引号（裸写 `$env:SystemRoot\System32\cmd.exe` 会 ParserError）。
- 前端 `DisposeForUpdate()`：只关 stdin，不杀进程树。
- 删除范围限定在 `update` 目录内，删前 `relative_to()` 校验，目标目录必须已有 `DxWorkbench.exe`。
