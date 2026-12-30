# 模块、能力与页面（P1–P5 落地手册）

> 适用版本：v1.9.14 之后（P0 契约层已就位）
> 读完这一篇，你应该能：加一个 RPC 模块、加一个页面、用三大能力拼一条业务流程、
> 加一个配置节、写一个插件。配置与插件各自还有专篇：[`config.md`](config.md)、[`plugins.md`](plugins.md)。

> 当前说明：内置模块均通过 IDxModule 组装，Domains/ 仅保留入口。图片批处理见 [image-batch.md](image-batch.md)。
> 统一验证用 tools/dev.py，版本只改 version.json。下面的 P0–P8 示例保留演进背景，
> 实际命令与边界以 agent-workflow.md、AGENTS.md 和运行时 schema 为准。

---

## 一、全景

```
src/DxCore/
  Contracts/            P0 契约层：Handle<TReq,TRes>、schema、错误码
  Modules/              P1 模块层：DxServices（容器）、IDxModule、ModuleHost、IConfigStore/ITaskRunner
  Capabilities/         P3 能力层：IBrowserCapability、IImageCapability、IAiCapability
  Domains/              DomainRegistry 组装入口
  ImageBatch/           本地批量压缩、扫描、方向校正与处理报告
  Checkin/              P8：打卡（module / config / login / signin / runner / captcha / scheduler）
  Release/              P7：一键发版（module / build / publish / git / docs / toolchain）
  Update/               P6：更新（module / api / package / apply）
  Modules/ToolboxModule.cs   P1 首个实例化模块（原 Domains/ToolboxDomain.cs）

src/DxWorkbench.App/
  Services/PageCatalog.cs   P2 页面登记表
  Services/Icons.cs         P2 导航图标
  ViewModels/               各页 VM（都继承 PageViewModel）
```

启动顺序（`DomainRegistry.RegisterAll`）：

```
容器注册 IConfigStore / ITaskRunner
   → CapabilityRegistry.Register（浏览器 / 图片 / AI）
      → 老域 static Register()
         → ModuleHost.Add<ToolboxModule>()（构造函数注入）
            → ModuleHost.Start(map) 逐个 Register
退出时 ModuleHost.Shutdown() 逆序收尾（ToolboxModule 关浏览器）
```

---

## 二、P1：写一个模块

```csharp
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Domains;

public sealed record PingRequest(string? Text);
public sealed record PingResult(string Echo, int Length);

public sealed class DemoModule : IDxModule
{
    private readonly IConfigStore _config;      // 容器注入，不再 Store.LoadConfig()
    private readonly ITaskRunner _tasks;        // 包装 Jobs，便于替换

    public DemoModule(IConfigStore config, ITaskRunner tasks)
    {
        _config = config;
        _tasks = tasks;
    }

    public string Name => "demo";
    public int Order => 50;                     // 小的先注册

    public void Register(IRpcMap map)
    {
        map.Handle<PingRequest, PingResult>("demo.ping", req =>
            new PingResult(req.Text ?? "", (req.Text ?? "").Length));

        // 长任务：立刻返回 job id，结果走 job.done 事件
        map.Handle<EmptyRequest, System.Text.Json.Nodes.JsonObject>("demo.scan", _ =>
            _tasks.Start("demo-scan", job =>
            {
                job.Status("正在扫描…");
                return new System.Text.Json.Nodes.JsonObject { ["ok"] = true };
            }));
    }
}
```

挂上去只要一行（`DomainRegistry.RegisterAll` 里）：

```csharp
ModuleHost.Add<DemoModule>();
```

### 容器规则

| 项 | 说明 |
|---|---|
| 生命周期 | 全部单例，工厂只执行一次 |
| 注册 | `Services.Add<T>(instance)` 或 `Services.Add<T>(s => new T(...))` |
| 取用 | `Services.Get<T>()` / `TryGet<T>()` / `ModuleHost.Find<T>()` |
| 构造 | `Services.Create(type)` 选「参数最多且全部可解析」的构造函数，解析不到再看默认值 |
| 边界 | 没注册的服务不会被反射偷偷 new，直接抛错（错误信息里列出缺哪个） |

