# 配置：分片、结构校验与迁移

> 适用版本：1.9.15+（`_schema_version = 3`）
> 相关代码：`src/DxCore/Config/`、`src/DxCore/Store.cs`
> 相关 RPC：`config.schema` / `config.validate` / `config.migrate`

## 一、为什么"分片"但不"分文件"

配置文件仍然只有一个：`%APPDATA%\DailyCheckin\config.json`。

原因很实在：Python 内核、老版本安装包、以及用户手工备份的 `config.bak-*.json` 都按单文件读。
真拆成 `config.d/*.json` 等于单方面改存储协议，老用户升上来会丢配置 —— 这个代价换不来什么好处。

**分片分在代码里**：每个模块声明自己那一节的默认值和字段，`Store.DefaultConfig()` 只是把它们拼起来。
效果是一样的（谁的功能谁维护），但没有兼容风险。

```
ConfigSchema（结构总表）
├── core     打卡调度与账号（顶层键）
├── shop     商品图下载
├── gallery  产品图管理
├── update   在线更新
├── ai       AI 应用
└── toolbox  全能助手
        ↓ 拼装
Store.DefaultConfig() → config.json（单文件，键名层级与 Python 侧一致）
```

## 二、加一个配置项（三步）

以"给工具箱加一个并发数"为例。

**第一步：在对应节里加字段**

```csharp
// src/DxCore/Config/ConfigSchema.cs
Register(new ConfigSection(
    "toolbox", "toolbox", 50,
    new JsonObject
    {
        ["url"] = "https://www.588ku.com/",
        ["delay"] = 800,
        ["page_size"] = 20,
        ["last_dir"] = "",
        ["concurrency"] = 2,          // ← 新增：默认值
    },
    new ConfigField[]
    {
        // ……原有字段
        new("concurrency", ConfigFieldType.Int, 2, "同时抓取的页数（1-4）"),
    },
    "全能助手"));
```

**第二步：版本 +1，补一步迁移**

```csharp
// src/DxCore/Config/ConfigSchema.cs
public const int Version = 3;   // 2 → 3

// src/DxCore/Config/ConfigMigration.cs
new(2, "补 toolbox.concurrency", cfg =>
    Fill(cfg, "toolbox", ("concurrency", 2))),
```

**第三步：验证老配置能升上来**

```bash
DxCore.exe --mode schema --module config   # 看字段是否出现在清单里
# 或者在运行中的内核上：
#   config.validate  → 应为 ok
#   config.migrate   → 应为 changed=false（Load 时已自动迁完）
```

`Fill` 只补**缺失**的键。用户特意把 `concurrency` 设成 1 或 0，迁移不会覆盖。

## 三、三个 RPC

### `config.schema`

```jsonc
// 请求：不传 section 返回全部
{ "section": "toolbox" }
```

```jsonc
// 响应
{
  "version": 2,
  "count": 1,
  "sections": [{
    "name": "toolbox",
    "owner": "toolbox",
    "order": 50,
    "description": "全能助手",
    "defaults": { "url": "https://www.588ku.com/", "delay": 800, "page_size": 20, "last_dir": "" },
    "fields": [
      { "name": "delay", "type": "int", "required": false, "description": "每页之间的等待毫秒数", "default": 800 }
    ]
  }]
}
```

不存在的节返回 `invalid_arg`，消息里带可用节名。

### `config.validate`

检查当前磁盘上的配置：节是否存在、字段类型对不对。

```jsonc
{ "ok": false, "count": 1, "problems": ["toolbox.delay 应为 int"] }
```

只报**结构问题**，不做业务校验（比如 `hour` 是不是 0-23，那是界面的事）。
未知键不报错 —— 老配置里留着已删除功能的字段很常见，判错会让用户起不来。

### `config.migrate`

正常情况下用不到：`Store.LoadConfig()` 读到版本落后会自动迁移，迁移前自动备份成
`config.bak-schema{旧版本}-{时间戳}.json`。

