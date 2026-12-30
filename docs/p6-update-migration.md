# P6：update.* 从 Python 桥迁到 .NET

> **状态：已完成（v1.9.15 迁移，v1.9.18 删除旧内核）。** 13 个方法全部由
> `src/DxCore/Update/` 实现；`LegacyBridge.cs`、`DailyCheckin.exe` 与 9.2k 行 Python
> 源码已在 v1.9.18 删除，`DXB_LEGACY_UPDATE` 回退开关同时失效。
> 下面的评估内容保留原文，方便回看当时的判断依据；实施记录见第七节，删除记录见第八节。

## 原始评估（P5 结束时）

> 结论先说：**能删，但不在本轮做。** 依赖面已经摸清（只有 `update.*` 13 个方法），
> 但重写的是"一旦出错就把用户锁死"的升级链路，需要单独一轮带完整回归。

## 一、依赖面（实测）

`DXB_NO_LEGACY=1` 关掉桥接，逐个探方法：

| 方法 | 关桥后 |
|---|---|
| `update.info` / `save` / `check` / `download` / `install` / `skip` | `unknown_method` |
| `update.clearCache` / `openRelease` / `openTokenPage` | `unknown_method` |
| `update.envInfo` / `envCheck` / `envDownload` / `envInstall` | `unknown_method` |
| `sys.*` / `config.*` / `toolbox.*` / `gallery.*` / `ai.*` / `shop.*` / `checkin.*` / `release.*` | 全部正常 |

**13 个方法，全部是 `update.` 前缀**，除此之外零依赖。
`RpcHost` 的转发条件也是死的：`name.StartsWith("update.")`。

## 二、这 13 个方法背后是什么

`updater.py` 1280 行，实际干的事：

| 能力 | 行数量级 | 风险 |
|---|---|---|
| Gitee Release 查询、附件挑选、token 处理 | ~200 | 低，纯 HTTP |
| 分卷下载 + 大小校验 + 断点 | ~150 | 中 |
| 安全解压（zip slip 防护） | ~50 | 中 |
| 环境包版本协商、按需下载安装 | ~350 | 高，装错环境整包起不来 |
| 生成 apply 脚本、替换正在运行的文件、重启 | ~200 | **极高**，失败即锁死 |
| 清理缓存、打开页面 | ~50 | 低 |

`MacUpdateDomain.cs`（583 行）已经用 C# 实现了同一套接口，但它走 GitHub、
且"环境随包内置"，所以避开了最麻烦的环境包与分卷逻辑。Windows 这套不能照抄。

## 三、为什么本轮不做

1. **升级链路没有第二次机会**。用户在 1.9.14 上点"立即更新"，如果新更新器把
   `D:\Apps\DailyCheckin` 替换到一半失败，旧版已删、新版没装上，用户只能重装。
   这类事故不是"发个补丁"能救的。
2. **本轮已经改了配置结构**（`_schema_version`、`ConfigSchema`、迁移链）。
   如果再叠加一个全新的更新器，出问题无法判断是哪边引起的。
3. **测试覆盖不了**。真正要验的是"从 1.9.14 升到 1.9.15"的完整链路，
   只能在真实安装版上跑一次；跑完本机就变成新版，回不去。
4. 收益是"安装包减 60MB、单技术栈"，**不影响二开体验** ——
   插件、契约、配置分片这些二开真正需要的东西，P0–P5 已经给完了。

## 四、分步计划（每步可回退）

### 第 1 步：只读接口搬过来（低风险）

C# 实现 `update.info` / `update.save` / `update.skip` / `update.clearCache` /
`update.openRelease` / `update.openTokenPage` / `update.envInfo`。

这 7 个方法不碰文件系统（除清缓存），出问题最多是"读不到版本号"，界面会显示"检查失败"，
用户可以继续用旧版。**做完就能让桥接只服务 6 个方法。**

验收：界面「设置与更新」页能正常显示当前版本、仓库、环境状态；`update.check` 仍走 Python。

### 第 2 步：检查与下载（中风险）

C# 实现 `update.check` / `update.download`。下载到 `%TEMP%\dx_stage_*`，
只写临时目录，不碰安装目录。

验收：能从 Gitee 拉到分卷、字节数对得上、解压后目录结构正确（`DxWorkbench.exe` 在位）。
失败时用户看到的只是"下载失败"，安装目录完好。

### 第 3 步：安装（高风险，单独一轮）

C# 实现 `update.install`：生成 apply 脚本 → 退出 → 替换 → 重启。

必须做到的几件事：
- 先把新目录整体 `robocopy` 到 `*.new`，成功后再改名，绝不在原地覆盖；
- 保留旧目录为 `*.old`，重启失败时脚本回滚；
- 脚本自身写日志到 `%TEMP%\dx_apply.log`，用户能发给我们看；
- 超时兜底：脚本 90 秒没完成就回滚并重启旧版。

验收：在**虚拟机**里从 1.9.14 升到 1.9.15，再故意把新包改坏，确认能回滚。

### 第 4 步：环境包（高风险）

`update.envCheck` / `envDownload` / `envInstall`。做完这步，`LegacyBridge` 可以整段删除，
`DailyCheckin.spec`、`*.py`（9.2k 行）、PyInstaller 打包步骤一起下线。

## 五、如果只想先减依赖、不冒险

