# 二次开发：三条路怎么选

先分清要动哪一层，选错路会白干：

| 目标 | 该走哪条 | 要不要重打包 | 界面能改吗 |
|---|---|---|---|
| 加后端能力（新 RPC 方法） | **插件** | 不用 | 不能 |
| 加后端能力 + 界面入口 | **定制版**（改源码） | 要 | 能 |
| 改现有行为 / 修 bug | 改源码 | 要 | 能 |

一句话：**插件只能扩后端，界面是另一个进程，插件碰不到。**

## 更常见的四种"加功能"（v1.9.25 起）

真正高频的需求往往不是"加 RPC"，而是下面四种，优先走这些现成扩展点：

| 需求 | 怎么做 | 要动的文件 |
|---|---|---|
| **加浏览器任务** | 拿 `Caps.Browser.Session()`，用 `IBrowserPage` 的 `Goto/Eval/Shot/DownloadImages/WaitFor` 原语编排，业务放自己的 `XxxTasks.cs` | 只加 1 个模块文件 + 注册一行；**不改能力接口** |
| **加 AI 小工具** | 写一份 JSON 提示词模板（含 `{{变量}}`），调 `ai.prompt.run`；或调 `ai.prompt.save` 直接写进用户目录 | 0 代码（模板文件），详见 `docs/ai-prompts.md` |
| **加可取消的长任务** | 用 `WorkflowRunner.Run(job, ctx => ...)`，靠 `ctx.Step/Retry/Checkpoint` 拿进度、重试和取消；任务自动进「任务中心」 | 业务模块里 1 处调用 |
| **加一个界面页** | 写 VM + axaml，`App.axaml` 注册 DataTemplate，`PageCatalog` 加一行；RPC 用 `RpcTyped` 的强类型代理 | 3 个文件，不碰 MainWindow |

浏览器能力层已经刻意"原语化"：`IBrowserCapability` 只有生命周期，`IBrowserSession` 只给通用页面操作。
**任何业务词（兑换码、闲鱼、店铺）都不该出现在 `Capabilities/` 里** —— 那是 1.9.25 之前的坏味道，已清理。

---

## 一、写一个插件（不改源码，不动安装包）

### 1. 建工程

照 `plugins-samples/hello-dx/` 抄。关键是 `csproj` 里这一行：

```xml
<Reference Include="DxCore">
  <HintPath>$(DxCorePath)</HintPath>
  <Private>false</Private>   <!-- 必须 false -->
</Reference>
```

`Private=false` 不能漏。漏了会把 `DxCore.dll` 复制到插件目录，插件的
`AssemblyLoadContext` 会加载一份新的 `DxCore`，`IDxPlugin` 就成了「两个不同的类型」，
加载器找不到实现——表现为「插件编译成功但加载失败」，很难查。

`DxCorePath` 指向内核的 `DxCore.dll`：

```
../../src/DxCore/bin/$(Configuration)/net10.0/DxCore.dll
```

### 2. 实现 `IDxPlugin`

```csharp
using DxCore.Contracts;
using DxCore.Plugins;

namespace MyPlugin;

// 请求 / 响应都写 record：契约层靠构造参数生成文档、判断必填
public sealed record PingRequest(string? Who = null);
public sealed record PingResult(string Message);

public sealed class MyPlugin : IDxPlugin
{
    public string Name => "my-plugin";
    public string Version => "1.0.0";
    public string Description => "示例";

    public void Register(IPluginContext ctx)
    {
        // 方法名建议「插件名.动作」，避免和内置前缀撞车
        ctx.Map.Handle<PingRequest, PingResult>("my-plugin.ping",
            r => new PingResult($"pong {(r.Who ?? "anonymous")}"));

        ctx.Log("已注册 my-plugin.ping");
    }
}
```

`IPluginContext` 只给四样东西，刻意收窄：

| 成员 | 用途 |
|---|---|
| `Map` | 注册 RPC |
| `Services` | 容器：`Get<IAiCapability>()` 等 |
| `PluginDir` | 插件自己的目录，放资源文件 |
| `Log(msg)` | 写 `app.log`，自动带 `[plugin:名字]` 前缀 |

### 3. 部署

```
%APPDATA%\DailyCheckin\plugins\my-plugin\
    MyPlugin.dll
    plugin.json
```

`plugin.json`：

```json
{
  "name": "my-plugin",
  "version": "1.0.0",
  "assembly": "MyPlugin.dll",
  "enabled": true
}
```

`assembly` 可省略（省略时扫描目录里所有 dll 找 `IDxPlugin` 实现）；
`enabled: false` 可临时停用而不删文件。

### 4. 验证

```bash
DxCore.exe --mode plugins     # 列出已加载插件、注册了哪些方法、失败原因
```

输出里每个插件一行 `[OK]` 或 `[FAIL]`，退出码 0/1，适合脚本判断。

### 5. 插件的限制（刻意的）

- **不能覆盖已存在的方法名**：冲突直接注册失败，避免插件把内置功能顶掉。
- **不能加界面**：要加页面只能走定制版。
- **`Register` 抛异常只让这一个插件失效**，不影响主程序和其它插件。
- `Register` 里不要做耗时初始化（它在启动路径上）。

---

## 二、给内置模块加一个 RPC 方法

最常见的二开。四步：

### 1. 选模块

按前缀找归属（`gallery.*` → `GalleryModule`）。新功能属于哪个域就加在哪个模块，
**不要新开前缀**除非真的是新域。

### 2. 写 DTO

