# Agent 开发与验证工作流

当前实现：Avalonia 11 + .NET 10，Python 只用于 tools 脚本。版本唯一维护源为根目录 version.json。
SDK 选择由 global.json 固定在 .NET 10；Python 3.9+，推荐 3.13。

## 统一入口

以下 Windows/macOS 通用命令默认把产物写到 .work，并使用隔离数据目录、缓存和模拟计划任务。
也可以为每个命令传相同的 --work <目录> 或设置 DXB_WORK。

```bash
python tools/dev.py build
python tools/dev.py test
python tools/dev.py probe
python tools/dev.py plugin-check
```

- build：构建前端、内核、测试工程。
- test：内核 xUnit、Avalonia 控件渲染回归、真实客户端的 300 次并发请求/重启/取消/错误恢复，以及 Python 发布校验回归。
- probe：静态 XAML 绑定检查、完整组合 10 页 VM 加载与数据断言、完整模块/契约登记检查。
- plugin-check：编译示例 DLL，验证 RPC、三种页面声明、长任务，以及客户端漏收事件时的快照恢复。

界面启动：`python tools/dev.py run`，使用持久的 .work/dev-data 和 dev-cache，不触碰正式用户配置。
Windows 也可使用 run-dev.cmd（先构建再启动）。

## 新增业务功能

1. 写 IDxModule，构造注入 IConfigStore、ITaskRunner 与所需能力；在 Domains/Domains.cs 登记。
2. 请求、响应定义 DTO，使用 IRpcMap.Handle 注册。明确返回字段，保留既有 JSON 字段名。
3. 长任务使用 ITaskRunner.Start；外部操作前及循环中调用 job.Check，进度使用 job.Progress。
   用 IConfigStore.Update 执行短暂的配置读改写，防止后台缓存覆盖并发设置；网络调用必须放在回调外。
   浏览器 profile 共享的操作需要互斥；取消检查放在持有互斥闸门的 try/finally 内，确保闸门释放。
4. 业务错误返回结构化 RpcException。任务完成由 done/failed/cancelled 终态判定。
5. build 后执行 `python tools/dev.py sync-rpc` 生成代理和 docs/api.md，再 build/test/probe。

`schema.typed` 表示使用泛型注册；`concreteResponses` 和 `genericResponses` 单独说明响应结构。
通用 JsonObject 被登记为 typed，也仍是通用响应，不应把两者等同。

## 任务队列与配置迁移

长任务由 4 个独立工作线程执行，最多排队 32 项。AI 和普通模块默认各并发 2 项；
打卡、店铺、图库、图片批处理、发布、更新、环境和存储各并发 1 项。队列满返回 busy，不创建虚假的任务句柄。
queued 与 running 都会显示在 task.list；取消排队任务后，等执行槽释放，进入包装器检查点并释放模块闸门。
不要在任务里同步等待另一个排队任务；工作流内部直接调用/await 各步骤，避免同组额度耗尽。

配置默认继续兼容旧分片。单文件模式需显式迁移；先退出其他工作台/内核进程，使用本次版本的内核。
以下命令应显式设置 DXB_DATA_DIR 指向需要操作的目录，测试时必须用隔离目录：

```bash
DxCore --mode call --method config.storageInfo --params '{}'
DxCore --mode call --method config.migrateStorage --params '{}'
DxCore --mode call --method config.migrateStorage --params '{"dry_run":false}'
DxCore --mode call --method config.rollbackStorage --params '{}'
DxCore --mode call --method config.rollbackStorage --params '{"dry_run":false}'
```

迁移和回滚默认仅预览。迁移先保存主文件、分片与解析后的完整快照，再提交单文件模式标记。
单文件模式继续写 config.json，保留上一份有效主配置 config.last-good.json，不再双写旧分片。
旧分片留作备份，修改旧分片不再影响当前设置；回滚会把迁移后的最新设置重新生成分片。
回退旧版本程序之前须先回滚存储格式；旧版程序无法识别单文件模式标记。
这些命令只迁移存储格式，保留账号密文和未知配置字段，不替换业务配置。

## 新增界面

社区工具请走 [市场协议](plugins.md)。全新环境只显示 4 页，完整业务组合 10 页。市场测试覆盖长驻内核的启停、迁移和重装。

仅做本地可信 DLL 调试时，使用隔离数据目录、模拟计划任务和 DXB_DEV_PLUGINS=1。旧接口见 plugins-samples/hello-dx。

