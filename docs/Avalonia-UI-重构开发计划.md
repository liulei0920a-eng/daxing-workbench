# 大星网络工作台 · Avalonia UI 重构开发计划

> 版本：v1.5.2（build 2026-12-03）为基线
> 目标：**业务内核不动，界面全部换成 Avalonia**，交付一个可替换现有 tkinter 界面的新客户端。

---

## 一、现状盘点

### 1. 代码结构

| 文件 | 行数 | 性质 | 可复用性 |
|---|---|---|---|
| `ui.py` | 3097 | 全部界面：主窗口 + 6 页 + 所有点击处理 | ❌ 重写 |
| `gallery.py` | 1812 | **界面与逻辑混杂**：相册 UI（约 1100 行）+ 文件扫描/重命名/回收站/剪贴板（约 700 行） | ⚠️ 拆分后逻辑可复用 |
| `engine.py` | 691 | Playwright 打卡 + ddddocr 验证码 | ✅ 零改动 |
| `shop.py` | 769 | 商战网络商品图抓取 | ✅ 零改动 |
| `ai_app.py` | 967 | 聚合AI 客户端（纯标准库） | ✅ 零改动 |
| `toolbox.py` | 437 | 内置浏览器会话 + 兑换码/闲鱼/半方 | ✅ 零改动 |
| `toolbox_js.py` | 721 | 注入脚本 | ✅ 零改动 |
| `updater.py` | 533 | Gitee 发行版更新、分卷下载、robocopy 替换 | ✅ 零改动 |
| `store.py` | 370 | 配置读写 + Windows DPAPI 加密 + 日志 | ✅ 零改动 |
| `scheduler.py` | 153 | 计划任务 | ✅ 零改动 |
| `installer.py` | 226 | 安装/卸载/注册表 | ⚠️ 入口 exe 名变化需微调 |
| `main.py` | 322 | 命令行分发 | ⚠️ 增加 `serve` 模式 |

**结论**：约 75% 的代码（业务 + 基础能力）可以原样保留，重构集中在 `ui.py` + `gallery.py` 的 UI 部分。

### 2. 界面现状（6 页）

1. **每日打卡** — 定时/开机补跑/验证码重试设置；账号 Treeview（备注/账号/状态/密码）；添加·编辑·删除·启停；立即测试、保存、查看日志、打开数据目录。
2. **商品图下载** — 商战账号；关键词多行文本；输出目录；批量大小/间隔；两个勾选项；开始/停止/保存/打开目录/诊断。
3. **产品图管理** — 根目录下拉 + 文件夹树 + 缩略图瀑布（自动换列）+ 底部大图预览与 AI 修图：**方框/画笔/箭头标记画布**、颜色、撤销、清空、提示词、尺寸/模型、生成中进度、停止。
4. **全能助手** — 内置浏览器（Edge 内核，独立登录态）；三个子页：兑换码查询（Excel 导入/列映射/间隔/进度/导出）、闲鱼订单扫描导出 CSV、半方数卡扫描导出 Excel。
5. **AI 应用** — Key 配置/测试/余额；对话（流式、停止、token 用量）；图片生成（参考图、多张、缩略图打开）；视频生成（异步任务、首帧图）；语音/音乐；模型详情与价格；拉取平台能力；接口反馈。
6. **关于与更新** — 版本、检查更新、下载进度、安装、跳过版本、更新说明；数据与日志（导出/导入配置、清空日志、打开数据目录）。

### 3. 现有交互模型（决定新架构的关键）

- 主线程 Tk + 后台 `threading.Thread` + `queue.Queue` + `root.after` 轮询回主线程。
- 日志通过 `store.add_log_listener` 全局广播 → 底部日志面板。
- 长任务靠模块级 `stop_flag` / `threading.Event` 取消。
- 所有密钥 DPAPI 加密，只有当前 Windows 用户可解。

---

## 二、目标架构

