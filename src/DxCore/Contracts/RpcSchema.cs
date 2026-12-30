using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;

namespace DxCore.Contracts;

/// <summary>sys.schema 的入参。</summary>
public sealed record SchemaQuery(string? Module = null, bool Verbose = false);

/// <summary>sys.schema 的出参。Total/Typed 用来量化「契约化迁移到哪一步了」。</summary>
public sealed record SchemaResult(
    int Protocol,
    int Total,
    int Typed,
    IReadOnlyList<MethodSchema> Methods, int ConcreteResponses = 0, int GenericResponses = 0);

public sealed record MethodSchema(
    string Name,
    string Module,
    bool Typed,
    TypeSchema? Request,
    TypeSchema? Response);

public sealed record TypeSchema(
    string Name,
    string Type,
    IReadOnlyList<FieldSchema>? Fields = null,
    TypeSchema? Items = null,
    bool Nullable = false);

/// <summary>
/// 字段描述。Type 是完整的 TypeSchema 而不是字符串：数组元素类型、嵌套对象的字段
/// 都要能继续往下走，否则 docs/api.md 只能写「array」，前端也没法生成元素类型。
/// </summary>
public sealed record FieldSchema(string Name, TypeSchema Type, bool Required)
{
    public JsonNode? Default { get; init; }
}

/// <summary>
/// 反射生成接口清单。这是 P0 的核心产出：
///   * 一份机器可读的 schema（给前端生成强类型代理、给 CI 做破坏性变更检查）
///   * 一份人可读的 api.md（给二开者，见 tools/gen_api_doc.py）
///
/// 老方法没有 DTO，如实标 typed=false —— 不假装有契约，迁移进度才可信。
/// </summary>
public static class RpcSchema
{
    // 递归深度 3：覆盖「响应对象 → 数组 → 元素字段」（如 ai.get 的 models[{name,kind,desc}]）。
    // 深度 2 时数组元素会退化成 JsonElement，前端拿不到 m.Name/m.Kind，强类型代理就不完整。
    private const int MaxDepth = 3;

    /// <summary>读 C# 的可空标注：string? 与 string 在反射里是同一个 Type，只能靠它区分。</summary>
    private static readonly NullabilityInfoContext Nullability = new();

    public static SchemaResult Build(string? module = null, bool verbose = false)
    {
        var all = RpcContracts.Methods();
        var picked = string.IsNullOrWhiteSpace(module)
            ? all
            : all.Where(m => string.Equals(m.Module, module, StringComparison.OrdinalIgnoreCase)).ToList();

        var methods = picked.Select(m => new MethodSchema(
            m.Name,
            m.Module,
            m.Typed,
            m.Typed ? Describe(m.RequestType!, 0) : null,
            m.Typed && verbose ? Describe(m.ResponseType!, 0) : null)).ToList();

        var generic = all.Count(m => m.ResponseType is not null && typeof(JsonNode).IsAssignableFrom(m.ResponseType));
        return new SchemaResult(Protocol.ProtocolVersion, all.Count, RpcContracts.TypedCount(), methods,
            all.Count - generic, generic);
    }

    public static JsonObject BuildJson(string? module = null, bool verbose = false)
        => System.Text.Json.JsonSerializer.SerializeToNode(Build(module, verbose), RpcMap.Out)!.AsObject();

    private static TypeSchema Describe(Type type, int depth, bool nullableHint = false)
    {
        var nullable = nullableHint || Nullable.GetUnderlyingType(type) is not null;
        var t = Nullable.GetUnderlyingType(type) ?? type;

        if (Scalar(t, out var scalar))
            return new TypeSchema(t.Name, scalar, Nullable: nullable);

        // JsonObject 本身是 IEnumerable<KeyValuePair<...>>，不先拦会被当成数组
        if (typeof(JsonNode).IsAssignableFrom(t))
            return new TypeSchema(t.Name, t == typeof(JsonArray) ? "array" : "object", Nullable: nullable);

        if (t != typeof(string) && TryEnumerable(t, out var itemType))
            return new TypeSchema(t.Name, "array", Items: Describe(itemType!, depth + 1), Nullable: nullable);

        if (depth >= MaxDepth)
            return new TypeSchema(t.Name, "object", Nullable: nullable);

        return new TypeSchema(t.Name, "object", Fields(t, depth), Nullable: nullable);
    }

