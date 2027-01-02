# 更新日志

## v2.4.22 · 2027-01-02

- 接入官方网站：官网 https://52agent.cn 已上线，提供产品介绍、安装包下载与开发文档中心（软件开发、插件开发、API、打包签名、安装下载、更新日志），安装包随每次更新同步。「设置与更新 → 提交发布 → 开源仓库」菜单新增双语「官网 / Official website」入口，README 与安装文档同步加入官网链接。

## v2.4.21 · 2027-01-02

- 新增双语发布检查清单（docs/release-checklist.md / .en.md）：基线确认、推送前 build/test/probe 门禁、GitHub 与 Gitee 双平台同步核对、Mac/Windows 打包与签名清单校验、每版报告要素。Agent 工作流文档已链接该清单。
- 文档完善（不单独升版）：新增双语打包与签名发布指南（docs/packaging-and-signing.md / .en.md），系统整理 Mac 打包、Windows 打包、清单签名与验签、双平台发布核对与每日两版门禁；README 中英同步更新当前版本、全局双语入口与文档链接。

## v2.4.20 · 2026-12-31

- 补充中英文界面文案和动态提示。在顶部和状态栏均可切换语言，macOS 顶部入口位于「视图」菜单。
- 英文模式保留网站后台地址、目标账号、分类和删除确认中的账号原名。

## v2.4.19 · 2026-12-30

- 插件开发 Skill 支持一句话从 GitHub 或 Gitee 更新，验签、校验文件并读取新文档。公开包不含本机信息。
- 统一开源仓库入口、开发手册与 Windows 安装器链接。合并手册时保留目标目录的独立 Skill 文件夹。

## v2.4.18 · 2026-12-30

- 公开发行启用新发布签名密钥。v2.4.17 及更早的用户请手动安装本版一次，之后可正常在线更新。
- 「设置与更新 → 提交发布 → 开源仓库」可直接访问 GitHub 和 Gitee。拉取源码独立放在源码目录旁，只快进官方 main 分支。
- 公开安装包、更新包及 Windows v3 运行包均移除可选识别模型和字符集。需要此功能的用户可自行将获得授权的两个文件放入数据目录下的 models 文件夹。

- 工作区与插件市场下载的开发 Skill 默认带有本机安装位置和插件目录。ZIP 另含 workbench.local.json。公开分享前可取消勾选，导出通用版。

- 官方更新免登录，macOS 从 GitHub、Windows 从 Gitee 检查正式版。旧的官方仓库地址和令牌不会影响公开更新。修复尚未发包时误报失败、检查状态不结束和 GitHub 校验清单下载格式错误。

## v2.4.17 · 2026-12-30

- 修复 OpenSSL 发布签名被重复解码的问题。打包时先用发布公钥验证签名，再保存更新清单。
- macOS 正式环境使用系统钥匙串接口。旧密钥迁移后先回读比对，确认一致才清理旧文件。遇到两把不同的密钥会保留两份，继续用旧文件密钥写入，兼容读取两种密文。钥匙串锁定时不会覆盖已有密钥。
- 通过 DXB_DATA_DIR 指定的独立数据目录单独保存密钥。开发、测试与插件检查不再共用正式钥匙串。测试模式缺少独立目录时停止密钥操作。

## v2.4.16 · 2026-12-30

开源前安全整改（依据《v2.4.15-开源前评估.md》）：

- **移除内置共享令牌与强制更新验签**：更新器不再内置任何 Gitee 访问令牌，未配置用户令牌时匿名访问，遇到需要权限的仓库给出手动下载提示；Windows/macOS 在线更新在检查、下载、缓存复用、解压和安装前校验发行版签名清单 `DailyCheckin-<版本>-manifest.json`（macOS 为 `...-manifest-<架构>.json`），客户端内置 RSA 公钥，绑定版本、平台、架构、文件长度与 SHA-256，缺签、坏签、平台/架构不符、版本降级或文件被篡改均停止更新；新增 `tools/release_sign.py` 签名/验签工具并接入发布打包与上传校验，发布脚本同时上传签名清单。
- **敏感数据默认不外传**：配置导出默认不再包含密码与 API 密钥（界面勾选「包含密码与 API 密钥」才明文导出）；「本地数据结构」默认只批量保存纯业务数据，配置、运行状态、插件状态/记录/信任清单等敏感数据集默认跳过，需单行「脱敏保存」并确认，密码、令牌、密钥等字段替换为 `***` 后再写入业务库。
- **定时任务权限收紧**：可调度方法限定为已启用官方插件与当前已加载插件的白名单，排除 `schedule/sys/update/plugin/config` 等受保护前缀；按方法名分级为 `read` / `write` / `irreversible` 并在 `schedule.methods`、任务列表返回 `risk` / `owner`，不可逆方法（删除、清空、卸载、发布等）禁止创建定时任务；执行前再次复核白名单与接口归属，插件卸载、停用或归属变化时任务直接失败且不调用接口；任务结果摘要与错误信息自动脱敏密码、令牌、Bearer 与 URL 参数。`schedule.*` 契约只增字段并已执行 `dev.py sync-rpc` 重新生成 `RpcGenerated.cs` 与 `docs/api.md`（188 方法）。
- **macOS 密钥迁移钥匙串**：主密钥优先保存在系统钥匙串（`security` 通用密码项），旧版 `.secret.key` 首次读取时自动迁移并在成功后删除；钥匙串不可用时才回退为 0600 权限的本地密钥文件。
- **开源合规与公开快照**：新增 `LICENSE`（Apache-2.0）、`NOTICE`、`THIRD_PARTY_NOTICES.md`、`CONTRIBUTING.md`、`.github/CODEOWNERS`，重写 `SECURITY.md`；移除 AI 应用与插件安装向导中的推广邀请参数；README 与安装文档改为公开 Releases 下载说明；新增 `tools/export_public_snapshot.py`（无 Git 历史导出、排除 OCR 模型/私钥、扫描凭据与推广残留）；OCR 模型与字符集改为对外部路径/条件编译依赖（`DXB_OCR_MODEL`），公开快照不再携带来源待核资产；GitHub Actions 默认 `permissions: read-all`，仅 tag 发布 job 在 `environment: release` 申请写权限，全部 action 固定完整 commit SHA，macOS 打包下载外部验证码模型并生成签名清单。
- 测试：新增 `ReleaseSignatureTests`（正常验签、篡改/版本不符/平台不符/大小或哈希不符、确认无 `BuiltinToken`、本地数据默认跳过敏感项与脱敏保存、配置导出默认不含密钥）及 `ScheduleTests` 风险分级、白名单复核、摘要/错误脱敏回归；更新 `BusinessSyncTests` 与 `UiTests` 适配敏感数据默认策略及邀请链接移除。

## v2.4.15 · 2026-12-30

- 「设置与更新 → 关于与更新」的「让工作台保持最新」卡片新增「一键更新」主按钮：点击一次依次完成「检查更新 → 下载并校验 → 安装并重启」（检查强制忽略「跳过此版本」，本地已有同版本更新包时直接进入安装，不再弹出更新说明或安装确认框）；任一步失败即停止并保留已完成的步骤状态，已是最新版本时给出明确提示且不进入下载。
- 保留原有分步按钮：「检查更新」「下载更新」「安装并重启」「跳过此版本」全部可用；卡片内补充说明文字区分一键与分步操作。「一键更新」沿用现有更新进度条、状态文字与下载缓存状态，不改变 `update.*` RPC 契约。
- 测试：`UiTests` 新增「一键更新」按钮渲染与分步按钮保留回归（浅色/深色、1080 宽度不溢出），以及用假更新作业验证一键流程严格按 检查 → 下载 → 安装 顺序执行和最终状态。未开启 PublishTrimmed，未新增硬编码颜色。

## v2.4.14 · 2026-12-29

- 去掉首次进入工作区时的迁移提示与「知道了」按钮：`MarketPageViewModel` 不再暴露 `Migration` 与 `AcceptAsync`，工作区顶部不再显示旧版按需安装迁移文案；`MarketStore` 的迁移记录与 `acceptMigration` 协议保持兼容，插件市场仍正常显示社区目录状态。
- 顶部「任务中心」改为「定时任务」，重做整个页面：支持按名称/接口/参数/结果搜索与启用状态筛选，新建/编辑/删除定时任务，启停、立即执行并查看上次执行时间、结果或错误、下次执行时间；可选每天固定时间、每隔 N 分钟（1–10080）或指定时间单次执行，参数为 JSON 对象（≤64 KB），单次任务执行后自动停用，最多 200 个任务。配置持久化到数据目录 `schedules.json`（原子写，损坏时备份 `.bad` 并安全重建）。
- 新增定时任务内核模型与 `schedule.*` RPC：`schedule.list/get/methods/create/update/delete/run`，后台 `ScheduleEngine` 在工作台运行期间每 15 秒检查到期任务并调用所选已启用插件接口（支持返回 `job` 句柄的长任务并等待终态，10 分钟超时取消），记录 `running/success/failed/cancelled` 与结果摘要；禁止调度 `schedule.*` 与 `sys.shutdown`。`schedule.methods` 动态列出已安装官方原生插件与本地/worker 插件的可调度接口。
- 插件可调用定时任务接口：声明 `automation` 权限的进程内原生插件可通过 `ctx.Services.TryGet<IScheduleCapability>()` 做增删改查与立即执行，worker 插件可通过 `Host.CallAsync("schedule.list|get|methods|create|update|delete|run", …)` 调用；每次操作写入插件审计 `plugin-audit.jsonl`，与界面共用同一份存储。`skills/daxing-plugin-dev/SKILL.md`、`docs/plugins.md` 与设置页菜单说明同步更新。
- 测试：新增 `tests/DxCore.Tests/ScheduleTests.cs` 8 项回归，覆盖校验/持久化/下次执行时间计算/启停/单次自动停用/重启时把残留的「运行中」标为中断且不立即重跑/损坏兜底/手动与到期执行/失败取消/重复执行互斥；重写 `UiTests` 定时任务页筛选、搜索、清空、行选择与大小宽度浅深色渲染回归，更新默认菜单标题断言；`dev.py sync-rpc` 重新生成 `RpcGenerated.cs` 与 `docs/api.md`（188 方法 / 133 concrete / 55 generic）。未开启 PublishTrimmed，未新增硬编码颜色。

## v2.4.13 · 2026-12-29

- 业务数据页新增「本地数据结构」卡片：可逐项或一键把本机的配置（`config`）、运行状态、界面主题、顶部菜单、固定入口、提示词模板、插件安装状态、个人插件清单、插件计算记录、原生插件信任清单、本地资料库索引、自动化工作流和任务历史共 13 类本地数据保存到业务数据库的 `dxb_local_data` 表；单数据集上限 8 MB，按 SHA-256 校验，未变化自动跳过，凭据字段保持原有密文；保存结果计入待同步并随现有「同步数据」上传到远程 MySQL。新增 `business.localData` / `business.saveLocalData` 两个 RPC 与 `BusinessSettings.LocalDatasets` 统计；`BusinessDatabase.EnsureSchema` 对旧 v1 业务库自动补建附加表，不升 `schema_version`，旧客户端仍可用。
- 「图片批处理」改为独立页面 (`imagebatch`)：新增 `ImageBatchPageViewModel`、`ImageBatchPage` 与 `PageCatalog` 页面登记，从工作区卡片或产品图管理「图片批处理…」都跳转到该页面并自动带入图库文件夹；删除 `ImageBatchWindow` 弹窗及 `ToolPage` 内置批处理承载，从图库入口不再弹窗。
- 「每日打卡」并入 AI 应用页面，成为「每日打卡」标签：AI 页面副标题与标签区增加每日打卡并随 AI 页面加载；从官方原生插件列表移除独立 `daxing.checkin` 卡片并清理旧安装记录，`checkin.*` 权限与 `--mode checkin` 命令行、计划任务、模块激活/停用全部改为跟随 AI 应用；原打卡设置、账号与历史数据保留。官方原生插件由 10 个减为 9 个。
- 测试：新增 `BusinessSyncTests` 本地数据结构保存/同步与旧 v1 业务库补表回归；`ImageBatchUiTests` 改为独立页面小/大宽度布局回归；`ToolNavigationTests` 验证图片批处理快捷入口进入独立页面；`UiTests` 验证业务数据本地数据结构卡片与 AI 页面每日打卡标签；`MarketTests` / `market_smoke.py` 将原生数量改为 9 并验证未装 AI 时 `checkin.get` 被拒、安装后可用，且 `business.localData` / `business.saveLocalData` 可保存并回读；`checkin_regression.py` 在完整测试状态下 20/20 通过。`RpcGenerated.cs` 与 `docs/api.md` 经 `dev.py sync-rpc` 重新生成（181 方法 / 126 concrete / 55 generic）。未开启 PublishTrimmed，未新增硬编码颜色。

## v2.4.12 · 2026-12-29

- 修复 AI 应用启动后「对话」底部模型下拉框显示空白的问题：`AiPageViewModel` 在把已保存的 `chat_model / image_model / video_model / audio_model` 和模型列表写入界面时，原来的顺序是先给绑定属性赋值、再清空并重填 `ComboBox` 的 `ItemsSource`，导致 Avalonia 把 `SelectedItem` 清空并把空值写回视图模型，重启或设为启动页后仍看不到默认模型。现在先复位旧选择、填好模型列表并把缺失的默认模型补进列表，最后再恢复四个选择；「刷新模型」同样保留当前选择。
- 新增 `UiTests.AiPageShowsSavedDefaultModelsInBoundSelectors` 回归：绑定真实 `AiPage` 后依次校验首次加载和重复加载（模拟启动刷新）时对话下拉 `SelectedItem` 为 `gem-3.8-flash`，文本/图片/视频/语音四个默认值不回退；修复前该测试稳定失败（`Actual: null`），修复后通过。
- 未改 RPC 契约，未开启 PublishTrimmed，未新增硬编码颜色。

## v2.4.11 · 2026-12-29

- AI 应用安装向导第 2 步改为「选择默认模型」：填写 API Key 后自动拉取平台模型列表，分别选择文本、图片、视频默认模型（优先带出本机原有默认模型）；拉取失败可点「重新拉取」或返回修改 Key，三类模型未齐全时不能开始安装。安装完成后自动把所选模型写入 `ai.save`，打开 AI 应用即可直接使用，无需再手动选模型。
- 新增 `plugin.aiModels` 作业 RPC（在 AI 插件未安装时也可用）：用向导填写的 Key 或本机已保存的 Key 拉取 `/v1/skills/models` 与媒体模型清单，按文本/图片/视频归类并更新本机模型缓存；遇到网络失败且有本机缓存时回退缓存并提示，不保存 API Key。`RpcGenerated.cs` 与 `docs/api.md` 已通过 `dev.py sync-rpc` 重新生成（179 方法，124 concrete / 55 generic）。
- 测试：`UiTests` 更新浅色/深色 AI 安装向导回归，校验第 2 步模型下拉、默认预选、切换选择后安装回调收到所选模型，以及拉取失败后「重新拉取」恢复；`market_smoke.py` live 用例补测未安装时 `plugin.aiModels` 无 Key 安全失败、`ai.save`/`ai.get` 保存并回读文本/图片/视频默认模型；其余插件安装向导仍保持「了解插件 → 确认安装 → 完成」。未开启 PublishTrimmed，未新增硬编码颜色。

## v2.4.10 · 2026-12-29

- AI 应用安装向导第 1 步改为「注册并填写 API Key」：提供「注册聚合AI账号」按钮（打开 `https://best.lk888.ai`）和「获取 API Key」按钮（打开 `https://best.lk888.ai/api/console/keys`），API Key 输入框掩码显示；未填写且本机尚无 Key 时不能进入下一步，已保存过 Key 时可直接下一步（填写新 Key 则覆盖）。
- 安装时自动配置 API Key：第 3 步先安装并激活 AI 应用插件，再调用 `ai.save` 将 Key 加密保存到本机；失败可返回或重试，且重试不会重复安装插件。Key 只在向导内收集并写入配置，不写日志、不回显。其他插件安装仍保持原「了解插件」第 1 步。
- 测试：`UiTests` 新增浅色/深色 API Key 向导回归（未填禁止下一步、填写后进入确认、回调收到 Key、已有 Key 可直接下一步）；`market_smoke.py` live 用例校验 AI 未安装时 `ai.get` 不可用，安装后 `ai.save`/`ai.get` 正常且响应不含明文 Key。

## v2.4.9 · 2026-12-29

- 全部插件默认改为未安装：全新数据目录不再自动预装 10 个官方原生模块；旧数据目录首次启动时一次性将 `daxing.*` 官方原生模块重置为未安装，保留个人/社区插件、业务数据与原有菜单数据，迁移提示改为「已切换为按需安装：全部插件默认为未安装，原有数据与菜单已保留。请到插件市场安装需要的插件。」，确认按钮改为「知道了」。`MarketStore.State` 新增 `DefaultsReset` 标记确保重置只执行一次，之后用户重新安装的官方插件不会被再次清空。
- 插件安装向导：插件市场卡片点「安装」（以及开发者中心的个人插件安装、本地原生插件导入）改为弹出三步模态向导——了解插件、核对信息/权限/摘要、安装进度与成功或失败结果；失败可返回或重试，安装中禁止关闭窗口。新增 `PluginInstallDialog` 与 `Ui.InstallPluginAsync`，更新/卸载/回滚/启停仍保留二次确认。
- 测试：`MarketTests` 新增旧目录重置只发生一次、个人插件保留且重新安装后再次启动仍为已装；`UiTests` 新增浅色/深色向导三步与失败分支回归；`market_smoke.py` 适配新迁移断言。未改 RPC 契约，未开启 PublishTrimmed，未新增硬编码颜色。

## v2.4.8 · 2026-12-29

- 从插件市场「发现」中下架剩余两个社区 API 1 标题检查小工具：`duolexing.short-title`（短标题检查）与 `duolexing.social-title`（公众号标题检查）。`MarketStore.RetiredBuiltins` 增加这两个 ID，`Available()` 过滤已签名社区目录中的同名记录，`Inspect()` 同时清理旧安装记录；插件市场只保留 10 个官方模块，社区目录中保留示例 `sample.short-title` 与后续投稿。
- 删除 `market/community/duolexing.short-title.json` 与 `duolexing.social-title.json`（源目录不再包含这两个条目；线上旧签名目录即使在缓存中也由客户端过滤）；`market_smoke.py` 社区目录场景改用 `sample.short-title`。
- 扩展 `RetiredOfficialApi1PackagesStayHiddenAndLegacyInstallRecordsAreDropped`，增加签名社区目录包含这两个 ID 时 `market.list` 不返回、其他社区包仍保留的断言。未改 RPC 契约，未开启 PublishTrimmed，未新增硬编码颜色。

## v2.4.7 · 2026-12-28

- 隐藏任务中心、插件市场、设置与更新三个基础页面的左侧固定菜单侧边栏：`MainWindowViewModel.ShowShelf` 改为仅在非顶部基础页（插件功能页/工具页）显示，工作区与上述三个基础页不再占用侧栏宽度，页面内容区自动横向铺满；顶部四个基础入口仍可直接切换，插件功能页继续保留「返回工作区」和固定菜单侧栏。
- 扩展 DxUi 回归 `TopMenuOnlyShowsFourBasePagesAndPluginPagesStillOpen`，断言四个基础页 `ShowShelf=false`、插件功能页 `ShowShelf=true`。未改 RPC 契约，未开启 PublishTrimmed，未新增硬编码颜色。

## v2.4.6 · 2026-12-28

- 顶部菜单收敛为固定四个基础入口：**工作区、任务中心、插件市场、设置与更新**；每日打卡、商品图下载、产品图管理、AI 应用、图文同步、开发文档、原生插件页和 UI 插件页面等插件功能不再占顶部菜单。插件功能继续从工作区卡片、插件市场「打开」或 `PageNav` / `DXB_START_PAGE` 打开，所有页面仍正常加载并可程序跳转。
- `PageCatalog` 新增 `TopMenuKeys` / `TopMenuPages` / `IsTopMenu` 标记四个顶部入口；`MainWindowViewModel` 的叶子导航表改为保留全部可用页面（含插件功能页与动态 `pluginui.*`），仅 `NavItems` 过滤顶部四项；打开不在顶部的插件页时清空顶部高亮，不再误亮其他入口。`MenuSettingsService` 与「菜单设置」限制为四个基础入口（可改名、排序、分组，四项固定显示不可隐藏），旧版 `ui_menu.json` 中的插件页条目自动忽略。
- 有信任清单时，工作区工具栏保留「原生插件」按钮用于打开原生插件页面（不再出现在顶部菜单）；同步更新 `docs/plugins.md` 与 `skills/daxing-plugin-dev/SKILL.md` 的页面入口说明。
- 测试：新增 `TopMenuOnlyShowsFourBasePagesAndPluginPagesStillOpen`；全页渲染、菜单设置与 macOS 原生菜单回归按四入口契约更新。未改 RPC 契约，未开启 PublishTrimmed，未新增硬编码颜色。