```
┌──────────────────────────────────────────────┐
│  DxWorkbench.exe（Avalonia 12 / net10.0）      │  ← 唯一用户入口
│  MVVM：View + ViewModel + Service             │
│  · 侧边导航 6 页 · 底部状态栏 · 可折叠日志抽屉    │
│  · 图片解码/缩略图/标记画布（Skia）             │
└───────────────┬──────────────────────────────┘
                │  JSONL over stdio（stdin/stdout）
                │  请求/响应 + 事件推送
┌───────────────┴──────────────────────────────┐
│  backend\DailyCheckin.exe --mode serve        │  ← 现有 Python 内核
│  store / engine / shop / ai_app / toolbox /   │
│  updater / scheduler / gallery_core           │
│  DPAPI、Playwright、OCR 全部留在这里            │
└──────────────────────────────────────────────┘
```

### 1. 为什么用「Python 内核 + 进程间通信」

| 方案 | 评价 |
|---|---|
| **A. Python 内核 + stdio RPC（推荐）** | 业务逻辑零重写；Playwright/ddddocr/ONNX 全部沿用；风险集中在界面；可用同一份 `config.json` 与登录态，新旧版可来回切换 |
| B. 全 C# 重写 | Playwright 有 .NET 版，但 ddddocr 要移植 ONNX 模型、商战抓取 700 行 DOM 逻辑要重写、注入脚本要重调，工期 ×2.5 且回归风险高 |
| C. pythonnet 嵌入同一进程 | 省一次 IPC，但 GIL、线程模型、PyInstaller 打包、崩溃隔离都是坑，出问题难查 |

### 2. 通信协议（JSON Lines）

一行一条消息，UTF-8，stdout 只走协议，日志走 stderr + 事件。

```json
{"id":7,"method":"config.get","params":{}}
{"id":7,"result":{"config":{"enabled":true,"hour":9}},"error":null}

{"event":"log","data":{"line":"2026-12-03 19:50:01 [打卡] 开始"}}
{"event":"task.progress","data":{"task":"shop","phase":"keyword","done":2,"total":5,"text":"aippt"}}
{"event":"task.done","data":{"task":"shop","ok":true,"result":{"files":42}}}
{"event":"ai.delta","data":{"stream":"chat","text":"你好"}}
```

约定：
- 每个长任务返回 `task_id`，配 `*.cancel` 方法；
- 事件只增不改，前端按 `event` 名分发；
- 协议常量集中在一个文件，C# 侧 DTO 手写对齐（不引代码生成，减少构建依赖）。

### 3. 方法清单（按域）

> 下表是重构立项时的规划命名，与当前实现不完全一致。**实际方法清单以 `DxCore.exe --mode schema` 为准。**
> 例如 `gallery.aiEdit` 已在 .NET 内核实现（v1.9.30），实际注册名见 `gallery.*` 模块；取消走通用 `job.cancel`。

| 域 | 方法 |
|---|---|
| sys | `ping` `version` `paths` `openPath` `revealInExplorer` |
| config | `get` `save` `export` `import` `clearLog` `logTail` |
| checkin | `accounts.save` `accounts.delete` `accounts.toggle` `run` `cancel` |
| shop | `run` `cancel` `probe` `manualLogin` `save` |
| gallery | `roots.add` `roots.remove` `tree.list` `scan` `meta` `note.set` `rename` `delete` `import` `saveAs` `copyImage` `aiEdit` `aiEdit.cancel` `aiModels` |
| toolbox | `browser.open` `browser.close` `browser.status` `browser.test` `redeem.import` `redeem.start` `redeem.cancel` `redeem.export` `xianyu.scan` `xianyu.export` `bf.scan` `bf.cancel` `bf.export` |
| ai | `models` `modelDetail` `pricing` `balance` `chat.send` `chat.cancel` `image.generate` `video.generate` `audio.generate` `task.status` `capabilities` `feedback` |
| update | `check` `download` `install` `skip` `staged` `cacheSize` `clearCache` |

### 4. 关键设计决策

**图片不经 IPC。** 后端只返回路径与元数据，前端自己 `Bitmap.DecodeToWidth` 异步解码（缩略图 320px、预览限屏），避免几百 MB 二进制在管道里跑。