### 收尾

`Shutdown()` 默认空实现。需要释放资源的模块覆写它，`ModuleHost` 会**逆序**调用
（后启动的先收），所以「浏览器模块先关、任务表后清」不会倒挂。

> 迁移已收尾：14 个模块全部是 `IDxModule`，`Domains/` 只剩 `Domains.cs` 一个组装入口，
> 没有 `static Register()` 了。加域就写一个模块类 + `ModuleHost.Add<T>()` 一行，
> 编译 + 跑 `--mode caps` 确认注册上了。

---

## 三、P2：加一个页面

三步，其中只有第 3 步会碰到既有文件（一行）。

1. 写 VM：`src/DxWorkbench.App/ViewModels/XxxPageViewModel.cs`

```csharp
public sealed class XxxPageViewModel : PageViewModel
{
    public XxxPageViewModel(Rpc rpc) : base(rpc)
    {
        Title = "我的工具";
        Subtitle = "一句话说明";
    }

    protected override async Task LoadCoreAsync()
    {
        var res = await Rpc.CallAsync("demo.get");
        // ...
    }
}
```

2. 写视图：`src/DxWorkbench.App/Views/Pages/XxxPage.axaml`，并在
   `App.axaml` 的 `DataTemplates` 里加一条 `<DataTemplate DataType="vm:XxxPageViewModel">`。

3. 登记（`Services/PageCatalog.cs`）：

```csharp
new("xxx", "我的工具", Icons.Spark, 60, rpc => new XxxPageViewModel(rpc)),
```

`Order` 决定导航顺序（现有 10/20/30/40/50/90，留了空档）。
定制版可以在窗口创建前调 `PageCatalog.Register(new PageDescriptor(...))` 动态追加。

---

## 四、P3：三大能力

### 接口一览

| 能力 | 关键方法 |
|---|---|
| `IBrowserCapability` | `OpenAsync` / `StatusAsync` / `CloseAsync` / `QueryManyAsync` / `ScanXianyuAsync` / `BfStart|Snapshot|Data|StopAsync` / `Shutdown` |
| `IImageCapability` | `IsImage` / `ReadInfo` / `UniquePath` / `SendToRecycleBin` / `CopyToClipboard` |
| `IAiCapability` | `HasKey` / `CreateClient` / `ModelsAsync` / `BalanceTextAsync` / `ChatAsync` / `GenerateAsync` |

取用方式：

```csharp
// 新模块：构造函数注入
public MyModule(IAiCapability ai, IBrowserCapability browser, IImageCapability image) { ... }

// 老 static 域：迁移期的桥（新代码别用）
var ai = Caps.Ai;
```

### 编排示例：抓图 → AI 重绘 → 入库（15 行）

```csharp
public async Task<int> RedrawAsync(IReadOnlyList<string> sources, string prompt, string outDir)
{
    var ai = Caps.Ai;
    var image = Caps.Image;
    var model = ai.CreateClient();                       // 没配 Key 会抛 AiError("config")
    var done = 0;

    foreach (var src in sources.Where(image.IsImage))
    {
        var prms = new JsonObject
        {
            ["prompt"] = prompt,
            ["image"] = AiApp.DataUrl(src),               // 参考图转 data url
            ["n"] = 1,
        };
        var files = await ai.GenerateAsync("image", model: "gpt-image-1", prms, outDir,
            status: s => Store.Log($"[重绘] {s}"));
        foreach (var f in files) done++;                   // 需要入库就调 Gallery 的写库方法
    }
    return done;
}
```

要点：
* 能力层不认识 `Job`，进度/取消通过 `status`、`stop`、`checkpoint` 回调传进来 ——
  在模块里 `status: job.Status, checkpoint: job.Check` 就复用了现有的进度条与取消按钮；
* 生成结果落在 `outDir`，返回本地绝对路径，后续入库/改名随便接；
* 想让 AI 直接读本地图，`AiApp.DataUrl(path)` 已经处理好编码与大小。

---

## 五、验证

