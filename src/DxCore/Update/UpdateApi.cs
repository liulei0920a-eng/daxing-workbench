using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DxCore.Update;

/// <summary>
/// 更新链路的业务错误。kind 与 Python 侧 UpdateError 对齐（network / auth / format /
/// io / disabled / cancelled），前端已有按 kind 分支的逻辑，迁移时保持同一个词汇表。
/// </summary>
public sealed class UpdateException : Exception
{
    public UpdateException(string message, string kind = "error", string detail = "") : base(message)
    {
        Kind = kind;
        Detail = detail;
    }

    public string Kind { get; }
    public string Detail { get; }

    /// <summary>转成契约层的结构化错误，前端拿到的是 code + message。</summary>
    public Contracts.RpcException ToRpc() => new(Kind switch
    {
        "auth" => "auth",
        "network" => "network",
        "format" => "invalid_format",
        "io" => "io",
        "disabled" => "disabled",
        "cancelled" => "cancelled",
        _ => "internal",
    }, Message, Detail);
}

/// <summary>版本号比较，语义与 version.py 的 parse / is_newer 一致（只认前几段数字）。</summary>
public static class UpdateVersion
{
    private static readonly Regex Num = new(@"(\d+(?:\.\d+)*)", RegexOptions.Compiled);

    public static int[] Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return new[] { 0 };
        var m = Num.Match(text);
        if (!m.Success) return new[] { 0 };
        return m.Groups[1].Value.Split('.')
            .Select(s => int.TryParse(s, out var v) ? v : 0)
            .ToArray();
    }

    public static bool IsNewer(string? latest, string? current)
    {
        var a = Parse(latest);
        var b = Parse(current);
        var n = Math.Max(a.Length, b.Length);
        for (var i = 0; i < n; i++)
        {
            var x = i < a.Length ? a[i] : 0;
            var y = i < b.Length ? b[i] : 0;
            if (x != y) return x > y;
        }
        return false;
    }
}

/// <summary>
/// Gitee Release API 的薄封装。只做「取 JSON + 把 HTTP 状态翻译成人话」，
/// 不认识发行版结构——那是 <see cref="PackageService"/> 的事。
/// </summary>
internal static class GiteeApi
{
    public const string Root = "https://gitee.com/api/v5/repos";

    private static readonly HttpClient Http = CreateClient();
    internal static StreamDownloader Downloader => new(Http);

    private static HttpClient CreateClient()
    {
        var c = new HttpClient(new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        })
        {
            // 大文件下载走的是流式读取，超时按「两次读取之间的空闲」算，30 分钟足够
            Timeout = TimeSpan.FromMinutes(30),
        };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"DailyCheckin-Updater/{AppInfo.AppVersion}");
        return c;
    }

    /// <summary>token 走 access_token 查询参数：Gitee 的 releases 接口对它兼容性最好。</summary>
    public static string WithToken(string url, string token)
    {
        if (string.IsNullOrEmpty(token)) return url;
        var sep = url.Contains('?') ? "&" : "?";
        return url + sep + "access_token=" + Uri.EscapeDataString(token);
    }

    public static HttpResponseMessage Send(string url, string token = "")
    {
        var full = WithToken(url, token);
        try
        {
            return Http.Send(new HttpRequestMessage(HttpMethod.Get, full));
        }
        catch (TaskCanceledException e)
        {
            throw new UpdateException("连不上更新源：请求超时。", "network", e.Message);
        }
        catch (HttpRequestException e)
        {
            throw new UpdateException($"连不上更新源：{e.Message}", "network", e.ToString());
        }
    }

    public static JsonNode? Get(string url, string token = "")
    {
        using var resp = Send(url, token);
        var code = (int)resp.StatusCode;
        if (code >= 400)
        {
            // 文案与 Python 版逐字一致：用户在两个版本之间切换时看到的是同一句话
            if (code is 401 or 403)
                throw new UpdateException(
                    "更新源拒绝访问（401/403）：令牌无效、过期，或没有该仓库的读取权限。",
                    "auth", $"HTTP {code}");
            if (code == 404)
                throw new UpdateException(
                    "更新源不存在（404）：仓库可能改名/删除，或者它是**私有仓库**而没填访问令牌。",
                    "auth", "HTTP 404");
            if (code >= 500)
                throw new UpdateException($"Gitee 服务异常（HTTP {code}），请稍后再试。", "network", $"HTTP {code}");
            throw new UpdateException($"请求失败（HTTP {code}）。", "network", $"HTTP {code}");
        }

        var body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        try
        {
            return JsonNode.Parse(body);
        }
        catch (Exception e)
        {
            throw new UpdateException("更新源返回的不是有效 JSON。", "format", e.Message);
        }
    }

    public static JsonObject GetObject(string url, string token = "")
        => Get(url, token) as JsonObject
           ?? throw new UpdateException("更新源返回的数据结构不对。", "format");

    /// <summary>读取签名清单等纯文本资源，错误提示与 Get 保持一致。</summary>
    public static string GetText(string url, string token = "")
    {
        using var resp = Send(url, token);
        var code = (int)resp.StatusCode;
        if (code >= 400)
        {
            if (code is 401 or 403)
                throw new UpdateException(
                    "更新源拒绝访问（401/403）：令牌无效、过期，或没有该仓库的读取权限。",
                    "auth", $"HTTP {code}");
            if (code == 404)
                throw new UpdateException(
                    "更新源不存在（404）：仓库可能改名/删除，或者它是私有仓库而没填访问令牌。",
                    "auth", "HTTP 404");
            throw new UpdateException($"下载更新校验清单失败（HTTP {code}）。", "network", $"HTTP {code}");
        }
        return resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
    }

    public static JsonArray GetArray(string url, string token = "")
        => Get(url, token) as JsonArray
           ?? throw new UpdateException("更新源返回的列表结构不对。", "format");

    /// <summary>附件清单：name -> {id, size}。私有仓库下载必须走 API 附件接口。</summary>
    public static Dictionary<string, (long Id, long Size)> AttachIds(string repo, long releaseId, string token)
    {
        var map = new Dictionary<string, (long, long)>(StringComparer.Ordinal);
        if (releaseId <= 0) return map;
        var url = $"{Root}/{repo}/releases/{releaseId}/attach_files";
        var arr = GetArray(url, token);
        foreach (var node in arr)
        {
            if (node is not JsonObject a) continue;
            var name = Str(a["name"]);
            if (name.Length == 0) continue;
            map[name] = (Long(a["id"]), Long(a["size"]));
        }
        return map;
    }

    // ---------------------------------------------------------------- 取值助手
    public static string Str(JsonNode? node)
    {
        try { return node?.GetValue<string>() ?? ""; }
        catch { return ""; }
    }

    public static long Long(JsonNode? node)
    {
        if (node is null) return 0;
        try { return node.GetValue<long>(); }
        catch
        {
            try { return (long)node.GetValue<double>(); }
            catch { return 0; }
        }
    }

    public static bool Bool(JsonNode? node, bool fallback = false)
    {
        try { return node?.GetValue<bool>() ?? fallback; }
        catch { return fallback; }
    }
}
