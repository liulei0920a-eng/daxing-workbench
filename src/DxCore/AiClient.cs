using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DxCore;

/// <summary>
/// 一个 base + key 的轻量客户端，可直接在后台线程里用。
/// 对应 Python 侧 ai_app.Client。
/// </summary>
public sealed class AiClient
{
    private static readonly HttpClient Http = new()
    {
        // 单个请求的超时由 CancellationTokenSource 控制
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public AiClient(string baseUrl = AiApp.DefaultBase, string key = "")
    {
        Base = AiApp.NormaliseBase(baseUrl);
        Key = (key ?? "").Trim();
    }

    public string Base { get; }
    public string Key { get; }

    // ------------------------------------------------------------ 低层请求
    private HttpRequestMessage NewRequest(HttpMethod method, string path, JsonNode? body)
    {
        if (Key.Length == 0) throw new AiError("还没有填写 API Key", "config");
        var req = new HttpRequestMessage(method, AiApp.BuildUrl(Base, path));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Key);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.TryAddWithoutValidation("User-Agent", "DailyCheckin/AI");
        if (body is not null)
        {
            var json = body.ToJsonString(Protocol.Compact);
            req.Content = new StringContent(json, new UTF8Encoding(false), "application/json");
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json")
            {
                CharSet = "utf-8",
            };
        }
        return req;
    }

