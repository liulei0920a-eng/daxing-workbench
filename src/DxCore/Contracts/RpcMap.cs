using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace DxCore.Contracts;

/// <summary>
/// 全局契约登记表。两张表：
///   * RpcHost.Method 直接注册的老方法 → Track(name, null, null)，标 untyped；
///   * IRpcMap.Handle 注册的新方法 → Track(name, TReq, TRes)，带字段级结构。
///
/// 登记与 RpcHost 的 Handlers 是同一份事实的两个视角：前者给机器（文档 / 前端类型生成），
/// 后者给分发。两边都写在一个地方，避免「文档说支持、实际没注册」。
/// </summary>
public static class RpcContracts
{
    private static readonly Dictionary<string, MethodContract> Registry = new();
    private static readonly object Gate = new();

    public static IRpcMap Map { get; } = new RpcMap();

    internal static void Track(string name, Type? request, Type? response)
    {
        lock (Gate)
            Registry[name] = new MethodContract(name, ModuleOf(name), request is not null, request, response);
    }

    /// <summary>方法名前缀即模块名：gallery.list → gallery。二开者按前缀就能看出归属。</summary>
    internal static string ModuleOf(string name)
    {
        var i = name.IndexOf('.');
        return i > 0 ? name[..i] : name;
    }

    public static IReadOnlyList<MethodContract> Methods()
    {
        lock (Gate) return Registry.Values.OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
    }

    public static int TypedCount()
    {
        lock (Gate) return Registry.Values.Count(m => m.Typed);
    }
}

/// <summary>IRpcMap 的实现：把 DTO 绑定、校验、序列化三件脏活收口，业务方法只留业务。</summary>
internal sealed class RpcMap : IRpcMap
{
    /// <summary>入参：前端发 camelCase，C# 侧是 PascalCase，统一忽略大小写。</summary>
    internal static readonly JsonSerializerOptions In = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>出参：一律 camelCase，与前端既有字段习惯一致；null 字段不输出，减小报文。</summary>
    internal static readonly JsonSerializerOptions Out = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public void Handle<TReq, TRes>(string name, Func<TReq, TRes> handler) where TReq : class
        => Register(name, typeof(TReq), typeof(TRes), prm => handler(Bind<TReq>(prm, name)));

    public void Handle<TReq, TRes>(string name, Func<TReq, RpcContext, TRes> handler) where TReq : class
        => Register(name, typeof(TReq), typeof(TRes),
            prm => handler(Bind<TReq>(prm, name), new RpcContext { Method = name }));

    public void HandleAsync<TReq, TRes>(string name,
        Func<TReq, RpcContext, CancellationToken, Task<TRes>> handler) where TReq : class
        => Register(name, typeof(TReq), typeof(TRes), prm =>
        {
            var req = Bind<TReq>(prm, name);
            // handler 层不传取消 token：长动作由 Jobs.Start 起独立线程承担，
            // 取消走 job.cancel → Job 自身的 CancellationTokenSource，不经过这里。
            // 这里同步等待是刻意的 —— RpcHost 的工作线程本来就该被这次调用占住。
            return handler(req, new RpcContext { Method = name }, CancellationToken.None)
                .GetAwaiter().GetResult();
        });

    private static void Register(string name, Type request, Type response, Func<JsonObject, object?> invoke)
    {
        // 顺序要紧：RpcHost.Method 内部会以 untyped 登记一次，这里随后覆盖成真实契约，
        // 反过来写就会被 Method 的 Track(null) 抹掉类型信息。
        RpcHost.Method(name, prm => ToNode(invoke(prm)));
        RpcContracts.Track(name, request, response);
    }

    private static TReq Bind<TReq>(JsonObject prm, string name) where TReq : class
    {
        prm = Normalize(prm);
        TReq? req;
        try
        {
            // 空 params 也能反序列化：EmptyRequest 无成员，全可选字段的 DTO 走默认值
            req = prm.Deserialize<TReq>(In);
        }
        catch (JsonException e)
        {
            throw new ArgumentException($"{name} 的参数格式不对：{e.Message}");
        }
        if (req is null) throw new ArgumentException($"{name} 缺少参数");
        Validate(req, name);
        return req;
    }

    /// <summary>
    /// 参数名归一。历史接口里有 page_size / last_dir / code_col 这种 snake_case，
    /// 新代码习惯写 pageSize；这里给每个 snake_case 键补一份 camelCase 别名
    /// （已有同名键就不覆盖），两种写法都能落到同一个属性上。
    /// 这样二开者不用记「哪个方法用哪种风格」，也不会因为少写一个下划线拿到默认值。
    /// </summary>
    private static JsonObject Normalize(JsonObject prm)
    {
        List<(string From, string To)>? aliases = null;
        foreach (var kv in prm)
        {
            if (!kv.Key.Contains('_')) continue;
            var camel = Camel(kv.Key);
            if (camel == kv.Key || prm.ContainsKey(camel)) continue;
            (aliases ??= new List<(string, string)>()).Add((kv.Key, camel));
        }
        if (aliases is null) return prm;
        foreach (var (from, to) in aliases) prm[to] = prm[from]?.DeepClone();
        return prm;
    }

    private static string Camel(string name)
    {
        var parts = name.Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return name;
        var sb = new System.Text.StringBuilder(parts[0]);
        for (var i = 1; i < parts.Length; i++)
            sb.Append(char.ToUpperInvariant(parts[i][0])).Append(parts[i][1..]);
        return sb.ToString();
    }

    /// <summary>
    /// 对外参数名。C# 属性是 PascalCase，JSON 侧是 camelCase，
    /// 报错必须用调用方实际看到的那个名字，否则照着提示改还是改不对。
    /// </summary>
    private static string JsonName(string? name)
        => string.IsNullOrEmpty(name) ? name ?? "" : char.ToLowerInvariant(name[0]) + name[1..];

    /// <summary>
    /// 必填校验。System.Text.Json 不会因为 record 构造参数为 null 就报错，
    /// 所以「缺了必填字段」必须自己拦，否则前端拿到的是难查的 NullReferenceException。
    /// 判定规则：构造参数没有默认值 且 类型不可空（int? / string? 都算可选）。
    /// </summary>
    private static void Validate(object req, string name)
    {
        var type = req.GetType();
        var ctor = type.GetConstructors()
            .OrderByDescending(c => c.GetParameters().Length)
            .FirstOrDefault();
        if (ctor is null) return;

        foreach (var p in ctor.GetParameters())
        {
            if (p.HasDefaultValue) continue;
            var prop = type.GetProperty(p.Name!,
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (prop is null || IsOptional(p, prop.PropertyType)) continue;
            if (prop.GetValue(req) is null)
                throw new ArgumentException($"{name} 缺少必填参数：{JsonName(p.Name)}");
        }
    }

    private static readonly NullabilityInfoContext Nullability = new();

    private static bool IsOptional(ParameterInfo p, Type type)
    {
        if (Nullable.GetUnderlyingType(type) is not null) return true;
        if (type.IsValueType) return false;
        var info = Nullability.Create(p);
        return info.ReadState == NullabilityState.Nullable || info.WriteState == NullabilityState.Nullable;
    }

    private static JsonNode? ToNode(object? value) => value switch
    {
        null => null,
        JsonNode node => node,
        _ => JsonSerializer.SerializeToNode(value, Out),
    };
}