## v2.4.5 · 2026-12-28

- 修复插件市场进入「开发者中心」后无法返回的问题：顶部按钮改为切换按钮，打开后显示「返回插件市场」，再点一次即可收起开发者中心并恢复插件卡片列表；面板右上角「收起」按钮保留。
- 新增 Avalonia 无头 UI 回归 `DeveloperCenterButtonTogglesBackToMarket`，验证按钮文案切换、`EditorOpen` 状态与插件卡片列表显示/隐藏。未改 RPC 契约，未开启 PublishTrimmed，未新增硬编码颜色。

## v2.4.4 · 2026-12-28

- 移除插件市场「发现」中四个无用的官方 API 1 内置工具：`daxing.image-inspector`（图片尺寸检查）、`daxing.quote`（报价计算器）、`daxing.title-check`（商品标题检查）、`daxing.word-count`（文案字数统计）。插件市场列表只保留原生模块、社区目录与个人插件；`text.check`/`text.count`/`price.quote`/`images.inspect` 动作与开发 Skill 模板仍保留，供社区/个人插件使用。
- 兼容旧安装记录与旧缓存目录：`MarketStore` 将上述四个 ID 列为已下架内置项，旧版本地安装记录自动清理，缓存目录中即使残留同名条目也不再展示；`market/packages` 目录清空并保留占位文件。
- 测试：新增 `RetiredOfficialApi1PackagesStayHiddenAndLegacyInstallRecordsAreDropped` 回归；`market_smoke.py` 无签名目录场景改用本地个人模板验证 API 1 安装/调用/停用/启用/卸载链路。未改 RPC 契约，未开启 PublishTrimmed，未改界面颜色。

## v2.4.3 · 2026-12-28

- 按《v2.4.2 代码复评与改造方案》第一阶段修复 worker 任务登记、认领与撤销一致性。新增 JobScheduler 预留容量（`TryReserve`/`ReleaseReservation`/`TryEnqueueReserved`）与 `Jobs.Reserve`/`TryActivateReserved`/`RevokeReservation`：宿主先预留任务编号和排队容量，不占用工作线程、不提前调度任务体；收到原调用合法句柄后才绑定调用、提交队列、挂接响应门控并放行 `job-go`。返回句柄前（80ms、4.9s、5.1s、6.1s）任务体不会执行；超过 60 秒预留时限、调用返回错误或子进程退出时撤销预留、向 worker 发送 `job-revoke`，任务体零写入、不产生第二个任务编号；只有未声明握手的旧 worker 才走兼容路径。
- Worker 握手升级为 v2：`ready` 与任务哨兵携带 `handshake:2`，新增 `job-revoke` 消息和 `WorkerRuntime.Revoke`，清除未启动任务状态且不执行任务体、不发 `job-done`；原响应门控超时改为终止启动、不再忽略结果强行执行；已开始后 worker 退出的错误信息明确提示「任务可能已开始执行，请先核对副作用，禁止自动重试写操作」；`MarkDead`、任务结束与关闭清理待认领表、预留定时器和预留容量。
- 发布校验增强：`tools/release_manifest.py` 在导出 Skill ZIP 时增加 `DxRuntime.dll`、`DxWorkbench.UiContracts.dll` 与实际发货前端目录逐字节比对，不一致直接拒绝发布；`release_manifest.py` 单元测试覆盖 DLL 不一致场景。
- 测试与文档：`client_smoke.py` 新增延迟句柄边界（80ms、4.9s、5.1s、6.1s）、延迟 6.1 秒抛错、超过约定时限（61.2 秒）、开始后子进程崩溃用例，断言单个任务编号/单个终态、句柄返回前无写入、撤销后无残留任务；保留 100 次快速完成、确认取消与排队取消；`hello-worker` 增加 `DelayMs`/`FailAfterDelay` 与 `hello-worker.crash-after-start`；`FrameworkEvolutionTests` 新增预留/撤销/容量单测；`skills/daxing-plugin-dev/SKILL.md`、`worker-template/Worker.cs`、`docs/plugins.md` 同步新握手语义。未改 RPC 契约，未开启 PublishTrimmed，未改界面颜色。

## v2.4.2 · 2026-12-28

- 按《v2.4.1 架构复评与实施方案》完成稳定性修复 4 项。Worker 取消确认：`Jobs.Job` 增加一次性 `OnCancel` 回调，取消立即转发 worker；宿主等待 worker 回传 `job-done cancelled` 确认后才标为已取消，5 秒内未确认则终止 worker 并标为失败，消息含「取消未确认」提示，禁止自动重试写操作；排队任务取消直接发 `cancel-job`，worker 未收到 `job-go` 前不会执行任务体；worker 在每步写文件、写业务库或调用 `Host.CallAsync` 前必须执行 `job.Check()`。
- Worker 任务握手与早到终态缓存：新增 `job-request` → 宿主登记 `StartHeld` 生成任务标识 → `job-accepted`/`job-rejected`，再由 `job-go` 放行执行；快速任务完成不会早于宿主登记，旧协议保留有界早到终态缓存（32 条/30 秒）与重复终态去重；队列拒绝、worker 退出和超时都会清理待处理表。
- macOS 打包：`build_mac.sh` 校验 `Contents/MacOS/backend/.playwright` 与前端 `.playwright` 资源一致后才共享到 `Contents/Resources/.playwright` 并软链，不一致直接停止打包；兼容只有一份资源和单签 node。
- 发布校验：`tools/release_manifest.py` 将前端全部 `EmbeddedResource`（含 Skill 脚本与模板）纳入 `source_digest`，并在打包时实际调用 `DxWorkbench --export-plugin-dev-skill` 导出校验 Skill ZIP 与源码一致（支持 `--verify-skill-zip`），脚本/模板或导出包被篡改都会使旧清单失效。
- 文档与测试：`skills/daxing-plugin-dev/SKILL.md`、`worker-template/Worker.cs`、`docs/plugins.md` 同步握手、副作用前 `job.Check()` 与取消确认语义；`hello-worker` 新增 `hello-worker.fast`；`client_smoke.py` 新增 100 次快速完成恰好一个终态、取消后步骤文件不再增长、排队取消无副作用；`FrameworkEvolutionTests` 新增取消回调一次性回归；`test_release_guard.py` 新增嵌入脚本/模板变更与导出 ZIP 篡改拒绝测试。未改 RPC 契约，未开启 PublishTrimmed，未改界面颜色。

## v2.4.1 · 2026-12-28

- 插件开发 Skill 自动更新：Skill ZIP 新增 `update_skill.py` 与 `skill-version.json`（版本号取 `version.json`，记录全部条目 SHA256）。每次加载使用 Skill 或收到「更新 Skill」指令时先运行 `python update_skill.py`；脚本通过本机 `DxWorkbench --export-plugin-dev-skill <临时.zip>` 无头导出与当前工作台同版本的最新 Skill，校验清单、路径安全、文件哈希和版本（默认不降级）后覆盖更新当前目录，保留用户自建文件；已是最新直接返回，缺文件或被改动自动修复，也支持 `--zip` 离线包与 `--check` 只检查。
- 工作台新增无头导出开关 `DxWorkbench --export-plugin-dev-skill <目标.zip>`（早于单实例判断和 Avalonia 生命周期，工作台已打开时也能导出），`DxWorkbench.exe` v2.4.1 起支持。Skill ZIP 增加至 21 条目（含 `update_skill.py`、`skill-version.json`）；`SKILL.md` 顶部新增「使用前先更新（必须优先执行）」章节与包内容说明，`docs/plugins.md` 同步自动更新入口和离线更新方式。
- 测试：新增 `tests/python/test_skill_update.py` 覆盖 ZIP 更新与保留用户文件、同版本修复、哈希不匹配拒绝、路径穿越/未列文件拒绝、拒绝降级与 `--check`；DxUi `PluginDevSkillTests` 校验 21 条目与清单版本/SHA256；Python Skill 文档断言补 `update_skill.py` 与「使用前先更新」。未改 RPC 契约，未开启 PublishTrimmed。

## v2.4.0 · 2026-12-28

- 权限模型 v2：原生插件 `permissions` 扩展为 9 项（`network`、`business`、`business.read`、`business.write`、`automation`、`ui`、`ai`、`browser`、`image`），最多 9 项；旧权限 `business` 继续兼容并视为同时包含读/写。`LocalNativeInspectResult` 增加 `newPermissions`、`requiresReconfirmation`、`execution` 字段；升级新增权限时摘要明确列出「新增权限（升级需重新确认）」，`trusted.json` 记录 `execution` 与实际确认权限。
- 运行期权限门控与审计：新增 `PluginAudit` 写数据目录 `plugin-audit.jsonl`（导入/升级、业务库读写、任务启动、HTTP 请求与权限拒绝）；inproc 插件上下文新增 `DataDir`（`plugin-data/<name>/backend`）与 `HasPermission`，加载器按权限注入服务：业务库经 `GatedBusinessCapability` 要求 `business.read`/`business.write`（缺权限返回 `permission_denied` 并审计），`ITaskRunner` 经 `AuditedTaskRunner` 记录，`ai`/`browser`/`image` 分别门控对应宿主能力。
- 独立 worker 进程插件：`plugin.json` 支持 `"execution":"worker"`（禁止与 `uiAssembly` 同时声明）；新增 `IDxWorkerPlugin`、`IPluginWorkerContext`、`IPluginHostBroker`、`PluginWorkerJob` 契约与 `DxCore --mode plugin-worker --plugin <name>` 入口。worker 只拿 RPC 注册口与专属目录，业务库/HTTP 必须经 `Host.CallAsync`（`business.lookup/list/save`、`http.request`）由主进程按已确认权限校验并审计；支持 `StartJob` 长任务进度/取消、2 秒心跳与 15 秒超时；崩溃或心跳丢失只影响该插件，进行中调用返回 `plugin_crashed`、后续调用返回 `plugin_unavailable`，主进程存活。
- worker 主进程管理：`PluginWorkerManager` 启动前校验 `trusted.json` 与全部文件哈希、注册动态 RPC 代理、挂接任务中心进度与取消，并支持 worker 在 `plugin.json` 声明 `pages` 由宿主统一配置页面渲染；`Domains` 接入启动并在退出时先关闭 worker；`PluginLoader` 跳过 worker 目录避免重复加载。
- P1 交互补齐：`PluginUiDialogs` 增加 `HasOpenWindows` 与 `CloseAll`（插件卸载/窗口关闭时关闭自定义模态 `Window` 并返回默认结果）；补充自定义模态弹窗关闭与主题令牌桥回归测试；面板副标题与图标回退在 P0 已接入，本次补充文档说明代码构建与可选 AXAML 写法。
- 开发 Skill 与校验：新增 `worker-template/`（`MyWorker.csproj`、`Worker.cs`、`plugin.json`）并嵌入 Skill ZIP（共 19 条目，含 `DxRuntime.dll`、`DxWorkbench.UiContracts.dll` 与 worker 模板），新增示例 `plugins-samples/hello-worker`；`validate_plugin.py` 支持 9 项权限、`execution` 与 worker 禁 `uiAssembly` 规则并输出执行方式；`SKILL.md` 与 `docs/plugins.md` 同步权限 v2、审计、worker 契约、broker 参数、模板与页面说明；`hello-dx/plugin.json` 改为显式权限并补说明。
- 验证：`dev.py sync-rpc` 同步 178 方法（`RpcGenerated.cs`、`docs/api.md`）；DxCore 新增权限 v2/升级重新确认/`GatedBusinessCapability`/worker 清单回归；DxUi 新增自定义弹窗/主题桥与 Skill ZIP 19 条目回归；Python 新增 worker 模板与权限 v2 校验规则；`dev.py plugin-check` 增加 hello-worker 与 worker-template 编译及 worker RPC、broker 权限拒绝、长任务取消、崩溃隔离断言。未开启 PublishTrimmed，界面颜色仍只引用 `Tokens.axaml`。

## v2.3.0 · 2026-12-28

- 新增原生插件 UI 契约程序集 `DxWorkbench.UiContracts`（net10.0，Avalonia 11.3.23），定义 `IPluginUi`、`IPluginUiContext`、`PluginUiPage`、`IPluginNavigation`、`PluginUiDialogs`（标准对话框 + 自定义模态 `Window`）、`IPluginRpc`（仅允许 `<插件名>.` 前缀 RPC 与长任务）、`IPluginTheme`、`FileFilter` 与进度记录；插件页面内部子导航完全由插件控制。
- 原生插件清单 `plugin.json` 支持可选 `uiAssembly` 与 `ui` 权限（两者必须成对存在）；插件包禁止携带 `DxRuntime.dll`、`DxWorkbench*.dll`、`DxCore*.dll`、`Avalonia*.dll`、`SkiaSharp*.dll` 等宿主共享程序集；导入摘要显示「界面程序集：xxx（前端进程内加载，完全信任）」「自定义界面（完全信任）」与风险提示，信任记录保存界面程序集及哈希；新增 `plugin.uiList` RPC 只返回通过内核信任与加载校验的 UI 插件。
- 前端新增 `PluginUiLoader`：再次校验 `trusted.json` 中 `uiAssembly` 哈希与 `ui` 权限，为每个 UI 插件建独立 `AssemblyLoadContext`（共享宿主 Avalonia/契约程序集），反射加载 `IPluginUi` 并校验页面 key；加载失败只记录错误不崩宿主，`DXB_SAFE_MODE=1` 跳过；新增宿主壳页面 `PluginUiPage` / `PluginUiPageViewModel`（支持 Refresh/Dispose 钩子与错误视图）。
- `PageCatalog` 增加副标题 `Subtitle` 与 `UnregisterPrefix`；`MainWindowViewModel` 动态登记插件导航项 `pluginui.<插件名>.<页面key>`，插件启停/配置变更/退出时注销并释放页面，菜单设置可改名/分组/隐藏/排序；插件页面内部子导航保持自由。
- 开发 Skill 升级：打包新增 `lib/DxWorkbench.UiContracts.dll` 与 `ui-template/` 原生 UI 插件模板（后端/界面双 DLL，演示自定义页面、RPC、对话框与子导航）；新增示例 `plugins-samples/hello-ui`（`hello-ui.echo` + `main`/`about` 两页）；`validate_plugin.py` 支持原生 UI 清单校验（1–4 项权限、`ui` 与 `uiAssembly` 成对、保留 DLL 名禁用、pages ≤10）；更新 `SKILL.md` 与 `docs/plugins.md`。
- 打包与校验：`tools/build.py verify()`、`tools/make_installer.py` 必带文件与 `tools/release_manifest.py` 二进制清单补充 `DxWorkbench.UiContracts.dll`；`tools/dev.py plugin-check` 编译 `hello-ui` 与 `ui-template` 前后端工程并验证 `hello-ui.echo`、`plugin.uiList`。
- 测试：DxCore 新增 UI 权限/保留 DLL/信任记录/篡改检测回归；DxUi 新增 `PluginUiHostTests`（真实 UI 插件加载、哈希与权限拒绝、子导航、RPC 前缀约束、动态 PageCatalog 注册/注销、宿主壳渲染与钩子）；`PluginDevSkillTests` 覆盖 16 个 Skill ZIP 条目及两份 DLL；Python 新增原生 UI 清单规则测试；`dev.py build/test/probe/plugin-check` 通过。未开启 PublishTrimmed；插件 UI 经用户在导入时确认后允许自定义颜色/字体。

## v2.2.4 · 2026-12-28

- 更新冒烟脚本 `tools/update_smoke.py` 完整隔离数据、缓存与模拟计划任务：每次运行创建系统临时根目录（`dx_p6_` 前缀，下分 `data`/`cache` 子目录），抽出 `build_env(data_dir, cache_dir, base=None)` 统一设置 `DXB_DATA_DIR`、`DXB_CACHE_DIR`、`DXB_SCHEDULER_TEST=1` 且不修改传入环境；`Core` 接收数据/缓存目录并用隔离环境启动内核；`finally` 在正常结束、运行异常或内核启动失败时都会关闭内核并删除整个临时根目录。
- 测试：`tests/python/test_update_smoke.py` 在原有 6 项基础上新增 4 项，覆盖 `build_env` 三项隔离变量且不污染调用方字典、`Core` 启动环境、`run_smoke` 正常结束与异常退出后的临时根目录清理；Python 测试总数 31 → 35。未改 RPC 契约、未开启 PublishTrimmed、未改界面颜色。

## v2.2.3 · 2026-12-27

- 新增「插件 UI 设计规范」：`daxing-plugin-dev` Skill 明确插件没有自定义颜色、字体、布局或控件权限，声明式表单与原生插件 `pages` 统一由宿主 `Tokens.axaml` 浅/深色主题渲染；规范覆盖工具名称/说明、表单字段数量与顺序、标签长度与单位、下拉选项、输出结果数量、条件显示、批量明细列数，以及原生页面标题/图标/表格列宽/步骤/占位提示的推荐写法与交付验收清单；`docs/plugins.md` 同步说明。
- 离线校验器 `validate_plugin.py` 新增 UI 规范检查：检查名称与说明长度、字段数量、标签长度/结尾标点/重名、下拉选项数量与文案长度、多行列数与列标签、输出步骤数量与 label/unit 重复单位；原生插件 `plugin.json` 也可直接检查页面 title/字段/placeholder/表格列头与宽度/步骤提示。默认仅提示不阻止旧插件，新增 `--strict-ui` 将任何 UI 提示视为失败（退出码 1），新插件交付前应通过严格模式。
- 测试：Python 新增 UI 提示、`--strict-ui`、内置模板/原生模板严格通过及原生页面提示回归；DxUi 校验下载 Skill ZIP 内含 UI 设计规范与严格模式校验器。未改 RPC 契约与宿主界面行为，未开启 PublishTrimmed，颜色仍只引用 `Tokens.axaml`。

## v2.2.2 · 2026-12-27

- 业务同步冲突隔离：同一记录两端同时修改、服务器记录缺失或跨库业务编码重复时，仅跳过冲突记录及其外键依赖的同域记录（商品 → SKU → 成本，供应商 → 成本），其余无关联新增/修改继续上传下载，不再因一条冲突暂停整批同步。冲突双方数据与本地未确认状态保留，再次同步保持幂等，不会重复上传或产生重复数据；界面同步确认提示与 `docs/business-service.md` 同步改为“跳过冲突并继续同步其余记录”。
- 测试：`BusinessSyncTests` 更新并新增并发修改/重复编码隔离、重复同步幂等、冲突商品 SKU 与成本依赖跳过及修复编码后恢复上传回归；`dev.py build/test/probe/plugin-check` 通过。未改 RPC 契约、未开启 PublishTrimmed、界面颜色只引用 `Tokens.axaml`。

## v2.2.1 · 2026-12-26

- 开发 Skill 支持让 agent 在本机直接安装插件：`daxing-plugin-dev` 新增 `install_plugin.py`，自动定位本机 `DxCore`，声明式插件走 `plugin.inspectLocal` / `plugin.importLocal` 安装；原生插件先预览权限与风险，用户确认后再加 `--confirm` 调用 `plugin.importLocalNative`；安装后提示重启工作台生效，不直接改写数据目录。
- 开发 Skill ZIP 补齐原生插件开发所需文件：新增 `lib/DxRuntime.dll`、`install_plugin.py` 和 `native-template/`（`MyPlugin.csproj`、`Plugin.cs`、`plugin.json` 最小工程）；`SKILL.md` 写明包内容、Python/.NET 10 环境要求、本机安装命令、模板编译与 `.dxn` 打包步骤；下载弹层与 `docs/plugins.md` 同步更新。
- 程序发布目录随附 `DxRuntime.dll`（与 `DxCore.exe` 同级，macOS 在 `.app/Contents/MacOS/backend/`），并纳入代码更新层和安装包必带文件，安装/覆盖后即可在本地编译原生插件，不再只依赖源码仓库。
- 修复离线校验器拒绝 `plugin.exportLocal` 导出的规范化清单：`validate_plugin.py` 将 `required:null`、`columns:null` 等空值可选键按未设置处理，导出 JSON 可直接校验和试算。
- 测试：DxUi 校验 Skill ZIP 的 10 个条目（含安装脚本、原生模板与 `DxRuntime.dll` 长度）；`dev.py plugin-check` 增加原生模板编译和 `install_plugin.py` 导入个人插件回归；Python 新增导出空值字段用例。`dev.py build/test/probe/plugin-check` 通过。

## v2.2.0 · 2026-12-26

