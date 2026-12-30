using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DxCore.Update;

internal static class PublicUpdates
{
    internal const string Mac = "liulei0920a-eng/daxing-workbench";
    internal const string Windows = "ldaxing/daxing-workbench";

    // Older installations and imported settings may still reference either platform.
    internal static string Resolve(string? configured, string official)
    {
        var name = configured?.Trim().Trim('/') ?? "";
        return name.Length == 0 || name.Equals(Windows, StringComparison.OrdinalIgnoreCase)
            || name.Equals(Mac, StringComparison.OrdinalIgnoreCase)
            || name.Equals("ldaxing/win", StringComparison.OrdinalIgnoreCase)
            || name.Equals("duolexing/daxing-workbench", StringComparison.OrdinalIgnoreCase)
            ? official : name;
    }

    internal static JsonObject Empty(string repo) => new()
    {
        ["newer"] = false, ["current"] = AppInfo.AppVersion, ["repo"] = repo,
        ["no_release"] = true, ["message"] = "暂无正式安装包，发布后可直接更新"
    };

    // A missing latest release and a missing repository both return 404.
    // Only report an empty channel after the public release list confirms it.
    internal static JsonObject? Latest(HttpClient client, string repo)
    {
        var root = repo switch
        {
            Mac => $"https://api.github.com/repos/{Mac}/releases",
            Windows => $"{GiteeApi.Root}/{Windows}/releases",
            _ => throw new ArgumentException("非官方更新源", nameof(repo))
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        JsonNode Read(HttpResponseMessage response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                throw new UpdateException(status switch
                {
                    403 or 429 => "更新服务暂时限制访问，请稍后重试或打开发行版页面。",
                    404 => "无法访问官方发行版列表，请稍后重试。",
                    _ => $"更新服务请求失败（HTTP {status}），请稍后重试。"
                }, "network");
            }
            return JsonNode.Parse(response.Content.ReadAsStringAsync(timeout.Token).GetAwaiter().GetResult())
                ?? throw new JsonException();
        }
        try
        {
            using var latest = client.GetAsync(root + "/latest", timeout.Token).GetAwaiter().GetResult();
            if (latest.StatusCode == HttpStatusCode.NotFound)
            {
                using var list = client.GetAsync(root + "?per_page=1", timeout.Token).GetAwaiter().GetResult();
                if (Read(list) is not JsonArray rows) throw new JsonException();
                if (rows.Count == 0 || rows[0] is JsonObject first && Preview(first)) return null;
                throw new UpdateException("无法获取最新正式版，请稍后重试。", "network");
            }
            if (Read(latest) is not JsonObject release || release["tag_name"] is not JsonValue tag ||
                !tag.TryGetValue<string>(out var name) || string.IsNullOrWhiteSpace(name))
                throw new JsonException();
            return Preview(release) ? null : release;
        }
        catch (OperationCanceledException) { throw new UpdateException("连接更新服务超时，请稍后重试。", "network"); }
        catch (HttpRequestException) { throw new UpdateException("无法连接更新服务，请检查网络后重试。", "network"); }
        catch (JsonException) { throw new UpdateException("发行版数据格式异常，请稍后重试。", "format"); }
    }

    private static bool Preview(JsonObject release) =>
        GiteeApi.Bool(release["draft"]) || GiteeApi.Bool(release["prerelease"]);
}
