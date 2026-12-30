using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using DxCore.Update;

namespace DxCore.MacUpdate;

/// <summary>
/// GitHub 更新源：鉴权、取 JSON、带进度的分块下载。
///
/// macOS 走 GitHub release（Windows 走 Gitee，见 <c>DxCore.Update</c>），
/// 两边协议一致、渠道不同。官方发行版匿名访问。
/// </summary>
internal static class MacUpdateFeed
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"DailyCheckin-Mac/{AppInfo.AppVersion}");
        return c;
    }

    /// <summary>当前架构资产后缀（arm64 / x64），与 build_mac.sh 的 RID 呼应。</summary>
    internal static string Arch =>
        RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";

    /// <summary>令牌从配置里解密后加到请求头。解不出来就当没配（私有仓库会走 404 提示）。</summary>
    private static void SetToken(HttpRequestMessage req)
    {
        if (req.RequestUri is not { Scheme: "https", Host: "api.github.com" })
            throw new UpdateMacError("GitHub 更新 API 地址无效");
        var uri = req.RequestUri;
        if (!uri.IsDefaultPort || uri.UserInfo.Length > 0)
            throw new UpdateMacError("GitHub 更新 API 地址无效");
        if (uri.AbsolutePath.StartsWith($"/repos/{PublicUpdates.Mac}/", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            var cfg = Store.LoadConfig();
            var sec = cfg["update"] as JsonObject ?? new JsonObject();
            var repo = PublicUpdates.Resolve(sec["repo"]?.GetValue<string>(), PublicUpdates.Mac);
            if (repo == PublicUpdates.Mac || !uri.AbsolutePath.StartsWith($"/repos/{repo}/", StringComparison.OrdinalIgnoreCase)) return;
            var enc = (sec["token"]?.GetValue<string>() ?? "").Trim();
            var token = enc.Length > 0 ? Store.Decrypt(enc) : "";
            if (token.Length > 0)
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        catch (Exception)
        {
            // 令牌解不出来就当没配
        }
    }

    /// <summary>GET 一个 JSON。HTTP 错误翻译成用户能看懂的话（令牌无效 / 仓库不存在 / 其它）。</summary>
    internal static JsonObject? Latest(string repo)
    {
        if (repo == PublicUpdates.Mac) return PublicUpdates.Latest(Http, repo);
        var url = $"https://api.github.com/repos/{repo}/releases/latest";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        SetToken(req);
        using var resp = Http.Send(req);
        var body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        var code = (int)resp.StatusCode;

        if (code >= 400)
        {
            throw new UpdateMacError("更新源请求失败",
                code == 401 || code == 403
                    ? $"HTTP {code}：令牌无效或没有访问权限"
                    : code == 404
                        ? $"HTTP {code}：仓库/发行版不存在（私有仓库需在设置里填 GitHub Token）"
                        : $"HTTP {code}：{resp.ReasonPhrase}");
        }
        try
        {
            return JsonNode.Parse(body) as JsonObject ?? throw new InvalidDataException();
        }
        catch (Exception e)
        {
            throw new UpdateMacError("更新源返回的不是有效 JSON", e.Message);
        }
    }

    // The release asset API returns metadata unless the request asks for binary content.
    internal static string GetText(string url)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        ConfigureAssetRequest(req);
        using var resp = Http.Send(req);
        if (!resp.IsSuccessStatusCode)
            throw new UpdateMacError($"下载更新校验清单失败（HTTP {(int)resp.StatusCode}），请稍后重试。");
        return resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
    }

    /// <summary>
    /// GitHub 私有发行版必须通过附件 API 下载二进制内容。
    /// HttpClient 自动跟随 HTTPS 重定向，跨主机时移除 Authorization。
    /// </summary>
    internal static long DownloadFile(string url, string target, Job job, string label, long expected) =>
        new StreamDownloader(Http).DownloadAsync(url, target, expected,
            (done, total) => job.Progress("download", done, total, label),
            () => job.Stopping, configureRequest: ConfigureAssetRequest, resume: true)
            .GetAwaiter().GetResult();

    internal static void ConfigureAssetRequest(HttpRequestMessage request)
    {
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
        SetToken(request);
    }
}

/// <summary>更新流程里的业务错误：Message 给人看，Detail 给「点这里去下载」这类补充。</summary>
[Serializable]
public sealed class UpdateMacError : Exception
{
    public UpdateMacError(string message, string detail = "") : base(message) => Detail = detail;
    public string Detail { get; }
}