- 声明式插件升级到 API 3（文件上限 64 KB，1–32 字段、1–96 步骤、最多 8 张查表）：新增 `date` 与 `rows` 批量多行字段、可选字段 `required=false`、`text` 模板拼接、`dateadd/datediff` 日期运算、`lookup` 按表查值（数值/文本自动识别与 fallback）、`showWhen` 条件隐藏结果，以及 `ne/gt/gte/lte` 比较；API 2 清单仍按原规则校验和运行。ToolPage 支持日期、可选字段与多行文本输入，开发者中心支持 64 KB 上限并提示 API 1/2/3。
- 新增受控本地原生插件（C# DLL）：新增 `plugin.inspectLocalNative` / `plugin.importLocalNative` 两个 RPC，支持校验 `.zip`/`.dxn` 包格式、展示权限与风险、用户明确确认后安装到数据目录 `plugins/<name>/`，并把全部文件 SHA256 写入 `trusted.json`，重启生效。启动时仅加载受信任且哈希完全匹配的插件，未受信任、缺失、额外或被篡改的文件都会拒绝加载并给出原因；`DXB_SAFE_MODE=1` 时跳过加载并拒绝导入；工作区新增「导入原生插件」按钮，存在信任清单时注册「原生插件」页。原生插件可通过 `IDxPlugin` 注册 RPC、通过 `IBusinessCapability` 使用有限的业务商品/SKU 查询与保存能力、用 `HttpClient` 联网、用 `ITaskRunner` 做长任务；权限声明只作确认提示，不是运行时沙箱，文档已如实说明。
- 重写离线校验器 `skills/daxing-plugin-dev/validate_plugin.py` 支持 API 3 全部规则、默认/指定输入试算与可选字段；完善 `daxing-plugin-dev/SKILL.md` 与 `docs/plugins.md`，补充 API 3 语法、限制、报错对照和本地原生插件打包/编译/导入/权限说明，并保留 API 1/2 模板示例。
- 测试：DxCore 新增 API 3 日期/查表/模板/条件隐藏/批量行/可选字段/API 2 拒绝 API 3 特性，以及原生插件确认导入、哈希校验与篡改拒绝测试；Python 新增 API 3 校验试算、可选多行、错误模板和 Skill API 3 示例实测。`dev.py build`、`test`、`probe`、`plugin-check` 通过；未开启 PublishTrimmed，颜色只引用 `Tokens.axaml`。

## v2.1.3 · 2026-12-26

- 下载开发 Skill 的 ZIP 改为自包含：包含 `SKILL.md`、离线校验脚本 `validate_plugin.py` 和标题、毛利、库存三个模板；校验脚本无需第三方依赖，可校验清单结构，并对 API 2 用默认或 `--input` 指定输入试算结果，API 1 只校验格式。单文件下载仍为同一份 SKILL.md。
- 完善 `daxing-plugin-dev` Skill 与 `docs/plugins.md`：补明 percent 0–100、数值字符串格式、全部字段必填、text 字段不能参与计算、所有带 label 步骤都输出两位小数等硬限制；新增“目前不能表达”清单、常见报错对照、交付前自查、工作区进入「＋ 添加工具 → 插件市场 → 开发者中心」的准确入口，并补全 v2.1.2 的「默认打开/启动」说明；下载弹层文案同步注明 ZIP 内容。
- 修复配置备份恢复丢失默认启动页：`LayoutSnapshot` 增加 `DefaultOpen`，备份捕获并合并恢复；旧版不含该字段的备份不会清掉本机已有默认页，损坏或非法布局 id 会被忽略。
- 细化插件清单与表单校验报错：ID、version、api、name/author/category/description 分别报错；field/step 校验指出具体 key、字段标签、运算符、引用顺序、when、label/unit 等问题，便于 Agent 按提示修复。
- 测试：DxUi 校验 Skill ZIP 的五个条目与模板/脚本内容；DxCore 新增默认启动页备份恢复与旧备份兼容回归；Python 新增 `validate_plugin.py` 模板试算、双倍策略输入、除零与非法字段/超限用例。`dev.py build/test/probe/plugin-check` 通过。

## v2.1.2 · 2026-12-26

- 工作区顶部工具栏将「＋ 添加工具」按钮移到最左侧，与「下载开发 Skill」等按钮同排显示；窗口较窄时自动换行。
- 工作区每个已启用插件卡片新增「默认打开」按钮：点击后按钮变为「启动」并高亮，同时记住选择；下次启动工作台自动打开该插件页面（「业务数据」「提交发布」直接进入设置页对应标签）。再次点击「启动」立即打开当前默认插件；默认插件被停用、卸载或当前不可用时回退到工作区，`DXB_START_PAGE` 环境变量仍优先。
- 默认打开选择保存在本机数据目录 `ui_tools.json`，与卡片排序、固定菜单一起保留；补充 DxUi 回归测试覆盖按钮位置、默认打开切换与持久化、重启自动打开及不可用时回退。

## v2.1.1 · 2026-12-26

- 修复清空插件记录后任务历史仍残留原始输入：任务历史只保存状态与白名单摘要（计数、状态和短文本），不再写入表单输入、记录行或完整结果；启动时自动清洗旧版 `tasks.jsonl` 并原子重写。清空插件记录前先列出将删除的计算记录与输入预设数量，并提示历史只保留摘要。
- 修复首次载入 v2 目录后主记录损坏却找不到备份：每次提交先校验临时文件，再原子替换主记录并写入校验过的 `.bak` 最新备份，旧备份轮换为 `.bak.1`；首次启动读取旧记录时也会补齐备份。损坏主记录保留为 `.damaged-时间戳`，安全模式提示里列出可恢复版本与安装数量，恢复时选用最近一份有效备份。
- 修复业务数据两端完全一致时同步仍重写全部行：两端内容与本地基线已一致的记录跳过确认写入，未变更同步只更新必要的同步元数据，上传与下载计数保持为 0。
- 修复同款个人插件已安装后恢复记录与预设仍为 0：安装缺失插件与补回个人计算记录/输入预设改为独立选择；预览列出插件和记录/预设的新增、跳过、冲突数量。恢复只补回缺失记录和预设，保留已有插件版本、已有记录和已有预设，冲突或损坏数据不覆盖。
- 修复市场目录联网刷新阻塞本地插件：任务调度把目录拉取、本地插件计算和共享状态写入拆为独立分组，只有提交市场状态时短暂锁定共享数据，本地表单插件不再等待目录下载结束。
- 测试：DxCore 新增任务历史清洗与旧文件迁移、目录首次写入备份恢复、未变更同步写入计数、已有插件记录合并、插件安装与记录恢复分离、本地插件不被目录刷新阻塞等回归；`dev.py build/test/probe/plugin-check` 通过。未开启 PublishTrimmed，颜色只引用 `Tokens.axaml`。

## v2.1.0 · 2026-12-26

- 新增个人插件导入、启用/停用、回退与卸载，支持 API 2 声明式表单以及个人计算记录和输入预设。
- 支持双签名目录（目录协议 2），市场可按搜索、分类展示个人插件与官方工具；个人插件数据可随配置备份恢复。

## v2.0.0 · 2026-12-26

- 新增工作区与插件市场，支持搜索、分类、授权、安装、停用、卸载、更新与回退。新装默认零业务插件，已有配置保留原入口。
- 新增图片尺寸、标题、字数和报价四种声明式工具，以及独立社区目录的模板、验证和签名发布流程。
- 十个官方业务模块分别构建，支持签名更新包和重启恢复。增加精简内核构建、安装记录备份及安全模式。进入插件市场会核验在线社区目录，网络不可用时可继续使用本地工具。

## v1.9.81 · 2026-12-25

- 修复秀米编辑器点击「准备公众号同步」一直等待超时：真实编辑器的「导出」按钮是 `.btn-img.op-btn.done`（不是旧版 `.dropdown-toggle`），且菜单里的入口是「同步到公众号」；现在按真实按钮结构定位导出菜单，兼容普通「导出」与「继续导出」状态，找不到入口时返回明确提示，不再泛化为页面超时。
- 修复网站后台登录后准备导入报「文章管理站点与所选网站后台账号的会员中心不一致」：真实站点的文章管理 iframe 位于 `adm.webportal.top`，而配置的会员中心是 `wd98smsc.webportal.top`；现在把 `adm.webportal.top` 与 `i.vip.webportal.top` 视为平台文章管理域名，仍拒绝其他站点。
- 网站后台自动进入文章管理更稳：登录后复用当前 `webportal.top` 后台页面再进入文章管理，首个等待窗口由 4 秒延长到 10 秒，适配真实站点跨域名 iframe 加载；自动进入失败时把具体原因透传给界面，便于定位。
- 测试：浏览器 fixture 更新为真实秀米导出按钮与同步面板结构，并新增 `adm.webportal.top` 文章管理 iframe 回归；`dev.py build` 0 警告 0 错误，`DXB_XIUMI_BROWSER_TEST=1 python tools/dev.py test` 通过（DxCore 117、DxUi 65、client_smoke 3×100、Python 16），`dev.py probe` 9 页 / 161 RPC，`dev.py plugin-check` 通过。未开启 PublishTrimmed，未改 RPC 契约与界面颜色。

## v1.9.80 · 2026-12-24

- 修复秀米选中图文后自动进入编辑器仍提示「未进入选中的秀米编辑器」：真实站点进入图文后会把地址从 `#/paper/for/<id>` 重定向为 `#/paper/for/<id>/cube/0`，现在按文章 ID 识别同一篇图文，兼容 `/cube/<画布>` 路径与查询参数，不再要求地址逐字相同。
- 同步相关状态（防重复同步、检查同步结果）也统一按文章 ID 记录与比对；打开、切换文章和复用已打开编辑器时按文章 ID 查找页面。
- 测试：编辑器地址校验新增 `/cube/0`、带查询参数与非法子路径用例；浏览器回归模拟真实站点跳转到 `/cube/0` 后直接「准备公众号同步」「定位组件」「检查同步结果」并切换另一篇图文，全部通过。

## v1.9.79 · 2026-12-24

- 修复秀米文章列表中选中图文后直接点「准备公众号同步」「定位组件」报「找不到已打开的图文编辑器，请先打开选中的文章」：未打开编辑器时自动进入选中图文的编辑器详情页，已打开或切换选中文章时自动复用/打开对应文章，不再要求先手动点「打开选中图文」。
- 修复网站后台登录后直接点「准备导入文章」「确认导入」「检查导入结果」「调整文章分类」报「找不到文章管理页面，请先打开网站文章管理」：点击文章管理地址被站点重定向到概况页（`manageFrameZAllSiteStat`）时，自动点击左侧「文章 / 文章管理」菜单进入文章管理；入口缺失时兜底从会员中心点击「企业网站」→「文章管理」，并兼容外层壳页面与 `iframe#manageFramePage` 两种文章管理页面形态。
- 测试：DxCore 新增「未先打开编辑器直接准备同步/定位组件自动进入详情页并支持切换文章」与「准备导入从概况页自动点击侧栏文章进入文章管理」浏览器回归；原有自动登录读取、同步、导入与分类流程保持通过。未开启 PublishTrimmed，颜色只引用 `Tokens.axaml`。

## v1.9.78 · 2026-12-24

- 修复秀米「登录并读取图文」后仍停在首页、不再点击「我的秀米」的问题：点击读取时先直接访问文章列表 `https://xiumi.us/#/studio/papers`，已登录则直接渲染图文列表，不再依赖首页入口是否渲染或点击是否生效；登录流程结束后同样直达列表地址，偶发被带回首页时会在目标地址强制刷新一次。
- 修复已保持秀米登录态但停留在首页时被误判为未登录：除「退出登录」外，识别秀米顶部可见的「登录」入口（`a.usr-sign-in`）与文章列表搜索框，登录后入口隐藏即视为已登录，不再无谓跳转 `/auth` 导致操作中断；访问 `/auth` 被重定向回首页时也会复查登录态并进入文章列表。
- 测试：DxCore 新增「已登录态停留在首页再次读取图文仍直达文章列表并读到文章」回归，原有自动登录读取与后台导入流程保持通过。未开启 PublishTrimmed，颜色只引用 `Tokens.axaml`。

## v1.9.77 · 2026-12-24

- 修复网站后台账号未保存密码时点击「登录网站后台」只打开会员中心登录页、没有自动填写账号密码也没有登录的问题：添加/编辑网站后台账号时会员中心地址与登录密码改为必填（编辑已保存密码的账号仍可留空保持原密码），弹窗内直接提示并聚焦缺失项，避免保存出「密码未设置」的无效账号。
- 「登录网站后台」增加前置检查：账号缺少登录密码或会员中心地址时不再启动浏览器，而是弹出明确提示，引导先点「编辑后台账号」补填并「保存设置」；核心工作流也在导航前校验凭据，避免无凭据时把浏览器停在空白登录页。
- 会员中心登录页适配：自动填入企业账号与密码后补发 Vue 表单所需的 input/change 事件，提交后识别 `.error-tip` / 消息提示等新版错误区域并过滤空文本，同时增强验证码提示识别。
- 测试：DxUi 新增网站后台账号弹窗必填校验回归（缺密码/缺会员中心/未设密码的旧账号需补填/已保存密码可留空），DxCore 新增无密码账号点击登录不打开会员中心页面且明确提示的浏览器用例；`dev.py build/test/probe/plugin-check` 通过。未开启 PublishTrimmed，颜色只引用 `Tokens.axaml`。

## v1.9.76 · 2026-12-24

- 修复秀米自动登录后停留在首页或 `/auth/success` 的问题：登录成功后等待页面重定向落定，再优先点击「我的秀米」入口进入 `#/studio/papers` 文章列表（失败时兜底直达列表页）；重新读取图文时也会从首页自动点击「我的秀米」。
- 修复秀米图文列表只显示「预览 / 编辑 / 状态」看不到标题：标题改为读取卡片内 `.show-desc .title` / `.textarea-preview.title`，不再把整张卡片的操作按钮文字当标题，并保留旧版卡片结构兜底清洗。
- 修复网站后台账号右键复制无反应：改为在隧道阶段捕获右键 PointerPressed（并保留选中行兜底），解决 ListBoxItem 先处理事件导致上下文菜单拿不到当前行的问题；「复制后台账号」菜单可正常复制全部字段并生成不重名副本。
- 窗口最小化改为 Windows 系统标准行为：点最小化缩到底部任务栏并保留任务栏条目；点关闭 × 仍收进右下角系统托盘，托盘左键恢复窗口。
- 测试：DxUi 64 项（新增右键打开菜单并复制账号的真实指针交互回归）、DxCore 110 项（秀米浏览器夹具改为新版卡片 DOM，并新增自动登录后跳转首页再点击「我的秀米」的完整流程回归）、客户端烟雾 3×100、Python 16 项；`dev.py build/test/probe/plugin-check` 通过（浏览器用例在 `DXB_XIUMI_BROWSER_TEST=1` 下执行）。未开启 PublishTrimmed，颜色只引用 `Tokens.axaml`。

## v1.9.75 · 2026-12-24

- 图文同步新增「导出设置 / 导入设置」：新增 `xiumi.export`、`xiumi.previewImport`、`xiumi.import` 三个接口；导出 JSON 可选择包含明文密码或只导账号/语言/公众号/分类，导入前展示账号数量、导出时间与缺失密码提示并确认覆盖；导入后密码重新使用本机 DPAPI 加密，不含密码的文件导入时相同账号保留本机已保存密码，非法文件或版本会明确拒绝。
- 修复秀米自动登录卡在登录页：填写账号密码并强制勾选协议后补发 `input/change` 事件，并轮询等待登录按钮异步启用（最长 4 秒）再点击提交，避免响应式表单尚未启用按钮时被误判为不可用。
- 网站后台账号列表支持右键「复制后台账号」，复制所有字段并自动生成不重名的备注（「副本」「副本 2」），紧跟原行插入且保存时沿用已有密码；允许会员中心地址与登录账号相同但备注不同的账号共存，`xiumi.run` 新增可选 `portalLoginLabel` 按备注区分同名账号，旧请求保持兼容。
- 测试：DxCore 110 项（新增导出/导入往返、不含密码导入保留原密码、同登录不同备注副本保存与密码沿用、延迟启用登录按钮的浏览器拦截回归）、DxUi 63 项（新增复制后台账号与导出/导入按钮回归）、客户端烟雾 3×100、Python 16 项；`dev.py build/test/probe/plugin-check` 通过（DxCore 浏览器用例在 `DXB_XIUMI_BROWSER_TEST=1` 下执行）。未开启 PublishTrimmed，颜色只引用 `Tokens.axaml`。

## v1.9.74 · 2026-12-24

- 设置与更新新增「菜单设置」标签页：支持修改一级菜单名称（留空恢复默认名，最多 16 字）、新建/重命名/删除二级菜单分组（最多 12 个）、把页面归入或移出二级菜单、同级上下移动自定义排序、隐藏或显示页面（「设置与更新」入口固定显示不可隐藏）、恢复默认布局（先写入编辑区，保存后才生效）以及撤销未保存修改。
- 保存前校验空分组名、超过 16 字、同级重名与同组重名并给出明确提示；保存后顶部导航立即原位刷新并保持当前页面，布局持久化到本机数据目录 `ui_menu.json`；升级后新增页面自动追加到一级末尾，未知页面、重复项和非法分组归属自动修正。
- 顶部导航支持二级菜单分组：分组显示文件夹图标与下拉箭头，点击或按 Enter/空格/→ 展开子页面弹层，选中跳转并保持高亮；空分组或组内页面全部隐藏时不在顶部占位；若首项为分组则默认打开该分组第一页；macOS 原生菜单同步生成二级子菜单。
- 测试：新增 7 个 DxUi 用例，覆盖布局规范化与持久化往返、编辑器增删改排序与校验、设置页分组布局边界、顶部菜单分组打开子项与布局保存后实时刷新、macOS 原生菜单子菜单构建；DxUi 合计 62 项。颜色只引用 `Tokens.axaml`，未改动 RPC 契约、未开启 `PublishTrimmed`。

- 修复 macOS 打包后 Spotlight 出现多个大星网络工作台入口的问题。构建仅在系统临时目录生成一个 App，完成或退出时注销并清理临时应用，保留 DMG 安装包和发布校验材料。
- 清理本仓库旧版打包目录，更新安装说明，引导使用 DMG 替换应用程序中的现有版本。保留发布清单的二进制版本和 SHA-256 校验能力。

## v1.9.73 · 2026-12-24

- 图文同步网站后台升级为多账号：新增 `xiumi.portalAccounts`（备注、会员中心地址、登录账号、密码、启用状态、语言版本、目标公众号、目标分类），每个账号可独立设置语言与默认公众号/分类；配置结构升级到 v8，旧单账号配置自动无损迁移为首条账号并保留原加密密码。
- 每个网站后台账号使用独立持久化浏览器目录（`profiles/webportal-<摘要>`），切换账号关闭旧会话并清空文章导入准备态，避免串账号；密码使用本机 DPAPI 加密，保存空密码沿用已有密文，`xiumi.get` 只返回是否已设置，配置备份/恢复同步转换各账号密码且不写入明文；停用账号直接停止操作。
- 网站后台登录、打开文章管理、准备导入、确认导入、检查结果与调整分类全部按所选账号的会员中心、语言、目标公众号与分类执行，校验 iframe 域名属于该账号会员中心（兼容 `i.vip.webportal.top`）；接口新增 `portalAccounts` 与 `portalLoginAccount` 字段，旧客户端单账号请求保持兼容。
- 界面：图文同步页「网站后台与同步设置」单套表单替换为「网站后台账号」表格卡（备注/会员中心/登录账号/语言/目标公众号/目标分类/状态/密码），支持添加、编辑、删除、启用/停用与双击编辑弹窗，可保存多账号并显示当前选中的后台与语言；颜色只引用 `Tokens.axaml`，补 1080/1280 浅/深色布局回归。
- 测试：DxCore 108 项（新增 v7→v8 单账号迁移、多账号加密/空密码沿用/独立设置、独立 profile 与语言/分类浏览器流程、配置备份加密转换）、DxUi 55 项、客户端烟雾 3×100、Python 16 项；`dev.py build/test/probe/plugin-check` 通过。真实网站后台账号、验证码、中英文站点切换与公众号导入/分类仍需本机实机验收。

## v1.9.72 · 2026-12-23

