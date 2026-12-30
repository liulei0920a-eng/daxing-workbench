# 底层技术：两个进程、一套行协议

这份文档讲「它是怎么搭起来的」，不含发版步骤（那是 `build-release.md`）和踩坑清单
（`pitfalls.md`）。要改代码或做二开，先看这里。

## 1. 整体形态

整个程序是**两个独立的 exe**，不是单体：

```
DxWorkbench.exe   界面进程（Avalonia 11 / .NET 10 自包含）
   │  stdin/stdout 上的 JSONL
   ▼
DxCore.exe        内核进程（.NET 10 自包含，无界面）
   │
   ├─ Playwright → 商品图抓取、打卡
   ├─ ONNX Runtime → 验证码识别
   └─ 系统 API → 计划任务、DPAPI 加密、文件操作
```

关键约定：

- **前端不引用内核程序集**，两边只靠协议通信。所以 `src/DxWorkbench.App/DxWorkbench.App.csproj`
  里没有对 `DxCore` 的 `ProjectReference`，改内核不需要重编界面（反之亦然）。
- 内核由前端**拉起**，不是用户手动启动。发现顺序见 `BackendClient`：`DXB_BACKEND`
  环境变量 → 程序目录 `DxCore.exe` → `backend\DxCore.exe` → `install_dir.txt`。
- 内核崩溃时前端能感知（`BackendClient.Crashed`），正在等待的调用会立刻失败，
  不会让界面干等到超时。

## 2. RPC 协议（`src/DxCore/Protocol.cs`）

一行一条 JSON，UTF-8，不带换行。四种帧：

```jsonc
{"id":1,"method":"config.get","params":{}}            // 请求
{"id":1,"result":{...},"error":null}                  // 响应
{"id":1,"result":null,"error":{"code":"invalid_arg","message":"...","detail":"..."}}  // 错误
{"event":"log","data":{"line":"..."}}                 // 事件（没有 id）
```

硬规矩：

| 规则 | 说明 |
|---|---|
| `id` 由前端生成 | 内核原样回带，用于配对 |
| `result` / `error` 永远同时存在 | 二者互斥，不是「有就发」 |
| 事件没有 `id` | 只有 `event` + `data` |
| **协议只增不改** | 破坏性变更必须升 `Protocol.ProtocolVersion`（当前为 1） |

错误码是**结构化**的，前端按 `code` 分支，不要去 match 中文文案：

`bad_request` / `unknown_method` / `not_found` / `invalid_arg` / `internal` / `busy`

业务侧抛 `RpcException(code, message, detail)` 就能自定义码（见 `Contracts/RpcContracts.cs`）；
抛普通 `ArgumentException` 会被统一折成 `invalid_arg`。

## 3. 内核分层

调用链是四层，每层职责单一：

```
RpcHost          收帧、分发、错误兜底、写回
  └ IRpcMap      契约登记（Handle），负责 DTO 绑定 + 校验 + 序列化
      └ IDxModule  业务模块，只写业务
          └ 实现类   AiApp / ShopScraper / Toolbox / Captcha …（真正的脏活）
```

**为什么要有 `IRpcMap` 这一层**：业务模块只依赖接口，不直接碰 `RpcHost`。
将来把 stdio 换成命名管道或 WebSocket，业务代码零改动。

### RpcHost（`src/DxCore/RpcHost.cs`）

- `Main` 按 `--mode` 分支：`serve`（默认）/ `schema` / `caps` / `plugins` / `selftest`。
- 每个请求在工作线程上跑，异常统一转成 `error` 帧，不会打死进程。
- 进程级兜底：`AppDomain.UnhandledException` + `TaskScheduler.UnobservedTaskException`，
  未捕获异常会把堆栈写进 `app.log`（`InstallCrashGuard`）。

## 4. 模块系统（`src/DxCore/Modules/IDxModule.cs`）

```csharp
public interface IDxModule
{
    string Name { get; }              // 也是 RPC 前缀：gallery.list → gallery
    int Order => 100;                 // 小的先注册
    void Register(IRpcMap map);       // 登记本模块方法
    void Start() { }                  // 全部注册完之后调一次（可解析别的模块）
    void Shutdown() { }               // 逆序收尾
}
```

`ModuleHost` 负责三件事：按 `Order` 排序注册 → 注册齐了再逐个 `Start()` → 退出时**逆序** `Shutdown()`。
`Start()` 里不要放长时间阻塞的活（它跑在启动路径上），适合做自检、补迁移。

当前 **14 个模块**（`src/DxCore/Domains/Domains.cs`）：

| 模块 | 前缀 | 职责 |
|---|---|---|
| `ConfigModule` | `config.*` | 读写、结构、校验、迁移 |
| `SysModule` | `sys.*` | 版本、路径、打开文件、退出 |
| `LogModule` | `log.*` | 日志查看与清空 |
| `JobModule` | `job.*` | 长任务清单与取消 |
| `CheckinModule` | `checkin.*` | 打卡、验证码、计划任务 |
| `GalleryModule` | `gallery.*` | 产品图扫描、备注、回收站 |
| `AiModule` | `ai.*` | 设置、模型、对话、出图/视频/语音 |
| `ShopModule` | `shop.*` | 商品图下载、诊断、手动登录 |
| `StorageModule` | `storage.*` | 数据/缓存目录迁移与清理 |
| `ToolboxModule` | `toolbox.*` | 全能助手、表格导入导出 |
| `UpdateModule` | `update.*` | Windows 更新（Gitee） |
| `MacUpdateModule` | `update.*` | macOS 更新（GitHub + dmg），Windows 空转 |
| `ReleaseModule` | `release.*` | 一键发版（构建/发布/文档） |
| `PluginModule` | `sys.plugins` | 插件清单 |