**缩略图必须虚拟化。** 原版靠 Canvas + 后台解码线程硬撑，几千张也卡。新方案：`ItemsRepeater` + 自定义 `VirtualizingWrapPanel`，只渲染可视区 ±1 屏。

**标记画布由前端画。** 方框/画笔/箭头在 Avalonia 里绘制（Skia），把标记点按 0~1 比例传给后端 `gallery.aiEdit`；内核用 SkiaSharp 按原图分辨率重画标记图，连同原图一起作为参考图发给 AI，并在提示词里补上百分比位置说明。撤销/清空只维护内存里的标记列表。（v1.9.30 落地）

**线程模型沿用原版。** 每域一个 worker 线程（打卡 / 商战 / 全能助手 / AI / 更新），域内串行、域间并行；浏览器类任务全局限 1 个并给用户明确提示，避免抢登录态。

**DPAPI 不下沉到 C#。** C# 只拿到「已解密是否成功」的布尔值和掩码串，明文密码仅在 Python 进程内短暂存在。

**新旧并存。** `--mode gui` 保留 tkinter 界面一整个版本，`--mode serve` 给 Avalonia 用；验收通过后再把默认入口切走。

---

## 三、里程碑与交付物

> 工期按「一个熟练工程师、每天有效编码 6 小时」估算，含自测。

### M0 · 环境与骨架（0.5–1 天）

- 安装 .NET SDK 10（LTS，支持到 2028-11）与 Avalonia 模板
- 建 `sln`：`src/DxWorkbench.App`（Avalonia）、`tests/DxWorkbench.Tests`（xUnit）
- Python 侧新增 `serve.py` + `protocol.py`，`main.py` 加 `--mode serve`
- 打通 `ping` / `version` / `config.get`

**验收**：`dotnet run` 出窗口，标题与版本号来自后端；关窗口后端进程自动退出。

### M1 · 通信基础设施（1–1.5 天）

- RPC 客户端：请求并发、超时、错误映射、后端崩溃自动重启（含 backoff）
- 事件总线：日志、进度、任务完成三类；前端统一 `TaskRunner` 组件
- 配置读写（同一份 `%APPDATA%\DailyCheckin\config.json`，字段完全兼容）
- 全局异常兜底（对应原版 `_on_ui_error`），Toast / 确认框 / 文件夹选择服务

**验收**：任务管理器杀掉后端 → 界面提示并自动重连；日志实时滚动；配置改动后旧版 tkinter 打开能正确读到。

### M2 · 主框架与设计系统（1–2 天）

- 左侧导航（6 项 + 图标）+ 内容区 + 底部状态栏（计划任务状态、版本、检查更新）
- 可折叠日志抽屉（默认收起，记忆状态，对应 `show_log`）
- 统一控件样式：卡片、主/次按钮、输入框、数字框、DataGrid、进度条
- 浅色 / 深色主题（跟随系统，可手动切）

**验收**：六页可切换；1200×900 与 1024×700 下无溢出；键盘 Tab 顺序正常。

### M3 · 页面迁移（6–9 天，按复杂度排序）

| # | 页面 | 要点 | 估时 |
|---|---|---|---|
| 1 | 每日打卡 | 定时卡片、DataGrid 账号表（双击编辑）、账号弹窗（密码掩码）、测试打卡实时结果 | 1 |
| 2 | 商品图下载 | 关键词多行编辑、目录选择、批量参数、开始/停止、逐关键词进度、规则说明折叠区 | 1 |
| 3 | 关于与更新 | 版本信息、检查更新、下载分卷进度、安装确认、跳过版本、更新说明 Markdown 渲染、导出/导入配置、清空日志 | 1 |
| 4 | 全能助手 | 子页切换、内置浏览器状态灯、Excel 导入 + 列映射、查询进度、结果 DataGrid、三种导出 | 1.5 |
| 5 | AI 应用 | 对话流式（增量渲染 + 停止 + token 用量）、图片/视频/音频生成、参考图、任务轮询、模型详情弹窗、余额 | 2 |
| 6 | 产品图管理 | **最重**：根目录管理、文件夹树、虚拟化缩略图瀑布、右键菜单（8 项）、预览缩放平移、标记画布（3 工具 + 4 色 + 撤销）、AI 修图流程 | 2.5–3.5 |