- 图文同步专项 P7–P12 合并交付。配置结构升级到 v7 并自动迁移旧配置：新增秀米账号列表（备注、账号/手机号、启用状态、密码）与网站后台登录账号、密码、语言版本、后台静默运行选项；密码使用本机 DPAPI 加密，空密码保存沿用已有密文，`xiumi.get` 只返回是否已设置，配置导出、备份与跨机恢复同步转换秀米账号和网站后台密码，不写入明文。
- 秀米自动登录与图文列表：按秀米账号使用独立持久化浏览器目录（`profiles/xiumi-<摘要>`），自动填写账号密码、勾选登录协议并提交，已登录直接复用；密码错误读取页面提示，遇到验证码或按钮不可用停止并提示在浏览器人工接管，错误信息不包含密码。登录后进入「我的图文」，读取或按关键词过滤当前可见卡片，过滤无效链接并去重；刷新与切换账号清空旧列表，避免串账号。
- 网站后台操作：使用独立持久化浏览器目录（`profiles/webportal-<摘要>`），自动登录 `portal.jsp` 会员中心并进入企业网站文章管理，复用 `iframe#manageFramePage` 内容页并校验 `webportal.top` 站点域名；支持中文版与 English 语言选项，英文版尝试点击页面语言切换入口并如实提示结果；登录失败、验证码和异常会停下来提示人工处理。
- 公众号文章导入与分类：串联批量添加 → 公众号导入 → 选择公众号、目标分类、精确匹配完整标题并勾选，确认导入前再次核对 frame、文章 ID、选中状态和分类，提交后验证列表并防止重复导入；调整分类会实际点击「批量操作 → 修改 → 目标分类文字」，中英文分类按文字精确匹配，不写死位置；无法确认分类结果时明确提示人工核对。
- 界面与交互：图文同步页新增「秀米账号」表格与复用每日打卡的添加/编辑/删除/启停弹窗，新增「网站后台与同步设置」卡片（会员中心地址、登录账号、密码遮罩、语言下拉、目标公众号、默认分类、后台静默运行）；「登录并读取图文」一次完成登录与列表刷新；拆分「关闭秀米」「关闭网站后台」；同步状态提示验证码与人工接管。颜色只引用 `Tokens.axaml`，补 1080/1280 浅色/深色布局回归。
- 测试：DxCore 105 项（新增配置 v6→v7 迁移、凭据加密/沿用、配置备份转换，以及拦截页面下的秀米自动登录、错误密码不泄露密码、多账号独立目录、网站后台登录、文章导入与分类点击）、DxUi 55 项、客户端烟雾 3×100、Python 16 项；`dev.py build/test/probe/plugin-check` 与 `verify-release` 通过。真实秀米账号、网站后台账号、验证码、中英文切换与公众号导入/分类仍需本机实机验收。

## v1.9.66 · 2026-12-23

- 新增「图文同步」入口，连接秀米图文、微信公众号与企业网站文章管理，支持搜索、打开编辑器、定位组件、选择公众号、导入文章和调整分类。
- 支持使用独立持久浏览器登录；公众号发送、扫码授权与组件删除在浏览器确认，网站导入支持核对后提交及结果检查。按完整标题和账号匹配，防止重复提交。
- 新增可随配置备份恢复的同步偏好，兼容旧版本配置；优化顶部九个页面入口与浅色、深色双栏布局。
- 补充浏览器拦截页面流程、配置迁移、域名校验与 Windows 顶栏保留区布局回归。

## v1.9.65 · 2026-12-23

- 修复 `tools/update_smoke.py` 默认仍调用旧 `src/DxCore/bin/Debug/net10.0/DxCore.exe` 残留、导致本地版本停留在旧版的问题：默认优先使用仓库 `.work/artifacts` 的 Debug/Release 当前构建内核，其次 `DXB_WORK/artifacts` 与 dist 内（`workdir.DIST` / `.work/dist/DxWorkbench`）的 `DxCore`；都找不到时列出已检查路径并提示先构建或使用 `--exe`，保留 `--exe` 显式覆盖。
- 脚本入口改为 `main()`，新增 `tests/python/test_update_smoke.py` 6 个测试，覆盖显式 `--exe` 优先、开发构建产物优先、dist 回退、`DXB_WORK` 构建产物、缺失内核明确报错与缺失 `--exe` 返回码；Python 测试由 10 增至 16 项。
- 同步更新 README、架构分析与 Windows 发布手册中的命令说明；核对 v1.9.59 更新下载修复的 `MacUpdateTests` 断言（私有仓库附件 API、Range 续传、Content-Range 与 SHA-256 校验）保持通过；未改 RPC 契约、未开启 PublishTrimmed。

## v1.9.64 · 2026-12-22

- 「AI 应用 → AI 工具」新增提示词模板新建、读取、编辑与保存入口：通过 `ai.prompt.get` 载入完整字段，使用 `ai.prompt.save` 写入用户目录；保存后重新加载模板列表并选中刚保存的模板，内置模板 JSON 不会被直接修改。
- 模板编辑器支持 ID、名称、说明、类型、模型、温度、系统提示词、提示词、变量列表（变量名/显示名称/默认值/必填）与输出子目录编辑，可添加或删除变量。
- 保存前校验 ID/名称/提示词必填、类型仅限 `chat/image/video/audio`、温度为有效数字或留空、输出子目录拒绝绝对路径与 `..`、变量名非空且不区分大小写不重名；校验失败在编辑器内明确提示且不发起保存 RPC。
- 读取与保存按钮在忙碌时禁用并忽略重复触发；新增读取失败/保存失败提示与保存刷新失败提示；补充模板校验、读取保存、防重复与 1080/1280 宽浅/深色编辑器布局回归，DxUi 测试增至 53 项；未改 RPC 契约、未开启 PublishTrimmed，颜色只使用 Tokens.axaml。

## v1.9.63 · 2026-12-21

- 插件页面补齐表单提交校验：必填文本/密码/多行/选择/复选框及数字格式不合法时，直接列出字段名并阻止提交，字段下方同步显示错误，修改后自动清除。
- 提交、执行与刷新操作增加忙碌/运行中状态并禁用按钮防重复触发；步骤执行显示「进行中…」「已完成」「失败/已取消」及错误信息，失败状态标红。
- 插件表格无数据时在列表区域显示空状态提示；`plugin.pages` 声明错误与单页异常在页面顶部集中提示，页面列表同步标记「声明异常」，不影响其它页面加载。
- 补充插件表单校验、防重复提交、步骤执行状态、声明错误与空表格的 1080/1280 宽浅/深色界面回归，DxUi 测试增至 47 项；未改 RPC 契约、未开启 PublishTrimmed，颜色只使用 Tokens.axaml。

## v1.9.62 · 2026-12-20

- 新增「设置与更新 → 业务数据」1080/1280 宽浅色/深色界面回归，覆盖 MySQL 连接表单、TLS 选项、密码遮罩、五个操作按钮命令绑定、状态文案换行与冲突版本按钮显隐。
- 新增「设置与更新 → 配置备份」1080/1280 宽浅色/深色界面回归，覆盖备份密码、上传/刷新/分页/恢复按钮命令绑定、历史快照下拉、自动调整路径复选框与状态文案换行，DxUi 测试增至 42 项。
- 补充真实 MySQL 8 隔离测试库验收清单（保存/测试连接、首次同步与幂等、双向同步、冲突处理、断开与解除同步、加密配置上传、跨数据目录恢复及清理），明确当前尚未实机执行。
- 本次仅补充回归测试与验收文档，未改动业务/RPC 契约、未开启 PublishTrimmed、颜色仍只使用 Tokens.axaml。

## v1.9.61 · 2026-12-19

- 新增 MySQL 数据库完整配置备份与恢复，覆盖工作台设置、账号密码、AI 密钥、发布令牌、界面主题与提示词模板。
- 配置在客户端使用独立备份密码加密，保存历史快照，支持跨电脑预览恢复和恢复前本机配置备份。
- 支持保留新电脑的数据库连接并适配失效路径，恢复后刷新主题、提示词与计划任务。
- 优化 MySQL 来源 IP 被拒绝时的错误提示，补充数据库备份加密、分片、密码验证及跨设备恢复回归测试。

## v1.9.60 · 2026-12-19

- 解除 MineAdmin 在线同步依赖，保留本地资料库、附件、素材和离线 ZIP 导入导出，兼容历史资料索引与文件。
- 新增本地 SQLite 业务数据库，商品、SKU、供应商和成本历史具备独立数据结构，支持离线使用。
- 设置与更新新增「业务数据」，支持配置自有 MySQL 数据库、测试连接、双向同步及冲突版本选择，数据库密码存储在本机加密凭据中。
- 完善旧配置兼容、本地业务数据保护与 RPC 契约，Mac 和 Windows 共用同一业务内核。

## v1.9.59 · 2026-12-19

- 修复 macOS 私有 GitHub 仓库在线更新下载返回 404 的问题，使用带鉴权的发行附件 API 下载二进制安装包。
- 修正 DMG 优先选择、下载断点与完整文件响应处理，校验附件大小及发行版提供的 SHA-256。
- 下载失败或取消时清理界面进度状态，补充附件 API、续传和缓存校验回归测试。

## v1.9.58 · 2026-12-19

- 修复 macOS 从 Finder 启动工作台后「一键打包」找不到 dotnet 的问题，自动查找用户目录、DOTNET_ROOT 和常见 macOS 安装位置中的 .NET 10 SDK。
- 打包前校验 SDK 与 global.json 的兼容性，编译全过程使用同一个 SDK，增加 Finder 精简 PATH 和旧运行时回归测试。

## v1.9.57 · 2026-12-19

- 重做「发现新版本」弹窗：新版本/当前版本/安装包大小改为顶部摘要栏，更新说明按标题、段落和列表渲染并去掉原始 Markdown 符号，说明区固定最大高度可滚动，支持 Esc 关闭，不再把整段说明居中堆在一个纯文本框里。
- 「设置与更新」页的更新进度条改用工作台主色绿色，替代系统默认的蓝色进度条。
- 补充更新弹窗浅/深色渲染与进度条主色回归断言，DxUi 测试增至 38 项。

## v1.9.56 · 2026-12-19

- 「产品图管理」页把「管理文件夹」路径下拉与操作按钮压缩为紧凑工具条，移到页面标题右侧的页头空白区；移除页面顶部原管理卡片，下方文件夹与图片工作区整体上移约 90px，留出更多浏览高度。
- 新增 1080/1280 宽浅/深色页头工具条布局回归：八个操作按钮保持单行、不遮挡标题与全局刷新按钮，且工作区起始位置满足高度上限，DxUi 测试增至 36 项。

## v1.9.55 · 2026-12-19

- 优化标签页选中态配色：「设置与更新」「AI 应用」等页签改为深绿实底配白字，悬停时保持深色实底并加深，不再变灰底或出现低对比文字。
- 新增选中态与悬停态在浅色/深色主题下的对比度回归测试，DxUi 测试增至 34 项。

## v1.9.54 · 2026-12-19

- 安装更新时新增独立状态窗：Windows 替换脚本弹出「安装更新」进度窗，按「等待程序退出 → 替换文件 → 校验更新文件 → 重启工作台」更新进度条与状态文字；失败时提示查看更新日志，界面创建失败则自动跳过，不影响替换流程。
- 「设置与更新」页增加更新进度条（检查、下载、安装与校验状态可见），安装确认前不再提前显示底部「正在安装…」；补充 1080/1280 宽浅/深色布局回归断言，DxUi 测试增至 32 项。

## v1.9.53 · 2026-12-19

- 任务中心新增关键词搜索（任务名、ID、结果、错误）与状态筛选（全部/运行中/失败/已取消/已完成），并在任务行展示来源模块与任务 ID；筛选计数、空状态提示与「清除筛选」同步，清理历史按全量记录判断，保留运行中取消、历史选中详情与事件刷新兼容。
- 补充搜索/状态筛选组合与计数空状态回归断言，以及筛选激活态在 1080/1280 宽浅/深色下的布局断言，DxUi 测试增至 30 项。

## v1.9.52 · 2026-12-18

- 修复 macOS 提交发布页「更新」无法读取 Git 提交的问题，使用系统原生 Git 执行源码检查和快进拉取。
- 补齐 GUI 启动时的 Git 路径查找，准确显示命令失败及超时信息，保留本地未提交改动。
- 修复发布清单 Git 路径在 macOS 符号链接目录下的规范化校验。
- 增加含中文与空格路径的真实 Git 仓库拉取回归，覆盖更新、已是最新和读取失败。

## v1.9.51 · 2026-12-18

- AI 应用新增「AI 工具」标签页：列出已有提示词模板（文本翻译、主题海报等），按模板变量生成输入项并校验必填项，运行调用 `ai.prompt.run`，展示流式文本结果或生成文件并支持打开；模板仍由后端 `prompts` 目录管理。
- 补充提示词模板解析、必填变量拦截与 1080/1280 宽浅/深色布局回归断言，DxUi 测试增至 29 项。

## v1.9.50 · 2026-12-18

- 标注画布的选中框/控制点与删除角标颜色迁移到主题令牌（新增 `MarkAccentBrush` / `MarkBadgeBrush`，浅色/深色成对），去掉界面控件色硬编码；标注工具色板与实际成图颜色保持不变。
- 补充图片批处理窗口与任务中心在 1080/1280 宽、浅色/深色下的布局回归断言（操作区不越界、底部按钮不裁切），并实机补验深色单行标题栏的系统按钮显示。

## v1.9.49 · 2026-12-17

- Windows 主窗口参考 WorkBuddy 改为单行标题栏：扩展客户区让导航菜单直接成为系统标题栏，去掉系统标题栏与页面导航上下两行叠加；保留系统最小化、最大化、关闭按钮与窗口拖动，支持双击标题栏切换最大化。
- 顶栏右侧预留系统按钮热区，收紧导航项左右留白，1080 宽最小窗口下 8 个页面入口和 3 个操作图标仍全部可见；macOS 继续使用系统原生菜单栏，不受影响。
- 补充标题栏扩展属性与系统按钮热区布局的 UI 回归断言。

## v1.9.48 · 2026-12-16

- 顶部导航参考 WorkBuddy 改为贴顶扁平白色菜单条：去除悬浮圆角卡片与阴影，品牌星标加细竖线分隔，导航项收紧间距与字号，选中态改为浅绿圆角底配绿色文字和底部细线。
- 明暗主题同步新增导航选中态令牌，调整顶栏悬停色与右侧图标按钮尺寸，页头内容区上边距随之收紧。

## v1.9.47 · 2026-12-16

- 升级整体视觉体系：暖白纸面渐变背景与松绿主色，明暗主题同步适配；统一卡片圆角、柔和投影、字号层级与控件对比度。
- 顶栏改为悬浮胶囊样式，加入品牌星标与选中指示条；页头增加主色竖条，状态栏增加版本胶囊；同步优化按钮、输入框、表格、标签页和空状态样式。

## v1.9.46 · 2026-12-16

- 修复 `tools/dev.py` 在 PATH 中的 dotnet 缺少 .NET 10 SDK 时仍优先选用、导致 build/test/probe/plugin-check 启动失败的问题；现在优先选择包含 .NET 10 SDK 的 DOTNET_ROOT 或本机安装，找不到时再回退 PATH。
- 修复 `tools/release_manifest.py` 在 git 不在 PATH 时无法记录或校验发布清单的问题（make_installer / publish_release 会因此失败）；现在支持 `DXB_GIT` / `GIT_EXE` 指定，并自动查找 PortableGit。补充 Python 单元测试。

## v1.9.45 · 2026-12-15

- macOS 的页面入口移至屏幕顶部系统菜单栏的「工作区」，Windows 的页面入口移至窗口顶部。
- Mac 安装包补齐验证码识别模型，打包时验证模型能够在本机架构上加载。修正 Mac 上的组件修复提示。

## v1.9.44 · 2026-12-15

- 将八个页面入口移到底部，主工作区域使用整个窗口宽度。
- 当前页面在底部高亮，支持方向键切换。主题、运行日志和数据目录集中在右下角。
- 产品图管理保留工作区看板、图库内切换和返回看板入口。

## v1.9.43 · 2026-12-15

- 产品图管理先显示工作区卡片，支持自定义名称、管理多个文件夹、按名称或路径搜索、上移和下移排序。
- 点击卡片进入对应图库，可在顶部切换工作区或返回看板。之前登记的文件夹归入「默认工作区」。
- 删除工作区只移除登记，磁盘上的图片与文件夹保留。切换图库时丢弃上一工作区尚未返回的读取结果。
- 修复 macOS 安装包的签名顺序，完整校验内含的 Playwright 驱动。

## v1.9.42 · 2026-12-14

- 产品图管理新增"图片批处理"窗口：多选图片/文件夹、递归统计、四档预设、自定义长边/质量/目标体积和跳过小图。
- 本地 JPEG 自适应压缩，校正照片方向、透明图白底；原图保留，输出目录结构保持，同名文件自动编号。
- 接入有界任务队列、进度与取消；坏图单独记录，取消后保留已输出文件和处理报告。
- 新增 imagebatch.preview/run 契约、前后端共享结果定义和使用说明，以及方向/碰撞/取消/界面布局回归。

## v1.9.41 · 2026-12-14

- 修复 `FailedMainWriteDoesNotPublishNewShards` 回归测试在 Windows 上的平台兼容问题：配置文件 rename 失败时 Windows 抛 `UnauthorizedAccessException`、Unix 抛 `IOException`，断言改为同时接受两种异常，保留「失败时不发布分片」的核心校验。

## v1.9.40 · 2026-12-13

- 接入 MineAdmin 文档素材与完整离线资料库。
- 补齐 CHANGELOG（此前版本已发布，文档段落缺失）。

## v1.9.39 · 2026-12-13

- 长任务改为 4 个执行槽、32 项等待队列，增加模块并发额度；排队任务可查询、请求取消，队列满明确返回 busy。
- 打卡、商品设置和常用任务启动响应增加明确 DTO，保留原 JSON 字段；重新生成客户端代理和 API 文档。
- RPC 生成器保留接口默认值与 64 位整数，避免配置迁移默认预览被错误生成为执行。
- 增加单文件配置迁移预览、备份及回滚接口；迁移后停止分片双写，回滚保留迁移后的最新设置，默认不自动迁移真实数据。
- 图库与发布 VM 按职责拆分，静态 UI 探针支持 partial 源文件；打卡、商品页面消费生成的响应类型。
- 发布取消等待真实终态；步骤进度 100% 不再提前显示整个任务成功，缺少最终结果不再冒充完成。
- 新增调度并发/排队、配置迁移/回滚/恢复、协议兼容、发布状态与 partial 探针回归。

## v1.9.38 · 2026-12-10

- 配置读改写使用统一锁，防止后台 AI 缓存覆盖打卡、店铺和更新设置；主文件改为原子替换，分片写入中断时优先使用完整主文件。
- 主配置损坏时从完整分片恢复；主文件保存失败时停止分片写入。
- 修复任务中心重连后不再刷新、同一连接重复订阅，以及旧 RPC/主题订阅未释放；页面并发加载合并。
- 修复非法协议数据或异常事件订阅中断客户端读取；已完成任务不再接受取消，主要业务在开始外部操作前检查取消状态。
- 商品下载、诊断与登录共用浏览器 profile 互斥；任务中心取消可传入下载和手动登录循环。
- 移除打卡、商品页重复刷新按钮及任务/插件页重复标题卡；操作中禁用页头刷新。
- AI 刷新模型独立于保存和连接测试，保留未保存的设置；修复媒体输入框 Ctrl+Enter 误发对话、进度串到其它标签、部分流式回复丢失。
- 新增配置并发/故障恢复、取消/互斥、连接生命周期和界面交互回归。

## v1.9.37 · 2026-12-10

- 统一全局按钮的水平/垂直居中、字号、点击尺寸和焦点状态；深色勾选、半选、悬停与禁用状态使用高对比配色。
- 消息、确认、输入与账号弹窗统一留白、标题和操作区；多行输入支持 Ctrl+Enter 确认、Esc 取消。
- 输入框、下拉框、表格行与提示文字统一对齐和明暗配色；修复输入焦点底色突变及图片菜单切换主题后颜色不更新。
- 每日打卡、商品下载和设置页操作栏支持换行，缩窄窗口不再截断操作按钮；图片修图工具栏补齐换行间距。
- 新增真实控件渲染回归，覆盖 8 页、设置/AI 子标签、修图侧栏、两种主题和窗口宽度，接入 tools/dev.py test 与 CI 截图产物。

> 本机执行 macOS 原生窗口检查和隔离渲染回归；Windows 原生窗口及远程 CI 尚未运行。

## v1.9.36 · 2026-12-10

- Windows 更新改为网络流式读取，实时字节进度，支持读取超时与取消；任务快照恢复漏收事件后的完成状态。
- 更新下载与校验互斥，进行中禁止清缓存和安装，失效缓存不再显示可安装。
- 发布页面移除固定版本示例；未选择有效源码时禁用编辑，刷新保留发布草稿。
- 版本统一由 version.json 驱动程序集、构建和发布；发布前校验源码摘要、内置版本与产物哈希。
- 新增 task.snapshot/update.state，完善关键响应 DTO、任务取消与客户端回调隔离。
- 修复页面探针漏报失败；新增完整模块登记和更新下载回归。
- 新增 tools/dev.py、Windows/macOS CI、插件页面/长任务模板和 AGENTS.md。

> 本版源码检查在 macOS 上执行；Windows 实际更新安装、真实窗口浅深色以及远程 CI 运行需另行验收。


版本号唯一维护源是 `version.json`；这里按版本倒序记录对外可见的改动，
`tools/publish_release.py` 会自动把对应版本段落放进 Gitee 发行版说明。

## v1.9.35 · 2026-12-09

### 文档：架构现状更新；清理三处历史瑕疵

- 更新《架构分析与二开方案》：头部现状同步到 v1.9.35（112 方法全 typed、8 页、配置分片），新增第八节「架构健康自检」，记录六层审查结论、验收基线、关键设计与已清理瑕疵。
- 修正 `agent-workflow.md` 里过时的 `RegisterAll()` 写法为 `ModuleHost.Add<T>()`。
- 清理三处非阻断瑕疵：RPC 注释里 P0/P1「任务能力待接入」改为现状描述；`Jobs.Run` 的 `Active.Remove` 从 4 处收敛到 `finally` 唯一出口；删除 `PlaceholderPage` 死代码（页面文件、DataTemplate、VM）。
- 验证：全解决方案编译 0 警告 0 错误；单测 14/14；selftest exit 0；ui_tree 8 页；ui_verify 8 页 + 断言 PASS。

