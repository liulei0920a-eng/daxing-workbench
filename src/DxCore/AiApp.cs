using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DxCore;

/// <summary>带分类的接口异常。kind: config/auth/recharge/balance/network/api。</summary>
public sealed class AiError : Exception
{
    public AiError(string message, string kind = "api", int status = 0, string code = "")
        : base(message)
    {
        Kind = kind;
        Status = status;
        Code = code;
    }

    public string Kind { get; }
    public int Status { get; }
    public string Code { get; }

    public string Advice => Kind switch
    {
        "config" => "先在「AI 应用」顶部填 API Key 并保存。",
        "auth" => "Key 可能已删除或停用：到 best.lk888.ai →「API 密钥管理」重建一把。",
        "recharge" => "该账号还没充值过：到 best.lk888.ai 任意充值一次即可放行（不是 Key 无效）。",
        "balance" => "余额不足：到 best.lk888.ai 充值算力。",
        "network" => "检查网络 / 代理后重试。",
        "api" => "接口报错了。可到「模型与余额」页拉取最新能力清单，或在「接口反馈」里提交问题。",
        _ => "",
    };

    /// <summary>界面上直接显示：原始消息 + 人话建议。</summary>
    public override string Message => Advice.Length > 0 ? $"{base.Message}\n\n{Advice}" : base.Message;
}

/// <summary>
/// 聚合AI（api.lk888.ai）能力接入：纯 HttpClient + 媒体任务轮询。
/// 逐条对应 Python 侧 ai_app.py，不引入 SDK。
/// </summary>
public static class AiApp
{
    public const string DefaultBase = "https://api.lk888.ai/api";
    public const string SiteUrl = "https://best.lk888.ai";
    public const string RegisterUrl = SiteUrl;
    public const string KeyPage = "https://best.lk888.ai/api/console/keys";

    public const int ChatTimeout = 240;
    public const int MediaTimeout = 120;
    public const int TaskTimeout = 1800;