    private static async Task<(HttpResponseMessage Resp, string Text)> SendAsync(
        HttpRequestMessage req, int timeoutSec, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
        HttpResponseMessage resp;
        try
        {
            resp = await Http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AiError($"连不上接口：请求超时（{timeoutSec} 秒）", "network");
        }
        catch (HttpRequestException e)
        {
            throw new AiError($"连不上接口：{e.Message}", "network");
        }

        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var code = (int)resp.StatusCode;
            resp.Dispose();
            AiApp.RaiseHttp(code, text);
        }
        return (resp, text);
    }

    public async Task<JsonNode?> RequestAsync(string method, string path, JsonNode? body = null,
        int timeout = 60, CancellationToken ct = default)
    {
        using var req = NewRequest(new HttpMethod(method), path, body);
        var (resp, text) = await SendAsync(req, timeout, ct).ConfigureAwait(false);
        using (resp)
        {
            JsonNode? payload;
            try { payload = JsonNode.Parse(text); }
            catch { return new JsonObject { ["_text"] = text }; }
            return AiApp.Unwrap(payload);
        }
    }

    /// <summary>拿原始文本（拉能力清单时保留完整信息）。</summary>
    public async Task<string> RawGetAsync(string path, CancellationToken ct = default)
    {
        using var req = NewRequest(HttpMethod.Get, path, null);
        var (_, text) = await SendAsync(req, 60, ct).ConfigureAwait(false);
        return text;
    }

    // ------------------------------------------------------------ 能力 / 模型 / 余额
    public Task<JsonNode?> SkillsAsync(CancellationToken ct = default)
        => RequestAsync("GET", "/v1/skills", null, 60, ct);

    public Task<JsonNode?> GuideAsync(CancellationToken ct = default)
        => RequestAsync("GET", "/v1/skills/guide", null, 60, ct);

    /// <summary>kind 为空则全部；image/video/audio 会额外并上 /v1/media/models。</summary>
    public async Task<List<JsonObject>> ModelsAsync(string kind = "", CancellationToken ct = default)
    {
        var payload = await RequestAsync("GET", "/v1/skills/models", null, 60, ct).ConfigureAwait(false);
        var models = AiApp.ModelList(payload);
        var wants = kind is "image" or "video" or "audio"
            ? new[] { kind }
            : new[] { "image", "video", "audio" };

        foreach (var want in wants)
        {
            try
            {
                var extra = await RequestAsync("GET", $"/v1/media/models?type={want}", null, 45, ct)
                    .ConfigureAwait(false);
                foreach (var m in AiApp.ModelList(extra))
                {
                    var k = AiApp.Str(m["kind"]);
                    if (k is "other" or "") m["kind"] = want;
                    models.Add(m);
                }
            }
            catch (AiError) { /* 某个类型拉不到不影响整体 */ }
        }

        var outList = new List<JsonObject>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in models)
        {
            if (!seen.Add(AiApp.Str(m["name"]))) continue;
            outList.Add(m);
        }
        return outList;
    }

    public Task<JsonNode?> ModelDetailAsync(string name, CancellationToken ct = default)
        => RequestAsync("GET", "/v1/skills/models/" + Uri.EscapeDataString(name), null, 60, ct);

    public Task<JsonNode?> PricingAsync(string name, CancellationToken ct = default)
        => RequestAsync("GET", $"/v1/skills/models/{Uri.EscapeDataString(name)}/pricing", null, 60, ct);

    public Task<JsonNode?> BalanceAsync(CancellationToken ct = default)
        => RequestAsync("GET", "/v1/skills/balance", null, 45, ct);

    public Task<JsonNode?> UsageAsync(CancellationToken ct = default)
        => RequestAsync("GET", "/v1/skills/usage", null, 45, ct);

    public Task<JsonNode?> FeedbackAsync(string kind, string question, string endpoint = "",
        string context = "", CancellationToken ct = default)
        => RequestAsync("POST", "/v1/skills/feedback", new JsonObject
        {
            ["type"] = kind,
            ["question"] = question,
            ["endpoint"] = endpoint,
            ["context"] = context,
        }, 45, ct);

    // ------------------------------------------------------------ 对话
    public sealed record ChatDone(string Content, JsonNode? Usage, JsonNode? Raw);

    /// <summary>
    /// 逐块产出 ("delta", 文本)，最后产出 ("done", ...)。
    /// 服务端若没按 SSE 回（或直接返回整包 JSON），会退化成一次性整段。
    /// </summary>
    public async IAsyncEnumerable<(string Kind, object Data)> ChatStreamAsync(
        JsonArray messages, string model = "", double? temperature = null, int? maxTokens = null,
        Func<bool>? stop = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = messages.DeepClone(),
            ["stream"] = true,
        };
        if (temperature is not null) body["temperature"] = temperature.Value;
        if (maxTokens is > 0) body["max_tokens"] = maxTokens.Value;

        HttpResponseMessage? resp = null;
        var retriedNonStream = false;
        while (true)
        {
            using var req = NewRequest(HttpMethod.Post, "/v1/chat/completions", body);
            req.Headers.Accept.Clear();
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(AiApp.ChatTimeout));
            try
            {
                resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new AiError($"连不上接口：请求超时（{AiApp.ChatTimeout} 秒）", "network");
            }
            catch (HttpRequestException e)
            {
                throw new AiError($"连不上接口：{e.Message}", "network");
            }

            if (resp.IsSuccessStatusCode) break;

            var errText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var code = (int)resp.StatusCode;
            resp.Dispose();
            resp = null;

            // 少数部署不支持 stream：自动重试一次非流式
            if (!retriedNonStream && code is 400 or 422
                                    && errText.ToLowerInvariant().Contains("stream"))
            {
                retriedNonStream = true;
                body["stream"] = false;
                continue;
            }
            AiApp.RaiseHttp(code, errText);
            yield break;
        }

        using (resp)
        {
            var ctype = (resp.Content.Headers.ContentType?.MediaType ?? "").ToLowerInvariant();
            if (!ctype.Contains("event-stream"))
            {
                var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                JsonNode? payload;
                try { payload = AiApp.Unwrap(JsonNode.Parse(text)); }
                catch (JsonException) { throw new AiError($"返回的不是 JSON：{text[..Math.Min(200, text.Length)]}", "api"); }
                var (content, usage) = AiApp.ChatContent(payload);
                if (content.Length > 0) yield return ("delta", content);
                yield return ("done", new ChatDone(content, usage, payload));
                yield break;
            }

            var chunks = new List<string>();
            JsonNode? usageNode = null;
            JsonNode? rawDone = null;
            using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            while (true)
            {
                if (stop is not null && stop()) break;
                var rawLine = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (rawLine is null) break;
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith(':')) continue;
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                var data = line[5..].Trim();
                if (data == "[DONE]") break;

                JsonNode? obj;
                try { obj = JsonNode.Parse(data); }
                catch (JsonException) { continue; }

                if (obj is JsonObject oo && oo["error"] is not null) AiApp.RaiseHttp(200, data);

                var choice = (obj as JsonObject)?["choices"] is JsonArray ca && ca.Count > 0
                    ? ca[0] as JsonObject
                    : null;
                var delta = choice?["delta"] ?? choice?["message"];
                JsonNode? piece = (delta as JsonObject)?["content"];
                string pieceText;
                if (piece is JsonArray list)
                    pieceText = string.Concat(list.OfType<JsonObject>().Select(p => AiApp.FirstStr(p, "text")));
                else
                    pieceText = AiApp.Str(piece);

                if (pieceText.Length > 0)
                {
                    chunks.Add(pieceText);
                    yield return ("delta", pieceText);
                }
                if ((obj as JsonObject)?["usage"] is { } u) usageNode = u.DeepClone();
                rawDone = obj;
            }
            yield return ("done", new ChatDone(string.Concat(chunks), usageNode, rawDone));
        }
    }

    // ------------------------------------------------------------ 媒体生成
    public Task<JsonNode?> MediaGenerateAsync(string kind, string model, JsonObject prms,
        CancellationToken ct = default)
        => RequestAsync("POST", "/v1/media/generate", new JsonObject
        {
            ["type"] = kind,
            ["model"] = model,
            ["params"] = prms,
        }, AiApp.MediaTimeout, ct);

    /// <summary>平台认的参数名是 task_id（早期文档里的 id 会报「task_id 参数无效」）。</summary>
    public async Task<JsonNode?> TaskStatusAsync(string tid, CancellationToken ct = default)
    {
        var q = Uri.EscapeDataString(tid);
        try
        {
            return await RequestAsync("GET", $"/v1/skills/task-status?task_id={q}", null, 60, ct)
                .ConfigureAwait(false);
        }
        catch (AiError e) when (e.Kind is not ("auth" or "balance" or "recharge" or "config"))
        {
            return await RequestAsync("GET", $"/v1/skills/task-status?id={q}", null, 60, ct)
                .ConfigureAwait(false);
        }
    }

    /// <summary>轮询到终态。返回最后一次任务详情（含媒体地址）。</summary>
    public async Task<JsonNode?> WaitTaskAsync(string tid, string kind = "", Func<bool>? stop = null,
        Action<JsonNode?, string, double?>? onTick = null, int timeout = AiApp.TaskTimeout,
        double interval = 3.0, CancellationToken ct = default)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(timeout);
        JsonNode? last = null;
        var errs = 0;

        while (DateTimeOffset.UtcNow < deadline)
        {
            if (stop is not null && stop()) throw new AiError("已取消", "api");

            JsonNode? payload;
            try
            {
                payload = await TaskStatusAsync(tid, ct).ConfigureAwait(false);
                errs = 0;
            }
            catch (AiError e) when (e.Kind is not ("auth" or "balance" or "recharge" or "config"))
            {
                errs++;
                // 连续查不到就别傻等 30 分钟
                if (errs >= 5) throw;
                payload = last ?? new JsonObject();
            }

            last = payload ?? last;
            var (state, progress) = AiApp.TaskState(payload);
            onTick?.Invoke(payload, state, progress);

            var urls = AiApp.MediaUrls(payload, kind);
            if (AiApp.IsFailState(state))
            {
                var msg = AiApp.FirstStr(payload, "message", "msg", "error", "fail_reason");
                if (msg.Length == 0) msg = state;
                throw new AiError($"任务失败：{msg}", "api");
            }
            if (AiApp.IsOkState(state) || (urls.Count > 0 && state.Length == 0)) return payload;
            await Task.Delay(TimeSpan.FromSeconds(interval), ct).ConfigureAwait(false);
        }
        throw new AiError($"任务超时（{timeout / 60} 分钟还没完成），可稍后在平台查询任务 {tid}", "api");
    }

    // ------------------------------------------------------------ 下载
    public async Task<string> DownloadAsync(string url, string destDir, string kind = "image",
        string name = "", Action<long, long>? onProgress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(destDir);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", "DailyCheckin/AI");

        HttpResponseMessage resp;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(180));
            resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AiError("下载失败：请求超时", "network");
        }
        catch (HttpRequestException e)
        {
            throw new AiError($"下载失败：{e.Message}", "network");
        }

        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
                throw new AiError($"下载失败：HTTP {(int)resp.StatusCode}", "network");

            var total = resp.Content.Headers.ContentLength ?? 0;
            var contentType = resp.Content.Headers.ContentType?.MediaType ?? "";
            var ext = AiApp.GuessExt(kind, url, contentType);
            var stem = name.Length > 0 ? name : DateTime.Now.ToString("yyyyMMdd-HHmmss");

            var dest = Path.Combine(destDir, $"{stem}{ext}");
            for (var n = 1; File.Exists(dest); n++)
                dest = Path.Combine(destDir, $"{stem}-{n}{ext}");

            await using var fs = File.Create(dest);
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var buffer = new byte[256 * 1024];
            long done = 0;
            while (true)
            {
                var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read <= 0) break;
                await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                done += read;
                if (total > 0) onProgress?.Invoke(done, total);
            }
            return dest;
        }
    }
}