## v1.9.34 · 2026-12-09

### 修复：模型下拉重影；移除「全能助手」页

- 修复 AI 页模型下拉点击展开时的重影：5 个模型下拉（对话框 1 + 模型与余额 4）从可编辑改为纯选择，避免内部文本框与选中项双层渲染；当前模型若不在列表中仍会自动补入，不丢自定义值。
- 移除左侧导航「全能助手」页（含页面与 VM 文件）；后端 `toolbox.*` 方法保留，不影响任务中心与插件。导航从 9 页减为 8 页。

## v1.9.33 · 2026-12-09

### 优化：任务中心中文化 + 历史清理；AI 应用修重影、媒体模式支持上传文件

- 任务中心：任务名（`update-check`→检查更新、`gallery-ai`→AI 修图 等）、状态（`done`→已完成 等）、结果摘要（不再倾倒原始 JSON）全部中文化；历史区新增「清理历史」按钮，后端 `task.clear` 一键清空内存与磁盘记录，不影响运行中的任务。
- AI 应用：修复对话模型下拉重影（去掉会与选中值叠加的 PlaceholderText）；图片/视频/语音三个模式各加「选择文件…」按钮，可选本地参考文件转 DataUrl 传给平台；语音模式支持仅凭参考音频生成（不填文本）。视频参考从原来误用图片路径改为独立字段。
- 方法数 112/112 typed（新增 `task.clear`）。

## v1.9.32 · 2026-12-09

### 调整：「设置与更新」页合并「关于」与「版本更新」两个页签

- 两个页签合并为「关于与更新」，并挪到最前（配置备份之前）；品牌信息、版本检查/下载/安装、本机文件路径、更新偏好与运行环境面板集中在一处。
- 纯前端布局调整，功能与绑定不变。

## v1.9.31 · 2026-12-09

### 新增：迁移文件（选来源 → 按原结构剪切进当前目录）

- 商品图下载页、产品图管理页各加「迁移文件…」按钮：选一个来源文件夹，预览文件数/体积/同名冲突后确认，
  把来源下的文件按原目录结构剪切进当前配置的输出文件夹 / 管理文件夹，用于换电脑后的数据转移。
- 后端 `files.preview`（同步预览）与 `files.migrate`（长任务，可取消）走同一份目录计划；
  同名文件默认跳过不覆盖，来源与目标相同/嵌套直接拒绝，空目录不建。方法数 111/111 typed。

## v1.9.30 · 2026-12-09

### 修复：AI 修图按钮报「未知方法 gallery.aiEdit」

- 根因：切 .NET 内核时该方法被标为「阶段 2」始终没注册，但前端按钮一直在调它；旧 Python 内核里有完整实现。
- 移植到 `src/DxCore/Gallery/GalleryAiEdit.cs`：SkiaSharp 按原图分辨率重画标记，原图 + 标记图双参考图，
  提示词附百分比位置说明，结果落回原图目录 `{原名}_AI.{ext}`（自动避开重名）。
- `gallery.aiEdit` 注册为长任务（109/109 typed），取消走通用 `job.cancel`；AI 能力层的 `image` 参数
  同时兼容数组（多参考图）与字符串（单参考图）。
- 前端强类型代理已重生成，多出 `GalleryAiEditAsync`。

## v1.9.29 · 2026-12-09

### 验证环节代码化：无头界面探针

- 前端新增 `--probe` 无头模式：起后端 → 逐页 `EnsureLoadedAsync` → 导出每页 Loaded/Status/Busy 与
  真实数据条数（账号/模型/任务/文件夹…）到 JSON → 退出，不建窗口/托盘、不截图、不点坐标。
- 新增 `tools/ui_verify.py`：`--page` 筛选、`--expect 'page.key>value'` 数据断言、退出码可被 CI 判定。
  改完功能用断言锁住数据，替代「开界面肉眼点一遍」。
- `docs/agent-workflow.md` 补上静态结构验证（ui_tree）与运行时行为验证（ui_verify）两层说明。

## v1.9.28 · 2026-12-09

### Agent 纯代码驱动闭环

- **通用 RPC CLI**：内核新增 `--mode call --method <name> --params <json|@file>`，直接复用 serve 的
  Handlers 调一次并输出带 `ok` 的 JSON（日志走 stderr，agent 可直接解析），失败带 `error.code`，退出码 0/1/2。
- **UI 语义快照**：新增 `tools/ui_tree.py`，静态解析 PageCatalog + axaml + VM，输出每页控件/文本/命令/绑定，
  `--page` 筛选、`--check` 用全项目符号并集做一致性断言——改页面不再靠截图肉眼验。
- **操作手册**：`docs/agent-workflow.md`，固化「加 RPC 方法 / 造页面 / 文本化验证」三步命令。

## v1.9.27 · 2026-12-09

### 清理六个二开摩擦点

- **视图 DTO 化**：`update.info/save/envInfo`、`storage.info`、`ai.get/save` 六个视图改为 typed record，
  删除强类型代理生成器的 `RESPONSE_SHAPES` 硬编码补丁；字段用 `[JsonPropertyName]` 锁死 snake_case，
  保持对外协议不变。schema 递归深度调到 3，`ai.get.models[]` 元素字段完整入册。
- **插件页面 UI**：表单支持 text/password/textarea/number/checkbox/select 六种字段类型，
  渲染插件 icon 与 config 摘要。
- **单测迁 xUnit**：10 例控制台 runner 迁到 xUnit（可 `dotnet test`，IDE 识别），
  新增 4 例硬取消覆盖，共 14 例。
- **工作流硬取消**：200ms 后台 watchdog 竞速，业务体不配合 Checkpoint 也能在 await 点停下。
- **文档同步工具**：`tools/docs_sync.py` 的 scan/merge/diff + 在线资料库同步流程手册，
  本地仓库为唯一源、不自动覆盖。
- **数据健壮性**：`tasks.jsonl` 追加后原子裁剪到 120 条；配置分片引入内容哈希基线，
  外部改 config.json 或分片任一侧都能生效，不再误吞。

回归：内核 168/168、打卡 20/20、存储 25/25、更新 26/26、单测 14/14、专项冒烟 15/15。

## v1.9.26 · 2026-12-08

### 新功能：架构完善剩余三项

- **强类型 RPC 代理**：新增 `tools/gen_rpc_proxy.py`，从 `--mode schema` 自动生成前端 `RpcGenerated.cs`
  （108 方法 / 76+ DTO，方法名 = RPC 名转 PascalCase+Async）；设置更新、AI 应用页已改用强类型 DTO，
  不再手写 JSON 字段解析。用法见 [`rpc-proxy.md`](rpc-proxy.md)。
- **插件带页面**：`plugin.json` 新增 `pages` 声明，`ctx.RegisterPage()` 可编程式登记；
  新增 `plugin.pages` RPC 与「插件页面」通用页（表格/表单/步骤三种渲染），插件可端到端加界面，
  不再只能扩后端。`sys.plugins` 旧字段保持不变。
- **配置物理分片**：配置按节写到 `<数据目录>/config/*.json`，与 `config.json` 双写；
  老用户无感（无分片目录走原路径），分片损坏或主文件较新时自动回退主文件，手改 config.json 不会被分片盖掉。
  新增 `config.shards` 查看分片状态。
- **.NET 单测**：新增 `tests/DxCore.Tests`（零依赖控制台 runner，10 例覆盖默认值/校验/分片往返/
  损坏回退/老配置兼容/RPC 契约/迁移链/密钥脱敏/双写），`dotnet run --project tests/DxCore.Tests`。

契约：模块 15 个、RPC 108 个（原 106 + `config.shards` + `plugin.pages`），全部 typed。

## v1.9.25 · 2026-12-08

### 新功能：二开扩展点补齐

- **任务中心**：左侧新增「任务中心」页，所有长任务统一列表、取消、看历史与详情；
  后端新增 `task.list/history/detail/cancel`，任务历史落 `tasks.jsonl`（内存环形 100 条）。
- **工作流编排**：新增 `WorkflowRunner`，支持命名 Step、Retry、Checkpoint 和结果落盘，
  浏览器 / AI 任务可直接复用，不用各写一套进度与取消。
- **AI 应用模板**：新增 `ai.prompt.list/get/save/run`，提示词写成 JSON 模板即可加新 AI 小工具，
  支持 `{{变量}}` 替换；内置翻译 / 海报两个示例，用户模板放 `%APPDATA%\DailyCheckin\prompts\`。
- **前端强类型 RPC 代理**：新增 `RpcTyped`，页面不再手写 JSON 字段解析。

### 优化：浏览器能力原语化

- `IBrowserCapability` 瘦身为生命周期接口（打开 / 状态 / 关闭 / 拿会话）；
  新增 `IBrowserSession` / `IBrowserPage`，提供跳转 / 取标题 / 执行脚本 / 截图 / 下载图片 / 等待 / Cookie。
- 兑换码 / 闲鱼 / 搬方的业务实现从能力层搬回 `ToolboxModule`，新增浏览器任务不用再改能力接口。
-  RPC 方法总数 98 → 106（全部契约化），模块 14 → 15。

## v1.9.24 · 2026-12-08

### 优化：开发文档页 Markdown 排版

- 表格渲染成对齐的框线表（中英文混排按全角两列计算，超宽单元格自动折行）
- 无序列表改圆点、有序列表保留序号、引用画竖线、代码块带语言标记
- 整行加粗渲染成小标题，行内标记与 YAML frontmatter 清理

## v1.9.23 · 2026-12-08

### 优化：开发文档页标题与正文排版

- 左侧文档清单改为中文友好名（Windows / macOS + 用途），按手册目录顺序排
- 正文 `**加粗**` 不再裸显：整行加粗渲染成 `▍` 小标题，行内标记去掉
- 去掉反引号 / Markdown 链接标记，分文档开头的 YAML frontmatter 不再显示
- 顶部同步提示文案改通顺

## v1.9.22 · 2026-12-08

### 新增：开发文档页（本地看 + 在线维护）

左侧导航新增「开发文档」页，设置页「提交发布」也加了跳转按钮。
本地可直接读合并手册与仓库里的 8 份分文档，支持全文搜索和「下一个」跳转；
顶部按钮一键打开资料库在线文档（在线查看 / 搜索 / 下载 md / 直接改）。
开发文档以后以资料库为准，本地手册从仓库 skills/ 合并，改完记得同步回去。

## v1.9.21 · 2026-12-08

### 稳定性：崩溃有日志、不会双开、日志不再无限长

这一版没有新功能，全是排查问题和长期运行相关的加固。

**崩溃会留痕。** 之前内核或界面一旦出现未捕获异常，进程会直接消失：界面只是
「闪一下没了」，内核则表现为界面提示「后端已断开」，日志里什么都没有，只能靠猜。
现在两端都挂了兜底，异常和堆栈会写进同一份 `app.log`，界面侧的行前面带 `[UI]`。

**不会开出两个程序。** 以前重复双击会起第二个界面和第二个内核（两个托盘图标、
两套日志），更新时还可能两个进程同时跑替换脚本。现在第二次双击只会把已经在跑的
那个窗口从托盘翻出来。

**日志会自己滚动。** 常驻程序天天写，`app.log` 以前只增不减。现在超过 5MB 就滚一份
`app.log.1`（只留一份），界面上看日志也改成了流式读最后 N 行，日志很大时不会再卡一下。

## v1.9.20 · 2026-12-08

### 修复：从 1.9.17 及更早版本升级上来，计划任务会静默失效

1.9.18 删掉 Python 内核后，安装器会把老的 `DailyCheckin.exe` 清掉，但老版本建的
计划任务（`\DailyCheckin\DailyCheckin`）还指着它。到点任务启动失败（0x80070002），
界面上看不出任何异常，等于打卡悄悄停了。

现在内核启动时会自检一次：任务在、但它要执行的文件已经没了（或者指的不是当前这个
程序），就按现有设置重建任务。日志里会留一行 `task-target: ...`。

> **升级须知**：1.9.17 及更早的版本**不能**用界面上的「检查更新」升上来 ——
> 那几版的更新器还按 Python 时代校验包内容（必须含 `DailyCheckin.exe` 与
> `_internal\onnxruntime`、`cv2`、`numpy`），而 1.9.18 起的包里已经没有这些，
> 会报「分卷解压后找不到 DailyCheckin.exe」或「环境包解压后缺少验证码依赖」。
> 这些机器请直接下载 `DailyCheckin-1.9.20-Setup.exe` 手动安装：配置与账号都在
> `%APPDATA%\DailyCheckin`，覆盖安装不会丢。

## v1.9.19 · 2026-12-08

### 内部重构：所有业务域都改成模块，98 个方法全部有契约

`release.*`（1267 行）、`checkin.*`（1921 行）、`gallery.*`（438 行）、`ai.*`（378 行）、
`mac-update.*`（582 行）、`storage.*`（199 行）、`shop.*`（198 行）、`sys.*`（73 行）、
`config/log/job.*`（108 行）原来是「一个 static 类管到底」：配置读写、目录猜测、跑外部进程、
页面操作、上传、git 全挤在一起，改一处要往下翻八百行。现在都按 `update.*` 的样式拆成
目录 + `IDxModule` + typed 契约，**方法名与返回字段一个没改**，前端一行没动
（只有 AI 生成页的 duration 改成传数字，见下）。

- `Release/`（P7）：module / project-source / toolchain / version-writer / build / publish / git / skill-doc
- `Checkin/`（P8）：module / config / login-flow / signin-flow / runner / captcha / scheduler / json-help
- `Gallery/`（P9）：module / config / scan / file-ops
- `Ai/`（P10）：module / settings / jobs / generate
- `Shop/`（P11）：module / settings / jobs
- `Storage/`（P12）：module / migrator
- `MacUpdate/`（P13）：module / settings / feed / check / install
- `Sys/`、`Log/`、`Tasks/`（P14）：基础设施三件套
- `Config/` 补齐 config.get / save / export / previewImport / import（原在 CoreDomain）
- **98 个方法全部 typed**（schema 里 typed 从 32 涨到 98，100%），
  `Domains/` 只剩组装入口一个文件，再没有 `static Register()`

拆分后仍保留原有语义：打包与上传共用一把互斥闸门、打卡全量跑用命名互斥量防重入、
验证码失败换一张但「密码错误」立刻停手；产品图删除只走回收站，改名成功后备注跟着挪；
商品设置的脏数值只跳过该字段、不毁掉整次保存；存储迁移失败会把已写文件删干净；
配置保存时前端回传的空密钥一律按「没改」处理。

顺带修了两处：

- `Shop` 抓取器类改名 `ShopScraper` —— 它和新的 `DxCore.Shop` 命名空间同名，
  C# 会优先把 `Shop.Xxx()` 解析成命名空间，编译不过。（`Job` 类同理，任务模块的
  命名空间叫 `DxCore.Tasks`。）
- AI 视频生成的 `duration` 原来从界面传的是字符串，后端 `TryGetValue<double>` 永远失败，
  等于这个参数从来没生效。现在前端解析成数字，typed 契约按 `double?` 接。

### 修复：更新通道支持本机令牌访问受保护发行版

发行版仓库转为受保护仓库后，匿名访问会失败。更新器支持在本机「访问令牌」中配置用户自己的只读令牌；未配置令牌时不再自动回落到任何内置凭据，而是提示到发行版页面手动下载或配置自己的令牌。自 v2.4.16 起该旧共享令牌已彻底移除。

### 修复：计划任务显示「上次运行 11/30/1999」

计划任务从未运行时，Windows 给的 `LastRunTime` 是 `11/30/1999 00:00:00`。原判断
`value.StartsWith("1999")` 对美式短日期永远不成立，界面上就出现了 1999 年。
现在按「值里含 1999 / 1899 / 1601」判定，显示成「从未运行」。

## v1.9.18 · 2026-12-08

### Python 内核彻底下线

上一版把 `update.*` 全部迁进 .NET 之后，Python 那套过渡内核（`DailyCheckin.exe`，
9.2k 行）就只剩一个空壳：界面不再转发任何方法过去，它启动起来也没活干。这一版把它
整个删掉，仓库里只留 `version.py` 给打包脚本用。

用户能看到的变化：

- **安装包与更新包都小了一圈**。发布目录从 970 个文件 / 626MB 降到 568 个 / 288MB，
  代码包 78MB（原 240MB 分五卷）。原因是不用再带一份 Python 运行时、pyinstaller
  解出来的 `_internal` 和 `onnxruntime` / `cv2` / `numpy` 的重复副本。
- **启动少一次进程**。以前界面起来后会先拉一个 Python 内核挂着，现在只有 `DxCore.exe`。
- **浏览器驱动和内核天然对齐**。node 从 NuGet 里的 `Microsoft.Playwright` 包直接取
  （v22.20.0，82MB），不再复用 Python 环境里那份，不会再出现「驱动和 node 版本对不上」。

需要重新下载运行组件：环境包版本从 `v1` 升到 `v2`。内容换成界面依赖的 .NET /
Avalonia 运行时 + node 驱动 + 验证码模型，合计约 195MB，压缩成单卷 81MB（原来五卷
约 240MB）。装新版时如果本地还是旧环境，安装向导会自己拉一份。

### 顺手修掉的

- **环境版本号只有一个来源**。以前 `AppInfo.EnvVersion` 是写死在 C# 里的常量，
  `build_info.json` 里的 `env` 由 `version.py` 写入，改一处漏一处就会出现「代码要 v2、
  实际读成 v1」。现在内核直接读程序目录的 `build_info.json`，源码里只留兜底常量。
- **环境清单不再手工维护**。`tools/make_env.py` 打完包顺手写
  `release/setup/environment-manifest.json`（含 sha256 / size），
  `tools/publish_env.py` 上传后回填下载地址；`make_installer.py` 见到空地址会直接报错，
  不会再打出一个「装完下不到环境」的安装器。
- **安装向导的完整性检查跟上新结构**。原来查 `_internal\onnxruntime` / `cv2` / `numpy`
  三个已不存在的目录，现在只查 `_internal\playwright\driver\node.exe`、
  `_internal\ddddocr\common_old.onnx` 和两个 .NET 核心文件。
- **便携版的 `get_env.ps1` 改成公开直链下载**。它原来走 Gitee 的
  `/attach_files/<id>/download` 接口，实测匿名访问返回 401，等于便携包永远补不上
  运行组件。现在直接下 `releases/download/env-v2/...part1of1.zip`（单卷），下完校验
  体积再解压，完整性检查也从 `onnxruntime` / `cv2` / `numpy` 换成 node 驱动 + 验证码
  模型 + `Avalonia.Base.dll`。实测在空目录里跑一遍：220 文件 / 194.7MB 全部就位。
- 清掉内核与替换脚本里所有 Python 环境变量（`PYTHONPATH` / `PYTHONIOENCODING` 等）
  的设置与清理代码——已经没有 Python 进程需要照顾了。
- **装新版时把旧版的 Python 残留删掉**。老安装目录里那套 `_internal`（Python 运行时、
  `playwright` 包的 `.py` 源码、`onnxruntime` / `cv2` / `numpy`）约 300MB，1.9.18 起
  用不上了。安装向导只删明确列出的旧文件与旧目录，`driver\node.exe` 和验证码模型
  一律不碰，中途失败也不会把环境弄坏。实测本机 615MB → 288MB。

## v1.9.17 · 2026-12-08

### 修掉：上传/打包跑完了，进度条也满了，标题还写着「上传中」

脚本其实早就结束（发行版附件已经传上去，下面一行「已上传到 Gitee 发行版」也出来了），
可进度条上面那行字一直停在「上传中」，看着像还在跑。

原因是**两条投递路径的先后顺序不保证**：进度事件由读线程投递给界面，而「作业完成」
的回调由同步上下文投递，两边都要经过界面线程的队列。最后那条进度（`phase=upload`）
如果比完成回调晚一步落地，就会把已经写好的「上传完成」重新盖回「上传中」——进度条
停在 100%，字却永远倒退不回来。

两处一起改：

- 进度落地时再看一眼「当前等的还是不是这个作业」，作业已经收尾的迟到事件只补日志、
  不动进度；
- 收尾文案交给事件自己带（`done` 到 `total` 就显示「上传完成」/「打包完成」），
  这样即便它比完成回调晚到，写出来的也是同一个「完成」，不会再倒退。

「更新源码」走同一套逻辑，一并修好。

顺手修了个会让人误会的小地方：点「一键上传」时确认框里的版本号取的是输入框里
「下一个版本」，而实际发出去的是 `version.py` 里的版本，两者差一版（发 1.9.16 却问
「把 v1.9.17 发到…」）。现在确认框直接显示真正要发的版本。

## v1.9.16 · 2026-12-08

完善底层架构

## v1.9.15 · 2026-12-08

### 内核重构：给二开打地基

这一版界面几乎看不出变化，改动都在内核结构上，顺手修掉了两个藏得比较深的问题。

- **修：部分设置保存后不生效**。带下划线的参数（比如每页条数）界面显示保存成功，
  重开却回到默认值——参数名两种写法没对上。现在绑定时自动兼容，两种写法都能落到同一个字段。
- **修：配置文件结构被污染**。生成默认配置时把各分区的字段平铺到了顶层，商店账号、
  工具箱地址这类键跑到了错误位置，`gallery` 与 `ai` 两个分区还撞过名，模型名被写进了
  错误的分区。现在加了结构迁移（schema v3），旧配置读入时自动清理错位键，
  迁移前会留一份 `config.bak-schema*.json` 备份。
- **契约层**：98 个 RPC 方法里 32 个（工具箱、配置、插件、更新等）已收进强类型契约，
  参数类型和必填项在入口处校验，出错返回具体是哪个字段不对，不再是笼统的「调用失败」。
  其余方法走兼容通道，后续逐个迁移。新增 `--mode schema` 可导出完整接口结构。
- **在线更新换到 .NET 实现**：以前点「检查更新」要把随包的 Python 内核拉起来干活，
  现在 13 个 `update.*` 方法全部由内核自己实现，日常运行不再启动 Python 进程。
  下载、解压、校验、替换脚本的逻辑与原来逐条对齐（替换脚本一字未改），
  出错文案也保持一致。真机验证过：从 1.9.14 的包下载 85MB、解压 352 个文件、
  替换 970 个文件后自动重启。
  留了一条退路：设环境变量 `DXB_LEGACY_UPDATE=1` 可临时退回旧更新器，不用重装。
- **模块化**：内核按能力拆成模块（工具箱、浏览器、图片、AI、配置、插件），
  启动有明确顺序、收尾逆序关闭。以后加功能挂一个模块就行，不用再动主入口。
- **插件**：支持外部插件目录，第三方可以自己加方法；内置方法不允许被插件覆盖，
  单个插件出错只影响它自己。
- **构建**：日常清理不再删编译缓存，全量构建从 73 秒降到 25 秒左右；
  后端代码没改时直接复用上次的产物。

## v1.9.14 · 2026-12-07

### 两份技能文档合成一份《开发手册》

之前下载出来是两个技能目录、6 个 md，看着碎，翻起来还要来回跳。现在合成一份：

- 「skill 文档」把 `skills/` 下所有 md 拼成 **一份**《大星网络工作台-开发手册.md》放到文档目录，
  打开就是完整手册。
- 结构：一个标题做封面 → 目录（按 Windows 版 / macOS 版分组）→ 各章正文，章节间用分隔线。
  每份文档自己的大标题变成章节标题，其余标题整体降一级，层级不会乱。
- 细节：跳过 YAML frontmatter；代码块里的 `# 1) …` 这类注释不会被当成标题改坏。
- 旧版留下的两个技能子目录会自动清掉，桌面上不再同时躺两套。
- `release.skills` 返回值改为 `output`（手册路径）+ `sources`（并入了哪些技能文档）。

