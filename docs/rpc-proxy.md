# 强类型 RPC 代理（自动生成）

前端不必再手写 `Str(res, "xxx")` / `Bool(res, "xxx")`：后端 `--mode schema` 吐出的字段级契约可直接生成 C# DTO 与扩展方法。

## 重新生成

```bash
# 1) 先让内核把 schema 落到文件（不要用 subprocess capture_output，沙箱里会挂住）
DxCore.exe --mode schema > D:/DxBuild/schema_proxy.json

# 2) 跑生成器
python tools/gen_rpc_proxy.py --schema D:/DxBuild/schema_proxy.json
```

也可以交给脚本自己取：`python tools/gen_rpc_proxy.py --exe <DxCore.exe 路径>`；它用临时文件重定向 stdout，不会用 `capture_output=True`。

产物：`src/DxWorkbench.App/Services/RpcGenerated.cs`（自动生成，勿手改）。`--out` 可改输出路径。
`--mode schema` 在 `RpcHost` 里已用 `verbose: true`，response 字段默认就在 JSON 里。若文件开头混了插件日志，脚本会从第一个 `{` 开始解析。

## 命名规则

- 方法：`RPC 名去点转 PascalCase + Async`，如 `update.info → UpdateInfoAsync`、`ai.prompt.get → AiPromptGetAsync`。
- DTO：`<方法名><Request/Response>`，如 `UpdateInfoResponse`；嵌套对象按字段路径追加，如 `AiGetResponseModelsItemValue`。
- 请求字段变成可选参数（必填在前），末尾固定 `int timeoutMs = 30000, CancellationToken ct = default`。
- DTO 字段带 `[JsonPropertyName]` 对齐 schema 的 camelCase；可空字段用 `?`，数组用 `List<T>`，超过两层或 `JsonNode` 用 `JsonElement`。
- `task.list/history/cancel/detail` 由手写的 `RpcTyped.cs` 负责，生成时跳过，避免同签名扩展方法冲突。

## 在新页面里用

```csharp
var info = await Rpc.UpdateInfoAsync(20000);   // 强类型响应
Version = info.Version ?? "";                   // 缺字段给默认值
AutoCheck = info.AutoCheck ?? true;

// 非代理调用（例如 job）拿到的 JsonElement，也能用生成的 DTO 解析：
var typed = RpcGenerated.Parse<StorageInfoResponse>(raw);
```

`RpcGenerated.Parse<T>` 用 `JsonSerializerDefaults.Web`，并对 bool/int/double/string 做容错转换：坏值按缺省处理，保持原 `Str/Bool/Int/Dbl` 的行为。

## 响应 DTO 全部入 schema

`update.info` / `update.save` / `update.envInfo` / `storage.info` / `ai.get` / `ai.save` 六个视图已改为 typed record（`Contracts/ViewDtos.cs`），schema 自带完整字段（含 `ai.get.models[]` 的元素字段，依赖 `RpcSchema.MaxDepth=3`）。生成器不再有任何硬编码形状补丁——**新增视图只要后端返回 record，重新生成就能拿到强类型 DTO**。

## 集成注意

- 生成文件用 C# 12 record + `init` 属性，项目已开 `Nullable` / `ImplicitUsings`。
- 改了后端 DTO 后按下面命令重新生成即可；不要手改 `RpcGenerated.cs`，也不要改 `RpcTyped.cs`。
- 请求体仍可用匿名对象（保持旧字段拼法），响应侧用 `RpcGenerated.Parse<T>` 过渡；后续再把请求也换成生成的 `XxxRequest`。
- `task.*` 四个方法由 `RpcTyped.cs` 手写，生成器会跳过，避免扩展方法重名。
