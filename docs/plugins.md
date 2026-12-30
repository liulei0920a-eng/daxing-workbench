# 工作台插件开发

[English](plugins.en.md) · [中文](plugins.md)

## 中英文双语交付要求 / Bilingual plugin requirements

每个新增或更新的插件必须同时提供简体中文（zh-CN）和英文（en）两个版本，功能、版本号和权限保持一致。交付前逐项核对以下内容。

- **界面与市场**。插件名称、介绍、按钮、表单、占位符、空状态、确认框、错误提示和权限说明均需覆盖两种语言。保留用户输入、文件路径、品牌名、ID、字段键、RPC 名和计算公式。
- **使用文档**。同时提供 README.md 与 README.en.md 并互链，或在同一份文档中提供完整的中文和英文两节。两版都写清安装、权限与数据去向、样例输入输出、失败处理和卸载。市场仅接收 JSON 的目录中不要混入文档，改在 PR 中提供双语说明或链接。
- **声明式 JSON**。当前清单的名称和标签是单个字符串，使用简短双语文案，如「毛利 / Margin」。不要添加未声明的 i18n 字段、改动 ID 或重复上架。严格遵守长度限制，用校验器检查。原生 UI 插件使用成对资源，在页面打开时读取 CurrentUICulture，必要时提供自己的语言切换控件。独立 worker 和后端不能假设与宿主共享语言状态。
- **验收**。切换中文和英文，分别测试正常、空输入、错误和窄窗口，核对文字截断、数据保留和结果一致性。PR 写明两种语言的实测结果和未测项。

Every new or updated plugin must ship in **Simplified Chinese (zh-CN) and English (en)** with the same features, version and permissions.

- Translate the listing, controls, fields, placeholders, empty states, confirmations, errors and permission explanations. Preserve user data, paths, brands, IDs, keys, RPC names and formulas.
- Link README.md and README.en.md or include two complete sections. Cover installation, permissions, data flows, examples, troubleshooting and removal. For JSON-only submissions, include both guides or links in the PR.
- A declarative manifest has single-string labels. Use compact bilingual copy such as “毛利 / Margin”. Respect length limits, validate the file and keep one ID. Do not add unsupported i18n properties. Native UI plugins should use paired resources and read CurrentUICulture on page creation. Provide an explicit switch as needed. Worker processes do not inherit live host language changes.
- Test both languages with valid, empty and invalid input and a narrow window. Verify layout, retained input and matching results. Report what you tested and any gaps in the PR.

## 用开发 Skill 开始

在「工作区」或「插件市场」右上方选择「下载开发 Skill」。可离线导出 ZIP 或单文件 [SKILL.md](../skills/daxing-plugin-dev/SKILL.md)。ZIP 包含 `SKILL.md`、离线校验脚本 `validate_plugin.py`、本机安装脚本 `install_plugin.py`、自动更新脚本 `update_skill.py`、版本与文件哈希清单 `skill-version.json`、`lib/DxRuntime.dll`、`lib/DxWorkbench.UiContracts.dll`、标题/毛利/库存三个模板、`native-template/` 原生插件最小工程、`ui-template/` 原生 UI 插件模板与 `worker-template/` 独立 worker 插件模板；单文件只含同一份 SKILL.md。无需配置源码目录、数据库或发布令牌；同目录的 `DxRuntime.dll` 和 `DxWorkbench.UiContracts.dll` 也会随程序安装，方便本地编译原生插件。

- Skill 自带自动更新入口：每次 agent 加载使用该 Skill，或用户发送「更新 Skill」指令时，先运行 `python update_skill.py`。脚本调用本机 `DxWorkbench --export-plugin-dev-skill <临时.zip>` 无头导出与当前工作台同版本的最新 Skill 包，按 `skill-version.json` 校验版本、文件清单和 SHA256 后覆盖更新当前目录，保留用户自己放进去的文件；已是最新会直接返回，文件缺失或被改动会自动修复。也可以用 `python update_skill.py --zip <daxing-plugin-dev.zip>` 离线更新（默认拒绝降级，必要时加 `--allow-downgrade`）。自动导出需要工作台 v2.4.1 或更高；单文件 `SKILL.md` 不含更新脚本。