## v1.9.13 · 2026-12-07

### 文档下载目录可改，默认放桌面

上一版固定下到 `下载\DailyCheckin-skills`，还得自己去下载目录里翻。现在：

- 默认目标改成 **桌面\DailyCheckin-skills**，点完直接在桌面上就能看到，不用翻目录。
- 「源码与上传通道」里新增一行 **文档下载目录**：可手改路径、可点「选择…」挑目录、
  可「恢复默认」回到桌面；改过就记进配置，下次打开还是这个目录。
- 手改路径后不点「选择…」、直接点「skill 文档」也会按新路径下载，并顺手记住。
- `release.info` 多返回一个 `skills_dir`；新增 `release.skillsDir` 用于改/重置
  （传空串即恢复默认）。

## v1.9.12 · 2026-12-07

### 「skill 文件」改成「skill 文档」：下载而不是安装

上一版这个按钮会把开发技能装进 `~/.workbuddy/skills`，装上就改了本机技能库；文档更新后
还得再装一遍，而且装完提示「新会话生效」，看起来像没做成什么事。现在改成纯粹的「取文档」：

- 按钮改叫 **skill 文档**，点一下把仓库 `skills/` 下的 `SKILL.md` 与 `references/*.md`
  全部拷到 `下载\DailyCheckin-skills\<技能名>\`，拷完自动打开该目录。
- 每次先删同名子目录再整份拷，文档改名/删章节后下载目录里不会留旧文件。
- 「下载」目录不存在时退回用户主目录，macOS 下同样适用（`open` 打开）。
- 不再触碰 `~/.workbuddy/skills`，本机技能库保持原样。
- 按钮下方就地显示结果：`已下载 2 份开发文档（共 6 个文件）到 C:\Users\...\Downloads\DailyCheckin-skills`。

## v1.9.11 · 2026-12-07

### 修掉：点「更新」没反应 / 徽章被挤

「更新」点下去像没反应，其实后端在跑，只是两步都失败了：这台机器上没装 Git for Windows，
系统 PATH 里那条 `C:\Program Files\Git\bin` 指向早已删掉的目录，能用的 git 只有 WorkBuddy
自带的 PortableGit——桌面快捷方式启动的程序拿不到那条路径，于是 `git pull` 直接报「不是内部
或外部命令」。加上「失败信息写在页面下方的打包区、点完不滚下去看不见」，就成了彻底的静默失败。

- 后端自己找 git：先看 PATH，再看注册表外的常见安装位置，最后找
  `%USERPROFILE%\.workbuddy\binaries\PortableGit\versions\*`（cmd / mingw64\bin），
  找到后把目录插到进程 PATH 前面。真的一个都没有时给的提示是「没装 Git for Windows」，
  不再是含糊的「确认装了 git 并在 PATH 里」。
- 两个按钮下方加一行就地反馈：进行中、已是最新、拉到了哪几个提交、失败原因都在按钮下面，
  不用再往下翻。
- 「Windows」徽章那行改成栅格：徽章按内容自身宽度排，两个按钮靠右对齐，窗口窄的时候
  只压缩中间的渠道文字，不再把徽章挤变形。

## v1.9.10 · 2026-12-07

### 提交发布页：新增「更新」与「skill 文件」

开发机上的两个日常动作，以前每次都要切到终端敲命令，现在收进「源码与上传通道」那一行：

- **更新**：在选好的源码目录里跑 `git pull --ff-only`，把 Gitee 上的最新代码拉到本地。
  只做快进，本地有分叉或同一文件改过就明确报错（提示先提交/暂存），不会自动 merge
  把工作区搅乱。日志逐行显示 git 输出，完成后列出新增的提交，并自动重读版本号——
  仓库版本变了的话，「本次发布版本」会跟着重新建议。
- **skill 文件**：把仓库 `skills/` 下的开发技能复制到本机 `~/.workbuddy/skills`，
  新开一个会话就能直接用「Windows 版开发」「macOS 打包」这两份经验，不用再手抄命令。
  只覆盖同名技能目录，不动本机其它技能。

仓库新增 `skills/` 目录，随源码一起分发：

- `daxing-win-dev`：构建三步（build → make_release → make_installer）、覆盖安装、
  Gitee 发版与 3 个发行版的配额、作业号撞车、界面自测坐标偏移；
- `daxing-mac-dev`：`build_mac.sh` 逐段说明、codesign 与 `.playwright` 的坑、dmg、
  走 GitHub 的在线更新、launchd 定时任务、AES-GCM 配置加密。

内部：读 git 短命令的输出改走临时文件。Windows 上 `git` 是 cmd 下的 shim，会再拉起
真正的 git，孙进程继承管道后句柄迟迟不关，读管道会一直等——实测整个「更新」作业卡住
30 秒一条进度都没有。

内部：发版脚本重发同一版本不再静默跳过附件。`tools/publish_release.py` 新增 `--force`，
会把同名附件删掉重传；复用已有发行版时也会同步更新说明文字。此前重发同一个 tag 时
附件被判定「已存在」直接跳过，线上留的其实是上一次的旧包，而终端显示发布成功。

## v1.9.9 · 2026-12-06

### 修掉：上传跑完了，界面一直停在「上传中」

脚本明明已经结束（日志里连「跳过已存在附件」都打完了），进度条也满了，界面却一直
显示「上传中」，「一键打包」还是灰的——因为作业的完成通知没送到界面，界面就一直等着。

根因是**作业编号撞车**。内核在重启后作业号会从 1 重新数，而前端那张「还在等的作业」
表是按编号索引的：`update.check` 每 30 秒跑一次，上传又要好几分钟，两者很容易都叫 `j1`，
后登记的就把上传的等待顶掉了，上传的完成通知于是落到别处、被丢弃。

三处一起改：

- 内核作业号带上进程号（`j53401`），跨重启不会重名；
- 桥接转发 Python 内核的作业号时加世代前缀（`py1-j1`），Python 内核重启也不会撞；
- 界面等作业时顺手盯住内核：超过 25 秒没有进度、且内核报告已经空闲，就判定「其实已经
  跑完」，自动收尾并刷新，不再无限等下去；「取消」按钮也改成一定会停掉本地等待，
  就算内核那边早就跑完、取消请求没人应，界面也能立刻恢复正常。

另外，上一个任务没结束时再点打包/上传，会明确提示「上一个任务还在跑」，不再静默无反应。

## v1.9.8 · 2026-12-06

### 修掉：上传时报「文件大小已超出仓库附件配额：1 GB」

Gitee 每个仓库的发行版附件配额只有 1GB，老版本一直留着，几个版本之后新包就传不上去了。
现在「一键上传」会先清理旧发行版，**只保留最近 3 个**（当前版本 + 时间上最新的两个），
并且先删附件再删发行版——附件不删光，配额不会回收。

- 清理只发生在上传前，本地产物和 git 标签、代码历史都不动。
- 想多留几个可以传 `--keep-releases N`（默认 3）。
- 上传完成后会打印释放了多少配额，方便判断下次还能发几版。

### 调整：去掉「提交发布」页的构建日志卡片

那块日志框会把长行撑得很宽、和右侧文字叠在一起，看着乱；排错需要的信息本来就在
状态行里（哪一步失败、退出码、返回什么），完整日志也仍然落在 `%TEMP%\DxRelease\`。
页面同时去掉「清空日志」按钮。

## v1.9.7 · 2026-12-06

### 新增：设置里多了一个「提交发布」页签

发版以前要在三个脚本之间来回跑、手动改版本号、最后再去网页传附件。现在在
应用里点两下就完事，Windows 和 macOS 用同一套界面。

- 自动认平台：Windows 发 Gitee（`ldaxing/daxing-workbench`），macOS 发 GitHub；
  页签顶部直接显示当前平台与目标通道。
- 源码目录可选、可迁移：换盘符或换机器后重选一次即可，路径写进配置持久化。
- 版本号自动带：读 `version.py` 得到当前版本，下一个版本自动 +1 补丁位，
  也可以手改；版本描述一并写进 CHANGELOG。
- 一键打包：串的是仓库原有脚本 `build.py` → `make_release.py` →
  `make_installer.py`（mac 走 `build_mac.sh`），不另起一套发版逻辑；
  进度、当前步骤、日志都实时显示。
- 一键上传：源码包 + 安装包（mac 为 dmg）一起发，可选把运行环境分卷
  一起传到 `ldaxing/huanjing`，已存在的附件自动跳过。
- 产物目录按 `tools/workdir.py` 的规则解析（`DXB_WORK` → 非 C 盘
  `<盘符>:\DxBuild` → 仓库 `.work`），「打开产物目录」不会再指错地方。

### 修掉：打包卡在「1/3」不动

单文件内核下，venv 的 `python.exe` 会再拉起一个真正的解释器（孙进程），
它往继承来的匿名管道写第一个字节就永久阻塞——日志一行不出、子进程 CPU 为 0、
界面一直停在第一步。现在 Windows 走 `cmd /s /c "... > 日志 2>&1"` 再增量读
日志文件，macOS 继续用管道；顺手在 `%TEMP%\DxRelease\` 留一份完整构建日志。
取消或超时时按进程树整体收掉，不再留 `dotnet` / `pyinstaller` 孤儿。

## v1.9.6 · 2026-12-05

### 新增：可以在 macOS 上构建运行（Windows 行为完全不变）

同一份源码现在能打出 `.app` 和 `.dmg`。Windows 侧的发布流程、安装包、
自动更新一律没动，`core_smoke` 168/168 与改动前一致。

- 平台差异收在四个地方，公开接口签名一个没改：
  - 配置加密：DPAPI → AES-256-GCM + 本地主密钥（`MacPlatform.cs`）
  - 定时打卡：`schtasks` → `launchd`（`Scheduler.cs`）
  - 删图：`SHFileOperationW` → 移到 `~/.Trash`（`ImgUtil.cs`）
  - 用户目录：`%APPDATA%` → `~/Library/Application Support`（`StoragePaths.cs`）
- 后端查找按平台取可执行文件名（mac 上没有 `.exe`），内核在 `.app` 里
  放 `Contents/MacOS/backend/` 正好命中已有候选路径。
- 浏览器通道不再写死 `msedge`：mac 上装了 Edge 就用 Edge，没装退回
  Playwright 自带 Chromium。
- 新增 `build_mac.sh`（publish → 组装 .app → icns → ad-hoc 签名 → dmg）、
  `tools/make_icns.py`（不需要 Mac 也能生成 icns）、`docs/Mac版说明.md`。
- README 增加「十五、macOS 版：怎么打包、怎么验收」：前置条件、一条命令出包、
  Gatekeeper 放行、8 条验收清单、与 Windows 的差异表、常见问题。
- 暂不支持（mac 专属缺口）：复制图片到剪贴板、走 Gitee 的自动更新。

## v1.9.5 · 2026-12-05

### 产品图管理：标记可以选中、拖动、改大小、删掉了

- 画布右下角加了个小铅笔：点它才展开标记工具条（方框 / 圆形 / 箭头 / 画笔 + 颜色 + 撤销 / 删除），
  工具条最右边是叉号，点一下收起编辑区。不点铅笔时画布是只读的，不会误画。
- 画好的标记可以操作了：点一下选中（虚线框 + 八个白控制点），拖框内区域挪位置，
  拖控制点改大小（箭头拖两头、画笔整体缩放），选中时右上角出现红色叉号，点它直接删掉这一处；
  工具条上的垃圾桶也改成「先删选中的，没选中才整批清空」。
- 面板标题栏三个按钮（全屏 / 加宽 / 收起）换成一颗叉号，点一下直接关掉 AI 设计；
  底部那两个小图标（打开原图 / 保存修图设置）挪到标题栏右侧。要调宽度还是拖中间那道缝。
- 面板下半部分换了顺序：提示词输入框提到最上面，模型 / 尺寸选择挪到它下面，
  再下面是「开始修图」那一排；底部那句「在图上拖动画框…」的说明文字去掉。

## v1.9.4 · 2026-12-05

### 产品图管理：AI 设计面板按微信标注的样式重做

- 去掉面板顶部那块「原图预览」：原图本来就画在下面的画布上，留一块小预览纯属重复。
  图片的尺寸 / 格式 / 体积改成压在画布左下角的半透明小标签，不占版面。
- 「备注」输入框从面板搬到右键菜单（右键图片 → 备注…，弹框写、弹框存），
  面板里的位置让给画布。缩略图上的「备注」小角标照旧。
- 收起状态不再留 44px 窄条把手：收起就是彻底不占位，缩略图铺满整行。
  **默认就是收起状态**，要用 AI 设计时右键图片 —— 菜单第一项就是深色按钮样式的
  「✦ AI 设计」，点一下侧栏展开、并且用当前这张图直接开始改。
- 标记工具条参考微信图片标注：一排图标（方框 / 圆形 / 箭头 / 画笔）+ 四个颜色圆点
  + 撤销 + 清空，选中工具和颜色都有浅色底块，不再是一串文字单选按钮。
  新增「圆形」标记，界面画什么、发给 AI 的合成图就是什么（后端同步支持了圆圈）。
- 删掉文件夹列表底部那句「右键图片出菜单：打开原图 / …」的说明文字，
  菜单本身就在右键里，写一行小字占地方也用不上。

## v1.9.3 · 2026-12-05

### 产品图管理：AI 修图改成右侧面板，可加宽 / 全屏 / 收起

- 版面从「上浏览下修图」改成左右两栏：左边文件夹树 + 缩略图，右边整条 AI 修图区
  （预览、画布、备注、模型、提示词、按钮、标记工具条竖排），画布终于能占满整列高度。
- 面板右上角三个按钮（参考 WorkBuddy 的侧栏交互）：
  `全屏` 把浏览区收起、修图占满整个内容区；`加宽` 切到左右各一半；
  `收起` 收成 44px 窄条，只留一个向左箭头，点一下还原。
- 中间可以拖拽调宽（拖到 360–900px 之间会记住，切换页面回来还是这个宽度；
  加宽 / 收起 / 全屏状态同样会保留）。
- 窄列下重排了控件：管理文件夹拆成「按钮行 + 路径行」，搜索拆成「搜索行 + 筛选行」，
  并在窄宽度下自动换行，不再出现按钮被裁、文字竖排的情况。
- 画布空着时给一行「点左边的图片开始标记」提示；预览区固定 128px，选图后显示尺寸与体积。

## v1.9.2 · 2026-12-05

### 关闭与最小化改为收进系统托盘

- 点窗口的 × 或最小化，界面收进任务栏右下角通知区，进程和内核继续在后台跑
  （定时打卡、开机补跑不受影响），任务栏不再留窗口按钮。
- **只有右键托盘图标**才会出现菜单：`打开主界面` / `退出大星网络工作台`。
  左键单击图标直接恢复窗口；恢复时会先把最小化状态复位，不会回来只剩一条标题栏。
- 在线更新、系统关机/注销走的是同一个退出判断（`IsExiting`），不会被「关闭即收托盘」拦住，
  替换脚本仍能等到文件释放。
- 第一次收起时日志里会留一行提示，说明图标在托盘、右键才能退出。

## v1.9.1 · 2026-12-05

### 发布说明与安装向导健壮性

- 发行说明不再硬写「下载 Setup.exe」：安装包只有跑过 `tools/make_installer.py` 才存在，
  没打时改说「下载代码包 + 双击安装.bat」，避免说明指向不存在的附件。
- 安装向导在准备阶段拒绝 `Program Files` / `ProgramData`：本安装器是当前用户安装（不提升权限），
  装到需要管理员权限的目录只会以「无法写入运行组件」笼统失败，现在直接提示改到
  `LocalAppData\Programs\DailyCheckin` 这类用户目录。磁盘根、Windows 目录、非工作台的非空目录
  规则不变。
- 环境分卷下载单个给 30 分钟超时（原 15 分钟），失败自动重试两次并显示第几次尝试；
  慢速网络下不再因为一个分卷超时就要整个重装。已校验的分卷仍缓存在 `%TEMP%`，重跑只补缺的。
- 下载前先按分卷总体积估算所需空间（压缩包 + 解压副本 + 程序本体），空间不足直接报
  「约需 X GB，当前可用 Y GB」，不再等写到一半才失败。

## v1.9.0 · 2026-12-05

- 新增配置导入、预览和导出，兼容格式 1；完整备份敏感项需主动勾选，导入后本机加密，导入前自动备份。
- 适配跨电脑不存在的输出路径，商品图库随下载目录一起调整。
- 新增数据与缓存位置设置，复制并校验后切换，保留原始备份；支持清理受管理缓存。
- 整体采用中性浅深色界面、固定侧栏、统一间距与卡片样式；AI 对话采用中央画布与底部输入区，设置按备份、存储、更新、关于分组。
- 新增单 EXE 安装向导，可选择目录、桌面快捷方式；首次自动校验下载环境，兼容已有环境复用，卸载保留数据与个人文件。
- 修复单文件发布遗漏 .NET 浏览器 JS 驱动，避免安装后找不到 Playwright 驱动；复用环境中的 Node，驱动随代码更新。
- 修复数据路径在 Python 与 .NET 内核之间不一致、迁移中仍访问旧位置、导出路径跨用户失效的问题。

## v1.8.5（2026-12-05）

### 定时打卡、通信稳定性与双主题界面修复

- 修复新建计划任务不执行：.NET 内核支持 `--mode checkin`，当天成功自动跳过，`--force` 可重试；定时与手动任务同时触发时避免争用浏览器。
- 手动和定时打卡全部成功后均记录当天时间、成功账号数；部分失败不会误记为全部成功。
- 修复快速切页、并行读取数据时的通信写入失败，旧后端退出或迟到的消息不会影响新连接。
- 深色主题下的确认框、错误提示、输入框及账号状态颜色跟随主题；长消息可以滚动查看。
- 修复最小窗口下产品图页面的提示词、修图按钮和预览按钮重叠、裁切；长账号、日志和连接提示不再挤压其他控件。
- 定时任务创建失败会明确提示；账号编辑后启用数量及时更新。错误参数返回对应的可识别错误码。
- 修复验证码缩放精度：使用与 Pillow 一致的 22 位定点累加，避免边界像素及识别变体漂移。
- 完整构建补齐环境版本标记，并在发布校验中检查，避免显示未知环境或重复下载环境包。
- 增加定时打卡及前端并发通信回归工具：`tools/checkin_regression.py`、`tools/client_smoke.py`。

验证：Windows 10 x64 构建零警告、零错误；逻辑与浏览器测试 165/165、
业务冒烟 168/168、定时入口 18/18、前端并发 300/300、OCR 一致性 379/379。
六页浅/深主题、两种窗口尺寸及真实桌面启动通过；v1 环境上的真实代码升级、
依赖检查与重启通过，原环境文件逐字节保持。
PC 尚未配置业务账号与 AI Key，真实账号登录后的签到、商品下载和付费 AI 请求未验收。

## v1.8.4（2026-12-05）

### 按钮尺寸统一 + 去掉重复的状态信息

- 按钮几何尺寸收到一处：所有按钮共用 34px 最小高与 14,7 内边距，
  主按钮只保留配色与字重差异。此前主按钮单独用 16,8 / 34，次按钮是 13,6 / 32，
  同一行里主按钮会比次按钮高出一圈（AI 应用的「保存设置」「发送」、
  每日打分的「立即测试打卡」都中招）。
- 去掉左侧栏里和状态栏重复的信息：品牌区的版本号副标题、底部的
  「已连接 · pid …」「界面 Avalonia · 业务与界面分离」都移除，
  版本只在状态栏胶囊显示（悬停可看运行时版本），连接状态只在状态栏显示。
- 产品图管理的缩放「－ / ＋」跟着按钮尺寸对齐搜索行。

## v1.8.3（2026-12-05）

### 界面整体升级：双主题 + 统一线性图标 + 新应用图标

- 新增浅色 / 深色两套完整配色，可在底部状态栏一键切换「跟随系统 → 浅色 → 深色」，
  偏好写在 `%APPDATA%\DailyCheckin\ui_theme.txt`，不写后端配置、重装内核也不丢。
- 颜色全部收敛到 `Styles/Tokens.axaml` 的语义化令牌（Light / Dark 成对定义），
  页面不再写死色值；以前在深色下会露白的表头、气泡、备注角标、按钮描边一并修掉。
- 左侧导航换用 24 网格线性图标（日历 / 下载 / 图片 / 网格 / 星芒 / 信息），
  与应用图标同一套笔触；PNG 图标改为 `tools/make_icon.py` 生成的多尺寸 `.ico`。
- 外壳重做：品牌区（渐变星标 + 版本）、分组标题、状态栏改为图标按钮 + 版本胶囊，
  卡片统一 14 圆角与轻投影，表头统一 11.5px 半粗灰字，空状态与次级面板分级。
- 「关于与更新」卡片增加图标标题与版本徽标；修掉描述与构建日期重复占位、
  空文本块撑出空白的问题。
- 日志抽屉：长行不再顶出窗口（固定折行宽度）、按级别跟随主题配色
  （错误红 / 警告橙 / `===` 蓝），标题栏加图标、行数胶囊与收起按钮。
- 产品图管理页修复下半区（AI 修图）在小窗口下输入框与按钮重叠、工具条被裁掉的问题：
  上下两栏改为按比例伸缩并给最小高度兜底。

## v1.8.2（2026-12-05）

### 「关于与更新」新增独立的「环境更新」

- 环境包（ddddocr / onnxruntime / opencv / numpy 等第三方依赖，约 240MB）以前只能
  随代码更新被动补下，依赖内容变了却没发新代码时用户无法单独更新。
- 新增环境卡片：显示本机环境版本与线上最新版本，「检测环境更新」比对
  `ldaxing/huanjing` 的 `env-vN` 发行版；「下载并安装环境」下载分卷、校验 OCR 依赖
  后，由独立替换脚本只镜像 `_internal` 环境层并重启，**不碰任何代码文件**。
- 环境仓库是公开的，检测优先匿名、失败才回退「关于与更新」里已保存的令牌；
  没有新输入框。
- 环境包版本仍为 `v1`，本次不重下；新入口是给将来环境依赖变更时用的。
- 顺手清理：`DxCore.csproj` 里重复的 OnnxRuntime 包引用（NU1504 警告）已去重。

## v1.8.1（2026-12-05）

### 修复在线更新「下载完点了安装却没反应」

- 现象：v1.7/v1.8 里下载校验都成功、点了「安装并重启」后界面退出，
  但文件没替换、程序没重启，版本号原地不动。
- 根因：替换脚本由内核用 Popen 拉起、是内核的子进程；前端收到 `app.restarting`
  后走 `DisposeSync()` → `Kill(entireProcessTree: true)`，DxCore 侧桥接的
  `LegacyBridge.Shutdown()` 同样杀整棵进程树，于是刚启动的替换脚本被连坐杀掉
  （apply.log 只有头部、TEMP 里脚本原封残留）。
- 修复：新增 `BackendClient.DisposeForUpdate()`，更新退出只关 stdin、等内核自己走，
  绝不杀进程树；`Shutdown()` 用 `_updating` 标志挡住二次 `DisposeSync()`；
  DxCore 桥接关闭 Python 内核也不再杀树。替换脚本自身的 `Wait-Release`（180s）
  会等所有 exe 释放文件，逻辑不变。
- 环境包版本仍为 `v1`，不需要重下 240MB 环境包。

## v1.8.0（2026-12-05）

### 后端迁移到 .NET 10（DxCore），前端零协议改动

- 新增自包含 `DxCore.exe` 作为主后端，覆盖打卡、商品图、产品图、全能助手、AI 应用、
  配置导入导出、日志与计划任务等全部已迁域；JSONL/stdio 协议保持 v1 不变，
  界面通过「优先 DxCore、失败退 Python」的方式切换，不需要改任何业务调用。
- 验证码识别直接用 ONNX Runtime 跑 `common_old.onnx`，不再依赖 Python 的
  ddddocr / onnxruntime；预处理逐条对齐 Pillow（LANCZOS 系数按 float32 累加、
  纯最近邻 scale 用 float32 除法、RGBA/LA 预乘反预乘等），保证识别结果不漂。
- Python 内核在过渡版里仍然随包保留，只服务 `update.*`（在线升级链路继续用
  已经验证过 N 轮的 updater.py）；DxCore 按方法桥接，前端看到的是同一套协议。

### 升级链路同步适配

- `updater.py` / 替换脚本现在会校验并等待 `DxCore.exe`：解压缺它就拒绝安装，
  替换后比 SHA256，确认新内核真的落盘才报 UPDATE_OK（避免半升级）。
- 代码包里 `DxCore.exe` 归代码层，环境包版本仍为 `v1` —— 老用户升上来
  不会重下 240MB 环境包，验证码模型继续从环境包 `_internal/ddddocr` 读取。

### 顺手修掉的问题

- `rpc_toolbox.py` 的闲鱼订单扫描 / 半方数卡扫描：注入 JS 返回 `{headers, rows}`，
  原代码却按 `data[0], data[1]` 解包，必然 KeyError —— 现在两种形态都兼容。
- 商品图输出目录与勾选框路径未归一化，双内核返回给前端的字符串不一致 —— 已对齐。
- `tools/build.py` 的产物清单还写着前端 framework-dependent、编译日志编号 `1/3`，
  与实际的自包含 win-x64 / 四步构建不符 —— 已对齐（纯注释，不改动构建逻辑）。

### 验证

- `core_smoke` 164/164、`core_unit` 165/165（含 headless Edge 真机注入）、
  `core_ocr` 376/379（21/21 样本的最终识别结果与 Python 完全一致）。
- 打包版双内核桥接实测：`update.info/save/skip` 与 `update.check` 的 job 事件
  都能经 DxCore 正常往返；Avalonia 前端连 DxCore 打卡页渲染完整。

## v1.7.0（2026-12-05）

### 安装包拆成「代码包 + 环境包」，日常更新从 246MB 降到 7MB

以前每次发版都要把整个 534MB 发布目录（其中业务代码只有 7.7MB）重新打成 246MB 分卷，
用户每次更新都得重下 246MB。现在拆成两层：

| 层 | 体积 | 位置 | 什么时候变 |
|---|---|---|---|
| 代码包 | 约 7MB | 主仓库（本发行版） | 每次发版 |
| 环境包 | 约 240MB | https://gitee.com/ldaxing/huanjing/releases | 只在升级第三方依赖时 |

- 环境包里是第三方运行时：.NET + Avalonia、playwright、ddddocr、onnxruntime、
  opencv、numpy、Pillow，**不含任何业务代码**。
- `build_info.json` 新增 `env` 字段，声明本版代码需要哪个环境版本。
- 更新器先下代码包，再比对本地环境版本：**一致就完全不下环境包**。
- 全新安装时，`安装.bat` 发现缺环境会**自动去环境仓库下载**并解压，不用手动下分卷。

### 替换脚本两种模式（防止把环境删光）

- `mode=full`：stage 自带环境（全量包，或本次补下了环境包）→ robocopy `/MIR` 全量镜像
- `mode=code`：只更新代码、复用本机环境 → robocopy `/E` 只覆盖不删除，
  并额外校验本机 `_internal` 与验证码依赖都还在，缺一个就拒绝安装

### 其他

- 构建期新增 PowerShell 语法守卫（见 v1.6.25）。
- 新增 `tools/layers.py`（分层规则，单一事实来源）、`tools/make_env.py`、
  `tools/publish_env.py`。
- 本版额外附带完整分卷包，给 **1.7.0 之前的老更新器**过渡用；
  从 v1.7.1 起只发代码包。

### 兼容性

- v1.6.25 及更早版本的更新器只认完整分卷包，本版仍附带，所以能正常升上来。
- 升到 1.7.0 后本地会带上环境标记，之后的更新只下代码包。
- 环境版本 `v1` 与 1.6.25 的环境内容一致，已装用户不需要重新下载环境包。

## v1.6.25（2026-12-05）

### 修：点「安装并重启」完全没反应（v1.6.23 / v1.6.24 无法在线升级）

- 替换脚本里有一行写成了裸的 `$env:SystemRoot\System32\cmd.exe`。
  PowerShell 会把整段当成一个名叫 `SystemRoot\System32\cmd.exe` 的变量，
  直接 **ParserError** —— 整个脚本一行都不执行。
- 用户端的表现是：点了「开始安装」、程序退出、然后**什么都没发生**，
  日志里只有三行头信息，没有任何报错。
- 根因是启动界面那段代码（改用 cmd start / ShellExecute）引入的回归，
  而构建期的「纯 ASCII 守卫」查不出语法错。
- 现在构建期加了一道 **PowerShell 语法守卫**：`tools/build.py` 会让 PowerShell
  自己解析一遍替换脚本，有语法错直接让构建失败，并报出行号和原因。

### 重要：v1.6.23 / v1.6.24 的用户需要手动装一次

替换脚本是由**当前运行的旧内核**生成的，所以 v1.6.23 / v1.6.24 里的这个 bug
无法通过在线更新修好——它们的「安装并重启」都是坏的。

请手动下载本版分卷包，解压到同一目录后运行 `安装.bat`（或直接覆盖到安装目录）。
装上 v1.6.25 之后，在线更新恢复正常。

## v1.6.24（2026-12-04）

### 产品图管理：版面按老版本重排 + 右键菜单 + 缩略图缩放

- **工作区改成「预览 + AI 修图」为主体**（原来挤在右侧 306px 窄栏里，要滚动才能看全）：
  - 顶部一条「管理文件夹（支持多个，互不影响）」：下拉选根目录 + 添加 / 移除 / 打开 / 刷新
  - 中间是浏览区：左边文件夹树，右边搜索 + 缩略图；中间有分隔条，可以拖动调上下比例
  - 下方是 AI 修图工作区：左边原图预览（带尺寸/格式/大小 + 打开原图、在文件夹中显示），
    中间大画布（画框/箭头/线条），右边备注、模型与尺寸、提示词、开始修图 / 停止 / 清空提示词
  - 最底一条工具栏：方框 / 画笔 / 箭头、颜色、撤销、清空标记、保存设置
- **右键图片出菜单**（老版本那套）：打开原图、另存为…、重命名…、复制图片、在文件夹中显示、
  备注…、图片属性…、导入图片…、导入文件夹…、删除（回收站）；空白处右键可导入 / 刷新。
  双击缩略图直接打开原图。
- **缩略图可缩放**：右上角「－ / 数值 / ＋」，或按住 Ctrl 滚轮，范围 80~360 像素；
  大小会记住（写进配置的 `gallery.ui.thumb`，下次打开还是这个大小）。
- 修图任务可以中途「停止」（原来只能等它跑完）。
- 「导入图片…」支持一次多选。
- 备注既能在右边直接写，也能从右键菜单弹框写。

### 兼容性

- 缩放记忆走新的 `gallery.setUi`；连着老版本内核时这一项会静默跳过，其余功能照常。

## v1.6.17（2026-12-04）

### 加一道保险：替换脚本有中文就直接不让发布

- 1.6.15 那版的替换脚本里留了中文注释，而脚本要交给 `powershell -File` 跑，
  非 ASCII 会直接 `UnicodeEncodeError` → 那一版的用户**根本没法给自己升级**
  （要等到别人点升级才暴露，属于发布事故）
- 现在构建阶段就拦：`tools/build.py` 会生成一份替换脚本并检查
  - 必须纯 ASCII（有中文注释直接让构建失败）
  - 必须包含清理 `PYTHONPATH` 的逻辑（否则升级后内核起不来）
- 升级脚本没跑起来时，`%TEMP%` 里的临时 ps1/json 也会被清掉
  （之前一次升级失败能留下几十个临时文件）

## v1.6.16（2026-12-04）

### 修：升级后界面重开了，内核却秒退（code 5）

- 实测把升级链路跑通之后发现：替换脚本启动的新界面**拉不起内核**，
  界面状态栏写「后端进程已退出（code 5）」，手动重开一次又正常
- 根因不是杀软、也不是文件锁，是**环境变量**：
  替换脚本把用户环境里的 `PYTHONPATH` 原样继承给了新程序，
  而打包版内核带着别人的 `sitecustomize` 启动会直接退出（exit 5）
- 现在两处都拦：
  - 界面拉内核前，先把 `PYTHONPATH` / `PYTHONHOME` / `PYTHONSTARTUP` /
    `PYTHONOPTIMIZE` / `PYTHONEXECUTABLE` 等从子进程环境里剔掉
  - 替换脚本在自检和启动界面前，也先把这些变量清掉
- 这对普通用户同样是隐患：只要系统里设过 `PYTHONPATH`，
  升级后的内核就会起不来

## v1.6.15（2026-12-04）

### 修：升级后界面重开了，后端却起不来（杀毒软件锁文件）

- 实测升级流程的最后一步：替换脚本把新文件覆盖上去，**紧接着启动界面**，
  界面拉后端时被拒（`access denied`），状态栏一直显示「后端已断开」，
  要手动再开一次程序才正常
- 原因不是代码问题，是**刚写进去的 exe 被杀毒软件独占扫描**，
  实测这个锁能持续 1~2 分钟
- 现在两边都改了：
  - 替换脚本在启动界面前**先等新文件真正释放**（最多等 2 分钟），日志写
    `post-copy release: kernel=True ui=True`
  - 界面的重试窗口从 49 秒拉长到约 3 分钟（2/4/8/15/20/30/45/60 秒），
    状态栏会写「后端启动失败（…），N 秒后重试（k/8）…」
- 也就是说：即使杀毒扫描还没完，界面也会自己等到后端起来，不用手动重开

## v1.6.14（2026-12-04）

### 修：升级「成功」但 exe 其实没换

- 实测发现一种半替换：程序还在运行时点更新，`build_info.json` 换成了新版，
  但 `DailyCheckin.exe` / `DxWorkbench.exe` 被占着换不了；
  旧逻辑只校验版本号，于是照样写 `UPDATE_OK`，用户以为升好了，其实是残包
- 现在替换脚本除了比版本号，还**逐个比对两个 exe 的 SHA256**，
  对不上就写 `UPDATE_FAILED`，并且**不启动界面**（避免留一个半残的安装）
- 替换失败时的日志会写明是哪个文件 `hash mismatch`，一眼能看出问题

## v1.6.13（2026-12-04）

### 修：升级后偶尔「后端起不来」

- 实测 1.6.12 在线升级后，替换脚本把新文件覆盖到安装目录，
  紧接着启动的界面**连续 23 秒拉不起后端**（日志里全是 exit=5 访问被拒绝），
  原因是刚写进去的 exe 正被杀毒软件扫描占用
- 原来的重试只有 2 次、间隔 2 秒和 4 秒，等不到扫描结束就放弃了
- 现在最多重试 5 次，间隔 2 / 4 / 8 / 15 / 20 秒（合计约 49 秒），
  状态栏会写「后端启动失败（…），N 秒后重试（k/5）…」
- 顺带确认：换到 D 盘后，在线升级的替换目标、安装目录、开始菜单入口、
  每日打卡的计划任务全部指向 `D:\Apps\DailyCheckin`

## v1.6.12（2026-12-04）

### 开始菜单入口自己会指对

- 每次启动，后台顺手把开始菜单里的「大星网络工作台」指向**当前安装目录**里的界面程序
- 换盘安装、或者升级换了目录之后，不用手动去改快捷方式
- 改不了也不影响使用（那条老入口被系统占用时会跳过，界面照常用）；
  这时日志里会写「开始菜单入口暂时改不了」，手动删掉旧入口即可
- 自愈时不会再塞一个 `.vbs` 进去，开始菜单不会变成两条

## v1.6.11（2026-12-04）

### 把程序装到 D 盘，C 盘不再留 500MB

- 安装目录变成可配置：优先级 `DC_INSTALL_DIR` 环境变量 > `%APPDATA%\DailyCheckin\install_dir.txt`
  记录的安装位置 > 默认 `%LOCALAPPDATA%\Programs\DailyCheckin`（默认值不变，老用户无感）
- 新增 `tools/migrate_install.py`：把已安装的程序整体搬到别的盘。
  顺序是「先复制 → 校验（版本 + 两个 exe 校验和）→ 改开始菜单/注册表/计划任务 → 记新位置 →
  最后才清旧目录」，任何一步失败都保留旧目录，不会留下装不上的状态
- 在线更新不用改：更新器本来就是按「运行中 exe 所在目录」写回，
  程序搬到哪儿，升级就装到哪儿
- 换盘后开始菜单入口如果还指着老位置（有时文件被系统锁住改不了），
  旧位置会留一个兼容入口 + 启动时自动自愈快捷方式

### 构建产物不再堆在 C 盘

- 新增 `tools/workdir.py`：产物统一落在 `D:\DxBuild`（可用 `DXB_WORK` 改道，
  没有非 C 盘时退回仓库内 `.work/`）
- `build.py` / `make_release.py` / `publish_release.py` 全部改用该路径；
  虚拟环境也建在 D 盘（`tools/bootstrap.py` 一条命令搞定）
- 新增 `tools/clean_build.py`：清理中间产物、分卷、截图以及源码目录里的
  `bin/obj/__pycache__`；`build.py --clean` 构建完自动清，
  `publish_release.py` 发布成功后默认清空本地产物

### 顺手修的

- 命令行输出按系统代码页解码，之前按 UTF-8 解会抛 `UnicodeDecodeError`
- 中文路径下 COM 保存快捷方式会报「无法保存文件格式」，
  改成先存 ASCII 临时路径再改名，并且**回读目标路径**确认真的改对了
  （以前只看「文件存在」就当成功）

## v1.6.10（2026-12-04）

### 加固：后端启动失败自动重试 + 断线原因写进日志

- 刚替换完的 `DailyCheckin.exe` 第一次启动偶发「进程创建成功但立刻退出」
  （杀毒软件正在扫新文件），以前会直接判定「后端已断开」
- 现在启动失败会自动重试 2 次（间隔 2/4 秒），状态栏显示「正在重试 1/2…」
- 后端异常退出时，把它最后一屏 stderr 抄进界面「运行日志」，下次再出问题
  不用猜；`app.log` 也会先写「加载依赖…」、就绪后写「后端就绪」，能看出慢在哪

## v1.6.9（2026-12-04）

### 修复：升级后重启，界面显示「后端已断开」

- 实测 1.6.7 → 1.6.8 的替换本身成功了（`apply.log` 里 `UPDATE_OK` +
  `installed version=1.6.8` + `DEPS_CHECK_OK`），但重启后的界面显示后端断开，
  要点「重新连接」才能用
- 根因：界面等后端「就绪」只给 20 秒，而后端启动时要先同步加载验证码组件
  （onnxruntime + ddddocr）。刚被 robocopy 覆盖的 500MB 文件正在被杀毒软件扫描，
  这一步超过 20 秒，界面就当成启动失败、把后端进程杀了
- 现在：就绪超时放到 120 秒，启动期间状态栏写明「正在启动后端（首次启动要加载
  验证码组件，可能要几十秒）」；`app.log` 先打一行「加载依赖…」，加载完再打「后端就绪」，
  从日志就能看出慢在哪一步
- 另外后端意外退出会自动重连一次（更新重启时不会误触发），失败才提示手动重连

## v1.6.8（2026-12-04）

### 修复：点「检查更新」像卡住，最新版本也不给回复

- 两个问题叠在一起：
  - 「检查更新」任务太快（本机 300 毫秒就返回），后端先把 `job.done` 推给界面、
    后回 `job id`，界面还没登记这个任务就把事件丢了，于是一直停在
    「正在检查更新…」直到 3 分钟超时
  - 就算检查成功了，页面上那句「正在检查更新…」也不会被清掉；已是最新版本时
    又**不弹任何提示**，看起来就是「点了没反应」
- 现在：后端等响应写出去再放行任务线程；界面把早到的事件缓存下来、登记后补发；
  后端中途退出会立刻让等待中的任务报错，不再干等
- 反馈也补齐：检查中显示「已等待 N 秒」，检查完必弹结果框
  （`已是最新版本 v1.6.8。检查用时 0.4 秒。`），页面加一行「上次检查：11:20:31」
- 顺带修掉两个老问题：
  - 「启动时自动检查更新」勾选框以前是摆设，现在真的会在启动后静默查一次，
    有新版本时在状态栏提示，不弹窗打断
  - 「重新连接」换掉后端之后，各页面还握着断掉的旧连接，现在一并重绑

## v1.6.7（2026-12-04）

### 加固：依赖自检加一次重试

- 刚被 robocopy 覆盖的 `DailyCheckin.exe` 偶尔会先被杀毒软件扫一遍，第一次
  `--mode deps` 直接返回非 0（实测遇到 rc=5），`apply.log` 里就会留下
  `DEPS_CHECK_FAILED` 的假告警
- 现在最多重试 4 次（每次间隔 3 秒），日志逐次记录 `deps attempt N rc=...`，
  4 次都失败才算真失败
- 实测 1.6.6 升级到 1.6.7 的完整日志：

  ```
  robocopy rc=1
  UPDATE_OK files=624
  installed version=1.6.7
  deps attempt 1 rc=0
  DEPS_CHECK_OK
  started
  ```

## v1.6.6（2026-12-04）

> 功能与 1.6.5 相同。这一版用来在真机安装目录里完整验证
> 「检查更新 → 下载全部分卷 → 校验 → 替换 → 依赖自检 → 自动打开新版界面」。

- 1.6.5 → 1.6.6 的实测结果（`%APPDATA%\DailyCheckin\update\apply.log`）：

  ```
  robocopy rc=1
  UPDATE_OK files=624
  installed version=1.6.6
  DEPS_CHECK_OK
  started
  ```

- 账号、登录态、产品图目录设置都在 `%APPDATA%\DailyCheckin`，升级不动

## v1.6.5（2026-12-04）

> 与 1.6.4 功能相同，用来在界面里完整跑一次「检查更新 → 下载 → 安装并重启」。

### 修复：替换脚本根本没被执行

- 换脚本时用 `DETACHED_PROCESS` 启动，PowerShell 会立刻以 0 退出、脚本一行都不执行
  （临时目录里 `dailycheckin_update_*.ps1` 原封不动留着、日志没内容）。
  改成 `CREATE_NO_WINDOW` + 显式 `/dev/null` 标准流后正常
- `apply.log` 现在是一次升级的完整证据链：

  ```
  === apply start ===
  src=... dst=... start=...
  files released: kernel=True ui=True
  robocopy rc=1
  UPDATE_OK files=624
  installed version=1.6.5
  DEPS_CHECK_OK
  starting ...\DxWorkbench.exe
  started
  ```

### 说明

- 1.6.0 ~ 1.6.3 的用户仍需**手动装一次** 1.6.4 或更新版本（那几版的替换脚本有问题）

## v1.6.4（2026-12-04）

### 修复：在线更新「下载完提示成功，但版本没变」

- 根因：替换脚本是 `.cmd`，由 cmd.exe 解析执行。实测在真实安装目录里
  `robocopy` 调用失败时脚本拿不到真实返回码，`apply.log` 里照样写 `UPDATE_OK`
  （robocopy 自己的日志是 0 字节），用户只看到「已更新」，实际一个文件都没换
- 改成：Python 写一份 JSON 参数（UTF-8）+ 一段纯 ASCII 的系统自带脚本语言文件，
  `robocopy` 的 `$LASTEXITCODE` 可靠。日志现在会明确写出：
  `robocopy rc=1`、`UPDATE_OK files=624`、`installed version=1.6.4`
- 新增落地校验：复制完读目标 `build_info.json`，版本对不上直接写
  `UPDATE_FAILED version mismatch`，不再出现「假成功」
- 依赖自检改用 .NET `Process`：Windows 自带脚本 5.1 的 `Start-Process` 在本机遇到
  重复的 `HTTPS_PROXY` / `https_proxy` 环境变量会直接报错，导致 `DEPS_CHECK_FAILED`
- **1.6.0 ~ 1.6.3 的用户请手动装一次本版**（老版本的替换脚本就是出问题的那一版），
  1.6.4 之后恢复一键升级

## v1.6.3（2026-12-03）

> 与 1.6.2 功能相同。这一版的用途是**在界面里完整验证一次在线更新**：
> 「关于与更新 → 检查更新 → 下载 → 安装并重启」，确认 1.6.2 修好的替换脚本
> 在真实安装目录里能换掉文件、跑完依赖自检并自动打开新版界面。

- 1.6.0 / 1.6.1 的用户：因为那两版的替换脚本生成会失败，请手动安装一次 1.6.2 或更新版本
- 1.6.2 及以后：一键升级正常

## v1.6.2（2026-12-03）

### 修复：1.6.1 点「安装并重启」会失败

- 原因：替换脚本 `_APPLY_CMD` 里新加的注释写成了中文，而脚本是按 **ASCII** 落盘的，
  生成 `dailycheckin_update_*.cmd` 时直接抛 `UnicodeEncodeError`，更新卡在最后一步：
  包已经下载校验完，但文件没替换、程序也没重启（界面只看到一句「已启动替换脚本」）
- 注释改回英文，并在写文件前做一次 ASCII 校验——以后再有非 ASCII 字符会**明确报错**
  「替换脚本含非 ASCII 字符」，而不是静默失败
- 1.6.1 的用户请手动装一次 1.6.2；1.6.2 之后更新链路恢复一键升级

## v1.6.1（2026-12-03）

> 这一版是用来验证「在线更新」全链路（检查 → 下载 → 校验 → 替换 → 自检 → 重启）的正式版本。

### 加固：更新替换过程可追溯

- `apply.log` 只写阶段标记（等锁 / 拷贝 / 替换结果 / 依赖自检），保持 UTF-8 可读；
  robocopy 的明细（GBK 输出）单独写 `apply.log.robocopy`，失败时看这一个文件即可
- 替换前同时等 `DxWorkbench.exe`（界面）与 `DailyCheckin.exe`（内核）释放文件锁，
  避免「界面还开着导致文件换不掉、更新失败但看起来没报错」
- 替换完成后自动执行 `--mode deps`，把验证码依赖的检查结果写进 `apply.log`：

  ```
  DEPS_CHECK_OK / DEPS_CHECK_FAILED
  ```

  失败时再看 `%APPDATA%\DailyCheckin\deps.log`

### 修复

- 老版本（1.5.x tkinter 界面）升级上来的安装目录里会残留 `_tkinter.pyd`、`_tcl_data\`、
  `libcrypto` 等旧依赖；现在 `/MIR` 覆盖会一并清掉，安装目录不留垃圾

## v1.6.0（2026-12-03）

### 界面整体换成 Avalonia，旧前端彻底删掉

- 新界面 `DxWorkbench.exe`（Avalonia 11 + .NET 10，自包含运行时，机器不用装 .NET）
- 旧的 tkinter 界面（`ui.py` 约 3100 行、`gallery.py` 约 1800 行）**已删除**，
  业务逻辑全部留在 Python 内核，界面通过 JSONL/stdio RPC 调用，一套代码
- 六页功能对齐：每日打卡 / 商品图下载 / 产品图管理 / 全能助手 / AI 应用 / 关于与更新
- 交互改进：打卡账号**双击弹窗编辑**；密码改过但没落盘时列里显示橙色「待保存」，
  只有真正写进配置才显示「已保存」

### 打包与升级

- 安装包结构变成「界面 + 内核」两只 exe：
  `DxWorkbench.exe`（点这个启动）、`DailyCheckin.exe`（内核，界面自动拉起）、`_internal\`
- 更新器适配新结构：替换前等**界面与内核都退出**，装完先自检依赖再启动新版界面
- 更新包校验新增「验证码依赖」检查：`ddddocr / onnxruntime / cv2 / numpy`
  缺任何一个直接拦在安装前，不再出现「装完登录不上又不知道原因」
- **下载最新版时会自动安装 ddddocr**：替换脚本落地后立刻跑 `DailyCheckin.exe --mode deps`；
  源码模式缺包会自动 pip 安装（阿里云 / 清华 / 官方源依次重试），结果写进
  `%APPDATA%\DailyCheckin\deps.log` 与 `apply.log`，界面上也有状态提示

### 修复

- 图形验证码一直刷新、登录失败：`ddddocr` 缺失时现在会**自动补装**并在界面亮黄条，
  不再静默当作「没认出来」
- 源码版启动后端时若缺验证码组件，会在后台自动装好，不用手动 pip

## v1.5.2（2026-12-03）

### 修复：点「导出配置…」没反应、没有文件

- 原因：`_on_export_cfg()` 里写成了 `self.wait_window(d)`，而 `App` 不是 Tk 子类、没有这个方法，
  点击时立刻抛 `AttributeError`；打包成无控制台的 exe 后，Tk 回调异常被静默吞掉，
  界面表现就是「点了没反应」
- 改为 `self.root.wait_window(d)`，弹窗确认后正常落在你选的位置
  （默认目录是桌面，文件名 `大星网络工作台-配置-日期时间.json`）

### 加固

- **界面异常不再静默**：接管 `report_callback_exception`，任何按钮回调里的未预期异常都会
  弹窗说明并写进「运行日志」，以后不用再靠猜
- 子线程回主线程统一走 `_ui_after()`，窗口关闭或 Tk 不在主循环时安静丢弃，不再往 stderr 抛堆栈
- `--mode selftest` 新增「配置导出/导入往返」检查，装完可直接验证这条链路

## v1.5.1（2026-12-03）

- 修：导入配置时不再清掉**本机**的模型缓存与余额——之前导入后「AI 应用」里的模型下拉会变空、
  余额显示「未知」，要手动点一次刷新才回来。现在缓存类字段一律保留本机现有值，
  只搬账号、定时、关键词、目录、模型设置这些真配置

## v1.5.0（2026-12-03）

### 新增：导出 / 导入配置（换电脑不用重填）+ 清理日志

都在「关于与更新 → 数据与日志」：

- **导出配置…**：勾选是否包含账号密码与 AI Key → 选位置存成 JSON（默认桌面，
  文件名 `大星网络工作台-配置-日期时间.json`）。账号、定时、商品图下载的关键词与目录、
  产品图文件夹与 AI 修图设置、AI 应用的模型与地址、更新源，全都会带过去
- **导入配置…**：选文件后先显示「来源 / 导出时间 / 账号数 / 是否含密码」，确认再写入；
  旧配置自动备份成 `config.bak-日期时间.json`，导入完成可以直接点「现在重启」生效
- 密码换机器也能用：导出时解成明文，导入时用**新机器的 DPAPI 重新加密**；
  选了「不含密码」的导出，导入后本机原有密码会保留（账号按用户名对应，店铺账号一致才沿用）
- 模型缓存、上次查到的余额这类缓存不带过去，免得新机器显示上一台的数据
- **清理日志**：一键清空 `app.log`，会先告诉你释放多少 KB；只删日志，账号/配置/备注都不动
- 同一块面板还有「查看日志」「打开配置文件夹」，并显示配置路径、日志体积、备份份数

### 修复

- 自动检查更新在「更新源 404」时后台线程会碰 Tk 变量报 `main thread is not in main loop`，已改为主线程先取好令牌状态

## v1.4.3（2026-12-03）

- 启动时也清一次旧名字的快捷方式（安装那一刻如果被系统占住删不掉，下次打开软件会自动补删）

## v1.4.2（2026-12-03）

### 改名：应用名称为「大星网络工作台」

- 窗口标题、开始菜单快捷方式、「应用和功能」里的显示名统一成 **大星网络工作台**
- 标题栏标题：`大星网络工作台 · 每日打卡 · 商品图下载 · 产品图管理 · 全能助手 · AI 应用`
- 安装时自动清理旧名字的快捷方式（`每日打卡.lnk`），开始菜单不会留两份
- 安装目录、配置目录、可执行文件名（`DailyCheckin.exe`）、计划任务、卸载注册表项都**没变**：
  老版本可以一键升级过来，账号、登录态、产品图文件夹设置全部保留

## v1.4.1（2026-12-03）

### 修复：AI 修图时标注的彩色线条被画进了结果图

1.4.0 只把「原图 + 标记」合成一张发过去，模型常把红框当成画面内容照着画。现在改成：

- **发两张图**：一张未标记的原图（画面基准）+ 一张标注图（位置提示）；模型只支持单张参考图时自动只发标注图
- **文字写清标记位置**：按原图分辨率把每处标记换算成 `左 12%、上 34%、右 88%、下 64%` 一并写进提示词，
  模型吃不到图也能定位
- **明确告诉模型**：彩色框线只是记号、不是画面内容，成品里不能出现；替换文字要先擦掉旧字再写新的
- 参考图超过 9MB 会自动转 JPEG，仍超就缩到 2048 以内（平台单文件上限 10MB）
- 修好「已完成」状态提示被选中事件覆盖的问题（现在会停留在「已生成并保存：xxx_AI.png」）

实测：`tt-image-2.6` + 800x800 + 一处红框 → 约 40 秒出图，旧文字擦干净、红框不再出现。

## v1.4.0（2026-12-03）

### 产品图管理：新增「AI 修图」，图片操作收进右键菜单

原来底部是「文件名 / 信息 / 备注框 + 一排按钮」，占地方又用不上；现在整块换成 AI 修图：

- **右键菜单**：在缩略图或左下大图上点右键，出全部操作
  打开原图 / 另存为… / 重命名… / 复制图片 / 在文件夹中显示 / 备注… / 图片属性… / 导入图片… / 导入文件夹… / 删除（回收站）
  - 文件名、尺寸、大小、修改时间、位置这些信息收进「图片属性…」弹窗，可一键复制路径
  - 备注从输入框改成「备注…」按钮 + 弹窗，保存后自动刷新列表并选中该图
- **AI 修图**：
  - 左边是选中图的大画布，可用 **方框 / 画笔 / 箭头**（红黄蓝绿四色）圈出要改的地方，支持撤销、清空
  - 右边写要求，点「开始修图（发给 AI）」，会把**原图 + 标记合成后的标注图**两张一起发给 AI
    （模型只收一张时自动只发标注图），并自动补一段说明：标出的位置就是要改的地方、
    彩色线条只是记号不能出现在成品里、替换文字要先擦掉旧字；同时把标记位置换算成
    「左 12%、上 34%、右 88%、下 64%」这类文字，模型只吃文字时也有依据
  - 结果另存为 `原文件名_AI.png`（同目录，不覆盖原图），完成后自动刷新并选中
  - 用的是「AI 应用」里的 Key 和余额，不用再填一遍
  - 实测：`tt-image-2.6` + 800x800 + 红框标记，40 秒出图，红框**不再**被画进结果
- **模型设置**（弹窗）：选修图模型（列表来自「AI 应用」的图片模型，也可手输）+ 生成尺寸，
  尺寸含 **800x800**、1024x1024、1024x1536、1536x1024、768x768、512x512、1280x720、720x1280、原图尺寸
- 修图设置存在 `gallery.ai`，标记只在内存里，换图即清空

## v1.3.2（2026-12-03）

- 启动后 6 秒内的日志（自动检查更新之类）不再点亮「显示日志 ●」，避免一打开软件就看到提示点，其实没有你的操作

## v1.3.1（2026-12-03）

### 改进：运行日志可以收起

- 底部「运行日志」默认**收起**，把高度让给上面的内容——产品图预览、AI 对话、订单表格不用再被日志压着
- 状态栏右侧新增开关：**显示日志 ▴** / **隐藏日志 ▾**，点一下即可切换，位置记住、下次启动沿用
- 收起期间有新日志时按钮变 **显示日志 ●**，点开就能看到刚才的内容（收起不丢日志，`app.log` 照常写）
- 修了展开时状态行被挤出可视区的问题（日志框插回页脚固定位置，不再盖住「计划任务 / 检查更新」那一行）

## v1.3.0（2026-12-03）

### 新增：AI 应用（第五个标签页）

接的是聚合AI（`api.lk888.ai`），按桌面 `SKILL.md` 的接口说明实现，纯标准库 HTTP，不装 SDK：

- **AI 对话**：模型可选可手输，系统提示 + 温度可调，回答流式显示、可停止，显示 token 用量
- **图片生成**：提示词 / 尺寸 / 张数 / 负向提示 / 参考图（图生图，base64），结果出缩略图，点开即看
- **视频生成**：异步任务轮询（进度可见，可切页等待），支持首帧图，完成后直接播放
- **语音 / 音乐**：文本转语音（音色、mp3/wav/m4a）或音乐描述生成，完成可试听
- **模型与余额**：查余额、拉取平台能力（写 `API_CAPABILITIES.md`）、模型列表与实时价格、原始 JSON、接口反馈
- API Key 由用户自己填，Windows DPAPI 加密保存；错误按「Key 无效 / 没充值 / 余额不足 / 接口报错」分类提示
- 接口返回结构做了宽松解析：任务号、状态、媒体地址多字段兼容，直接回地址或回任务号都能处理

### 其它

- 修复标签页变高后底部日志面板被挤出窗口的问题（底部区域先占位）
- 主窗口标题、README、开发说明书、能力清单同步更新
- 打包加入 `ai_app`（无新增第三方依赖）

## v1.2.0（2026-12-03）

### 新增：全能助手（原浏览器插件）

- 新标签页「全能助手」，把原来那个 Chrome 插件搬进软件，不用再装插件：
  - **兑换码查询**：导入 Excel → 在已登录的页面上逐条查 → 状态写回 → 导出 Excel
    （千库 / 千图 / 包图 / 配音鹅等通用站点）
  - **闲鱼订单**：自动翻页抓「我买到的」全部订单 → 导出 CSV
  - **半方数卡**：自动翻页、按订单归并商品行 → 导出 Excel
- 内置 Edge 浏览器窗口（独立 profile，登录一次记住），任务在后台跑，不占用你正在用的浏览器
- 页面元素逻辑沿用原插件，新增「测试页面元素」排查按钮
- 半方「每页条数」会真的去切换（原插件只点开下拉没选值）；
  修复「结算模式」会把同一行后面几列文本一起吞进去的问题

### 其它

- 主窗口标题、README、开发说明书、能力清单同步更新
- 打包加入 `openpyxl`（Excel 读写）与 `toolbox` / `toolbox_js`

## v1.1.1（2026-12-03）

### 产品图管理 · 重命名重做

- 原来的系统输入框又小又挤（英文 OK / Cancel、没有留白），换成自绘对话框：
  600px 宽、中文「确定 / 取消」、正常边距与字号
- 自动全选原名，直接打字就替换；回车 = 确定，Esc = 取消
- 输入时实时校验：空文件名、`\ / : * ? " < > |` 非法字符、擅自改扩展名、同名冲突，
  有问题的提示直接标红，不合法时点「确定」不会关窗
