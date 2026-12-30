---
name: daxing-plugin-dev
description: 为大星网络工作台开发、验证和安装个人 JSON 插件、C# 原生插件、worker 与 Avalonia UI 插件。用户要求“帮我更新这个 Skill 到最新版并读取”或“更新大星插件开发 Skill”时，更新并重新读取本技能。Build plugins for Daxing Workbench or update and reload this Skill.
---

# 大星工作台插件开发

工作台源码（main） · [GitHub](https://github.com/liulei0920a-eng/daxing-workbench) · [Gitee](https://gitee.com/ldaxing/daxing-workbench)
[插件社区](https://github.com/liulei0920a-eng/workbench-market) · [通用 Skill ZIP](https://raw.githubusercontent.com/liulei0920a-eng/daxing-workbench/plugin-skill/daxing-plugin-dev.zip) · [Gitee 镜像](https://gitee.com/ldaxing/daxing-workbench/raw/plugin-skill/daxing-plugin-dev.zip)

## 使用前先更新 / Update and reload

用户说「帮我更新这个 Skill 到最新版」「更新大星插件开发 Skill」或 “update this Skill” 时，在当前 Agent 已安装的 `daxing-plugin-dev` 独立目录中执行一次以下命令。Windows 可用 `py -3` 代替 `python3`。

```sh
python3 update_skill.py --latest --read
```

1. 命令从 GitHub 下载，连接失败时自动尝试 Gitee。先验证发布签名、压缩包和文件哈希，再更新并输出本地 `SKILL.md`。保留个人路径及额外文件。不要把本机路径上传到仓库。
2. 从本次输出读取新版指令，输出截断时重新打开当前目录的 `SKILL.md`，按需重读脚本。只执行一次，不因重读本节再次更新。向用户报告版本、实际来源和读取结果。仅请求更新时到此结束，不安装工作台或插件。
3. 无法写入、网络或校验失败时说明原因，不宣称已更新。可用 `--latest --check` 只检查（退出码 10 表示可更新），用 `--zip <可信离线包> --read` 离线更新，或用 `python3 update_skill.py --read` 从本机工作台导出。不要为在线更新自动降级。日常开发可离线使用已装版本。
4. 只有单文件时，将这份文档放在可写的独立目录中，命名为 `SKILL.md`。从下列地址之一下载引导脚本到临时文件，用 Python hashlib.sha256 核对文件字节与文件名中的 64 位摘要一致后执行 `python3 <临时文件> --dir "<独立目录>" --latest --read`。无法执行命令时可直接打开[最新文档](https://raw.githubusercontent.com/liulei0920a-eng/daxing-workbench/plugin-skill/SKILL.md)在本轮阅读，说明未更新本地文件。不要在工作台源码目录或合并开发手册所在目录直接覆盖文件。

- https://raw.githubusercontent.com/liulei0920a-eng/daxing-workbench/plugin-skill/bootstrap/bea8e5aac878ce0b3084f401463f9b180c11404a590e3a164f120d1deb3380a0.py
- https://gitee.com/ldaxing/daxing-workbench/raw/plugin-skill/bootstrap/bea8e5aac878ce0b3084f401463f9b180c11404a590e3a164f120d1deb3380a0.py

On an explicit update request, run the command once in the installed Skill directory. Read the returned document, reopening SKILL.md if truncated. Report the version and source. If only the document is available, verify the bootstrap script against the SHA-256 in its filename before running it with `--dir`. Report failures honestly. Updating this Skill leaves the desktop app and installed plugins unchanged.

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

## 默认交付个人自用版

先确认工作台有「导入插件」按钮。原版 2.0.1 只接收签名目录。新版个人插件无需源码、Python、数据库、签名或投稿。

1. 明确输入样例和期望结果。单一固定动作选 API 1；多字段、计算、判断选 API 2；需要文本拼接、日期计算、查表、条件隐藏结果、可选字段或批量多行时选 API 3。需要读写业务库、联网或复杂流程自动化时，改用「本地原生插件（C# DLL）」路线；需要自定义界面布局/颜色/字体/控件/任意 Avalonia 页面时，改用「原生 UI 插件（uiAssembly + ui 权限）」路线（见下文，必须让用户明确确认来源和权限，尤其 UI 插件在前端进程内完全信任运行）。仅在影响结果的需求缺失时追问。优先直接交付 UTF-8 无 BOM 的 `<id>.dxplugin.json`，只能聊天时输出一个可直接复制的完整 JSON 代码块。另给正常、边界和错误样例，区分实测与预期。
2. 生成清单后先用本 Skill 附带的 `validate_plugin.py` 校验；没有 Python 时交回工作台校验。用户在「工作区 → 导入插件」选文件，或在「工作区右上角 → ＋ 添加工具 → 插件市场右上角 → 开发者中心」粘贴清单，校验、试跑、确认安装。试跑不写入正式记录。校验失败时根据提示修正后重新交付完整文件。更新时保留 ID 与作者，提高三段版本号。个人使用不提交 PR。
   - 如果当前助手能在这台电脑上执行命令、且已安装大星网络工作台，可直接用下面的 `install_plugin.py` 安装（声明式插件是纯数据，可自动安装；原生插件必须先让用户确认权限，再加 `--confirm`）。若不满足条件，交付 `.dxplugin.json` 让用户在界面导入。
3. 声明式清单仅使用示例规定的字段。禁止脚本、命令、DLL、SQL、路径、网络地址或 RPC。不要填入真实客户信息、成本或凭据。无法用声明式表达且不需要原生能力的，先指出宿主缺少的能力，不要编造可执行文件。原生插件只走单独的原生导入流程，不能塞进 `.dxplugin.json`。

## Skill 包内容与本机环境

Skill ZIP 自带完整离线工具，下载解压即可交给 agent：

- `SKILL.md`、`validate_plugin.py`：规则说明与离线校验/试算脚本。
- `install_plugin.py`：调用本机 `DxCore` 的公开 RPC 安装插件，不直接改写数据目录。
- `update_skill.py`：用 `--latest --read` 在线更新并读取，默认无参数从本机工作台导出，也支持 `--zip` 离线包；入口说明见上一节。
- `skill-version.json`：Skill ZIP 自动生成的版本与文件 SHA256 清单（版本号与工作台 `version.json` 一致），供 `update_skill.py` 判断是否最新、修复缺失文件，不手工修改。
- `lib/DxRuntime.dll`、`lib/DxWorkbench.UiContracts.dll`：编译本地原生插件 / 原生 UI 插件引用的契约程序集，**不要**复制进插件包。
- `templates/title.json`、`templates/profit.json`、`templates/stock.json`：声明式模板。
- `native-template/`：可直接编译的 C# 原生插件最小工程（`MyPlugin.csproj`、`Plugin.cs`、`plugin.json`）。
- `ui-template/`：可直接编译的原生 UI 插件模板（`MyUi.Backend.csproj`、`MyUi.Ui.csproj`、`BackendPlugin.cs`、`UiPlugin.cs`、`plugin.json`），演示自定义 Avalonia 页面与 RPC 调用。
- `worker-template/`：可直接编译的独立 worker 进程插件模板（`MyWorker.csproj`、`Worker.cs`、`plugin.json`），演示 `execution: "worker"`、`IPluginWorkerContext`、broker 调用宿主与长任务。

环境要求：

- 校验与安装脚本：Python 3.9+，只用标准库。在线更新验签使用系统 OpenSSL 或 Windows PowerShell。声明式插件不需要 .NET SDK、数据库、签名或发布令牌。
- 本地原生插件：需要 .NET 10 SDK（`dotnet --list-sdks` 能看到 `10.x`）。工作台安装目录也带同一份 `DxRuntime.dll` 与 `DxWorkbench.UiContracts.dll`（Windows 与 `DxCore.exe`/`DxWorkbench.exe` 同级；macOS 在 `.app/Contents/MacOS/backend/DxRuntime.dll` 等），优先用 ZIP 里的 `lib/DxRuntime.dll`（UI 插件另用 `lib/DxWorkbench.UiContracts.dll`）即可离线编译。UI 插件工程还需要 NuGet 包 `Avalonia`（版本 11.3.23，模板已声明），首次编译可能联网还原。

## 让 agent 直接安装到本机（本地命令行）

前提：本机已安装大星网络工作台（能自动找到 `DxCore.exe` 或 macOS app 包），且助手有本机命令执行权限。只通过下面的脚本或公开 RPC 安装，**不要直接往 `extensions/personal/`、`plugins/` 拷文件或改 `trusted.json`**。不要把账号、令牌、配置或业务数据发给助手。

在解压后的 Skill 目录运行：

```sh
python install_plugin.py --check-core
python install_plugin.py mytools.profit.dxplugin.json
python install_plugin.py --native my-native-tool.dxn --confirm
```

- 找不到工作台位置时加 `--core "D:\Apps\DailyCheckin\DxCore.exe"`，或设置环境变量 `DXB_CORE`；默认依次查 `--core`、`DXB_CORE`、Windows 注册表安装位置/默认安装目录、macOS `/Applications/大星网络工作台.app/Contents/MacOS/backend/DxCore`。
- 声明式插件走 `plugin.inspectLocal` → `plugin.importLocal`，与界面导入相同的结构校验、摘要确认和启用逻辑；同内容已安装会提示无需重复导入。更新时保留 ID 并提高版本号。
- 原生插件先走 `plugin.inspectLocalNative` 展示插件名、版本、权限和风险摘要；脚本**必须**显式加 `--confirm` 才会调用 `plugin.importLocalNative`。先把权限与风险给用户看并取得明确同意，再加 `--confirm`，不得绕过确认。
- 通过命令行安装后，正在运行的工作台不会热加载；若工作台已打开，需要重启工作台后查看新插件（原生插件始终需要重启才加载）。可先关闭工作台再运行安装脚本。
- 安装失败时脚本原样输出宿主错误原因，按提示修正后重试；不要直接修改数据文件兜底。若本机没有工作台或找不到 `DxCore`，仍可完成开发和离线校验，交付 `.dxplugin.json` / `.dxn` 由用户在界面导入。

## UI 设计规范（宿主统一渲染）

插件**默认没有自定义 UI 样式权限**：声明式 API 1/2/3 和原生插件 `pages` 不能指定颜色、字号、字体、圆角、CSS 或自定义控件，界面统一由宿主 `Tokens.axaml` 的浅色/深色主题渲染，插件只负责选字段、排顺序、写清文案。只有明确声明 `uiAssembly` 与 `ui` 权限的**原生 UI 插件**才能用 Avalonia 自定义页面布局、颜色、字体、控件与页面内部子导航；这类插件在前端进程内**完全信任**运行，必须在导入前取得用户明确确认，详见「原生 UI 插件」。声明式 API 2/3 表单和原生插件 `pages` 都遵守下面的规范。

- **工具名称**：`name` 用「对象 + 动作」的中文名词短语，建议 2–16 字（硬上限 32），不加冒号、句号、版本号或营销词，例如「商品毛利试算」。`description` 用一句话说清用途和结果，建议 12–80 字（硬上限 240），不写内部 key、路径或凭据。
- **表单字段**：建议不超过 12 个（API 3 硬上限 32）；超过时先合并同类项或拆成多个插件。顺序按填写流程：对象/商品 → 数量/金额 → 选项/日期 → 明细 → 可选备注；必填在前，相关字段相邻，同名 label 不要重复。
- **字段标签**：`label` 用业务中文，建议 12 字内（硬上限 32），不加冒号/句号；带单位的输入写成「售价（元）」「平台费率（%）」。类型按语义选：短文本 `text`、金额 `money`、数量/天数 `number`、比例 `percent`（0–100）、枚举 `select`、日期 `date`、多行明细 `rows`。
- **下拉选项**：建议 2–8 项（硬上限 16），每项 12 字内、互斥、常用项放前面；不要用 `1`/`2` 当选项，除非业务必须。`required=false` 只给真正可选的备注/补充项，核心计算字段保持必填。
- **输出结果**：只给用户真正关心的结果步骤加 `label`，中间步骤不加；带 `label` 的输出建议不超过 6 个，避免结果区刷屏。结果 label 建议 16 字内，用业务名词，不加「结果：」之类废话；单位写进 `unit`（如 `" 元"`、`"%"`、`" 件"`），label 不重复单位。百分比输出先乘 100，再用 `unit: "%"`。
- **布尔与条件显示**：比较步骤不要只显示裸 `0/1`；API 2 用 label 说明「1 表示是」，API 3 用 `text` + `showWhen` 输出业务提示。`showWhen` 只隐藏输出，不跳过计算；除零等错误仍会发生，核心结果不要隐藏。
- **批量多行**：`rows` 每张表建议不超过 6 列（硬上限 12），列 label 12 字内且互不重复；每行默认示例要能直接跑通，空明细给 `required=false` 并提示「没有可计算的明细行」。
- **原生插件页面**：`pages` 优先一个问题一页，建议不超过 4 页（硬上限 10）；页面 `title` 12 字内，`order` 按 10/20/30 递增，`icon` 用宿主已有图标 key 或简洁 StreamGeometry，不用表情文字。表格建议不超过 6 列（硬上限无）、列头 8 字内，`width` 建议 120–320；表格前两列放主键与名称。表单字段键用 `name`，`placeholder` 给示例且不超过 24 字，选项 2–8 项、每项 12 字内。`steps` 建议 3–8 步，`title` 用动宾短语，状态文字由宿主显示，不依赖颜色区分。
- **文案与验收**：使用简体中文和全角标点，不写内部 key、文件路径、令牌或真实客户信息；默认值能直接跑通，并至少检查空值、0、超长文本、非法下拉项等边界提示；1080/1280 宽度不横向溢出（表格由宿主滚动），浅色/深色都由宿主令牌保证对比度。
- **自动检查**：`validate_plugin.py` 默认对上述规范给出提示（不阻止旧插件）；加 `--strict-ui` 时任何 UI 提示都会返回非 0，新插件交付前应通过。原生插件的 `plugin.json` 也可直接用 `validate_plugin.py --strict-ui` 检查页面 UI 提示，完整包结构仍以工作台 `plugin.inspectLocalNative` 为准。

## API 2 自定义表单

JSON 上限 32768 字节。比 API 1 多一个 form 对象。api 为整数 2，action 为 form.calculate，permission 为 form.input，limit 为整数 0。ID 和版本规则见下文。

- fields 含 1–24 个字段，全部必填。每项都有 key、label、type、value。type 支持 text、number、money、percent、select。value 是非空字符串，最多 120 字符，不能全是空白，也不能含控制或格式字符。数值使用十进制字符串，最长 28 字符，最多 8 位小数，不能带空格、前导 `+` 或科学计数法。percent 的 5 表示 5%，计算为 0.05；percent 的默认值和输入都必须在 0–100 之间，不会接受 120 表示 120%。只有 select 需要 choices，含 2–16 个不同的非空字符串，每项最多 32 字符，value 必须取其中之一。选项按 1 起始序号计算。text 只作备注，但用户仍必须填写。
- steps 含 1–64 个步骤。每项都有 key、op、left、right。字段和步骤的 key 全局唯一，符合 `[a-z][a-z0-9_]{0,30}`。操作数只能是前面已定义的数值字段、数值步骤或十进制常量字符串；text 字段不能参与计算，不能引用未来步骤。支持 add、sub、mul、div、min、max、lt、eq、if。lt 和 eq 输出 1 或 0。仅 if 需指定 when（前面已定义的数值键或十进制常量），非零取 left，零取 right。if 不会跳过之前的步骤，也不是隐藏结果。
- 至少一个步骤指定 label 作为结果。标签最多 32 字符，unit 最多 10 字符，写了就不能全是空白或含控制/格式字符。中间数值用 decimal，所有带 label 的步骤都会按两位小数四舍五入输出，包括 lt、eq 的 1.00/0.00 和 if 的另一分支。unit 不改变数值，显示百分比需显式乘 100。除零会在运行时报告步骤 key。
- 表单输入必须是 JSON 对象，值全部是字符串，字段数量和 key 必须与 fields 完全一致；缺字段、多字段、空值、非法下拉项都会报错。安装后可由用户保存、查询和导出 CSV。宿主可按用户本次选择填入商品名称 product、SKU 名称 sku、进货 cost、运费 shipping、包装费 packing。名称必须是 text 字段且 key 为 product 或 sku，成本项必须是 money/number 字段且 key 为 cost、shipping 或 packing；按需使用这些键，保留手填选项。保存输入预设需用户确认，导出清单时不附带预设。插件无权直接操作业务库。

毛利示例默认得到平台费 5 元、利润 25 元、利润率 25%。售价为 0 时应报错。

```json
{"id":"mytools.profit","name":"商品毛利试算 / Profit","version":"1.0.0","author":"我的工作台","category":"商品","description":"从售价扣除进货、包装、运费和平台费用，试算每件利润与利润率。 Estimate unit profit and margin after costs and fees.","api":2,"action":"form.calculate","permission":"form.input","limit":0,"form":{"fields":[{"key":"product","label":"商品 / Product","type":"text","value":"示例 / Sample"},{"key":"price","label":"售价 ¥ / Price","type":"money","value":"100"},{"key":"cost","label":"进价 ¥ / Cost","type":"money","value":"60"},{"key":"packing","label":"包装 / Packing","type":"money","value":"2"},{"key":"shipping","label":"运费 / Freight","type":"money","value":"8"},{"key":"rate","label":"费率 / Fee (%)","type":"percent","value":"5"}],"steps":[{"key":"base","op":"add","left":"cost","right":"packing"},{"key":"total","op":"add","left":"base","right":"shipping"},{"key":"fee","op":"mul","left":"price","right":"rate","label":"平台费 / Fee","unit":" 元"},{"key":"net","op":"sub","left":"price","right":"total"},{"key":"profit","op":"sub","left":"net","right":"fee","label":"预估利润 / Profit","unit":" 元"},{"key":"ratio","op":"div","left":"profit","right":"price"},{"key":"margin","op":"mul","left":"ratio","right":"100","label":"利润率 / Margin","unit":"%"}]}}
```

库存示例默认补货 4 件。切换双倍策略后补货 16 件。

```json
{"id":"mytools.stock","name":"库存 / Stock alert","version":"1.0.0","author":"我的工作台","category":"商品","description":"库存低于安全线时，按所选策略给出补货数量。 Calculate how much stock to reorder when inventory runs low.","api":2,"action":"form.calculate","permission":"form.input","limit":0,"form":{"fields":[{"key":"stock","label":"库存 / Stock","type":"number","value":"8"},{"key":"min","label":"安全库存 / Min","type":"number","value":"12"},{"key":"policy","label":"策略 / Policy","type":"select","value":"安全线 / Min","choices":["安全线 / Min","双倍 / Double"]}],"steps":[{"key":"low","op":"lt","left":"stock","right":"min","label":"低库存 / Low (1=是)"},{"key":"target","op":"mul","left":"policy","right":"min"},{"key":"gap","op":"sub","left":"target","right":"stock"},{"key":"order","op":"if","left":"gap","right":"0","label":"建议补货 / Reorder","unit":" 件","when":"low"}]}}
```

## API 3 扩展声明式表单

API 3 兼容 API 2 的全部字段、运算符和输出规则，并新增文本拼接、日期计算、查表、条件隐藏结果、可选字段和批量多行。适合「客户名 + 明细行 + 地区费率 + 发货日期」这类固定规则。JSON 上限 65536 字节；`api` 为整数 3，`action` 仍为 `form.calculate`，`permission` 仍为 `form.input`，`limit` 为 0。`form` 可多一个 `tables` 数组。

### 字段与输入

- `fields` 含 1–32 个字段，`steps` 含 1–96 个步骤（API 2 仍分别为 24 和 64）。key 仍要求 `[a-z][a-z0-9_]{0,30}`，不要用大写字母或点号，建议 `ship_date`、`profit_amount` 这类小写下划线命名。
- 字段 `type` 新增 `date` 和 `rows`；其余为 `text`、`number`、`money`、`percent`、`select`。每个字段新增可选 `required`（布尔，默认 `true`）；`required=false` 时可省略该输入或传空字符串。`select` 即使可选，`choices` 仍必须有 2–16 个不同选项。
- `date` 使用 `yyyy-MM-dd` 严格格式，校验真实日期，不要写 `2026-2-3` 或带时间。
- `rows` 是批量多行字段：每个表单最多 1 个，必须带 `columns`（1–12 列，每列有 `key`、`label`、`type`、`value`，可选 `choices`、`required`）。列类型只能是 `text`、`number`、`money`、`percent`、`select`、`date`，不能再嵌套 `rows`。`value` 默认内容最多 4000 字符；每个非空行是一行明细，逗号分隔（若该行含 Tab 且不含逗号则用 Tab 分隔），支持双引号包裹含逗号和 `""` 转义。最多 100 行，每行最多 500 字符，每个单元格最多 120 字符。必填 `rows` 默认至少 1 行；`required=false` 时允许空值，结果返回 `没有可计算的明细行`。每列都必填时单元格不能为空；`required=false` 的列单元格留空时，数值/百分比列按 0，文本/下拉列按空字符串，日期列为空值。
- 普通字段和 `rows` 的列 key 与所有步骤 key 全局唯一。输入必须是 JSON 对象，值全部是字符串；API 3 允许省略可选字段，但出现未知字段仍报错。输入值仍限制最多 120 字符。
- 可选日期为空时参与日期运算或 `text` 模板引用会报错；可选 `select` 为空时文本为空、数值序号为 0。可选 `text` 为空时文本为空。

### 步骤与表

- 新增数值运算符：`ne`（不等于）、`gt`（大于）、`gte`（大于等于）、`lte`（小于等于），输出 1 或 0，显示为两位小数（1.00/0.00）。
- `text` 步骤：写 `{"key":"summary","op":"text","template":"{customer} 发货 {ship_date}","label":"汇总"}`，只能填 `template`、可选 `label`、`unit`、`showWhen`，不能带 `left/right/when/table`。模板最多 240 字符，占位符只能写 `{key}`，花括号必须配对；只能引用前面已定义的文本/日期/数值字段或步骤（数值按十进制原样，日期为 `yyyy-MM-dd`，下拉字段取选中文本）。
- `dateadd` 步骤：`left` 必须是前置日期字段或日期步骤，`right` 是整数天数（前置数值键或十进制常量，范围 -36500 至 36500），输出 `yyyy-MM-dd` 日期。`datediff` 步骤：`left` 和 `right` 都必须是前置日期，输出 `left - right` 的天数（两位小数）。日期运算不能填 `when` 或 `table`。
- `lookup` 步骤：必须填 `table` 指向 `form.tables` 中的表，`left` 是前置文本/日期/数值键（按对应文本查键），`right` 可选作未命中时的 fallback。表值全部是十进制数字时，结果按数值处理并输出两位小数；否则按文本输出。可选表最多 8 张，每张 1–50 组键值，键最多 64 字符、值最多 120 字符。表、字段和步骤共享同一 key 命名空间。
- `showWhen` 可选写在前置步骤上，值只能是前置数值键或十进制常量；非零才把该步骤结果放到输出里，零则隐藏该步骤输出，但**该步骤仍会计算并写入后续可引用的值**，不是条件跳过。隐藏不了计算错误，例如除数为零仍会报错。
- 输出顺序同步骤顺序，所有带 `label` 且可见的步骤按 `标签  结果单位` 输出，数值四舍五入两位小数；`text` 和 `lookup` 文本不强制转数值。`rows` 每行输出 `第 N 行：结果 · 结果`；没有可显示步骤时为 `无显示结果`。单条结果行最多 500 字符，超出截断加 `…`。
- 模板与文本示例（非社区投稿 JSON，不要放到公开 community 目录）。把 `api` 设为 3 后可被离线校验器试算：

```text
{
  "id": "mytools.order-summary",
  "name": "订单汇总试算",
  "version": "1.0.0",
  "author": "我的工作台",
  "category": "商品",
  "description": "按地区费率和发货日期，批量计算订单明细利润并生成汇总文本。",
  "api": 3,
  "action": "form.calculate",
  "permission": "form.input",
  "limit": 0,
  "form": {
    "fields": [
      {"key": "customer", "label": "客户", "type": "text", "value": "示例客户"},
      {"key": "start", "label": "下单日期", "type": "date", "value": "2026-12-01"},
      {"key": "days", "label": "发货天数", "type": "number", "value": "10"},
      {"key": "region", "label": "地区", "type": "select", "value": "华东", "choices": ["华东", "华北"]},
      {"key": "note", "label": "备注", "type": "text", "value": "", "required": false},
      {"key": "items", "label": "明细", "type": "rows", "value": "商品A,100,60\n商品B,80,50", "columns": [
        {"key": "item", "label": "商品", "type": "text", "value": "商品A"},
        {"key": "price", "label": "售价", "type": "money", "value": "100"},
        {"key": "cost", "label": "成本", "type": "money", "value": "60"}
      ]}
    ],
    "tables": [{"key": "rates", "label": "地区费率", "values": {"华东": "0.05", "华北": "0.08"}}],
    "steps": [
      {"key": "ship_date", "op": "dateadd", "left": "start", "right": "days", "label": "发货日期"},
      {"key": "rate", "op": "lookup", "left": "region", "table": "rates", "label": "地区费率"},
      {"key": "fee", "op": "mul", "left": "price", "right": "rate", "label": "平台费"},
      {"key": "profit", "op": "sub", "left": "price", "right": "cost"},
      {"key": "profit_amount", "op": "sub", "left": "profit", "right": "fee", "label": "利润", "unit": " 元"},
      {"key": "high", "op": "gt", "left": "profit_amount", "right": "30"},
      {"key": "alert", "op": "text", "template": "高利润", "label": "提示", "showWhen": "high"},
      {"key": "summary", "op": "text", "template": "{customer}：{item}，发货 {ship_date}", "label": "汇总"}
    ]
  }
}
```

该示例默认结果为两行明细：第 1 行利润 35.00 元并显示「提示 高利润」，第 2 行利润 26.00 元且提示不显示。

## API 1 固定动作

| action | permission | limit 整数 | 实际效果和测试样例 |
| --- | --- | --- | --- |
| text.check | text.input | 1–500 | 最多 500 个非空标题行。检查长度、连续空格、按半角空格分词后忽略大小写的重复词。 |
| text.count | text.input | 0 | 统计非空白字符、非空行及每 400 字向上取整的阅读分钟数。输入 `春 夏` 得 2 字、1 行、1 分钟。 |
| price.quote | numbers.input | 0 | 输入进价和毛利率百分数，支持空格、逗号、中文逗号或 Tab 分隔。进价 0–1000000000，毛利率 0–99.99。输入 `60 40` 得 100.00 元，毛利率 100 应被拒绝。 |
| images.inspect | images.metadata.selected | 0 | 检查用户选择的 1–200 张本地 PNG、JPEG、WebP，每张最多 64 MiB。800×600 应报告非正方形，无法识别的图片显示“无法识别”；不修改图片。 |

标题按行去首尾空白后计算 UTF-16 长度，文本输入去首尾空白后最多 32000 个 UTF-16 单元。标题检查只按半角空格分词，不会自动做中文分词。先查重，若现有插件已经满足需求，告知可复用的 ID 和差异。

个人版可将 mylogin 换成 mytools 等自定义标识。

```json
{
  "id": "mylogin.title-20",
  "name": "短标题 / Titles",
  "version": "1.0.0",
  "author": "mylogin",
  "category": "商品",
  "description": "逐行检查商品标题是否超过 20 字符，标出重复词和连续空格。 Flags titles over 20 characters, repeated words and extra spaces.",
  "api": 1,
  "action": "text.check",
  "permission": "text.input",
  "limit": 20
}
```

- API 1 文件为普通 UTF-8 JSON，最多 8192 字节。仅保留示例中的十个键，禁止重复键、注释和额外字段。
- ID 由英文句点分隔的两段组成。每段 2–31 位，小写英文字母开头，后续仅小写英文字母、数字或短横线。公开投稿时第一段匹配 PR 作者，保留前缀 daxing. 不可使用。登录名不符合规则时联系维护者。
- api 固定为整数 1。version 为字符串 x.y.z，每段 0–99999，除 0 外不能有前导零。name、author、category、description 分别最多 32、48、12、240 个 UTF-16 单元，非空且不含控制或格式字符。

## 本地校验与常见报错

下载的 Skill ZIP 包含 `SKILL.md`、`validate_plugin.py`、`install_plugin.py`、`lib/DxRuntime.dll`、`templates/title.json`、`templates/profit.json`、`templates/stock.json` 和 `native-template/` 下的原生插件最小工程。在解压目录运行（Python 3.9+，只用标准库，无需安装依赖）：

```sh
python validate_plugin.py mytools.profit.dxplugin.json
python validate_plugin.py mytools.profit.dxplugin.json --strict-ui
python validate_plugin.py mytools.stock.dxplugin.json --input '{"stock":"8","min":"12","policy":"补至双倍安全线"}'
python validate_plugin.py native-template/plugin.json --strict-ui
```

脚本会按宿主规则校验清单结构；API 2 和 API 3 不传 `--input` 时用字段默认值试算并打印结果，传 `--input` 时按指定输入试算（API 3 可省略可选字段）；API 1 只校验清单结构，固定动作请在工作台预览。只校验清单加 `--no-run`。校验失败时退出码非 0，并给出中文原因。输出末尾会按「UI 设计规范」给出提示：默认只提示不阻止旧插件，加 `--strict-ui` 时任何 UI 提示都会退出 1。对原生插件的 `plugin.json` 运行脚本时只检查 UI 规范；完整结构与权限以工作台 `plugin.inspectLocalNative` 为准。`validate_plugin.py` 不替代工作台里的安装前确认、权限核对和 API 1 试跑。文件大小上限：API 1 为 8192 字节，API 2 为 32768 字节，API 3 为 65536 字节。

如果手头有工作台源码仓库，也可以运行 `python3 market/registry.py validate --file <插件>.json`，它只校验格式。下载的 ZIP 不含 `registry.py`。

常见错误对照：

| 提示 | 原因与处理 |
| --- | --- |
| `应在 0–100 之间（5 表示 5%）` | percent 字段默认值或输入超过 100；改成 number 字段自行按百分数计算，或限制在 0–100。 |
| `需要十进制数字` | 数值字段用了数字类型、带空格、前导 `+`、科学计数法或超过 8 位小数；改成字符串并去除空格/正号。 |
| `left/right 只能引用前面已定义的数值字段` | 引用了 text 字段、拼错 key 或引用了后面的步骤；调整顺序或字段类型。 |
| `默认值必须属于 choices` / `必须从 choices 中选择` | select 的 value 或输入值不在 choices 中；逐字匹配，区分大小写。 |
| `只有 if 可以填写 when` / `使用 if 时必须填写有效 when` | when 只能给 if 步骤且必须引用前置数值或常量。 |
| `至少为一个结果步骤填写 label` | 至少给一个步骤加 label，否则没有输出行。 |
| `步骤 X 的除数不能为零` | 运行时除数为 0；给用户提示或避免除以可能为 0 的字段。 |
| `缺少输入字段` / `字段数量不匹配` | API 2 输入必须包含全部字段且不能多字段；API 3 可省略 `required=false` 的字段，但不能出现未知字段。 |
| `template 占位符 {x} 只能引用前面已定义的字段或步骤` | `text` 模板写错 key、引用了未来步骤或 `tables`；只引用前置字段/步骤并检查花括号配对。 |
| `dateadd 需要引用前置日期字段或日期步骤` / `dateadd 的天数必须是 -36500 至 36500 的整数` | 确认 `left` 是前置 `date` 字段/步骤、`right` 是整数天数（不能带小数或超出范围）。 |
| `lookup 需要引用 tables 中已定义的 table` / `查表 X 不包含键` | 检查 `table` 名称、表的键值，或给 `right` 填 fallback；表值全是数字时 fallback 也必须是数字。 |
| `showWhen 只能引用前面已定义的数值字段、数值步骤或十进制常量` | `showWhen` 不能引用文本/日期、未来步骤或当步自身；先算标志步骤再隐藏显示。 |
| `多行字段 X 需要 1–12 个列定义` / `明细行第 N 行需要 M 列` | 检查 `rows` 的 `columns`，以及每行逗号/Tab 分隔后的单元格数；含逗号的文本单元格用双引号包起来。 |
| `必填多行字段 X 至少需要一行明细` | 给 `rows` 填至少一行默认数据，或把该字段设为 `required: false`。 |
| `存在额外字段` / `重复 JSON 字段` | 清单只能使用规定键，JSON 不能写注释、重复键或额外字段；API 2 不能写 API 3 的 `required/tables/rows/showWhen` 等键。 |
| `UI 规范提示` | 结构仍可用，但文案/字段数/选项数等不符合上面的 UI 设计规范；新插件交付前修正并跑 `--strict-ui`。 |

交付前自查：先用 `validate_plugin.py --strict-ui` 通过；确认默认结果和至少一个边界/错误样例（如 0、负数、空值、非法选项、超长文本）；更新时保留 ID 和作者并提高 version；不把真实成本、客户信息或令牌写进示例。

## 目前不能表达

声明式 API 3 已经能表达文本拼接、日期计算、查表、条件隐藏结果、可选字段和批量多行，但仍不是通用脚本或数据库插件。遇到下面的需求不要硬编近似实现后声称完成：

- 声明式 JSON 仍不能写任意表达式/脚本、循环、递归、动态字段名或多张 `rows` 表；`showWhen` 只隐藏输出，不会跳过计算。
- 声明式 JSON 不能读取本地任意文件（除 `images.inspect` 的图片）、联网、访问路径、调用内置 RPC、读写业务库或嵌入脚本/DLL。
- 所有数值仍按 decimal 计算，输出统一两位小数；没有任意字符串截取、正则、条件分支拼接（只能模板占位 + `showWhen` 隐藏输出）。
- 需要联网、读写业务库或复杂流程自动化时，走下面的「本地原生插件（C# DLL）」受控扩展，不要修改声明式 JSON 绕过限制。

## 本地原生插件（C# DLL，受控）

声明式 API 1/2/3 不够用时，可开发本地原生插件。原生插件是 .NET 10 DLL，默认在宿主 `DxCore` 进程内运行，也可以声明 `"execution": "worker"` 放到独立 worker 子进程运行。它能注册 RPC、声明配置驱动页面、联网、通过宿主能力访问业务库，或用 `ITaskRunner`/worker job 做长任务。**进程内原生插件不是沙箱**：它拥有宿主进程权限；worker 插件在独立进程运行，但联网、业务库等能力仍需经宿主 broker 按 `permissions` 放行。只允许用户明确信任并确认导入的插件；权限声明用于安装前确认和运行时能力门控，不替代代码审计。安全模式（`DXB_SAFE_MODE=1`）下不加载原生插件，也不可导入。

### 包与清单格式

- 导入包为 `.zip` 或 `.dxn`，**只能包含顶层文件**：`plugin.json` 和根目录 `*.dll`；最多 16 个 DLL（共 17 个文件），压缩包不超过 32 MB，解压后不超过 48 MB，单文件不超过 24 MB，`plugin.json` 不超过 16 KB。不要放子目录、pdb、deps.json、注释文件或其它资源；需要资源请放插件运行时自行创建的数据目录。
- `plugin.json` 使用严格字段，未知字段会被拒绝：只允许 `name`、`version`、`assembly`、`uiAssembly`、`execution`、`description`、`permissions`、`pages`、`enabled`。`name` 为 2–31 位小写字母/数字/短横线（`[a-z][a-z0-9-]{1,30}`），`version` 为 `x.y.z`，`assembly` 为包根目录中的入口 DLL 文件名，`uiAssembly` 为可选的前端界面 DLL 文件名，`execution` 可选 `inproc`（默认，宿主进程内）或 `worker`（独立子进程；不能再声明 `uiAssembly`）。`permissions` 必须是非空数组、最多 9 项，只能取 `network`（联网）、`business`（旧键，等同 business.read + business.write）、`business.read`（业务库只读）、`business.write`（业务库写入）、`automation`（流程与任务自动化）、`ui`（自定义界面，完全信任，仅 inproc）、`ai`（宿主 AI 能力）、`browser`（宿主浏览器能力）、`image`（宿主图像能力）。声明 `uiAssembly` 必须同时声明 `ui`，反之必须提供 `uiAssembly`。`enabled` 可省略，默认 `true`。不要照抄开发样例里的 `note` 字段，原生导入会把它当额外字段拒绝。
- 插件包禁止携带宿主共享程序集：`DxRuntime.dll`、`DxWorkbench*.dll`、`DxCore*.dll`、`Avalonia*.dll`、`SkiaSharp*.dll`，否则导入直接报错。前端会为每个 UI 插件创建独立加载上下文并共享宿主的 Avalonia 与 `DxWorkbench.UiContracts`。
- `pages` 可选，最多 10 项，声明后重启会在工作台的「原生插件」页出现可操作界面。每项是 `{ "key": "短名", "title": "标题", "kind": "form|table|steps", "rpc": "插件名.方法", "submitRpc": "插件名.方法", "columns": [...], "fields": [...], "steps": [...] }`；`kind=form` 用 `fields` 和 `submitRpc`，`kind=table` 用 `columns` 和 `rpc`，`kind=steps` 用 `steps`。页面 key 不能与内置保留 key 冲突，方法名建议统一用 `插件名.动作` 前缀，不能覆盖内置 RPC。
- 清单示例（字段说明，不是可直接投稿的社区 JSON）：

```text
{
  "name": "my-native-tool",
  "version": "1.0.0",
  "assembly": "MyNativeTool.dll",
  "description": "查询业务库 SKU 并联网补充信息",
  "permissions": ["network", "business"],
  "enabled": true,
  "pages": [
    {
      "key": "lookup",
      "title": "SKU 查询",
      "kind": "form",
      "submitRpc": "my-native-tool.lookup",
      "fields": [{"name": "code", "label": "SKU 编码", "type": "text", "required": true}]
    }
  ]
}
```

### C# 插件写法

1. 准备 .NET 10 SDK 和 `DxRuntime.dll`：直接引用 Skill ZIP 解压目录的 `lib/DxRuntime.dll`（推荐，离线可用），或工作台安装目录的 `DxRuntime.dll`（Windows 与 `DxCore.exe` 同级，macOS 在 `.app/Contents/MacOS/backend/`），或源码仓库构建产出。引用必须 `<Private>false</Private>`，绝不能把 `DxRuntime.dll` 拷进插件包，否则会出现两份 `IDxPlugin` 类型不相等。可直接复制 `native-template/` 改：`MyPlugin.csproj` 默认引用 `../lib/DxRuntime.dll`，把工程移出 Skill 目录时编译加 `-p:DxRuntimePath=<解压目录>/lib/DxRuntime.dll`。
2. 实现 `DxCore.Plugins.IDxPlugin`：`Name`、`Version`、`Description` 和 `Register(IPluginContext ctx)`。在 `Register` 里用 `ctx.Map.Handle<TReq,TRes>("插件名.动作", handler)` 注册方法，请求/响应写成 public record；方法名不能与内置 RPC 重名。`ctx.DataDir` 是本插件专属可写数据目录（`plugin-data/<插件名>/backend`），`ctx.HasPermission("business.write")` 可判断声明权限（旧键 `business` 自动包含读和写）。不要做耗时初始化，耗时任务放进 `ITaskRunner`。
3. 联网直接用 .NET `HttpClient`（声明 `network` 权限）。业务库通过 `ctx.Services.TryGet<IBusinessCapability>(out var business)`：`Lookup`/`List` 需要 `business.read` 或旧键 `business`，`Save` 需要 `business.write` 或旧键 `business`；未声明的操作由宿主返回 `permission_denied` 并写入插件审计（`plugin-audit.jsonl`）。`ITaskRunner` 和 `IScheduleCapability`（定时任务增删改查/立即执行）需要 `automation`；`IAiCapability`、`IBrowserCapability`、`IImageCapability` 分别需要 `ai`、`browser`、`image`，未声明时 `TryGet` 返回 false。业务模块未启用或未注册服务时 `TryGet` 返回 false，要返回明确错误，不能假定服务一定存在；能力范围仅限宿主暴露接口，不是任意 SQL 执行器。
4. 复杂流程/长任务用 `ctx.Services.Get<ITaskRunner>().Start("任务名", job => { job.Check(); ...; return new JsonObject { ... }; })`，并返回 `RpcDto.Read<JobStartedResponse>(started)`；不要在工作台 UI 线程死循环。定时任务用 `ctx.Services.TryGet<IScheduleCapability>(out var schedules)`（`DxCore.Schedules`，声明 `automation` 权限）：`List/Get/Methods/Create/Update/Delete/Run`，与「定时任务」页共用同一份 `schedules.json` 和运行队列；`ScheduleCreateRequest(Name, Method, Params, Frequency, Time, IntervalMinutes, RunAt, Enabled)` 支持 `daily`（`Time` 为 `HH:mm`）、`interval`（1–10080 分钟）、`once`（本地 `yyyy-MM-dd HH:mm`），`Method` 只能指向已注册的插件接口，不能调度 `schedule.*` 或 `sys.shutdown`；每次增删改查会写插件审计。也可用 `ctx.RegisterPage(new PluginPageDescriptor(...))` 代替 `plugin.json` 的 `pages`。
5. 在插件工程目录用 `dotnet build -c Release` 编译；把输出目录里的入口 DLL（以及你确实需要的第三方依赖 DLL，总数不超过 16 个）和 `plugin.json` 一起压缩成 ZIP，所有文件必须在压缩包根目录，扩展名用 `.dxn` 或 `.zip`。例如在工程目录用 PowerShell：`Compress-Archive -LiteralPath .\bin\Release\net10.0\MyPlugin.dll,.\plugin.json -DestinationPath ..\my-native-tool.dxn`。示例：

```csharp
using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;
using DxCore.Plugins;

namespace MyNativeTool;

public sealed record LookupRequest(string Code);
public sealed record LookupResult(string Product, string Sku, bool HasCost);

public sealed class MyToolPlugin : IDxPlugin
{
    public string Name => "my-native-tool";
    public string Version => "1.0.0";
    public string Description => "查询业务库 SKU 并联网补充信息";

    public void Register(IPluginContext ctx)
    {
        ctx.Map.Handle<LookupRequest, LookupResult>("my-native-tool.lookup", req =>
        {
            if (!ctx.Services.TryGet<IBusinessCapability>(out var business))
                throw RpcException.Invalid("未启用业务数据模块，无法查询 SKU");
            var row = business.Lookup(req.Code, includeCost: false);
            if (string.IsNullOrWhiteSpace(row.Product)) throw RpcException.Invalid("找不到该 SKU");
            return new LookupResult(row.Product, row.Sku, row.Cost != null);
        });
    }
}
```

### 独立 worker 进程插件（`execution: "worker"`）

希望崩溃隔离、长时间运行或降低对宿主进程影响时，用 worker 插件。它在独立 `DxCore --mode plugin-worker` 子进程里加载，插件拿不到 `DxServices` / `ModuleHost.Services`，联网和业务库必须经宿主 broker。

- `plugin.json` 增加 `"execution": "worker"`，且不能声明 `uiAssembly`/`ui` 权限（界面插件只能在宿主前端进程内运行）。包结构、DLL 数量上限与 inproc 相同。
- 可直接复制 `worker-template/` 改：工程引用 `../lib/DxRuntime.dll`（移出目录时加 `-p:DxRuntimePath=...`），把 `MyWorker.dll` 和 `plugin.json` 放 ZIP 根目录。
- 实现 `DxCore.Plugins.IDxWorkerPlugin`：`Name` 必须与 `plugin.json` 的 `name` 一致，`Version`、`Description` 和 `Register(IPluginWorkerContext ctx)`。用 `ctx.Map.Handle<TReq,TRes>("插件名.动作", handler)` 注册 RPC，方法名必须以 `<插件名>.` 开头。
- `IPluginWorkerContext` 提供：`PluginName`、`PluginDir`、`DataDir`（可写数据目录 `plugin-data/<插件名>/worker`）、`HasPermission(string)`、`Log(string)`、`Host.CallAsync(action, argsJson, ct)`、`StartJob(name, job => { job.Progress(...); job.Check(); return resultJson; })`。
- broker 支持：`business.lookup`（`{code, includeCost}`，需 `business.read`）、`business.list`（`PluginProductQuery` 字段，需 `business.read`）、`business.save`（`PluginProductSave` 字段，需 `business.write`）、`http.request`（`{method, url, headers, body, timeoutMs}`，需 `network`；仅 http/https，不自动重定向，响应上限 1 MB，超时 1–120 秒）、`schedule.list` / `schedule.get` / `schedule.methods` / `schedule.create` / `schedule.update` / `schedule.delete` / `schedule.run`（需 `automation`，参数与 `schedule.*` RPC 相同，直接操作定时任务；返回结果里 `methodLabel` 已带插件名）。未声明的权限由主进程返回 `permission_denied` 并写审计。
- 长任务把 `ctx.StartJob(...)` 的返回值直接作为 RPC 处理函数返回值即可，**返回句柄前不要再做耗时操作**：主进程只预留任务标识和队列容量，不提前调度任务；收到原调用的合法句柄后才绑定并放行 `job-go`，随后转换为 `JobStartedResponse` 并推送 `job.progress`/`job.done`。排队中被取消不会执行任务体；返回句柄前（含 4.9、5.1、6.1 秒延迟）任务体不会启动；超过 60 秒预留时限、调用失败或子进程退出时自动撤销预留并通知 `job-revoke`，任务体零写入、不生成第二个任务编号（只允许不支持握手的旧 worker 走兼容路径）。每次写文件、写业务库或发起有副作用的请求前都必须调用 `job.Check()`；取消会传回 worker，只有任务体退出后主进程才报告 `job.cancelled`。若 5 秒内未确认停止，主进程会终止 worker 并标记「取消未确认」失败；若任务已开始后 worker 崩溃，提示先核对副作用、禁止自动重试写操作。
- worker 有 2 秒心跳；主进程 15 秒收不到心跳或子进程退出会标记该插件不可用，进行中的调用返回 `plugin_crashed`，后续调用返回 `plugin_unavailable`，宿主其他功能不受影响。重启工作台后恢复。
- worker 插件也可以在 `plugin.json` 声明 `pages`（表单/表格/步骤），宿主在「原生插件」页用统一配置界面渲染，页面里的 `rpc`/`submitRpc` 指向 worker 注册的方法即可。

### 原生 UI 插件（`uiAssembly`，完全信任白名单）

需要自定义布局、颜色、字体、控件或任意 Avalonia 页面时，在原生插件基础上增加 `uiAssembly` 和 `ui` 权限，并提供一个实现 `DxWorkbench.UiContracts.IPluginUi` 的界面 DLL。界面 DLL 在工作台前端进程内**完全信任**运行，可以访问本机文件、网络和工作台数据；没有进程级隔离，只允许用户明确信任并确认的插件，P0 阶段仅完成信任校验与确认流程。推荐把后端 RPC 与界面拆成两个 DLL：

- `assembly`：后端 DLL（`IDxPlugin`，注册 `插件名.动作` RPC）；`uiAssembly`：界面 DLL（`IPluginUi`），项目引用 Skill ZIP 的 `lib/DxWorkbench.UiContracts.dll`（`<Private>false</Private>`）和 Avalonia 包，编译后不要把任何 Avalonia / `DxWorkbench.UiContracts.dll` / `DxRuntime.dll` 放进插件包。多个界面文件时只打包自己的依赖 DLL，最多 16 个 DLL。
- 可直接复制 `ui-template/` 改：`MyUi.Backend.csproj` 引用 `../lib/DxRuntime.dll`，`MyUi.Ui.csproj` 引用 `../lib/DxWorkbench.UiContracts.dll`（移出目录时加 `-p:DxRuntimePath=... -p:DxUiContractsPath=...`），分别 `dotnet build -c Release`，把 `MyUi.Backend.dll`、`MyUi.Ui.dll`（以及自己额外的依赖 DLL）和 `plugin.json` 放压缩包根目录。
- `IPluginUi`：`Name` 必须与 `plugin.json` 的 `name` 一致，`Version`，`Register(IPluginUiContext ctx)`。在 `Register` 里用 `ctx.Navigation.RegisterPage(new PluginUiPage(key, title, subtitle, iconPath, order, CreateView, refresh?, dispose?))` 注册页面；`key` 用小写字母/数字/短横线/下划线（1–32 位，不含点），宿主会登记页面 key `pluginui.<插件名>.<key>` 供程序跳转；顶部菜单固定只保留工作区、定时任务、插件市场、设置与更新四个基础入口，不再显示插件功能页。页面内部子导航完全自由：可像 `ui-template/UiPlugin.cs` 那样在自定义控件里放 `TabControl`、按钮或 `ctx.Navigation.Open("about")`，不需要宿主参与。
- `IPluginUiContext` 提供：`PluginName`、`PluginDir`、`DataDir`（可写数据目录）、`Log(string)`；`Navigation`（`RegisterPage` / `Open(pageKey)`）；`Dialogs`（`InfoAsync` / `ConfirmAsync` / `PromptAsync` / `PickFileAsync` / `PickFolderAsync` / `ShowDialogAsync<T>(Window)`，其中 `ShowDialogAsync` 可显示自定义模态 `Window` 并以 `T` 返回结果，需在 UI 线程调用）；`Rpc`（`CallAsync` / `RunJobAsync`，**只能调用本插件名.前缀的 RPC**，例如 `my-ui-tool.echo`）；`Theme`（`IsDark`、`Changed` 事件、`Brush("...Brush")`、`Icon("...")`）。主题不是必须遵守，页面样式完全由插件决定。
- 没有 `pages` 也可以：`plugin.json` 可以只写 `name/version/assembly/uiAssembly/permissions:["ui"]/description`。若同时写了 `pages`，它们仍会在「原生插件」页作为声明式回退页面展示。
- 写法建议：`ui-template/UiPlugin.cs` 用 C# 代码构建 Avalonia 控件，不依赖 XAML 编译资源和路径，适合动态页面、子导航与可复用组件，推荐作为首选；界面固定的插件也可以在界面 DLL 工程里自行添加 `.axaml`（`<AvaloniaResource Include="**\*.axaml" />`）并在 C# 中 `AvaloniaXamlLoader.Load(this)`，宿主无需额外配置，但不要把 Avalonia DLL 打进插件包。
- 导入前摘要会写明「界面程序集：xxx（前端进程内加载，完全信任）」「自定义界面（完全信任）」，并列出风险提示；**必须取得用户明确同意**后才能加 `--confirm` 安装。安装后重启工作台生效。加载失败时看 `app.log` 的 `[plugin-ui:<插件名>]` 与 `[插件界面]` 行；安全模式下不加载 UI 插件。

### 安装、确认与生效

- 在工作区点「导入原生插件」，选择 `.zip`/`.dxn`。工作台先校验并显示插件名、版本、权限、程序集和文件数，用户确认后安装到数据目录的 `plugins/<name>/`，写入 `trusted.json` 信任清单（记录每个文件 SHA256）；安装完成会提示**重启工作台后生效**。
- 有本机命令行权限的 agent 可在用户确认权限后运行 `python install_plugin.py --native <包.dxn> --confirm`，其中 `plugin.inspectLocalNative` 先展示摘要，`plugin.importLocalNative` 安装并更新信任清单；不加 `--confirm` 只预览不安装。
- 重启时只加载 `trusted.json` 中受信任且每个文件哈希都匹配的插件；未受信任目录显示失败原因，文件被修改会提示「已被修改，需重新导入确认」。重新导入新版本会覆盖旧目录并更新信任清单。
- 工作区「原生插件」按钮仅在存在信任清单时出现，打开后插件声明的 `pages` 会渲染为表单/表格/步骤页面。声明 `uiAssembly` 的 UI 插件由 `PageCatalog` 动态登记页面 key `pluginui.<插件名>.<key>`（等待启动开发调试可用 `DXB_START_PAGE=pluginui.<插件名>.<key>`），顶部菜单不显示插件功能页，页面内部布局/子导航自由。若操作未生效或报错，先看日志 `app.log` 的 `[plugin:...]`、`[plugin-ui:...]`、`[插件界面]` 行；升级/卸载可在安全模式启动后处理。
- 原生插件调试不要放进正式数据目录手工拷 DLL；仓库开发验证走隔离数据目录（`DXB_DEV_PLUGINS=1`、`DXB_SCHEDULER_TEST=1`、隔离的 `DXB_DATA_DIR`）。交付给用户前必须自己确认包只含允许文件，且没有把 `DxRuntime.dll`、令牌、配置或业务数据打进去。

## 可选的公开投稿

只有用户要求分享时才准备投稿。在插件市场筛选个人插件，选择「准备上架」导出清单。检查模板默认值和署名。将文件放入 [社区仓库](https://github.com/liulei0920a-eng/workbench-market) 的 community/ 目录，文件名为 `<id>.json`，ID 第一段为 GitHub 小写登录名。先检查仓库支持的 API。不要跨 API 替换同一 ID。以下示例换成实际插件 ID。

```sh
python3 registry.py preview --id mylogin.title-20
python3 registry.py check
git status --short
```

确认预览中有目标名称、版本、动作和权限。preview 和 check 只检查清单，不能证明宿主动作已运行。示例可用以下输入逐行验收。

```text
12345678901234567890
123456789012345678901
短袖 短袖
纯棉  白色
```

依次应通过、提示超长、提示重复词、提示连续空格。另在临时副本中把 limit 改为 0，校验应拒绝。交付时区分预期和实测结果。

提交前可从干净的目标分支目录运行 `python3 -I registry.py preview --root ../proposed --base . --author mylogin`，其中 ../proposed 是含改动的完整仓库。仅按用户授权推送分支和创建 PR。插件 PR 只包含相关 community/*.json 普通文件，附 ID、版本、用途、权限说明、脱敏输入及预期输出。不要提交账户、令牌、私钥、用户配置或工作流改动。

维护者审核合并并签发目录后，在工作台「插件市场」刷新社区目录，按 ID 查找、核对权限、安装并从工作区打开。测试示例、停用和重新启用。离线市场导入需已签名的 catalog-v2.json，旧客户端使用只含 API 1 的 catalog.json，个人 JSON 请用「导入插件」，请勿将 Skill ZIP 当作插件。

## 需要修改宿主时

在工作台源码仓库读 AGENTS.md、docs/plugins.md 和 docs/agent-workflow.md。新增社区动作要同步更新宿主 src/DxCore/Market/Package.cs（API 2/3 在 FormSpec.cs）的验证和执行逻辑、输入界面、两仓 registry.py 及正反例测试，先确保目标客户端兼容再发布目录。受控本地原生插件契约见 docs/plugins.md 与 src/DxCore/Plugins/NativePluginStore.cs、PluginLoader.cs；官方原生模块参照 src/Native 和 src/DxCore/Market，页面在 PageCatalog 登记。使用 Python 3.9+ 和 .NET 10，依次运行 `python3 tools/dev.py build`、`test`、`probe`、`plugin-check` 四个子命令，使用隔离数据。不要将宿主改动混入社区插件 PR，也不要把本地原生 DLL 包当作社区声明式插件投稿。