    public static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp" };
    public static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".webm", ".mov", ".mkv" };
    public static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".wav", ".m4a", ".ogg", ".flac", ".aac" };

    private static readonly string[] ChatKinds = { "chat", "text", "llm", "language", "completion" };
    private static readonly string[] ImageKinds = { "image", "images", "img", "draw", "picture", "t2i", "txt2img" };
    private static readonly string[] VideoKinds = { "video", "videos", "vid", "t2v", "i2v" };
    private static readonly string[] AudioKinds = { "audio", "tts", "speech", "voice", "music", "sound", "asr" };

    private static readonly HashSet<string> OkStates = new(StringComparer.OrdinalIgnoreCase)
    {
        "success", "succeeded", "complete", "completed", "done", "finished",
        "ok", "ready", "processed",
    };

    private static readonly HashSet<string> FailStates = new(StringComparer.OrdinalIgnoreCase)
    {
        "failed", "fail", "error", "cancelled", "canceled", "rejected",
        "timeout", "expired", "stopped",
    };

    // ------------------------------------------------------------ 基础工具
    public static string NormaliseBase(string? baseUrl)
    {
        var b = (string.IsNullOrWhiteSpace(baseUrl) ? DefaultBase : baseUrl).Trim().TrimEnd('/');
        if (b.EndsWith("/v1", StringComparison.Ordinal)) b = b[..^3];
        return b.Length > 0 ? b : DefaultBase;
    }

    public static string BuildUrl(string baseUrl, string path)
    {
        var b = NormaliseBase(baseUrl);
        if (!path.StartsWith('/')) path = "/" + path;
        if (path.StartsWith("/v1/", StringComparison.Ordinal) && b.EndsWith("/v1", StringComparison.Ordinal))
            path = path[3..];
        return b + path;
    }

    private static bool IsNumber(JsonNode? n) => TryDouble(n, out _);

    /// <summary>
    /// 安全取 double。注意不能用 GetValue&lt;JsonElement&gt;()：
    /// JsonValue.Create 出来的节点不是元素型，那样取会抛 InvalidOperationException。
    /// </summary>
    private static bool TryDouble(JsonNode? n, out double d)
    {
        d = 0;
        if (n is not JsonValue v) return false;
        if (v.TryGetValue<double>(out d)) return true;
        if (v.TryGetValue<int>(out var i)) { d = i; return true; }
        if (v.TryGetValue<long>(out var l)) { d = l; return true; }
        if (v.TryGetValue<float>(out var f)) { d = f; return true; }
        if (v.TryGetValue<decimal>(out var m)) { d = (double)m; return true; }
        d = 0;
        return false;
    }

    public static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    /// <summary>按 keys 顺序取第一个非空值。</summary>
    public static JsonNode? First(JsonNode? obj, params string[] keys)
    {
        if (obj is not JsonObject o) return null;
        foreach (var k in keys)
        {
            if (!o.TryGetPropertyValue(k, out var v)) continue;
            if (v is null) continue;
            if (v is JsonValue jv && jv.TryGetValue<string>(out var s) && s.Length == 0) continue;
            return v;
        }
        return null;
    }

    public static string FirstStr(JsonNode? obj, params string[] keys) => Str(First(obj, keys));

    /// <summary>把平台错误体翻成 AiError。错误体形如 {"error":{"code":"...","message":"...","type":"..."}}</summary>
    public static void RaiseHttp(int status, string text)
    {
        JsonNode? payload = null;
        try { payload = JsonNode.Parse(text); } catch { /* 非 JSON 错误体 */ }

        string code, msg, typ;
        if (payload is JsonObject po && po["error"] is JsonObject err)
        {
            code = FirstStr(err, "code");
            msg = FirstStr(err, "message", "msg");
            typ = FirstStr(err, "type");
        }
        else
        {
            code = FirstStr(payload, "code", "error_code");
            msg = FirstStr(payload, "message", "msg", "error", "detail");
            typ = FirstStr(payload, "type");
        }

        var low = $"{code} {typ} {msg}".ToLowerInvariant();
        string kind;
        if (low.Contains("recharge_required")) kind = "recharge";
        else if (status == 401 || low.Contains("invalid_api_key") || low.Contains("authentication") || low.Contains("unauthorized")) kind = "auth";
        else if (status == 402 || low.Contains("insufficient_balance") || msg.Contains("余额")) kind = "balance";
        else if (status == 403 && !msg.Contains("余额")) kind = "auth";
        else kind = "api";

        if (msg.Length == 0) msg = $"HTTP {status} {text[..Math.Min(160, text.Length)]}".Trim();
        throw new AiError(msg, kind, status, code);
    }

    /// <summary>统一处理 {"code": 402, "msg": "..."} 这种 HTTP 200 但业务失败的情况。</summary>
    public static JsonNode? Unwrap(JsonNode? payload)
    {
        if (payload is not JsonObject o) return payload;
        if (o["error"] is JsonObject) RaiseHttp(200, o.ToJsonString(Protocol.Compact));

        var codeNode = o["code"];
        if (codeNode is null) return payload;
        var codeOk = codeNode switch
        {
            JsonValue v when v.TryGetValue<int>(out var i) => i is 0 or 200,
            JsonValue v when v.TryGetValue<string>(out var s) => s is "0" or "200" or "success" or "ok",
            JsonValue v when v.TryGetValue<bool>(out var b) => b,
            _ => false,
        };
        if (codeOk) return payload;

        var msg = FirstStr(o, "message", "msg", "error", "detail");
        if (msg.Length == 0) msg = "接口返回失败";
        var low = $"{Str(codeNode)} {msg}".ToLowerInvariant();
        var kind = low.Contains("insufficient") || msg.Contains("余额") ? "balance"
                   : low.Contains("recharge") ? "recharge"
                   : low.Contains("key") || low.Contains("auth") ? "auth"
                   : "api";
        throw new AiError(msg, kind, 200, Str(codeNode));
    }

    public static IEnumerable<JsonNode?> Walk(JsonNode? obj, int depth = 0)
    {
        if (depth > 6) yield break;
        yield return obj;
        switch (obj)
        {
            case JsonObject o:
                foreach (var kv in o) foreach (var x in Walk(kv.Value, depth + 1)) yield return x;
                break;
            case JsonArray a:
                foreach (var v in a) foreach (var x in Walk(v, depth + 1)) yield return x;
                break;
        }
    }

    // ------------------------------------------------------------ 模型列表
    /// <summary>按类型名 / 模型名猜能力类型。短词只认整词，避免 provider 命中 vid。</summary>
    public static string KindOf(string? text)
    {
        var t = (text ?? "").ToLowerInvariant();
        var tokens = t.Split(new[] { ' ', '-', '_', '.', '/', ':', ',', '(', ')' },
            StringSplitOptions.RemoveEmptyEntries).ToHashSet();

        if (t.Contains("图片") || t.Contains("图像") || t.Contains("绘图")) return "image";
        if (t.Contains("视频")) return "video";
        if (t.Contains("语音") || t.Contains("音频") || t.Contains("音乐")) return "audio";
        if (t.Contains("对话") || t.Contains("文本") || t.Contains("语言")) return "chat";

        (string[] Words, string Kind)[] groups =
        {
            (ChatKinds, "chat"), (ImageKinds, "image"), (VideoKinds, "video"), (AudioKinds, "audio"),
        };
        foreach (var (words, kind) in groups)
            if (words.Any(tokens.Contains)) return kind;
        foreach (var (words, kind) in groups)
            if (words.Any(w => w.Length >= 5 && t.Contains(w))) return kind;
        return "other";
    }

    public static JsonObject? NormModel(JsonNode? item, string fallbackKind = "")
    {
        if (item is JsonValue v && v.TryGetValue<string>(out var s))
        {
            var k = fallbackKind is "" or "other" ? KindOf(s) : fallbackKind;
            return new JsonObject { ["name"] = s, ["kind"] = k, ["desc"] = "" };
        }
        if (item is not JsonObject o) return null;

        var name = FirstStr(o, "name", "model", "model_name", "id", "slug", "key");
        if (name.Length == 0) return null;

        var kindRaw = FirstStr(o, "type", "kind", "category", "model_type", "capability", "modality");
        var kind = kindRaw.Length > 0 ? KindOf(kindRaw) : "";
        if (kind is "" or "other")
        {
            var guess = KindOf(name + " " + FirstStr(o, "desc", "description", "title"));
            kind = guess != "other" ? guess : (fallbackKind != "other" ? fallbackKind : "other");
        }
        var desc = FirstStr(o, "desc", "description", "title", "summary", "intro");
        return new JsonObject { ["name"] = name, ["kind"] = kind, ["desc"] = desc, ["raw"] = o.DeepClone() };
    }

    private static List<JsonNode>? FindModelList(JsonNode? payload, int depth = 0)
    {
        if (depth > 4) return null;

        if (payload is JsonArray arr)
        {
            var allScalarOrObj = arr.All(x => x is JsonValue or JsonObject);
            if (arr.Count > 0 && allScalarOrObj)
            {
                var anyNamed = arr.Any(x => x is JsonObject xo &&
                    new[] { "name", "model", "id" }.Any(xo.ContainsKey));
                var anyStr = arr.Any(x => x is JsonValue xv && xv.TryGetValue<string>(out var s) && s.Length > 0);
                if (anyNamed || anyStr) return arr.OfType<JsonNode>().ToList();
            }
            foreach (var item in arr)
            {
                var got = FindModelList(item, depth + 1);
                if (got is not null) return got;
            }
            return null;
        }

        if (payload is JsonObject o)
        {
            foreach (var key in new[] { "models", "items", "list", "model_list", "data", "result", "rows" })
            {
                if (!o.TryGetPropertyValue(key, out var v)) continue;
                var got = FindModelList(v, depth + 1);
                if (got is not null) return got;
            }
            foreach (var kv in o)
            {
                if (kv.Value is not JsonArray list || list.Count == 0) continue;
                if (!list.All(x => x is JsonValue or JsonObject)) continue;
                var models = list.Select(x => NormModel(x, KindOf(kv.Key))).Where(m => m is not null).ToList();
                if (models.Count > 0) return models.Cast<JsonNode>().ToList();
            }
        }
        return null;
    }

    /// <summary>从任意返回结构里提取模型列表，去重后返回 [{name, kind, desc, raw}]。</summary>
    public static List<JsonObject> ModelList(JsonNode? payload)
    {
        var raw = FindModelList(payload) ?? new List<JsonNode>();
        var outList = new List<JsonObject>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in raw)
        {
            var m = NormModel(item);
            if (m is null) continue;
            var name = Str(m["name"]);
            if (!seen.Add(name)) continue;
            outList.Add(m);
        }
        return outList;
    }

    // ------------------------------------------------------------ 参数适配
    private static readonly string[] RefKeys =
    {
        "images", "image", "reference_images", "image_urls", "reference_urls",
        "reference_image", "attachments",
    };

    private static readonly HashSet<string> PluralKeys = new(StringComparer.Ordinal)
    {
        "images", "reference_images", "image_urls", "reference_urls", "attachments", "files",
    };

    /// <summary>模型详情 → 参数声明列表（兼容 params/parameters/fields/data 嵌套）。</summary>
    public static List<JsonObject> ParamList(JsonNode? detail)
    {
        var result = new List<JsonObject>();
        switch (detail)
        {
            case JsonArray arr:
                return arr.OfType<JsonObject>().Where(p => FirstStr(p, "name").Length > 0).ToList();
            case JsonObject o:
                foreach (var key in new[] { "params", "parameters", "fields" })
                {
                    if (o[key] is JsonArray list)
                        return list.OfType<JsonObject>().Where(p => FirstStr(p, "name").Length > 0).ToList();
                }
                foreach (var key in new[] { "data", "model", "detail" })
                {
                    if (o[key] is JsonObject or JsonArray)
                    {
                        var got = ParamList(o[key]);
                        if (got.Count > 0) return got;
                    }
                }
                break;
        }
        return result;
    }

    /// <summary>'800x800' / '800×800' / '800*800' → (800, 800)；解析不了返回 (0, 0)。</summary>
    public static (int W, int H) ParseSize(string? size)
    {
        var s = (size ?? "").ToLowerInvariant().Replace("×", "x").Replace("*", "x").Replace(" ", "");
        var idx = s.IndexOf('x');
        if (idx < 0) return (0, 0);
        return int.TryParse(s[..idx], out var w) && int.TryParse(s[(idx + 1)..], out var h) ? (w, h) : (0, 0);
    }

    private static string RatioOf(int w, int h)
    {
        if (w == 0 || h == 0) return "";
        var g = Gcd(w, h);
        return $"{w / g}:{h / g}";
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0) { (a, b) = (b, a % b); }
        return a;
    }

    /// <summary>在 ['1K','1.5K','2K','4K','auto'] 里挑一个够用的最小档。</summary>
    private static string PickTier(IEnumerable<string> options, int w, int h)
    {
        var opts = options.ToList();
        if (opts.Count == 0) return "";
        if (w == 0 || h == 0) return opts.Contains("auto") ? "auto" : opts[0];

        var pixels = (long)w * h;
        var want = pixels <= 1_100_000 ? 1.0 : (pixels <= 2_000_000 ? 1.5 : 4.0);

        var ranked = new List<(double Val, string Name)>();
        foreach (var o in opts)
        {
            var t = o.ToLowerInvariant().Replace(" ", "");
            if (t is "auto" or "") continue;
            var num = t.TrimEnd('k');
            if (double.TryParse(num, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var val))
                ranked.Add((val, o));
        }
        if (ranked.Count == 0) return opts.Contains("auto") ? "auto" : opts[0];
        ranked.Sort((a, b) => a.Val.CompareTo(b.Val));
        foreach (var (val, name) in ranked)
            if (val >= want) return name;
        return ranked[^1].Name;
    }

    private static List<string> OptionValues(JsonObject? p)
    {
        var list = new List<string>();
        if (p?["options"] is JsonArray arr)
            foreach (var o in arr)
            {
                if (o is JsonObject oo) list.Add(FirstStr(oo, "value"));
                else list.Add(Str(o));
            }
        return list;
    }

    /// <summary>按模型声明的参数拼 params，返回 (params, notes)。</summary>
    public static (JsonObject Params, List<string> Notes) ImageParams(
        JsonNode? detail, string prompt, IReadOnlyList<string> imageUrls, string size,
        int n = 0, string negative = "")
    {
        var ps = ParamList(detail);
        var notes = new List<string>();
        if (ps.Count == 0)
        {
            // 拿不到模型声明：退回最常见写法（prompt + images 数组 + size 像素）
            var fb = new JsonObject { ["prompt"] = prompt };
            if (imageUrls.Count > 0)
            {
                var arr = new JsonArray();
                foreach (var u in imageUrls) arr.Add(u);
                fb["images"] = arr;
            }
            if (size.Length > 0 && ParseSize(size) != (0, 0))
                fb["size"] = size.Replace("×", "x").Replace("*", "x").ToLowerInvariant();
            notes.Add("没有读到模型参数声明，按通用写法提交");
            return (fb, notes);
        }

        var byName = ps.ToDictionary(p => FirstStr(p, "name"), p => p, StringComparer.Ordinal);
        var outObj = new JsonObject();

        bool IsUpload(string name, JsonObject p) => FirstStr(p, "type") == "upload" || PluralKeys.Contains(name);

        var promptKey = byName.ContainsKey("prompt") ? "prompt" : (byName.ContainsKey("text") ? "text" : "");
        outObj[promptKey.Length > 0 ? promptKey : "prompt"] = prompt;

        var urls = imageUrls.Where(u => !string.IsNullOrEmpty(u)).ToList();
        if (urls.Count > 0)
        {
            var hit = RefKeys.FirstOrDefault(k => byName.ContainsKey(k));
            if (hit is not null)
            {
                if (IsUpload(hit, byName[hit]))
                {
                    var arr = new JsonArray();
                    foreach (var u in urls) arr.Add(u);
                    outObj[hit] = arr;
                    notes.Add($"参考图 {urls.Count} 张 → {hit}");
                }
                else
                {
                    // 单值字段塞不了多张：优先用最后一张（带标注的那张）
                    outObj[hit] = urls[^1];
                    notes.Add($"参考图 → {hit}（该字段只能放 1 张，只发标注图）");
                }
            }
            else
            {
                notes.Add("这个模型没有参考图参数，只能按文字生成");
            }
        }

        var (w, h) = ParseSize(size);
        if (w > 0 && h > 0)
        {
            if (byName.TryGetValue("size", out var target))
            {
                var opts = OptionValues(target);
                if (FirstStr(target, "type") == "select" && opts.Count > 0)
                {
                    var pick = PickTier(opts, w, h);
                    if (pick.Length > 0)
                    {
                        outObj["size"] = pick;
                        notes.Add($"尺寸档位 {pick}（该模型不给像素值）");
                    }
                }
                else
                {
                    outObj["size"] = $"{w}x{h}";
                }
            }
            else
            {
                foreach (var key in new[] { "imageSize", "resolution" })
                {
                    if (!byName.TryGetValue(key, out var kp)) continue;
                    var pick = PickTier(OptionValues(kp), w, h);
                    if (pick.Length > 0)
                    {
                        outObj[key] = pick;
                        notes.Add($"{key}={pick}");
                    }
                    break;
                }
            }

            var ar = byName.TryGetValue("aspect_ratio", out var a1) ? a1
                     : byName.TryGetValue("aspectRatio", out var a2) ? a2 : null;
            if (ar is not null)
            {
                var opts = OptionValues(ar);
                var ratio = RatioOf(w, h);
                var pick = opts.Contains(ratio) ? ratio : (opts.Contains("auto") ? "auto" : "");
                if (pick.Length > 0) outObj[FirstStr(ar, "name")] = pick;
            }
        }

        if (n > 1)
        {
            foreach (var key in new[] { "n", "count", "num_images" })
            {
                if (!byName.TryGetValue(key, out var kp)) continue;
                outObj[key] = FirstStr(kp, "type") == "select" ? n.ToString() : JsonValue.Create(n);
                break;
            }
        }

        if (negative.Length > 0)
        {
            foreach (var key in new[] { "negative_prompt", "negativePrompt" })
            {
                if (!byName.ContainsKey(key)) continue;
                outObj[key] = negative;
                break;
            }
        }

        foreach (var p in ps)
        {
            var name = FirstStr(p, "name");
            if (outObj.ContainsKey(name)) continue;
            if (p["required"]?.GetValue<bool>() != true) continue;
            if (name is "prompt" or "text") continue;

            var opts = OptionValues(p);
            var ptype = FirstStr(p, "type");
            if (ptype == "select" && opts.Count > 0)
            {
                var pick = opts.Contains("auto") ? "auto" : opts[0];
                outObj[name] = pick;
                notes.Add($"{name}={pick}（必填，自动取默认）");
            }
            else if (ptype == "switch")
            {
                outObj[name] = "false";
            }
        }
        return (outObj, notes);
    }

    // ------------------------------------------------------------ 任务状态
    public static string TaskId(JsonNode? payload)
    {
        if (payload is not JsonObject) return "";
        foreach (var obj in Walk(payload))
        {
            if (obj is not JsonObject o) continue;
            foreach (var key in new[] { "task_id", "taskId", "job_id", "jobId", "id", "task" })
            {
                if (!o.TryGetPropertyValue(key, out var val) || val is null) continue;
                // 任务号可能是字符串也可能是数字（Python 侧是 str(val)）
                var s = "";
                if (val is JsonValue v)
                {
                    if (v.TryGetValue<string>(out var str)) s = str;
                    else if (TryDouble(v, out var num))
                        s = num == Math.Floor(num) ? ((long)num).ToString() : num.ToString();
                }
                s = s.Trim();
                if (s.Length > 0) return s;
            }
        }
        return "";
    }

    /// <summary>-> (state, progress 0-100 或 null)。先看任务对象本身，再兜底深挖。</summary>
    public static (string State, double? Progress) TaskState(JsonNode? payload)
    {
        string state = "";
        double? progress = null;
        if (payload is not JsonObject po) return (state, progress);

        void Read(JsonNode? obj)
        {
            if (obj is not JsonObject o) return;
            if (state.Length == 0)
            {
                foreach (var key in new[] { "status", "state", "task_status", "taskStatus", "phase" })
                {
                    if (!o.TryGetPropertyValue(key, out var val)) continue;
                    var s = Str(val).Trim();
                    if (s.Length > 0) { state = s.ToLowerInvariant(); break; }
                }
            }
            if (progress is null)
            {
                foreach (var key in new[] { "progress", "percent", "percentage", "ratio" })
                {
                    if (!o.TryGetPropertyValue(key, out var val)) continue;
                    if (!TryDouble(val, out var d)) continue;
                    progress = d is >= 0 and <= 1 ? d * 100 : d;
                    break;
                }
            }
        }

        Read(po);
        if (state.Length == 0)
            foreach (var key in new[] { "data", "result", "task", "detail" })
            {
                Read(po[key]);
                if (state.Length > 0) break;
            }
        if (state.Length == 0)
            foreach (var obj in Walk(payload))
            {
                Read(obj);
                if (state.Length > 0) break;
            }
        return (state, progress);
    }

    public static bool IsOkState(string state)
    {
        if (state.Length == 0) return false;
        if (OkStates.Contains(state)) return true;
        return new[] { "success", "complete", "finish", "done", "成功", "完成", "已出图" }
            .Any(w => state.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsFailState(string state)
    {
        if (state.Length == 0) return false;
        if (FailStates.Contains(state)) return true;
        return new[] { "fail", "error", "取消", "失败", "错误" }
            .Any(w => state.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly HashSet<string> UrlKeys = new(StringComparer.Ordinal)
    {
        "url", "urls", "output", "outputs", "result", "results", "images", "videos", "audios",
        "audio", "files", "file", "media", "src", "download", "download_url", "file_url",
        "image_url", "video_url", "audio_url", "uri", "link",
    };

    private static readonly HashSet<string> BadKeys = new(StringComparer.Ordinal)
        { "avatar", "icon", "favicon", "logo", "thumb_icon" };

    /// <summary>这些键是「输入素材」（我们上传的参考图），不能当成结果下载。</summary>
    private static readonly HashSet<string> SkipKeys = new(StringComparer.Ordinal)
    {
        "input_files", "input_file", "inputs", "input", "source", "source_url", "origin",
        "original", "reference", "references", "reference_image", "ref_image", "attachments",
    };

    private static readonly HashSet<string> AllMediaExts =
        ImageExts.Concat(VideoExts).Concat(AudioExts).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>从任务结果里挖出可下载的媒体地址（兼容各种嵌套写法）。</summary>
    public static List<string> MediaUrls(JsonNode? payload, string kind = "")
    {
        var found = new List<string>();

        void Add(string val, string key)
        {
            var v = val.Trim();
            if (!v.StartsWith("http://", StringComparison.Ordinal) &&
                !v.StartsWith("https://", StringComparison.Ordinal)) return;
            if (BadKeys.Contains(key)) return;
            found.Add(v);
        }

        void WalkNode(JsonNode? obj, string key, int depth)
        {
            if (depth > 7 || SkipKeys.Contains(key)) return;
            switch (obj)
            {
                case JsonValue v when v.TryGetValue<string>(out var s):
                    if (UrlKeys.Contains(key) || key.EndsWith("_url", StringComparison.Ordinal)
                                               || key.EndsWith("_urls", StringComparison.Ordinal))
                        Add(s, key);
                    else if (s.StartsWith("http://", StringComparison.Ordinal) ||
                             s.StartsWith("https://", StringComparison.Ordinal))
                    {
                        var ext = PathExt(s);
                        if (AllMediaExts.Contains(ext)) Add(s, key);
                    }
                    break;
                case JsonObject o:
                    foreach (var kv in o) WalkNode(kv.Value, kv.Key.ToLowerInvariant(), depth + 1);
                    break;
                case JsonArray a:
                    foreach (var item in a) WalkNode(item, key, depth + 1);
                    break;
            }
        }

        WalkNode(payload, "", 0);

        var uniq = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var u in found)
            if (seen.Add(u)) uniq.Add(u);

        var want = kind switch
        {
            "image" => ImageExts,
            "video" => VideoExts,
            "audio" => AudioExts,
            _ => null,
        };
        if (uniq.Count == 0 || want is null) return uniq;
        var match = uniq.Where(u => want.Contains(PathExt(u))).ToList();
        return match.Count > 0 ? match : uniq;
    }

    private static string PathExt(string url)
    {
        try { return Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant(); }
        catch { return ""; }
    }

    // ------------------------------------------------------------ 余额
    /// <summary>把余额返回里的数字字段拍平（只取浅层，避免把价格表也扫进来）。</summary>
    public static JsonObject BalanceInfo(JsonNode? payload)
    {
        var outObj = new JsonObject();
        if (payload is not JsonObject o) return outObj;
        var data = o["data"] is JsonObject d ? d : o;
        foreach (var kv in data)
        {
            if (TryDouble(kv.Value, out var num)) outObj[kv.Key] = num;
            else if (kv.Value is JsonValue v && v.TryGetValue<string>(out var s)
                     && double.TryParse(s, System.Globalization.NumberStyles.Float,
                         System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                outObj[kv.Key] = parsed;
        }
        return outObj;
    }

    public static string BalanceText(JsonNode? payload)
    {
        var info = BalanceInfo(payload);
        if (info.Count == 0) return "余额：接口没返回数字（可到官网查看）";

        string[] order =
        {
            "balance", "credits", "credit", "remaining", "remain", "available",
            "quota", "amount", "total", "points", "money",
        };
        var keys = order.Where(info.ContainsKey).ToList();
        if (keys.Count == 0) keys = info.Select(kv => kv.Key).Take(3).ToList();

        var parts = new List<string>();
        foreach (var k in keys.Take(3))
        {
            if (TryDouble(info[k], out var v))
            {
                var text = v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
                parts.Add($"{k} {text}");
            }
        }
        return "余额：" + string.Join(" · ", parts);
    }

    public static string GuessExt(string kind, string url = "", string contentType = "")
    {
        var ext = PathExt(url);
        var allowed = kind switch
        {
            "image" => ImageExts,
            "video" => VideoExts,
            "audio" => AudioExts,
            _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        };
        if (allowed.Contains(ext)) return ext;

        var ct = contentType.ToLowerInvariant();
        var table = new Dictionary<string, string>
        {
            ["image/png"] = ".png", ["image/jpeg"] = ".jpg", ["image/webp"] = ".webp",
            ["video/mp4"] = ".mp4", ["video/webm"] = ".webm",
            ["audio/mpeg"] = ".mp3", ["audio/mp3"] = ".mp3", ["audio/wav"] = ".wav",
            ["audio/x-wav"] = ".wav", ["audio/ogg"] = ".ogg",
        };
        foreach (var kv in table)
            if (ct.Contains(kv.Key)) return kv.Value;

        return kind switch { "image" => ".png", "video" => ".mp4", "audio" => ".mp3", _ => ".bin" };
    }

    public static string CapabilitiesMarkdown(JsonNode? skills, JsonNode? guide, string baseUrl, string keyHint = "")
    {
        var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        var skillsText = (skills?.ToJsonString(new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = true,
        }) ?? "null");
        if (skillsText.Length > 200000) skillsText = skillsText[..200000];

        var guideIsJson = guide is JsonObject or JsonArray;
        var guideText = guideIsJson
            ? guide!.ToJsonString(new JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                WriteIndented = true,
            })
            : Str(guide);
        if (guideText.Length > 200000) guideText = guideText[..200000];

        var lines = new List<string>
        {
            "# 聚合AI 能力快照（由软件自动生成）",
            "",
            $"- 生成时间：{now}",
            $"- 接口地址：{NormaliseBase(baseUrl)}",
            "- 认证方式：`Authorization: Bearer <API Key>`",
            $"- 官网 / Key 管理：{SiteUrl}",
            $"- Key 位置：{(keyHint.Length > 0 ? keyHint : "软件「AI 应用」顶部（Windows DPAPI 加密保存）")}",
            "",
            "## GET /v1/skills 原始返回",
            "",
            "```json",
            skillsText,
            "```",
            "",
            "## GET /v1/skills/guide 原始返回",
            "",
            guideIsJson ? "```json" : "```text",
            guideText,
            "```",
            "",
            "> 说明：本文件每次点「拉取平台能力」都会覆盖更新；密钥不会写入这里。",
            "",
        };
        return string.Join("\n", lines);
    }

    public static string UsageText(JsonNode? usage)
    {
        if (usage is not JsonObject o || o.Count == 0) return "";
        var parts = new List<string>();
        (string Key, string Label)[] fields =
        {
            ("prompt_tokens", "输入"), ("completion_tokens", "输出"), ("total_tokens", "合计"),
        };
        foreach (var (key, label) in fields)
        {
            if (TryDouble(o[key], out var v)) parts.Add($"{label} {(int)v} tokens");
        }
        return string.Join(" · ", parts);
    }

    /// <summary>本地图片 -> data:&lt;mime&gt;;base64,&lt;...&gt;（平台支持直接传，单文件 ≤10MB）。</summary>
    public static string DataUrl(string path)
    {
        byte[] raw;
        try { raw = File.ReadAllBytes(path); }
        catch (Exception e) { throw new AiError($"读不了这个文件：{e.Message}", "config"); }
        if (raw.Length > 10 * 1024 * 1024)
            throw new AiError($"参考文件 {raw.Length / 1048576.0:F1}MB，超过平台 10MB 限制，先压缩一下。", "config");

        var mime = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".m4a" => "audio/mp4",
            ".ogg" => "audio/ogg",
            ".flac" => "audio/flac",
            ".mp4" => "video/mp4",
            ".webm" => "video/webm",
            ".mov" => "video/quicktime",
            _ => "application/octet-stream",
        };
        return $"data:{mime};base64," + Convert.ToBase64String(raw);
    }

    public static string DefaultOutputDir()
    {
        var d = Path.Combine(Store.AppDir(), "ai_output");
        Directory.CreateDirectory(d);
        return d;
    }

    public static (string Content, JsonNode? Usage) ChatContent(JsonNode? payload)
    {
        if (payload is not JsonObject o) return ("", null);
        var choice = o["choices"] is JsonArray arr && arr.Count > 0 ? arr[0] : null;
        var msg = (choice as JsonObject)?["message"] ?? (choice as JsonObject)?["delta"];
        JsonNode? content = (msg as JsonObject)?["content"];
        string text;
        if (content is JsonArray list)
            text = string.Concat(list.OfType<JsonObject>().Select(p => FirstStr(p, "text")));
        else
            text = Str(content);
        return (text, o["usage"]);
    }
}
