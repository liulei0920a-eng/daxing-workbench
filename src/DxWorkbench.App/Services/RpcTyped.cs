using System.Text.Json;
using System.Text.Json.Serialization;

namespace DxWorkbench.App.Services;

/// <summary>
/// 一次强类型 RPC 调用的返回值。<see cref="Value"/> 是反序列化后的 DTO，
/// 调用方不再自己从 JsonElement 里抠字符串字段。
/// </summary>
public sealed record TypedResult<T>(T Value);

/// <summary>
/// 强类型 RPC 代理示例：把 Rpc.CallAsync 的 JsonElement 用 JsonSerializer
/// 转成 DTO。用扩展方法而不是有状态的 wrapper，是为了后端重连、页面 Rebind
/// 之后不会捏着一个指向旧 Rpc 的代理对象。
///
/// 以后新页面加契约：这里加一个 DTO + 一个 XxxAsync 扩展方法，
/// ViewModel 直接拿强类型数据，不用再手写 Str(res, "xxx") / Int(res, "xxx")。
/// </summary>
public static class RpcTyped
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static TypedResult<T> Parse<T>(JsonElement json)
    {
        if (json.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return new TypedResult<T>(default!);
        var value = JsonSerializer.Deserialize<T>(json.GetRawText(), Options)
            ?? throw new InvalidDataException($"RPC 返回空对象：{typeof(T).Name}");
        return new TypedResult<T>(value);
    }

    // ---------- task.list ----------

    public static async Task<TypedResult<TaskListData>> TaskListAsync(this Rpc rpc,
        CancellationToken ct = default)
    {
        var json = await rpc.CallAsync("task.list", null, 30000, ct).ConfigureAwait(false);
        return Parse<TaskListData>(json);
    }

    public sealed record TaskListData
    {
        [JsonPropertyName("jobs")] public List<TaskBrief> Jobs { get; init; } = new();
    }

    public sealed record TaskBrief
    {
        [JsonPropertyName("job")] public string Job { get; init; } = "";
        [JsonPropertyName("name")] public string Name { get; init; } = "";
        [JsonPropertyName("stopping")] public bool Stopping { get; init; }
        [JsonPropertyName("age")] public double Age { get; init; }
        [JsonPropertyName("module")] public string Module { get; init; } = "";
        [JsonPropertyName("kind")] public string Kind { get; init; } = "";
        [JsonPropertyName("status")] public string Status { get; init; } = "";
    }

    // ---------- task.history ----------

    public static async Task<TypedResult<TaskHistoryData>> TaskHistoryAsync(this Rpc rpc,
        CancellationToken ct = default)
    {
        var json = await rpc.CallAsync("task.history", null, 30000, ct).ConfigureAwait(false);
        return Parse<TaskHistoryData>(json);
    }

    public sealed record TaskHistoryData
    {
        [JsonPropertyName("jobs")] public List<TaskRecord> Jobs { get; init; } = new();
    }

    /// <summary>历史/详情里的单条记录。时间、结果、错误都用 JsonElement 承接，
    /// 后端给字符串、数字或对象都不会把整页反序列化打挂。</summary>
    public sealed record TaskRecord
    {
        [JsonPropertyName("job")] public string Job { get; init; } = "";
        [JsonPropertyName("name")] public string Name { get; init; } = "";
        [JsonPropertyName("status")] public string Status { get; init; } = "";
        [JsonPropertyName("created")] public JsonElement Created { get; init; }
        [JsonPropertyName("finished")] public JsonElement Finished { get; init; }
        [JsonPropertyName("result")] public JsonElement Result { get; init; }
        [JsonPropertyName("error")] public JsonElement Error { get; init; }
    }

    // ---------- task.cancel / task.detail ----------

    public sealed record TaskOk
    {
        [JsonPropertyName("ok")] public bool Ok { get; init; }
    }

    public static async Task<TypedResult<TaskOk>> TaskCancelAsync(this Rpc rpc, string job,
        CancellationToken ct = default)
    {
        var json = await rpc.CallAsync("task.cancel", new { job }, 15000, ct).ConfigureAwait(false);
        return Parse<TaskOk>(json);
    }

    public static async Task<TypedResult<TaskRecord>> TaskDetailAsync(this Rpc rpc, string job,
        CancellationToken ct = default)
    {
        var json = await rpc.CallAsync("task.detail", new { job }, 15000, ct).ConfigureAwait(false);
        return Parse<TaskRecord>(json);
    }

    // ---------- 展示辅助 ----------

    /// <summary>把 JsonElement 统一成可显示的文本（空值给空串）。</summary>
    public static string Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? "",
        JsonValueKind.Number => value.ToString(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Object or JsonValueKind.Array => value.GetRawText(),
        _ => "",
    };

    /// <summary>结果摘要：一行内展示，过长截断，避免把详情面板撑爆。</summary>
    public static string Summary(JsonElement value, int max = 160)
    {
        var text = Text(value);
        if (text.Length == 0) return "—";
        var single = string.Join(" ", text.Split(new[] { '\r', '\n', '\t' },
            StringSplitOptions.RemoveEmptyEntries));
        if (single.Length == 0) return "—";
        return single.Length <= max ? single : single[..max] + "…";
    }

    /// <summary>后端时间字段是 ISO 字符串，列表里转成简短本地时间。</summary>
    public static string TimeText(JsonElement value)
    {
        var text = Text(value);
        if (text.Length == 0) return "";
        return DateTimeOffset.TryParse(text, out var time)
            ? time.ToLocalTime().ToString("MM-dd HH:mm")
            : text;
    }

    /// <summary>秒数转「1分23秒」，任务列表里比原始数字好读。</summary>
    public static string AgeText(double seconds)
    {
        if (seconds <= 0) return "刚刚";
        if (seconds < 60) return $"{seconds:0.#} 秒";
        if (seconds < 3600) return $"{Math.Floor(seconds / 60):0} 分 {seconds % 60:0} 秒";
        return $"{Math.Floor(seconds / 3600):0} 时 {Math.Floor(seconds % 3600 / 60):0} 分";
    }

    // ---------- 任务中心展示 ----------

    /// <summary>后端 job 名（英文/连字符）转中文显示名；未知名称保留原文，方便排查。</summary>
    public static string JobName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "未命名任务";
        return name switch
        {
            "update-check" => "检查更新",
            "update-download" => "下载更新",
            "env-check" => "检测运行环境",
            "env-download" => "下载运行环境",
            "checkin" => "每日打卡",
            "gallery-ai" => "AI 修图",
            "imagebatch-preview" => "图片统计",
            "imagebatch-compress" => "图片批处理",
            "files-migrate" => "迁移文件",
            "shop-run" => "商品图下载",
            "shop-login" => "商品站登录",
            "shop-probe" => "商品站探测",
            "storage" => "存储迁移",
            "toolbox-banfang" => "八方任务",
            "toolbox-bf-stop" => "停止八方任务",
            "toolbox-xianyu" => "闲鱼任务",
            "toolbox-redeem" => "兑换任务",
            "toolbox-open" => "打开工具",
            "toolbox-test" => "工具测试",
            "ai-chat" => "AI 对话",
            "ai-generate" => "AI 生成",
            "ai-models" => "拉取模型",
            "ai-balance" => "查询余额",
            "ai-capabilities" => "拉取平台能力",
            "ai-test" => "测试连接",
            "ai-feedback" => "提交反馈",
            "ai-workflow" => "AI 工作流",
            "release-pull" => "拉取源码",
            "open" => "打开路径",
            _ => name,
        };
    }

    /// <summary>后端状态值转中文；未识别的保留原文。</summary>
    public static string JobStatus(string status) => status switch
    {
        "" or "done" => "已完成",
        "running" => "运行中",
        "stopping" => "取消中",
        "cancelled" or "canceled" => "已取消",
        "failed" or "error" => "失败",
        "queued" or "pending" => "等待中",
        _ => status,
    };

    /// <summary>
    /// 任务结果摘要：对象/数组不做原始 JSON 倾倒，挑常见关键字段拼成一句中文；
    /// 纯字符串/数字照常显示。过长截断。
    /// </summary>
    public static string JobResult(JsonElement value, int max = 80)
    {
        if (value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
        {
            var parts = new List<string>();
            void Add(string key, string label)
            {
                if (value.ValueKind == JsonValueKind.Object
                    && value.TryGetProperty(key, out var v) && v.ValueKind is not JsonValueKind.Null)
                {
                    var text = v.ValueKind == JsonValueKind.Array
                        ? v.GetArrayLength().ToString()
                        : Text(v);
                    if (text.Length > 0) parts.Add(label + text);
                }
            }
            Add("count", "共 ");
            Add("rows", "记录 ");
            Add("files", "文件 ");
            Add("models", "模型 ");
            Add("moved", "已移动 ");
            Add("skipped", "跳过 ");
            Add("total", "总计 ");
            Add("succeeded", "成功 ");
            Add("failed", "失败 ");
            Add("overTarget", "超目标 ");
            if (parts.Count == 0)
            {
                // 检查更新返回的是 {newer:false, current:"1.9.32"}，给个可读说法
                if (value.ValueKind == JsonValueKind.Object
                    && value.TryGetProperty("newer", out var newer)
                    && newer.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    var cur = value.TryGetProperty("current", out var c) ? Text(c) : "";
                    return (cur.Length > 0 ? "当前 " + cur : "检查完成")
                        + (newer.ValueKind == JsonValueKind.True ? " · 有新版本" : " · 已是最新");
                }
                return "完成";
            }
            return string.Join(" · ", parts);
        }
        return Summary(value, max);
    }
}