**验收**：逐页对照原版功能清单，每页单独可交付、可回退。

### M4 · 打包、安装与更新（1.5–2 天）

- 输出结构：
  ```
  DailyCheckin/            ← 安装目录（沿用原路径）
  ├─ DxWorkbench.exe       ← Avalonia 主程序
  ├─ backend\DailyCheckin.exe + _internal\
  └─ build_info.json
  ```
- `updater.py` 适配：新增产物清单校验、替换前先结束 backend 子进程
- `installer.py`：注册表 DisplayVersion / 卸载项 / 开机计划任务指向新入口
- 首次启动检测「旧版残留」并提示迁移（配置本来同路径，无需迁移）
- 体积预估：Python 侧 ~180MB + .NET 自包含 ~60MB ≈ 240MB；框架依赖版省 ~55MB 但要求装 .NET 运行时

**验收**：干净机器上安装 → 打卡任务按计划触发 → 检查更新能下载并替换 → 卸载干净。

### M5 · 回归测试与切换（1–2 天）

- 功能对照表逐项过（含真实站点：打卡登录+验证码、商战下载、闲鱼/半方扫描、AI 四类能力）
- 性能：5000 张图片目录滚动、内存峰值、连续 3 小时运行无泄漏
- 交付：默认入口切到 Avalonia；tkinter 保留 `--mode gui` 一个版本作为回退

**验收**：所有原版功能在新版可完成，日志/配置/登录态互通。

**总工期：约 12–17 个工作日（3 周左右）**，M3 的「产品图管理」是唯一可能超期项。

---

## 四、需要提前准备的环境

| 项 | 现状 | 需要做什么 |
|---|---|---|
| .NET SDK | ❌ 只有 runtime 5.0/6.0 | 装 .NET SDK 10（约 250MB） |
| Avalonia 模板 | ❌ 无 | `dotnet new install Avalonia.Templates` |
| Python 依赖 | ❌ playwright / ddddocr / openpyxl / pillow / onnxruntime / opencv 全缺 | 建 venv 安装（约 500MB，含 OCR 模型） |
| 浏览器 | ✅ 系统有 Edge | Playwright 用 `channel="msedge"`，无需下载 Chromium |
| `requirements.txt` | ❌ 仓库里没有 | 我补一份（按 `DailyCheckin.spec` 反推） |

> 注：当前系统 Python 是 3.13。`ddddocr`/`onnxruntime` 在 3.13 上的轮子需要验证；若有问题，退回 3.11/3.12 venv（只影响本地调试，不影响打包机）。

---

## 五、风险与对策

| 风险 | 影响 | 对策 |
|---|---|---|
| Python 3.13 + ddddocr/onnxruntime 轮子缺失 | 本地跑不起来，无法自测 | 先用 3.11/3.12 venv；实在不行用已安装的 exe 加一个临时调试入口 |
| 缩略图瀑布性能 | 几千张图滚动卡顿 | 第一天就做虚拟化原型，不达标不往下写 |
| 标记画布与 PIL 合成效果不一致 | AI 修图效果退化 | 用同一组样例图做像素级对比（导出 PNG 与旧版 PIL 结果比对） |
| IPC 契约漂移 | 前后端字段对不上，静默出错 | 协议常量单点定义 + 每个方法写一条黄金用例（JSON 快照测试） |
| 更新器替换两套产物 | 更新后启动失败 | 先做 `--dry-run` 校验清单，再实际替换；保留上一版本目录 |
| 打包体积翻倍 | 用户下载慢、分卷更多 | 自包含 + trimming，或框架依赖 + 安装时检测运行时 |
| 真实站点依赖登录态 | 部分功能无法自动回归 | 需要你配合登录一次；抓取类改动一律先跑 `probe` 诊断 |