这个方法是给两种情况准备的：

```jsonc
{ "dryRun": true }   // 只看会做什么，不写盘
```

- 迁移逻辑出问题时手动重跑；
- 二开者改完迁移步骤后自测（`dryRun` 先看 `steps` 对不对）。

## 四、类型判定为什么不用 `TryGetValue<long>`

踩过的坑：默认值是 `new JsonObject { ["hour"] = 9 }` 建的，内部是 `JsonValue<int>`。
`JsonValue<int>.TryGetValue<long>()` 返回 **false** —— 它只认 `int`。
于是 `config.validate` 会把所有整数项误报成"应为 int"。

现在统一按 `JsonValueKind` 判断：

```csharp
if (type == ConfigFieldType.Array)  return node is JsonArray;
if (type == ConfigFieldType.Object) return node is JsonObject;
if (node is not JsonValue v) return false;

return type switch
{
    ConfigFieldType.Int or ConfigFieldType.Number => v.GetValueKind() == JsonValueKind.Number,
    ConfigFieldType.Bool => v.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
    _ => v.GetValueKind() is JsonValueKind.String or JsonValueKind.Null,
};
```

## 五、插件怎么加配置节

```csharp
public void Register(IPluginContext ctx)
{
    ConfigSchema.Register(new ConfigSection(
        "myplugin", "myplugin", 200,
        new JsonObject { ["threshold"] = 10 },
        new ConfigField[] { new("threshold", ConfigFieldType.Int, 10, "触发阈值") },
        "我的插件"));

    var cfg = ctx.Services.Get<IConfigStore>().Load();
    var threshold = cfg["myplugin"]?["threshold"]?.GetValue<int>() ?? 10;
    // ……
}
```

注意两点：

1. **同名节会抛错**。插件不能改内置节的默认值，否则"内置功能行为突然变了"这类问题极难查。
2. **插件节不进 `DefaultConfig` 的备份承诺**。插件被删掉后，它的节会留在 config.json 里（不报错、不清理），重装插件还能接着用。

## 六、一个必须记住的坑：拼默认值时不能平铺

`ConfigSchema.Defaults()` 的第一版把所有节的 `Defaults` 都塞进了顶层，结果
`shop.username`、`toolbox.url`、`gallery.roots` 全变成顶层键；`gallery.ai` 还和 AI 节撞名，
把 `model / size / hint` 混进了 `cfg.ai`。

现象很隐蔽：功能都正常（Python 按 `cfg["shop"]` 取，不受影响），只是配置文件里多出
三十来个垃圾键，`cfg.ai` 里混着 `gallery.ai` 的字段。

所以拼装规则是死的：

- **core 节的键在顶层**（`enabled / hour / accounts …`）；
- **其余节一律是嵌套对象**（`cfg["shop"]`、`cfg["toolbox"]` …）；
- `Upgrade` 的 step 0 也不能给 core 建 `cfg["core"]` —— 没有任何代码读它。

已升到 v2 的配置由 `v2→v3` 自动清理：删平铺的顶层字段、删 `cfg.core`、
删 `cfg.ai` 里混进来的 gallery 字段。清理只删「确认是垃圾」的键，
用户自定义的节（如 `release`）与自定义字段不动。

## 七、迁移的边界

| 会做 | 不会做 |
|---|---|
| 补缺失的节与字段 | 删用户已有的键 |
| 把类型不对的容器拉回默认（`Normalize`，每次读都跑） | 改用户设的值（包括空串） |
| 迁移前备份 | 迁移失败时阻断启动（单步失败只跳过该步） |
| 版本号写回 `_schema_version` | 降级（高版本配置被低版本读到，只按本版本结构规整） |

`Normalize` 与 `Upgrade` 的分工：

- `Normalize`：**每次**读配置都跑，防手改坏、防老版本写坏，保证界面拿到的结构永远可用；
- `Upgrade`：只在版本落后时跑，负责"补新字段"，不负责"修坏数据"。