- 超长文件名中间省略显示，提示行不再被撑出窗口
- 粘贴带扩展名的完整文件名时自动去掉扩展名，不会变成 `xxx.png.png`

### 其它

- 主窗口与所有弹窗使用软件自己的图标（原来标题栏是 Tk 默认羽毛）
- `app.ico` 随安装包一起分发（`_internal/app.ico`）

## v1.1.0（2026-12-02）

### 在线更新

- 新增「关于与更新」标签页：检查更新、一键升级、启动时自动检查（默认开）
- 下载全部分卷（断点续传、已下完跳过）→ 解压校验 → 关闭程序 → 覆盖安装 → 自动重启
- 语义版本比较、跳过此版本、更新说明展示
- 私有仓库需要填 Gitee 私人令牌（勾 projects）

### 其它

- 版本号统一由 `version.py` 提供，安装后控制面板版本自动同步
- 新增命令行：`--mode update [--apply] [--silent]`、`--version`
- 升级后自动清理旧版本缓存

## v1.0.0（2026-11-30）

- 每日打卡：多账号、图形验证码 OCR、定时 + 开机双触发器、当天去重
- 商品图下载：按关键词抓取全部 SKU 主图 + 详情图
- 产品图管理：多根目录、缩略图、搜索、备注、导入、重命名、删除（回收站）、复制图片