```csharp
// 参数：必填用非空类型，可选用 ?，需要容错就用 JsonNode?
public sealed record GalleryTagRequest(string? Path, string? Tag);

// 返回值：能给 record 就给 record；结构不固定才用 JsonObject
public sealed record GalleryTagResult(bool Ok, string Tag);
```

**可空性就是契约**：

| 写法 | 含义 |
|---|---|
| `string Path` | 必填，缺了报 `invalid_arg` |
| `string? Path` | 可选 |
| `JsonNode? Value` | 可选且容错：类型不对可以自己跳过，不让整个请求失败 |

### 3. 登记

```csharp
map.Handle<GalleryTagRequest, GalleryTagResult>("gallery.tag", r => Tag(r));
```

在模块的 `Register(IRpcMap map)` 里加这一行就完了。绑定、校验、序列化都由契约层做。

错误用 `RpcException`：

```csharp
throw RpcException.NotFound("图片");        // code = not_found
throw RpcException.Invalid("路径为空");     // code = invalid_arg
throw RpcException.Busy("正在扫描");        // code = busy
```

### 4. 验证契约生效

```bash
DxCore.exe --mode schema --module gallery   # 应能看到新方法，typed=true
python tools/core_smoke.py --exe D:/Apps/DailyCheckin/DxCore.exe
```

### 前端怎么调

```csharp
var r = await _rpc.CallAsync("gallery.tag", new { path, tag });
var ok = r.GetProperty("ok").GetBoolean();
```

长动作（超过 1 秒）用 `RunJobAsync`，进度走 `job.progress` 事件。

---

## 三、加一个业务模块

一个域需要独立状态或独立生命周期时才值得开模块。两步：

### 1. 写模块类

```csharp
namespace DxCore.Mine;

public sealed record MineListRequest(int? Limit);

public sealed class MineModule : IDxModule
{
    public string Name => "mine";
    public int Order => 120;          // 默认 100；要早于谁就调小

    public void Register(IRpcMap map)
    {
        map.Handle<MineListRequest, JsonObject>("mine.list", r => List(r.Limit ?? 50));
    }

    // 全部模块注册完之后调一次，可解析别的模块
    public override void Start()
    {
        var cfg = ModuleHost.Find<IConfigStore>();
        // 自检、补迁移放这里，不要阻塞
    }

    public void Shutdown() { /* 关资源 */ }
}
```

依赖走构造函数注入：

```csharp
public MineModule(IConfigStore cfg, ITaskRunner tasks, IAiCapability ai) { … }
```

### 2. 注册

`src/DxCore/Domains/Domains.cs` 的 `RegisterAll()` 里加一行：

```csharp
ModuleHost.Add<MineModule>();
```

顺序由 `Order` 决定，不用管加在哪一行。

### 3. 想加横切能力（很少需要）

`Capabilities/` 下加接口 + 实现，然后在 `CapabilityRegistry.Register` 里登记，
`--mode caps` 就能看到。加之前先确认 `IAiCapability` / `IBrowserCapability` /
`IImageCapability` 是否已经够用——大多数需求是够的。

---

## 四、加一个界面页面（定制版）

### 1. 写 VM

继承 `PageViewModel`，构造函数接 `Rpc`：

```csharp
public partial class MinePageViewModel : PageViewModel
{
    private readonly Rpc _rpc;
    public MinePageViewModel(Rpc rpc) { _rpc = rpc; }
}
```

### 2. 写 axaml

放 `Pages/MinePage.axaml`，颜色**只引用** `Styles/Tokens.axaml` 的令牌，
不要写死颜色值——否则深色模式会瞎。

### 3. 登记

`Services/PageCatalog.cs` 加一行：

```csharp
new("mine", "我的功能", Icons.Spark, 60, rpc => new MinePageViewModel(rpc)),
```

`Order` 决定左侧导航顺序（现有 10/20/30/40/50/90，留了插队空间）。
Key 重复会直接抛错，不会静默覆盖。

`MainWindowViewModel` 不用动——导航、图标、排序都由登记表驱动。

---

## 五、加一个配置节

配置结构是集中校验的（`Config/ConfigSchema.cs`），新节要登记，否则
`config.validate` 和迁移逻辑不认它：

```csharp
ConfigSchema.Register(new ConfigSection
{
    Name = "mine",
    Title = "我的功能",
    Fields = new[] { /* 字段定义 */ },
});
```

不登记也能读写（`config.json` 是自由 JSON），但**校验、默认值、迁移都不会管它**，
升级时容易出问题。

---

## 六、改完必须过的检查

```bash
dotnet build DxWorkbench.slnx            # 0 警告 0 错误
DxCore.exe --mode selftest               # 纯逻辑自检，最快
DxCore.exe --mode schema                 # 新方法在不在、typed 是不是 true
DxCore.exe --mode caps                   # 模块数与能力是否符合预期
python tools/core_smoke.py --exe <内核>   # 98 项协议冒烟，别只看自己改的那块
python tools/ui_session.py --exe <界面>   # 界面改动必须跑
```

界面改动还要**浅色 + 深色各截一张**确认。

---

## 七、三条红线

1. **不要改 `ProtocolVersion` 之外的协议语义**。加方法随便加；删方法、改字段类型、
   改错误码含义，都必须升 `Protocol.ProtocolVersion` 并在 CHANGELOG 写明，
   否则老客户端会静默出错（1.9.18 起没有第二份 Python 协议实现）。
2. **不要抢方法名前缀**。`gallery.*` 只能由 `GalleryModule` 注册。插件用 `插件名.动作`。
3. **不要动 `_internal/`**。那是环境层，改了等于换环境包，要升 `ENV_VERSION` 并重新发布，
   否则老用户更新后缺文件、跑不起来。