把 `LegacyBridge` 的启动条件从"任何 update.*"收窄成"只在 download/install/env* 时才起 Python"。
这样日常启动不碰 Python，只有用户真的点"下载/安装"才起 —— 现在其实已经是懒启动，
所以收益主要是日志更干净。

## 六、本轮的实际动作

- 保留 Python 内核与桥接，**不改升级链路**；
- 把评估写进本文档，下一步按上面的顺序推进；
- `--mode plugins` / `--mode caps` / `--mode schema` 三个自检口留着，
  以后每迁一步都能快速验证容器与契约没坏。

## 七、P6 实施记录（v1.9.15）

### 落地结构

```
src/DxCore/Update/
├── UpdateApi.cs       Gitee HTTP 薄封装 + 版本比较 + 错误词汇表（network/auth/format/io/disabled）
├── PackageService.cs  查发行版 / 分卷下载 / 安全解压 / stage 校验 / 环境包协商
├── ApplyService.cs    替换脚本（原样搬 updater.py）+ 脱离启动 + 安装目录判定
└── UpdateModule.cs    13 个方法契约化、任务编排、退出时机
```

分层的目的：**出错最坏结果可预测**。前两层只写缓存目录，出错只是「下载失败」，
旧版照常能用；只有用户点「立即安装」才走到第三层。

### 与 Python 版的行为对齐

- 错误文案逐字保留（用户在新旧版之间切换时看到同一句话）；
- 跳过已下载、分卷挑选规则、`code_only` / `env_download` 字段、stage 嵌套目录判断都一致；
- 替换脚本 **一字未改**，只换了「谁生成、谁拉起」；
- `is_frozen` 换成「安装目录判定」：`bin\Debug` / `bin\Release` 下视为源码运行，禁止替换。

### 两处必须知道的差异

1. **`LocalEnvVersion()` 读安装目录，不读程序集目录。**
   内核可能从 `backend\` 启动，且 `DXB_INSTALL_DIR` 用于隔离测试 ——
   写成 `AppContext.BaseDirectory` 会导致「明明装了 v1 却判成本机没有环境」，
   然后白下 251MB 环境包。
2. **拉起 PowerShell 时三个标准流必须接管后丢弃。**
   不接管：子进程继承 JSONL 协议管道，robocopy 输出直接污染协议流；
   只接管不读：管道缓冲写满会让 robocopy 卡死。

### 验证记录

| 项 | 结果 |
|---|---|
| `dotnet build` | 0 警告 0 错误 |
| `--mode caps` | rpc 98 个、契约化 32 个（update 13 个全 typed） |
| `tools/update_smoke.py` | 24/24（info/save/skip/envInfo/envCheck/clearCache/install 拒绝路径） |
| `tools/core_smoke.py` | 168/168，无回归 |
| 真实 check | 有令牌时正常返回「已是最新 v1.9.15」 |
| 真实 download | 1.9.14 代码包 85MB / 44s，解压 352 文件、校验通过、mode=code 复用本机环境 |
| 端到端 install | 假安装目录从 1.9.14 替换到 1.9.15，`apply.log` 记 `UPDATE_OK files=970`，界面自动重启 |

`deps` 检查在测试目录里连续 6 次 rc=5（杀毒扫描新写入的 exe），脚本按设计重试后
不阻塞启动 —— 与 Python 版行为一致，真实安装目录下历来正常。

### 回退方式

v1.9.15–v1.9.17 期间可设 `DXB_LEGACY_UPDATE=1` 临时退回 Python 更新器。
**v1.9.18 起该开关已失效**（Python 内核已删）：出问题只能回退到上一个版本的安装包。

### 下一步（删 Python 后端的前提）

新更新器需要在真实用户机上完整跑过一轮升级（1.9.15 → 1.9.16）再删。删除时：

1. `Domains.cs` 去掉 `LegacyBridge.Shutdown()`，删 `LegacyBridge.cs`；
2. `tools/build.py` 去掉 `--backend` 段，`DailyCheckin.spec` 与 9.2k 行 `.py` 一起下线；
3. `stage()` 校验已改为只认 `DxWorkbench.exe` + `DxCore.exe`，不用再改；
4. 替换脚本里 `DailyCheckin.exe` 的 `Wait-Release` 与 deps 检查自带 `Test-Path` 兜底，删了也不会报错。

## 八、删除记录（v1.9.18）

真实升级 1.9.15 → 1.9.16 → 1.9.17 连跑三轮无误后动手删：

| 删除对象 | 说明 |
|---|---|
| `src/DxCore/LegacyBridge.cs` | 桥接进程管理，`Domains` 里 3 处 `Shutdown()` 一并去掉 |
| `DailyCheckin.exe` 与 9.2k 行 `.py` | `main.py` / `serve.py` / `rpc_*.py` / `updater.py` / `engine.py` … 根目录只剩 `version.py` |
| `DailyCheckin.spec` + PyInstaller 步骤 | `tools/build.py` 从 4 步变 3 步，`--backend` / `--force-backend` 一并删除 |
| `release/安装.bat`、`release/卸载.bat` | 便携安装入口，依赖 `--mode install/uninstall` |
| 环境层里的 Python 运行时 | `_internal` 只剩 node 驱动与验证码模型，环境包 v1 → v2（81MB 单卷） |

环境层的 node 改从 NuGet 的 `Microsoft.Playwright` 包取（`tools/build.py::find_playwright_node`），
与 `Microsoft.Playwright` 版本天然对齐，不会再出现驱动与 node 版本错配。