    private static List<FieldSchema> Fields(Type type, int depth)
    {
        var outList = new List<FieldSchema>();
        var required = RequiredNames(type);
        var parameters = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length)
            .FirstOrDefault()?.GetParameters() ?? [];
        foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.GetIndexParameters().Length > 0) continue;
            var info = Nullability.Create(p);
            // 显式 JsonPropertyName 优先（视图 DTO 用 snake_case 锁定旧协议字段），
            // 没有特性才回退到 camelCase（普通 DTO 的既有习惯）。
            var fieldName = p.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonPropertyNameAttribute), false)
                is System.Text.Json.Serialization.JsonPropertyNameAttribute[] attrs && attrs.Length > 0
                    ? attrs[0].Name
                    : Camel(p.Name);
            outList.Add(new FieldSchema(
                fieldName,
                Describe(p.PropertyType, depth + 1, info.ReadState == NullabilityState.Nullable),
                required.Contains(p.Name))
            {
                Default = ParameterDefault(parameters.FirstOrDefault(parameter => string.Equals(parameter.Name, p.Name, StringComparison.OrdinalIgnoreCase)))
            });
        }
        return outList;
    }

    private static JsonNode? ParameterDefault(ParameterInfo? parameter)
    {
        if (parameter?.HasDefaultValue != true) return null;
        var value = parameter.DefaultValue;
        return value is string or bool or byte or short or int or long or float or double or decimal
            ? System.Text.Json.JsonSerializer.SerializeToNode(value) : null;
    }

    /// <summary>
    /// 必填判定：构造参数没有默认值，且类型不可空。
    /// 可空值类型（int?）看 Type；可空引用类型（string?）只能看 NullabilityInfo。
    /// </summary>
    private static HashSet<string> RequiredNames(Type type)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ctor = type.GetConstructors()
            .OrderByDescending(c => c.GetParameters().Length)
            .FirstOrDefault();
        if (ctor is null) return set;

        foreach (var p in ctor.GetParameters())
        {
            if (p.HasDefaultValue) continue;
            if (Nullable.GetUnderlyingType(p.ParameterType) is not null) continue;

            if (!p.ParameterType.IsValueType)
            {
                var info = Nullability.Create(p);
                if (info.ReadState == NullabilityState.Nullable ||
                    info.WriteState == NullabilityState.Nullable) continue;
            }
            set.Add(p.Name!);
        }
        return set;
    }

    private static bool TryEnumerable(Type type, out Type? item)
    {
        item = null;
        if (type.IsArray) { item = type.GetElementType(); return true; }
        foreach (var i in type.GetInterfaces())
        {
            if (!i.IsGenericType) continue;
            var def = i.GetGenericTypeDefinition();
            if (def != typeof(IEnumerable<>) && def != typeof(IReadOnlyList<>)
                && def != typeof(IList<>) && def != typeof(List<>)) continue;
            item = i.GetGenericArguments()[0];
            return true;
        }
        return false;
    }

    private static bool Scalar(Type t, out string name)
    {
        name = t switch
        {
            _ when t == typeof(string) => "string",
            _ when t == typeof(bool) => "boolean",
            _ when t == typeof(int) || t == typeof(long) || t == typeof(short) => "integer",
            _ when t == typeof(double) || t == typeof(float) || t == typeof(decimal) => "number",
            _ when t == typeof(DateTime) || t == typeof(DateTimeOffset) => "datetime",
            _ when t.IsEnum => "string",
            _ => "",
        };
        return name.Length > 0;
    }

    private static string Camel(string name)
        => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];
}