---

## 六、待确认的决策点

1. **后端方案**：Python 内核 + IPC（推荐）/ 全 C# 重写 / pythonnet 嵌入
2. **界面形态**：左侧导航（推荐）/ 保留顶部六标签
3. **打包形态**：自包含免装运行时（+60MB，推荐）/ 框架依赖（体积小，要求装 .NET 10）
4. **环境准备**：由我现在安装 SDK + venv 依赖，还是你自己装好后我再开工
5. **旧界面**：保留 `--mode gui` 可回退（推荐）/ 直接删除
6. **视觉风格**：沿用现在的紧凑实用风 / 换成更现代的留白 + 卡片风（信息密度会下降）

---

## 附录 · M0 实施记录（2026-12-03）

**已完成**
- .NET SDK 10.0.404 装到 `%LOCALAPPDATA%\Microsoft\dotnet`（winget 源索引过期，只到 SDK 9，改用官方 dotnet-install 脚本；不写系统盘）
- Python 侧新增 `protocol.py`（协议常量）、`serve.py`（单线程保序 RPC + 事件推送 + 日志广播）、`main.py --mode serve`
- Avalonia 工程 `src/DxWorkbench.App`（Avalonia 11.3.23 + net10.0 + CommunityToolkit.Mvvm 8.4）
- 主窗口：左侧六项导航（矢量图标）、后端状态卡、实时日志（ListBox 虚拟化、贴底、按级别着色）、底部状态栏
- `BackendClient`：JSONL 请求/响应、事件分发、超时、stderr 兜底、优雅退出、崩溃通知
- `run-dev.cmd`、`requirements.txt`、`src/README.md`、`tools/shot.py`（窗口截图自测）

**实测结论**
- 版本/PID/计划任务/配置路径全部来自后端，日志实时流 + 历史回填
- 关闭窗口 → 后端写 `=== 后端服务退出 ===` 后正常退出，无孤儿进程
- 隔离 APPDATA 验证配置读写：顺序正确、密文保留且可解密、`*_set` 标记不落盘

**踩过的坑（已修，后续别重复）**
1. `Encoding.UTF8` 写 pipe 会带 BOM → Python `json.loads` 直接报错。必须 `new UTF8Encoding(false)`
2. 线程池并发派发会让 `config.save` 与随后的 `config.get` 乱序 → 改单线程队列保序
3. 嵌套 ScrollViewer 里 `ScrollToEnd()` 在布局前调用无效 → 换 ListBox + `ScrollIntoView`
4. 历史日志与实时事件交界处会重复一行 → 按重叠长度裁剪
5. XAML 注释里不能出现 `--`（`<!-- ---------- -->` 直接编译失败）

**与计划的偏差**
- 用 Avalonia 11.3.23 而非 12.x：DataGrid、虚拟化面板等第三方生态在 11.3 上最齐，等 12 生态稳定再升
- 目标框架 net10.0（LTS，支持到 2028-11）

---

## 附录 · M1 实施记录：六页业务全部迁移（2026-12-03）

**后端（Python 侧，业务逻辑零改动，只加壳）**
- 新增六个 RPC 域：`rpc_checkin.py` / `rpc_shop.py` / `rpc_gallery.py` / `rpc_toolbox.py` / `rpc_ai.py` / `rpc_update.py`
- `serve.py` 加任务机制：`Job`（进度 `job.progress`、`job.done`、`job.failed`、`job.cancelled`）、`job.cancel`、`job.list`
- 抽出 `imgutil.py`（原 `gallery.py` 里的无 tkinter 版本），这样 serve 模式不再依赖 tkinter
- 密文只留 Python 侧：前端只拿 `password_set` / `key_set` / `token_set` 布尔标记，空值 = 不修改

