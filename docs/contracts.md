# 契约层使用指南（P0）

> 2026-12 引入。目标：新增/迁移一个 RPC 方法时，不用再手扣 `JsonObject`，
> 接口结构自动出现在 `docs/api.md` 里，缺参数在编译期或调用期就能发现。

## 一句话原理

`RpcContracts.Map.Handle<TReq, TRes>(name, handler)` 做四件事：

1. `JsonObject` → `TReq`（忽略大小写，`{}` 也能反序列化）
2. 必填校验：record 构造参数没有默认值且值为 null → 抛 `invalid_arg`
3. `TRes` → camelCase JSON（null 字段不输出）
4. 把 `TReq` / `TRes` 的字段级结构登记进契约表 → `sys.schema` / `docs/api.md`

老的 `RpcHost.Method(name, prm => ...)` 保持可用，只是登记成 `untyped`。

## 加一个方法（三步）

```csharp
// 1) DTO：放 src/DxCore/Contracts/，或自己的域旁边
public sealed record EchoQuery(string Text, int Times = 1);   // Text 必填，Times 可选
public sealed record EchoResult(string Echo, int Length);

// 2) 登记：任意域的 Register() 里
RpcContracts.Map.Handle<EchoQuery, EchoResult>("demo.echo",
    q => new EchoResult(string.Concat(Enumerable.Repeat(q.Text, q.Times)), q.Text.Length));

// 3) 出文档
//    dotnet build src/DxCore && python tools/gen_api_doc.py
```

异步版：

```csharp
RpcContracts.Map.HandleAsync<DownloadQuery, DownloadResult>("demo.download",
    async (q, ctx, ct) =>
    {
        ctx.Log($"开始下载 {q.Url}");
        var bytes = await http.GetByteArrayAsync(q.Url, ct);
        return new DownloadResult(q.Url, bytes.Length);
    });
```

`HandleAsync` 会在 RPC 分发线程上阻塞等待，只适用于很短的异步操作。
网络下载等长任务必须用 `ITaskRunner.Start` / `Jobs.Start`，由独立的有界调度器承担进度和取消。
任务启动方法可用 `map.HandleJob<TRequest>(...)` 登记，明确返回 job/name；这份响应契约不等同于任务最终结果的契约。

## DTO 约定

| 约定 | 原因 |
| --- | --- |
| 用 `record`，不要用可变 class | 结构即契约，`with` 表达式好改值 |
| 必填字段**不给**默认值 | 编译器 + `Validate` 一起兜底 |
| 可选字段给默认值（`= 1` / `= null`） | 前端不传也能跑 |
| 不要用 `JsonObject` 当字段类型 | 会让 schema 退化，文档失去意义 |
| 字段名 camelCase 输出 | 与前端既有习惯一致，前端无需改名 |

## 错误处理

| 抛什么 | 前端收到 | 用途 |
| --- | --- | --- |
| `RpcException("not_found", "…")` | `code: "not_found"` | 业务语义错误，前端按 code 分支 |
| `ArgumentException("…")` | `code: "invalid_arg"` | 参数不合法（框架也用它拦必填缺失） |
| 其它异常 | `code: "internal"` + detail | 意外错误，前端只展示消息 |

**不要**用 `RpcException` 传中文错误文案当 code —— code 是给程序判断的，
message 才是给人的。

## 迁移一个老方法

以 `gallery.list` 这类方法为例：

1. 从方法体里把 `prm["xxx"]?.GetValue<string>()` 收拢成 DTO 字段
2. 把 `new JsonObject { ["k"] = v }` 的返回改成 `record`
3. `RpcHost.Method(...)` → `RpcContracts.Map.Handle<...>(...)`
4. **前端调用不用改**：DTO 按 camelCase 输出，键名与原来一致即可
5. `python tools/gen_api_doc.py` 看 diff，确认字段没丢

返回结构与原来不完全一致时（少字段/改名），必须同时改前端，
否则是静默的 `null`。这类改动建议一版只迁 2-3 个方法，便于定位。

## 验证

```bash
python tools/gen_api_doc.py --check     # 只跑 schema，确认内核能启动并登记
python tools/gen_api_doc.py             # 重新生成 docs/api.md
python tools/build.py --core            # 完整编译
```

`sys.schema` 也可以直接调（前端/脚本都行）：

```json
{"id":1,"method":"sys.schema","params":{"module":"gallery","verbose":true}}
```

## 当前边界

前端代理由 `tools/dev.py sync-rpc` 生成。typed 只表示泛型注册；schema 单独报告
concreteResponses/genericResponses，响应为 JsonObject 的接口仍需逐步补 DTO。
update.state/task.snapshot 支持状态恢复；任务终态结果由具体业务定义。
RpcContext.RequestId 尚未传递；取消由 job.cancel 和任务检查点承担。
Windows/macOS 的 update.* 实现各自注册，schema 按执行平台生成。
