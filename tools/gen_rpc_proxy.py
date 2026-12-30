"""从 DxCore 的字段级 schema 生成前端强类型 RPC 代理。

用法：
    python tools/gen_rpc_proxy.py --schema D:/DxBuild/schema_debug.json
    python tools/gen_rpc_proxy.py --exe <DxCore.exe 路径>   # 自己取 schema

数据来源是内核 CLI 的 `--mode schema`（RpcHost 里 verbose: true，含 response），
请求与响应的字段形状一律以 schema 为准，脚本不再内置任何按方法名硬编码的补丁。
注意：本脚本绝不使用 subprocess.run(capture_output=True) —— 沙箱里这会挂住。
`--exe` 模式用临时文件承接 stdout/stderr，再把文件读回来解析。
"""
from __future__ import annotations

import argparse
import json
import math
import re
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "src" / "DxWorkbench.App" / "Services" / "RpcGenerated.cs"

# RpcTyped.cs 已手写这四个扩展方法，生成代码跳过它们，避免同签名冲突。
SKIP_METHODS = {"task.list", "task.history", "task.cancel", "task.detail"}


def pascal(name: str) -> str:
    parts = re.split(r"[^0-9A-Za-z]+", name)
    text = "".join(p[:1].upper() + p[1:] for p in parts if p)
    if not text or text[0].isdigit():
        text = "M" + text
    return text


CS_KEYWORDS = {"abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char",
               "checked", "class", "const", "continue", "decimal", "default", "delegate", "do",
               "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
               "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int",
               "interface", "internal", "is", "lock", "long", "namespace", "new", "null",
               "object", "operator", "out", "override", "params", "private", "protected",
               "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof",
               "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true",
               "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using",
               "virtual", "void", "volatile", "while"}


def param_name(name: str) -> str:
    text = re.sub(r"[^0-9A-Za-z]+", "", name)
    text = text[:1].lower() + text[1:] if text else "arg"
    if not text or text[0].isdigit():
        text = "arg" + text
    return "@" + text if text in CS_KEYWORDS else text


def load_schema(path: Path) -> dict:
    text = path.read_text(encoding="utf-8-sig", errors="replace")
    # 重定向 (2>&1) 时内核日志会混在 JSON 前面，从第一个 { 开始用 raw_decode 忽略尾巴。
    start = text.find("{")
    if start < 0:
        sys.exit(f"schema 文件里找不到 JSON：{path}")
    data, _ = json.JSONDecoder().raw_decode(text[start:])
    if not isinstance(data.get("methods"), list):
        sys.exit(f"schema 结构不对（缺 methods）：{path}")
    return data


def read_schema_from_exe(exe: Path) -> dict:
    # 关键：capture_output=True 在沙箱里会挂住，必须把 stdout 落文件。
    with tempfile.NamedTemporaryFile(prefix="rpc-schema-", suffix=".json", delete=False) as tmp:
        tmp_path = Path(tmp.name)
    try:
        with tmp_path.open("wb") as sink:
            r = subprocess.run([str(exe), "--mode", "schema"], stdout=sink,
                               stderr=subprocess.STDOUT, timeout=180, check=False)
        if r.returncode != 0:
            sys.exit(f"内核输出 schema 失败（退出码 {r.returncode}）：{tmp_path.read_text(encoding='utf-8', errors='replace')[:400]}")
        return load_schema(tmp_path)
    finally:
        tmp_path.unlink(missing_ok=True)


def default_for(cs_type: str) -> str:
    if cs_type.endswith("?"):
        return "null"
    if cs_type == "string":
        return '""'
    if cs_type.startswith("List<"):
        return "new()"
    if cs_type in ("bool", "int", "long", "double"):
        return "false" if cs_type == "bool" else "0"
    if cs_type == "JsonElement":
        return "default"
    # 嵌套 DTO：给个空实例，避免非空属性拿到 null 触发可空警告。
    return "new()"