**前端（Avalonia 侧）**
- 六页 ViewModel + 页面：每日打卡、商品图下载、产品图管理、全能助手、AI 应用、关于与更新
- 公共件：`Rpc.RunJobAsync`（拿 job → 等 done，带进度/流式回调与超时取消）、`Ui`（自绘 MessageBox/Prompt/文件选择）、`Thumbs`（LRU 缩略图）、`PageViewModel`（懒加载 + 忙碌 + 统一报错）、`TableViewModel`（只读表格，三处复用）
- `MarkCanvas`：方框/箭头/画笔三种标记，坐标按 0~1 比例回传，后端按原图分辨率合成
- AI 对话流式渲染（`ai.delta` → 逐字追加 + 自动滚底）

**自测手段（都已进仓库）**
- `tools/rpc_smoke.py`：24 项后端冒烟（含真实文件增删改查、Excel 导入导出、job 失败回路）
- `tools/ui_session.py`：一条命令内启动 → 连点/拖拽/截图 → 退出的界面自测（沙箱会把子进程一起收掉，必须一次跑完）
- `tools/net_check.py`：真实网络动作（检查更新 / AI 连模型列表）的一次性验证

**踩过的坑（这轮）**
1. 沙箱每条命令结束都会杀掉子进程 → 界面验证必须“启动-操作-截图-关闭”在同一个命令里完成
2. `SetProcessDPIAware` 失效时点击坐标会被系统再放大 1.25 倍，点哪儿都偏 → 用 `shcore.SetProcessDpiAwareness(2)`
3. 自定义 `Control` 不参与命中测试（Panel 的 `Render` 是 sealed，没法照抄）→ 外面套一层 `Background="Transparent"` 的 Border 接指针，再换算坐标转发给画布
4. 页签点击被外层 ScrollViewer 的手势吃掉 → TabControl 别套在页面级 ScrollViewer 里
5. 首屏赶在后端就绪前加载会失败 → 失败不置 `Loaded`（可重试），且只写页脚不弹窗

---

## 附录 · 验证码识别修复（2026-12-03 晚）

**现象**：登录时账号密码、协议都正常，图形验证码一直刷新、从不自动填写 → 重试 8 次全废。

**根因**（两条）
1. 仓库 `.venv` 里没装 `ddddocr`，`_solve_captcha` 每次都抛 `ModuleNotFoundError`，
   被当成「没认出来」，于是循环「换一张」。打包版里有这个包，源码版没有。
2. `_normalize_captcha` 先删了 `=` 再解析，导致 `5x7=2` 被拼成 `5*72=360`；
   而且算术题答案（12）会和误读出的数字串（128）一起投票，被压掉。

**改动**
- `engine.py`
  - 新增 `OcrUnavailable`：组件缺失时立刻停止登录并给出「请 pip install ddddocr」，
    不再拿刷新验证码当重试。
  - `_solve_captcha` 改为多版本预处理（放大 / 反色 / 三档二值化）后**按题型分开计票**：
    含运算符的算式题与 4 位数字题各投各的。
  - `_normalize_captcha` 重写：先按 `=` 切掉右边（右边是要填的答案），
    支持 `a op b [op c]` 从左到右计算，`5x7=2 → 35`、`32-12=? → 20`。
- `rpc_checkin.py` + 打卡页：后端 `checkin.get` 增加 `ocr_ok`，组件缺失时页面顶部出现黄色警告条。
- `scheduler.py`：`_run_powershell` 改用临时文件收 stdout/stderr。
  原来用管道，serve 下子进程残留持有写端，读管道要等 EOF，
  实测把「保存设置」卡到 15~20 秒；改完 6.9 秒。
- `serve.py`：启动时同步做一次 OCR 自检（放后台线程会因 onnxruntime 导入独占 GIL 冻住请求）。

**踩坑**
- 后台线程 import onnxruntime 会长时间独占 GIL，把正在处理请求的线程一起冻住 →
  重活要么同步放在启动阶段，要么放到独立进程。
- 测试必须隔离配置：`rpc_smoke.py` 现在默认把 `APPDATA` 指到临时目录，
  跑完自动清理。此前它直接写真实配置，把用户账号和商品关键词覆盖空了。