> `UpdateModule` 和 `MacUpdateModule` 都注册 `update.*`，靠内部平台分支互斥，
> 不是重复注册——加模块时注意别踩这个模式。

## 5. 契约层（`src/DxCore/Contracts/`）

**98 个 RPC 方法，98 个是 typed 的（100%）**，没有「老式 `JsonObject` 裸传」了。

写法是「请求/响应各一个 record」：

```csharp
public sealed record LogTailRequest(int? Lines);
public sealed record GalleryRenameRequest(string? From, string? To);

map.Handle<LogTailRequest, JsonObject>("log.tail", r => Tail(r.Lines ?? 200));
```

契约层的三件事都收在 `RpcMap` 里，业务方法不用管：

1. **绑定**：前端发 camelCase，C# 侧是 PascalCase，`PropertyNameCaseInsensitive = true` 统一。
2. **校验**：record 构造参数「无默认值且不可空」即必填，缺了报 `invalid_arg`。
3. **序列化**：出参一律 camelCase，`null` 字段不输出。

可空性是**契约的一部分**：`int?` 表示「可不传」，`int` 表示「必须传」。
想让某个字段「传了非法值就保持原值」，就用 `JsonNode?` 而不是 `int?`——
`TryGetValue<int>` 失败时可以跳过，而不是整个请求报错（`shop.save` 就是这么处理的）。

`schema` 模式可以把契约导出成 JSON 给文档和前端类型生成用：

```bash
DxCore.exe --mode schema              # 全部
DxCore.exe --mode schema --module ai  # 单个模块
```

## 6. 能力容器（`src/DxCore/Capabilities/`）

能力是「跨模块的横切服务」，注册在 `DxServices` 容器里，模块构造函数注入：

| 接口 | 实现 | 用途 |
|---|---|---|
| `IAiCapability` | AI 网关（模型、余额、对话） | 任何模块要调 AI 都走它 |
| `IBrowserCapability` | Playwright 封装 | 抓取、登录、截图 |
| `IImageCapability` | SkiaSharp / 图片处理 | 缩放、裁剪、格式转换 |

`ModuleHost.Services.Get<IAiCapability>()` 拿实例；`ModuleHost.Find<T>()` 拿可选的（没有返回 null）。

**能力是「有就用、没有就降级」**：`--mode caps` 输出里 `browser/image/ai` 三个布尔值，
就是给二开者判断当前环境支持什么的。

## 7. 数据与安全

- **路径**：`src/Shared/StoragePaths.cs`（两个 exe 都 link 这一份）。
  Windows 是 `%APPDATA%\DailyCheckin`，macOS 是 `~/Library/Application Support/DailyCheckin`。
- **配置**：`config.json`，`Store` 负责读写。合并规则见 `Config/ConfigIo.cs`：
  先剔掉前端回传的 `_` 开头只读字段 → 深合并 → 把「合并后变空」的密钥补回原值
  （否则前端一次保存就把密码清空了）。
- **加密**：Windows 走 DPAPI，macOS 走 AES-GCM（`MacPlatform`）。密文格式两边不同，
  换平台要重新填一次密码，这是有意的。
- **日志**：`app.log`，超过 5MB 滚成 `app.log.1`（只留一份）。界面和内核写同一份，
  界面侧的行前面带 `[UI]`。读日志走 `Store.TailLog`（环形缓冲），不整份进内存。

## 8. 前端（`src/DxWorkbench.App/`）

Avalonia 11 + CommunityToolkit.Mvvm，**编译期绑定**（`AvaloniaUseCompiledBindingsByDefault`）。

```
Program.cs        单实例锁 + 崩溃兜底 + 启动 Avalonia
App.axaml.cs      托盘、激活信号监听、退出收尾
Services/
  BackendClient   拉起内核、收发帧、重连、崩溃通知
  Rpc             业务门面：CallAsync / RunJobAsync / CancelAsync
  PageCatalog     页面登记表（导航、图标、排序都靠它）
  ThemeService    浅色/深色
ViewModels/       每个页面一个 VM
Pages/            每个页面一个 axaml
```

两套调用方式，别用错：

- **`CallAsync`**：普通请求，直接等结果。
- **`RunJobAsync`**：长动作（下载、抓取、AI 生成），先回 `job` id，进度和结果走事件。
  早到的事件会被 `Rpc` 按 job id 存住，登记 waiter 时补发——避免界面永久卡在「正在…」。

界面颜色只引用 `Styles/Tokens.axaml` 的令牌，改完必须验浅色 + 深色两套。

## 9. 产物结构

发布目录分两层，更新时也是分开走的：

```
DxWorkbench.exe          ┐
DxCore.exe               ├ 代码层：每次发版都变，走 Gitee ldaxing/daxing-workbench
前端 dll / build_info.json ┘
_internal/               ┐
  playwright/driver/node.exe  ├ 环境层：只在升 ENV_VERSION 时变，走 Gitee ldaxing/huanjing
  ddddocr/common_old.onnx     ┘
其余顶层 dll（.NET / Avalonia 运行时）→ 环境层
```

`build_info.json` 是版本真源（`version` / `env`），更新器靠它校验「装的是不是这一版」。

## 10. 三条不能破的线

1. **协议只增不改**：删方法、改字段类型、改语义都要升 `Protocol.ProtocolVersion`（当前 1）并在 CHANGELOG 写明；1.9.18 起 Python 内核已删除，不再有第二份协议实现需要同步。
2. **方法名前缀即模块名**：`gallery.*` 只能由 `GalleryModule` 注册，二开加方法别抢别人的前缀。
3. **环境层不动**：改 `_internal` 里的东西等于换环境包，要升 `ENV_VERSION` 并重新发环境包，
   否则老用户更新后缺文件。
