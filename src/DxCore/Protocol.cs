using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DxCore;

/// <summary>
/// Avalonia 前端 &lt;-&gt; 内核之间的行协议（JSONL）。
///
/// 一条消息一行，UTF-8，不带换行的紧凑 JSON：
///   请求  {"id":1,"method":"config.get","params":{}}
///   响应  {"id":1,"result":{...},"error":null}
///   错误  {"id":1,"result":null,"error":{"code":"...","message":"...","detail":"..."}}
///   事件  {"event":"log","data":{"line":"..."}}
///
/// 约定（与 Python 侧 protocol.py 完全一致，迁移期两边必须互通）：
///   * id 由前端生成，内核原样回带；
///   * result / error 永远同时存在，二者互斥；
///   * 事件没有 id，只有 event + data；
///   * 协议只增不改，破坏性变更必须升 ProtocolVersion。
/// </summary>
public static class Protocol
{
    public const int ProtocolVersion = 1;

    public static class ErrorCode
    {
        public const string BadRequest = "bad_request";
        public const string UnknownMethod = "unknown_method";
        public const string NotFound = "not_found";
        public const string InvalidArg = "invalid_arg";
        public const string Internal = "internal";
        public const string Busy = "busy";
    }

    public static class Event
    {
        public const string Ready = "ready";
        public const string Log = "log";
        public const string Progress = "task.progress";
        public const string Done = "task.done";
        public const string Failed = "task.failed";
    }

    /// <summary>
    /// 紧凑单行 JSON；中文不转义（便于人眼调试，也和 Python 的
    /// ensure_ascii=False 对齐，否则 diff 验收会被转义符淹没）。
    /// </summary>
    public static readonly JsonSerializerOptions Compact = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    /// <summary>写盘用：与 Python 的 indent=2 对齐，配置文件要能被两边互读。</summary>
    public static readonly JsonSerializerOptions Indented = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    public static string Dumps(JsonNode? node) => node?.ToJsonString(Compact) ?? "null";

    public static string Response(long? id, JsonNode? result)
        => Dumps(new JsonObject
        {
            ["id"] = id,
            ["result"] = result,
            ["error"] = null,
        });

    public static string Error(long? id, string code, string message, string detail = "")
        => Dumps(new JsonObject
        {
            ["id"] = id,
            ["result"] = null,
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message,
                ["detail"] = detail,
            },
        });

    public static string EventMessage(string name, JsonNode? data)
        => Dumps(new JsonObject
        {
            ["event"] = name,
            ["data"] = data ?? new JsonObject(),
        });

    public static JsonNode? Parse(string line)
    {
        var node = JsonNode.Parse(line, documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });
        return node;
    }

    /// <summary>协议输出流：UTF-8 无 BOM，行缓冲，绝不带 BOM（前端 json.loads 见到 \ufeff 会报错）。</summary>
    public static StreamWriter OpenProtocolWriter(Stream stdout)
    {
        var writer = new StreamWriter(stdout, new UTF8Encoding(false), 65536)
        {
            AutoFlush = true,
            NewLine = "\n",
        };
        return writer;
    }
}