def field_default(field: dict, cs_type: str) -> str:
    """Use wire-schema constructor defaults for both request DTOs and optional parameters."""
    value = field.get("default")
    base = cs_type.rstrip("?")
    if isinstance(value, bool) and base == "bool":
        return "true" if value else "false"
    if isinstance(value, str) and base == "string":
        return json.dumps(value, ensure_ascii=True)
    if isinstance(value, int) and not isinstance(value, bool) and base in ("int", "long", "double"):
        return str(value)
    if isinstance(value, float) and math.isfinite(value) and base == "double":
        return repr(value)
    return default_for(cs_type)


def csharp_type(t: dict | None, owner: str, field: str, depth: int,
                extra: list[str], seen: set[str]) -> str:
    t = t or {"type": "object"}
    kind = t.get("type", "object")
    nullable = bool(t.get("nullable"))
    base: str
    if kind == "string":
        base = "string"
    elif kind == "boolean":
        base = "bool"
    elif kind == "integer":
        base = "long" if t.get("name") == "Int64" else "int"
    elif kind == "number":
        base = "double"
    elif kind == "datetime":
        base = "DateTime"
    elif kind == "array":
        item_owner = owner + pascal(field) + "Item"
        item = csharp_type(t.get("items"), item_owner, "value", depth + 1, extra, seen)
        base = f"List<{item}>"
    elif kind == "object" and t.get("fields") and depth < 2:
        name = owner + pascal(field)
        emit_record(name, t, depth, extra, seen)
        base = name
    else:
        # JsonNode / JsonObject / 深于两层的对象：用 JsonElement 兜底，避免生成失控。
        base = "JsonElement"
    return base + ("?" if nullable and not base.endswith("?") else "")


def emit_record(name: str, t: dict, depth: int, extra: list[str], seen: set[str]) -> None:
    if name in seen:
        return
    seen.add(name)
    fields = t.get("fields") or []
    lines = [f"    /// <summary>{name}：schema 自动生成的字段集合。</summary>",
             f"    public sealed record {name}", "    {"]
    for f in fields:
        original = f["name"]
        cs = csharp_type(f.get("type"), name, original, depth, extra, seen)
        lines.append(f'        [JsonPropertyName("{original}")] public {cs} {pascal(original)} '
                     f'{{ get; init; }} = {field_default(f, cs)};')
    lines += ["    }", ""]
    extra.append("\n".join(lines))


def param_spec(f: dict, owner: str, extra: list[str], seen: set[str]) -> tuple[str, str | None]:
    """返回 (C# 参数声明, 对象初始化里的赋值)；必填排前面由调用方排序保证。"""
    original = f["name"]
    cs = csharp_type(f.get("type"), owner, original, 0, extra, seen)
    pname = param_name(original)
    prop = pascal(original)
    required = bool(f.get("required"))
    if required:
        return f"{cs} {pname}", f"{prop} = {pname}"
    if cs.endswith("?"):
        return f"{cs} {pname} = {field_default(f, cs)}", f"{prop} = {pname}"
    if cs.startswith("List<"):
        return f"{cs}? {pname} = null", f"{prop} = {pname} ?? new()"
    fallback = field_default(f, cs)
    if fallback == "new()":
        # 可选参数只能用编译期常量，嵌套 DTO 改成可空参数再兜个空实例。
        return f"{cs}? {pname} = null", f"{prop} = {pname} ?? new()"
    return f"{cs} {pname} = {fallback}", f"{prop} = {pname}"