```bash
dotnet build src/DxCore/DxCore.csproj          # 后端
dotnet build src/DxWorkbench.App/DxWorkbench.App.csproj
./src/DxCore/bin/Debug/net10.0/DxCore.exe --mode caps     # 容器 + 模块 + 契约化进度
./src/DxCore/bin/Debug/net10.0/DxCore.exe --mode schema   # 全量接口清单
python tools/gen_api_doc.py                              # 刷新 docs/api.md
```

`--mode caps` 输出示例：

```json
{
  "capabilities": { "browser": true, "image": true, "ai": true },
  "ai_key": true,
  "modules": [ { "name": "toolbox", "type": "ToolboxModule", "order": 100 } ],
  "rpc": 81,
  "typed": 15
}
```

---

## 六、两个容易踩的点

1. **参数名两种风格都收**：`RpcMap` 会把 `page_size` 自动补一份 `pageSize` 别名，
   DTO 写 `PageSize` 就能同时接受两种写法（大小写也不敏感）。新增接口不必再纠结风格。
2. **必填判定看可空标注**：`string?` / `int?` 算可选，`string` / `int` 算必填；
   缺必填会在进业务代码前返回 `invalid_arg`，不会变成 NullReferenceException。

---

## 七、P4 / P5 新增的两个模块

P1 的 `ToolboxModule` 是"迁过来的老功能"，下面两个是"新写的"，可以当作模板。

### `ConfigModule`（Order = 5）

```csharp
public sealed class ConfigModule : IDxModule
{
    public string Name => "config";
    public int Order => 5;                       // 配置是地基，先注册

    private readonly IConfigStore _store;
    public ConfigModule(IConfigStore store) => _store = store;   // 构造函数注入

    public void Register(IRpcMap map)
    {
        map.Handle<ConfigSchemaQuery, ConfigSchemaResult>("config.schema", q => Describe(q.Section));
        map.Handle<EmptyRequest, ConfigValidateResult>("config.validate", _ => /* … */);
        map.Handle<ConfigMigrateQuery, ConfigMigrateResult>("config.migrate", q => Migrate(q.DryRun));
    }
}
```

注意 `Order = 5`：`ModuleHost.Start` 按 Order 升序注册，配置类方法先就位，
后面的模块注册时可以依赖它。

### `PluginModule`（Order = 900）

```csharp
public sealed class PluginModule : IDxModule
{
    public string Name => "plugin";
    public int Order => 900;   // 最后注册，sys.plugins 能看到前面所有模块
    public void Register(IRpcMap map)
        => map.Handle<EmptyRequest, PluginListResult>("sys.plugins", _ => /* … */);
}
```

真正的加载在 `DomainRegistry` 末尾：

```csharp
ModuleHost.Add<ConfigModule>();
ModuleHost.Add<ToolboxModule>();
ModuleHost.Add<PluginModule>();
ModuleHost.Start(RpcContracts.Map);      // 内置方法全部就位
PluginLoader.LoadAll(RpcContracts.Map);  // 插件最后加载，冲突检查才有意义
```

顺序反了会怎样：插件先加载就能抢注内置方法名，`GuardedRpcMap` 的冲突检查会失效。

## 八、P6 状态：`update.*` 已迁完

| 阶段 | 内容 | 状态 |
|---|---|---|
| P6 | `update.*` 13 个方法迁到 `src/DxCore/Update/` | **已完成（v1.9.15）** |
| P6+ | 删掉 Python 旧内核与 `LegacyBridge.cs`（减 9.2k 行、发布目录从 626MB 降到 288MB） | **已完成（v1.9.18）** |
| P7 | `release.*` 10 个方法从 1267 行静态类拆成 `src/DxCore/Release/` 七个服务 + 一个模块 | **已完成（v1.9.18）** |
| P8 | `checkin.*` 4 个方法 + 打卡引擎（1921 行）拆成 `src/DxCore/Checkin/` 六个文件 + 两个原有能力文件 | **已完成（v1.9.18+）** |

`update.*` 全部由 `src/DxCore/Update/` 实现，1.9.18 起没有 Python 内核、没有桥接进程，
也没有 `DXB_LEGACY_UPDATE` 回退开关。
实施细节、验证记录与删除步骤见 [`p6-update-migration.md`](p6-update-migration.md)。