- 有本机命令行权限的助手可在校验后直接安装：`python install_plugin.py <文件>.dxplugin.json`；原生插件先展示权限，再经用户确认执行 `python install_plugin.py --native <包>.dxn --confirm`。脚本通过 `DxCore --mode call` 调用 `plugin.inspectLocal` / `plugin.importLocal` 或 `plugin.inspectLocalNative` / `plugin.importLocalNative`，与界面导入走同一套校验和信任清单；命令行导入不会热加载，需重启工作台查看。

- [WorkBuddy](https://www.codebuddy.cn/docs/workbuddy/From-Beginner-to-Expert-Guide/Function-Description/Skills-Market) 和豆包工作在支持「上传技能」的客户端选择 ZIP。若要求选择目录，解压到 `daxing-plugin-dev` 文件夹后选择该文件夹。
- [Codex](https://developers.openai.com/codex/skills/) 将 ZIP 解压到项目的 `.agents/skills/daxing-plugin-dev/`，确保该目录直接包含 `SKILL.md`。可在对话中用 `$daxing-plugin-dev` 调用。
- 普通豆包对话或其他助手可直接附上 SKILL.md 或粘贴正文；如需本地校验和试算，一并提供 `validate_plugin.py` 和模板。仅支持对话的助手能生成清单与操作步骤，可在工作台校验和试跑。

示例请求：「用大星工作台插件开发 Skill，做一个检查 28 字商品短标题的插件。先检查已有插件，再生成 JSON，给出正常、超长和重复词样例，运行可用的校验，先不提交 PR。」

## 自用插件，离线安装

需要带「导入插件」的新版工作台。原版 2.0.1 只支持市场签名目录。

1. 将 Skill ZIP 或 Markdown 交给开发助手，要求返回一个 UTF-8 的 .dxplugin.json 文件。不要附带客户资料或凭据。
2. 在「工作区」或「插件市场」点「导入插件」。工作区没有「开发者中心」按钮时，点右上角「＋ 添加工具」进入插件市场，再从右上方打开「开发者中心」粘贴 JSON，或载入标题、毛利、库存模板。
3. 优先用 Skill 包里的 `python validate_plugin.py <文件>.dxplugin.json` 做离线校验，API 2 可直接看默认或指定输入的计算结果；再在工作台校验并试跑，核对权限、来源、规则变化及计算结果。毛利示例应显示 25 元和 25%，库存示例应建议补货 4 件。售价为零会提示出错步骤。遇到错误可复制校验提示，检查后交给助手修改。
4. 点击「安装或更新」并确认。主程序保留独立副本，原下载文件可移走。通过市场「个人插件」筛选后可编辑、导出、升级、回退到上一版、停用或卸载。升级时保留 ID 并提高三段版本号。卸载表单时可选保留或清除记录。
5. 自用无需账户、市场审核、Git、Python、SDK 或数据库。只有用户选择「准备上架」才生成投稿文件，需自己检查默认值和说明，再按社区流程提交。此操作不联网、不提交 PR、不复制记录或输入预设。

API 1 支持四种固定动作，最大 8192 字节。API 2 可组合 1–24 个必填字段和 1–64 个有序步骤，最大 32768 字节；percent 字段限制 0–100，所有字段必填，text 字段只作备注，不能输出字符串或批量多行。数值计算用 decimal，带 label 的步骤按两位小数四舍五入输出。API 3（最大 65536 字节，1–32 字段、1–96 步骤、最多 8 张查表）新增 `date`、`rows` 批量多行、可选字段 `required`、`text` 模板、`dateadd/datediff`、`lookup`、`showWhen` 条件隐藏输出和 `ne/gt/gte/lte` 比较，API 2 的清单仍按原规则校验和运行。控件、语法和限制见开发 Skill。Skill ZIP 自带的 `validate_plugin.py` 可离线校验结构和试算 API 2/3；有源码仓库时也可运行 `python3 market/registry.py validate --file market/templates/profit.json` 检查格式。

### UI 设计规范

声明式插件和原生插件 `pages` 没有自定义颜色、字体、布局或自定义控件权限，统一由宿主 `Tokens.axaml` 的浅色/深色主题渲染，插件只配置字段、选项、文案和页面类型。开发 Skill 的「UI 设计规范」规定了工具名称、字段顺序、标签与单位、下拉选项、输出数量、批量明细列数和原生插件表格/步骤的推荐写法；`validate_plugin.py` 会给出提示，新插件交付前用 `python validate_plugin.py <文件> --strict-ui` 检查（默认不加 `--strict-ui` 只提示，不阻止旧插件）。原生插件（含声明 `uiAssembly` 的 UI 插件）的 `plugin.json` 也可用同一脚本加 `--strict-ui` 检查，完整包结构仍由工作台 `plugin.inspectLocalNative` 校验。

需要自定义 Avalonia 页面时使用**原生 UI 插件**（`plugin.json` 增加可选 `uiAssembly` 与 `ui` 权限，前端进程内完全信任运行），详见开发 Skill 的「原生 UI 插件」章节与 `plugins-samples/hello-ui`。

### 本地原生插件（受控）

声明式 API 无法覆盖联网、业务库读写或复杂流程自动化时，可使用本地原生插件（.NET 10 DLL）。在「工作区」或「插件市场」点击「导入原生插件」，选择根目录放 `plugin.json` 与 `*.dll` 的 `.zip`/`.dxn` 包（最多 16 个 DLL、压缩包 ≤32 MB、解压 ≤48 MB、单文件 ≤24 MB、清单 ≤16 KB）。工作台先展示插件名、版本、程序集、文件数、权限和风险说明，用户明确确认后安装到数据目录 `plugins/<name>/`，并把全部文件的 SHA256 写入 `plugins/trusted.json`；需要重启工作台后生效。`plugin.json` 严格只允许 `name`、`version`、`assembly`、`uiAssembly`、`execution`、`description`、`permissions`、`pages`、`enabled`，`permissions` 非空且最多 9 项，只能为 `network`、`business`（旧键，含读写）、`business.read`、`business.write`、`automation`、`ui`、`ai`、`browser`、`image`（声明 `uiAssembly` 必须同时声明 `ui`，反之必须提供 `uiAssembly`；`execution` 只能为 `inproc`（默认）或 `worker`，worker 不能声明 `uiAssembly`）。插件包禁止携带 `DxRuntime.dll`、`DxWorkbench*.dll`、`DxCore*.dll`、`Avalonia*.dll`、`SkiaSharp*.dll` 等宿主共享程序集。编译可用 Skill ZIP 的 `lib/DxRuntime.dll`、`lib/DxWorkbench.UiContracts.dll` 与 `native-template/` / `ui-template/` / `worker-template/` 工程，或安装目录同级的契约程序集；契约 DLL 不能打进插件包。开发样例见 `plugins-samples/hello-dx`、`plugins-samples/hello-ui`、`plugins-samples/hello-worker` 与 `src/DxCore/Plugins/NativePluginStore.cs`。

原生插件实现 `IDxPlugin` 并通过 `ctx.Map` 注册带前缀的 RPC，可用 `HttpClient` 联网、用 `ITaskRunner` 跑长任务、用 `ctx.Services.TryGet<IBusinessCapability>()` 调用业务模块有限的商品/SKU 查询与保存接口、用 `ctx.Services.TryGet<IScheduleCapability>()` 增删改查和立即执行定时任务（`List/Get/Methods/Create/Update/Delete/Run`，需 `automation` 权限，与「定时任务」页共用 `schedules.json`；每次调用写插件审计）；`ctx.DataDir` 是插件专属数据目录，`ctx.HasPermission` 可检查已声明权限。**进程内原生插件不是沙箱**：它拥有宿主进程权限，必须安装可信来源；权限声明用于安装确认与运行时能力门控（`PluginLoader` 按权限注入服务：`business.read` 只能 Lookup/List、`business.write` 才能 Save，缺权限抛 `permission_denied` 并写 `plugin-audit.jsonl`；`ai`/`browser`/`image`/`automation` 分别门控对应服务）。导入 `plugin.import`、升级 `plugin.upgrade`（列出新增权限、摘要标注 `新增权限（升级需重新确认）`，需重新确认）、能力调用拒绝/HTTP 请求等写入数据目录 `plugin-audit.jsonl`。`DXB_SAFE_MODE=1` 时不加载原生插件并拒绝导入。每次启动加载前逐个校验信任清单中的文件名和哈希，未知目录、文件缺失、额外文件或被篡改的文件都会拒绝加载并显示原因；可通过重新导入更新信任哈希。开发验证仍使用隔离数据目录和 `DXB_DEV_PLUGINS=1` 的 `dev.py plugin-check`，正式数据目录只加载受信任插件。

**原生 UI 插件（P0–P1，完全信任白名单）**：`plugin.json` 声明 `uiAssembly` 与 `ui` 权限后，该 DLL 实现 `DxWorkbench.UiContracts.IPluginUi`，通过 `IPluginUiContext` 使用 `Navigation.RegisterPage`（宿主登记页面 key `pluginui.<插件名>.<key>` 供程序跳转，页面内部子导航完全由插件控制；顶部菜单固定只保留工作区、定时任务、插件市场、设置与更新，不显示插件功能页）、`Dialogs`（标准对话框、自定义模态 `Window` 与卸载/关闭时 `CloseAll`）、`Rpc`（仅允许本插件前缀 RPC）、`Theme`（可读取宿主令牌/图标，但不强制遵守）、`DataDir`、`Log`。前端 `PluginUiLoader` 会再次校验 `trusted.json` 中 `uiAssembly` 的哈希，并为每个 UI 插件创建独立 `AssemblyLoadContext`（共享宿主 Avalonia/契约程序集）；`plugin.uiList` 只返回已通过内核信任与加载校验的 UI 插件。导入摘要会标明「界面程序集：xxx（前端进程内加载，完全信任）」与「自定义界面（完全信任）」；该 DLL 在前端进程内可访问本机文件、网络与工作台数据，没有独立进程隔离，只允许用户明确确认的可信插件。

**独立 worker 进程插件（P3）**：`plugin.json` 声明 `"execution":"worker"` 后，宿主启动 `DxCore --mode plugin-worker --plugin <name>` 子进程，在独立 ALC 里加载实现 `IDxWorkerPlugin` 的入口 DLL。插件拿不到 `DxServices`/`ModuleHost.Services`，RPC 由宿主代理到主进程；业务库、HTTP 与定时任务必须通过 `IPluginWorkerContext.Host.CallAsync`（支持 `business.lookup/list/save`、`http.request`、`schedule.list/get/methods/create/update/delete/run`（需 `automation`）），主进程逐项按已确认权限校验并写审计。`StartJob` 返回哨兵对象：主进程先预留任务标识和队列容量（不占工作线程、不提前调度），收到原调用的合法句柄后才绑定、放行 `job-go` 并转换为 `JobStartedResponse`；返回句柄前任务体不得启动，超时（60 秒）、调用失败或子进程退出会撤销预留并向 worker 发送 `job-revoke`，任务体零写入且不会生成第二个编号；只有不支持握手的旧 worker 才进入兼容路径。worker 每次写文件或调用 `Host.CallAsync` 写业务库前必须调用 `job.Check()`，主进程收到 `job-done cancelled` 确认后才报告 `job.cancelled`，5 秒未确认会终止 worker 并把任务标为「取消未确认」失败；已开始后 worker 崩溃提示先核对副作用、禁止自动重试写操作；排队取消不会执行任务体。worker 2 秒心跳、15 秒超时，崩溃或心跳丢失只让该插件进行中调用返回 `plugin_crashed`、后续调用返回 `plugin_unavailable`，不影响主进程；worker 仍可在 `plugin.json` 声明 `pages`，由宿主统一页面渲染并调用代理后的 RPC。开发样例见 `plugins-samples/hello-worker`，模板见 Skill ZIP 的 `worker-template/`。

### 记录与业务数据

- 「计算」只显示结果。「计算并保存」把输入和结果存入本机，单个工具最多 200 条，含预设总计不超过 1 MiB。可筛选、导出 CSV、清空。输入预设按版本摘要分开，保留最近保存的两个版本，需主动载入。预设、记录和导出 CSV 可能含成本，请妥善保管。
- 可选启用「业务数据」。选择 SKU 时只填入商品名和规格。读取最新生效的进货、包装和运费需另行确认，不换算币种。新增商品只写编码和名称，重复编码会被拒绝。没有授权常驻读取、修改成本或覆盖商品。离线时可手填。
- 在加密配置备份中按需勾选个人插件、计算记录和预设、布局与安装清单。布局包含卡片排序、固定项和默认打开页；恢复旧备份不含默认打开时保留本机原值。与普通业务同步分开，仍包含原配置备份范围。恢复时预览变更，不覆盖已有个人包和数据。恢复的个人包默认停用，重新启动后手动启用。市场与官方工具按清单重新安装，不恢复信任或授予权限。
- 工作台使用 local: 前缀区分本机安装标识和社区 ID。个人包存于 extensions/personal，记录存于 plugin-data。个人工具与社区同名工具可以并存，市场刷新不替换个人版本。已知被撤回的同摘要版本不可安装和运行。

## 选择路线

| 需要 | 入口 | 更新方式 |
| --- | --- | --- |
| 本地个人工具（声明式） | 导入插件 / 开发者中心 | 确认导入更高版本 |
| 公开表单、文本检查、字数、报价、图片尺寸 | [社区模板及 PR 规则](../market/README.md) | 签名目录，确认后生效 |
| 可信业务模块、系统权限、原生 RPC | src/Native、src/DxCore/Market | 官方 .dxn 包，重启切换 |
| 本地原生插件（联网、业务库、流程自动化） | 工作区「导入原生插件」 | 确认权限与哈希信任，重启生效 |
| 原生 UI 插件（自定义 Avalonia 页面/布局/颜色/字体） | 工作区「导入原生插件」（`uiAssembly` + `ui` 权限） | 完全信任白名单，确认后重启生效 |
| 独立 worker 原生插件（崩溃隔离、权限门控、长任务） | 工作区「导入原生插件」（`execution: "worker"`） | 独立子进程 + 宿主 broker 按权限放行，确认后重启生效 |
| 原有本地 DLL 开发调试 | plugins-samples/hello-dx、hello-ui | 仅限隔离开发模式（`DXB_DEV_PLUGINS=1`） |

工作区展示启用的工具。新装只有工作区、市场、任务和设置四个基础页面。从插件市场安装后可在工作区打开。图片批处理拥有独立页面（也可从图库工具栏进入）；每日打卡并入 AI 应用页面的「每日打卡」标签，不再作为独立插件。业务数据和提交发布分别显示在设置的对应标签。全能助手保留命令行入口。

## 工作区和固定菜单

- 在工作区或插件市场，点击已启用插件旁的「固定到菜单」。插件页左上角可「返回工作区」，左下角可固定当前工具或取消固定。窄窗口的侧栏显示图标，悬停可查看名称。
- 工作区每个已启用插件卡片在按钮区右侧有「默认打开」按钮：点击后按钮变为高亮「启动」，并记住该页面；下次启动工作台自动打开它（「业务数据」「提交发布」直接进入设置对应标签）。再次点击「启动」立即打开。默认工具被停用、卸载或当前不可用时回退工作区；`DXB_START_PAGE` 环境变量仍优先。
- 拖动工作区卡片或左侧固定项到目标位置。两处排序互相独立，保存在本机数据目录的 `ui_tools.json`（含固定项和默认打开页 `DefaultOpen`），不改变顶部菜单分组或安装权限。停用、卸载或撤回后入口隐藏，重新启用同一插件会恢复原来的位置。
- 从工作区打开图片批处理，或在产品图管理点击「图片批处理…」时，都进入独立的「图片批处理」页面（自动带入当前图库文件夹），不再弹出独立窗口。「返回图库看板」仅返回图片路径列表。

## 用户与数据

- 如果首次发现旧 config.json 或 ui_menu.json，兼容版登记已有业务入口并给出迁移提示。用户可以检查已安装列表并停用不需要的工具。此步骤不改写原配置格式。保留旧资料库、图库和业务数据。停用或卸载 AI 应用会尝试清理打卡计划任务，失败则保留 AI 应用，重新启用后请检查「每日打卡」设置。旧的独立打卡安装记录会自动清理，原打卡设置和账号保留。
- 「从备份恢复」打开配置备份页。签名市场的安装状态保存在 extensions/state.json 中，精简内核使用 minimal.json。首次接受协议 2 后使用独立的 state.v2.json 或 minimal.v2.json，旧文件保留给旧客户端。配置备份不授予第三方权限，换机请重新安装。卸载保留原业务数据。
- 受限声明式工具只处理本次输入，插件不能指定文件路径、任意 RPC 或执行脚本。报价工具只处理输入数字。正式程序不加载未信任插件目录；仅通过「导入原生插件」确认并且文件哈希匹配信任清单的原生插件会加载。开发测试开启 DXB_DEV_PLUGINS=1、DXB_SCHEDULER_TEST=1 并指定隔离的 DXB_DATA_DIR 和 DXB_CACHE_DIR。
- 目录由 market.refresh 导入，支持本地绝对路径或无凭据的 HTTPS 直链。可设 DXB_MARKET_URL 预填来源。先校验签名和序号再使用清单，签名内包含实际 JSON 工具。若签名或新目录有问题，保留已有目录。已安装工具可离线运行。见 [贡献流程](../market/README.md)。
- 插件变更先调用 plugin.plan，再把确认过的 digest 交给 plugin.apply。操作包括 install、update、disable、enable、rollback、remove。调用工具用 plugin.invoke，核对当前摘要和启用状态。权限变化要重新确认。所有长任务等待终态。恢复损坏的安装记录使用 recover。若异常退出，用环境变量 DXB_SAFE_MODE=1 启动以跳过插件，退出并取消变量后重启。
- 社区签名和原生签名彼此独立。内置公钥随宿主编译，私钥不得入库。正式市场和原生包分别使用独立公钥。新版默认读取 gh-pages/catalog-v2.json。默认地址返回 404 时尝试原版 catalog.json，仍须通过签名校验。已接受新版目录后禁止降级。原生更新拥有宿主全部权限，当前只接受已安装官方模块的同宿主版本替换，最大 8 MB，重启生效。升级宿主后重新以自带模块为准。高风险事件处理见 [安全说明](../SECURITY.md)。

## 构建与验收

```sh
python3 tools/dev.py build
python3 tools/dev.py probe
python3 tools/dev.py test
python3 tools/dev.py plugin-check
python3 tools/market_catalog_smoke.py
dotnet build src/DxCore/DxCore.csproj -p:DxMinimal=true --artifacts-path .work/minimal
```

market_catalog_smoke.py 使用 OpenSSL 临时密钥和临时精简客户端，验证双目录签名、安装、计算、升级、回退及撤回。可用 `--registry ../workbench-market` 指向可信的独立市场仓库。勿指向未经审核的投稿工作树。

标准构建携带 10 个可选业务模块，支持离线安装及旧版迁移。精简构建只加载基础能力和声明式工具，不提供原生包装载。将 DXB_BACKEND 指向精简内核绝对路径以验证。原生页面模板、部分共享能力随宿主交付，需要更改界面或共享依赖时要重发宿主。

维护者可以在匹配的主机版本下单独编译替换包。以下示例假设已设置试用签名密钥文件的路径和测试后端路径。避免覆盖已发布包。

```sh
python3 tools/native_package.py imagebatch 2.0.1 --key "$NATIVE_TEST_KEY_FILE"
python3 tools/market_smoke.py "$DXB_BACKEND" --catalog market/dist/catalog.json --native .work/native/imagebatch-2.0.0-2.0.1.dxn
python3 tools/native_smoke.py "$DXB_BACKEND" .work/native
```

最后一条要求目录内有 10 个各不相同、版本一致的官方测试包。API 可查 [生成契约](api.md)，依赖分组见 [迁移基线](market-migration.md)。