def render(schema: dict) -> str:
    lines = [
        "// <auto-generated>",
        "// 自动生成，勿手改；运行 python tools/gen_rpc_proxy.py --schema <schema.json> 重新生成。",
        "// 数据源：DxCore.exe --mode schema（verbose，含 request/response 字段）。",
        f"// 协议版本 {schema.get('protocol')}，方法 {schema.get('total')} 个，已契约化 {schema.get('typed')} 个。",
        "// </auto-generated>",
        "#nullable enable",
        "using System.Globalization;",
        "using System.Text.Json;",
        "using System.Text.Json.Serialization;",
        "",
        "namespace DxWorkbench.App.Services;",
        "",
        "/// <summary>",
        "/// 由 DxCore 契约清单生成的强类型 RPC 代理：方法名 = RPC 名去点转 PascalCase + Async。",
        "/// DTO 字段名用 [JsonPropertyName] 对齐 camelCase，可空字段允许缺字段（调用方给默认值）。",
        "/// </summary>",
        "public static class RpcGenerated",
        "{",
        "    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)",
        "    {",
        "        NumberHandling = JsonNumberHandling.AllowReadingFromString,",
        "        Converters =",
        "        {",
        "            new TolerantBoolConverter(),",
        "            new TolerantIntConverter(),",
        "            new TolerantDoubleConverter(),",
        "            new TolerantStringConverter(),",
        "        },",
        "    };",
        "",
        "    /// <summary>把一次调用的 JsonElement 转成生成的 DTO；空结果返回 default。</summary>",
        "    public static T Parse<T>(JsonElement json)",
        "    {",
        "        if (json.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return default!;",
        "        var value = JsonSerializer.Deserialize<T>(json.GetRawText(), Options);",
        "        return value is null ? default! : value;",
        "    }",
        "",
    ]

    types: list[str] = []
    seen: set[str] = set()
    methods: list[str] = []
    duplicate_names: set[str] = set()
    method_names: set[str] = set()

    for m in schema["methods"]:
        name = m["name"]
        if not m.get("typed") or name in SKIP_METHODS:
            continue
        base = pascal(name)
        method_name = base + "Async"
        if method_name in method_names:
            duplicate_names.add(method_name)
            continue
        method_names.add(method_name)

        req = m.get("request")
        req_fields = (req or {}).get("fields") or []
        req_type: str | None = None
        if req_fields:
            req_type = base + "Request"
            emit_record(req_type, req, 0, types, seen)

        response = m.get("response")
        if response and response.get("type") == "object" and response.get("fields"):
            res_type = base + "Response"
            emit_record(res_type, response, 0, types, seen)
        else:
            res_type = csharp_type(response, base + "Response", "value", 0, types, seen)

        params: list[tuple[str, str | None]] = []
        assignments: list[str] = []
        ordered = sorted(req_fields, key=lambda f: not bool(f.get("required")))
        for f in ordered:
            decl, assign = param_spec(f, base + "Request", types, seen)
            params.append((decl, assign))
            if assign:
                assignments.append(assign)
        params += [("int timeoutMs = 30000", None), ("CancellationToken ct = default", None)]

        signature = ", ".join(decl for decl, _ in params)
        payload = "null" if not assignments else "new " + req_type + " { " + ", ".join(assignments) + " }"
        # DTO 是引用类型：空结果给空实例，保持老代码「缺字段给默认值」的容错。
        local = "json"
        names = {decl.split(" = ")[0].split()[-1] for decl, _ in params}
        while local in names:
            local = "_" + local
        result = f"Parse<{res_type}>({local})" + (" ?? new()" if res_type in seen else "")
        methods += [
            f"    /// <summary>调用 RPC \"{name}\"，返回强类型结果。</summary>",
            f"    public static async Task<{res_type}> {method_name}(this Rpc rpc, {signature})",
            "    {",
            f'        var {local} = await rpc.CallAsync("{name}", {payload}, timeoutMs, ct).ConfigureAwait(false);',
            f"        return {result};",
            "    }",
            "",
        ]

    lines += types
    lines += ["    // ------------------------------- 方法代理 -------------------------------", ""]
    lines += methods
    if duplicate_names:
        lines += ["    // 生成时发现重名方法（已跳过）：" + ", ".join(sorted(duplicate_names)), ""]

    lines += [
        "    // --------------------------- 容错标量转换 ---------------------------",
        "    /// <summary>bool 字段容忍字符串/数字，坏值按缺省处理。</summary>",
        "    private sealed class TolerantBoolConverter : JsonConverter<bool?>",
        "    {",
        "        public override bool? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)",
        "        {",
        "            switch (reader.TokenType)",
        "            {",
        "                case JsonTokenType.True: return true;",
        "                case JsonTokenType.False: return false;",
        "                case JsonTokenType.String: return bool.TryParse(reader.GetString(), out var b) ? b : null;",
        "                case JsonTokenType.Number: return reader.TryGetInt32(out var n) && n != 0;",
        "                default: reader.Skip(); return null;",
        "            }",
        "        }",
        "        public override void Write(Utf8JsonWriter writer, bool? value, JsonSerializerOptions options)",
        "        {",
        "            if (value.HasValue) writer.WriteBooleanValue(value.Value); else writer.WriteNullValue();",
        "        }",
        "    }",
        "",
        "    /// <summary>int 字段容忍字符串数字，坏值按缺省处理。</summary>",
        "    private sealed class TolerantIntConverter : JsonConverter<int?>",
        "    {",
        "        public override int? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)",
        "        {",
        "            switch (reader.TokenType)",
        "            {",
        "                case JsonTokenType.Number: return reader.TryGetInt32(out var n) ? n : null;",
        "                case JsonTokenType.String:",
        "                    return int.TryParse(reader.GetString(), NumberStyles.Integer,",
        "                        CultureInfo.InvariantCulture, out var s) ? s : null;",
        "                default: reader.Skip(); return null;",
        "            }",
        "        }",
        "        public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options)",
        "        {",
        "            if (value.HasValue) writer.WriteNumberValue(value.Value); else writer.WriteNullValue();",
        "        }",
        "    }",
        "",
        "    /// <summary>double 字段容忍字符串数字，坏值按缺省处理。</summary>",
        "    private sealed class TolerantDoubleConverter : JsonConverter<double?>",
        "    {",
        "        public override double? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)",
        "        {",
        "            switch (reader.TokenType)",
        "            {",
        "                case JsonTokenType.Number: return reader.TryGetDouble(out var d) ? d : null;",
        "                case JsonTokenType.String:",
        "                    return double.TryParse(reader.GetString(), NumberStyles.Float | NumberStyles.AllowThousands,",
        "                        CultureInfo.InvariantCulture, out var s) ? s : null;",
        "                default: reader.Skip(); return null;",
        "            }",
        "        }",
        "        public override void Write(Utf8JsonWriter writer, double? value, JsonSerializerOptions options)",
        "        {",
        "            if (value.HasValue) writer.WriteNumberValue(value.Value); else writer.WriteNullValue();",
        "        }",
        "    }",
        "",
        "    /// <summary>字符串字段只接受 JSON 字符串，其他类型按空串处理（与页面原 Str 一致）。</summary>",
        "    private sealed class TolerantStringConverter : JsonConverter<string>",
        "    {",
        "        public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)",
        "        {",
        "            if (reader.TokenType == JsonTokenType.String) return reader.GetString() ?? \"\";",
        "            reader.Skip();",
        "            return \"\";",
        "        }",
        "        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)",
        "            => writer.WriteStringValue(value ?? \"\");",
        "    }",
        "}",
        "",
    ]
    return "\n".join(lines)


def main() -> int:
    ap = argparse.ArgumentParser(description="schema JSON → RpcGenerated.cs")
    ap.add_argument("--schema", help="已有 schema JSON 文件（优先）")
    ap.add_argument("--exe", help="DxCore.exe 路径；自己跑 --mode schema 并重定向到临时文件")
    ap.add_argument("--out", default=str(OUT), help="输出 C# 路径")
    args = ap.parse_args()

    if args.schema:
        schema = load_schema(Path(args.schema))
    elif args.exe:
        schema = read_schema_from_exe(Path(args.exe))
    else:
        sys.exit("请用 --schema <path> 指定 schema JSON，或用 --exe <path> 让脚本自己取")

    text = render(schema)
    out = Path(args.out)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(text, encoding="utf-8")
    print(f"已生成 {out}（schema {len(schema['methods'])} 方法，{len(text)} 字符）")
    return 0


if __name__ == "__main__":
    sys.exit(main())
