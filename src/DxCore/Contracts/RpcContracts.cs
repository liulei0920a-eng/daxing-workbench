using System.Text.Json.Nodes;

namespace DxCore.Contracts;

/// <summary>
/// 业务错误：带结构化 code，RpcHost 会原样转成 {"error":{"code","message","detail"}}。
///
/// 与 ArgumentException 的区别：ArgumentException 表示「调用方参数写错了」，
/// 统一折成 invalid_arg；RpcException 允许自定义 code（如 "busy" / "not_found"），
/// 前端可以按 code 分支处理，而不是去 match 中文错误文案。
/// </summary>
public sealed class RpcException : Exception
{
    public RpcException(string code, string message, string detail = "") : base(message)
    {
        Code = code;
        Detail = detail;
    }

    public string Code { get; }
    public string Detail { get; }

    public static RpcException NotFound(string what) => new("not_found", $"找不到{what}");
    public static RpcException Invalid(string message) => new("invalid_arg", message);
    public static RpcException Busy(string message) => new("busy", message);
}

/// <summary>
/// 一次 RPC 调用的上下文：日志与元信息。长任务通过 Jobs.Start 启动，
/// 取消通过 job.cancel，业务方法不依赖这里。
/// </summary>
public sealed class RpcContext
{
    public required string Method { get; init; }
    public long? RequestId { get; init; }

    public void Log(string message) => Store.Log($"[{Method}] {message}");
}

/// <summary>没有任何参数的请求。用 record 而不是 struct，方便 STJ 反序列化空对象。</summary>
public sealed record EmptyRequest;

/// <summary>
/// 契约式 RPC 注册入口。业务模块只依赖这个接口，不直接碰 RpcHost，
/// 这样将来换传输层（stdio → 命名管道 / WebSocket）时业务代码零改动。
/// </summary>
public interface IRpcMap
{
    /// <summary>注册一个同步方法。<typeparamref name="TReq"/> 的字段名即 JSON 参数名。</summary>
    void Handle<TReq, TRes>(string name, Func<TReq, TRes> handler) where TReq : class;

    /// <summary>同上，额外拿到调用上下文（日志 / 请求 id）。</summary>
    void Handle<TReq, TRes>(string name, Func<TReq, RpcContext, TRes> handler) where TReq : class;

    /// <summary>
    /// 注册一个异步方法。当前实现会同步等待并占用 RPC 分发线程；
    /// 只用于短调用，长任务应走 Jobs.Start 立即返回句柄。
    /// </summary>
    void HandleAsync<TReq, TRes>(string name,
        Func<TReq, RpcContext, CancellationToken, Task<TRes>> handler) where TReq : class;
}

/// <summary>
/// 一个方法的契约描述。老方法（RpcHost.Method 直接注册）没有类型信息，
/// Typed=false、Request=null，保留在清单里是为了让「迁移进度」可量化。
/// </summary>
public sealed record MethodContract(
    string Name,
    string Module,
    bool Typed,
    Type? RequestType,
    Type? ResponseType);