- DLL 实现 IDxPlugin，注册业务 RPC。
- plugin.json 的 pages 使用 form/table/steps；表单字段键是 name，表格列键是 key。
- 表单提交和步骤执行支持长任务，等待真实终态后再显示完成。
- 插件在内核启动时加载，修改后必须重启内核；没有运行时热加载。
- 插件运行在内核进程中，只加载可信的本地插件。

复杂交互使用原生页面：写 VM、AXAML 与 code-behind，添加 App.axaml 的 DataTemplate，
再在 PageCatalog 登记。颜色引用 Tokens.axaml，并检查浅色、深色与窗口缩放。
图库 VM 按 Images/Files/Ai 分文件，发布 VM 按 Source/Build/Jobs/Log 分文件；修改相应职责文件，
保持主 VM、命令名和 XAML 绑定兼容。ui_tree 会合并这些 partial 文件的属性与命令。

图片批处理使用 imagebatch.preview/run 长任务和独立页面（`imagebatch`），参数/结果契约源码在
src/Shared/ImageBatchContracts.cs。使用、输出规则与验收见 [image-batch.md](image-batch.md)。
每日打卡不再是独立插件页面，而是内嵌在 AI 应用页面的「每日打卡」标签；计划任务、命令行与 RPC 权限随 AI 应用启用状态。

## 命令行与任务恢复

```bash
DxCore --mode call --method sys.ping --params '{}'
DxCore --mode call --method hello.work --params '{"steps":3}' --timeout-ms 10000
DxCore --mode schema
DxCore --mode caps
DxCore --mode version
```

Windows 可执行文件名为 DxCore.exe。call 的日志写 stderr，stdout 只输出 JSON；
长任务会等到真实终态，超时退出非零并请求取消。params 支持 @参数文件。
直接调用需显式设置 DXB_DATA_DIR、DXB_CACHE_DIR、DXB_SCHEDULER_TEST=1 做隔离。

前端 Rpc.RunJobAsync 以事件为主，并通过 task.snapshot 恢复漏收的终态；
update.state 提供更新任务快照。重连时必须重新订阅 Rpc，禁止从“后端空闲”推断成功。

## 验证边界与发布

静态 ui_tree 检查是符号检查；probe 只实例化 VM 并读取数据，不渲染实际控件。
新增的 DxUi.Tests 用真实应用样式渲染控件，检查勾选对比度、按钮居中、弹窗键盘行为以及 完整组合 10 页/子标签/修图侧栏的横向边界。
设置 `DXB_UI_SCREENSHOTS=<目录>` 可保存两种主题和 1080/1280 宽度的测试截图（仅示例数据）。
渲染回归与 VM 探针不能替代原生字体、系统标题栏、DPI 缩放和文件选择器的真实窗口验收。
CI 的 framework-checks 同时检查 Windows/macOS；编写了工作流不等于远程 CI 已运行。

版本从 version.json 进入 MSBuild 自动生成的程序集元数据；version.py 是兼容读取入口。
运行版本、所选源码版本、下一次发布草稿可不同，界面分别标注。

发布仍使用原有 Windows / Mac 构建脚本。打包后生成 release-manifest.json，
校验内置版本、日期、源码摘要、提交、平台与产物 SHA256。

```bash
python tools/dev.py verify-release --manifest <release-manifest.json>
```

上传脚本强制校验清单和干净源码树，源码或产物变化后必须重建。此检查不会上传、安装或覆盖正式程序。
每版发布按 [release-checklist.md](release-checklist.md) 逐项执行：一个主题、补丁号 +1、
门禁通过才推送、双平台哈希核对一致后再打包报告。

Windows 发布时，`DailyCheckin-<版本>-manifest.json` 只签在线更新实际下载的 `code.zip`，
没有代码包时才签完整 ZIP 分卷。附带手动安装器或可选分卷时，另发 `DailyCheckin-<版本>-manifest-full.json`
绑定全部 Windows 产物。两份清单不可互换。发布前用隔离缓存仅下载在线包，验证解压、安装前复核和损坏包拒绝逻辑。

## 本地业务数据库与远程同步

本地资料库位于 `src/DxCore/Library`，商品、SKU、成本等业务模块在 `src/DxCore/Business`。
业务数据默认 SQLite，远程数据库由用户配置，可通过手动同步使用 MySQL。
新增数据表时统一维护本地/远程结构版本、外键、定点金额表示、版本标记和同步基础版本；
发布过的数据库版本需要显式迁移。远程连接和长同步任务走业务模块与有界任务队列。
开发使用隔离数据目录和测试数据库，禁止用实际用户库模拟冲突。
详见 [business-service.md](business-service.md) 和 [local-library.md](local-library.md)。
