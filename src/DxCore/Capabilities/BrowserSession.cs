using System.Text.Json.Nodes;
#if !DX_MINIMAL
using Microsoft.Playwright;
#endif

namespace DxCore.Capabilities;

/// <summary>
/// 单个页面上的通用操作原语。这里只有「跳转 / 取值 / 执行 / 截图 / 下载 / 等待」，
/// 不含任何业务词；新增浏览器任务只需要组合这些原语，不用改能力接口。
/// 不向调用方暴露 Playwright 类型。
/// </summary>
public interface IBrowserPage
{
    /// <summary>当前页地址。</summary>
    Task<string?> UrlAsync();

    /// <summary>当前页标题。</summary>
    Task<string?> TitleAsync();

    /// <summary>执行页面脚本；arg 为 null 时不传参，timeoutMs &gt; 0 时启用超时。</summary>
    Task<T?> EvalAsync<T>(string script, object? arg = null, int timeoutMs = 0);

    /// <summary>执行返回 JSON 字符串的脚本，并解析成 JsonNode。</summary>
    Task<JsonNode?> EvalJsonAsync(string script, object? arg = null, int timeoutMs = 0);

    /// <summary>在当前页跳转，返回最终地址。</summary>
    Task<string?> GotoAsync(string url, int timeoutMs = 60000);

    /// <summary>截图；selector 为空截整页，否则只截该元素。</summary>
    Task ShotAsync(string path, string? selector = null);

    /// <summary>下载 selector 命中的图片（src / data-src）到 outDir，返回成功个数。</summary>
    Task<int> DownloadImagesAsync(string selector, string outDir);

    /// <summary>等待 selector 可见。</summary>
    Task WaitForAsync(string selector, int timeoutMs = 30000);

    /// <summary>当前上下文的 Cookie 快照（不暴露 Playwright 类型）。</summary>
    Task<JsonArray> CookiesAsync();
}

/// <summary>
/// 浏览器会话原语：能力层对外暴露的唯一「页面操作面」。
///
/// <see cref="RunAsync{T}"/> 把一段连续操作圈在同一个串行窗口里——原来的批量任务
/// （逐条查询、轮询快照）依赖这个保序语义，不会半路被别的浏览器任务插进来。
/// 单次操作可以直接用下面那些便捷方法，它们本质就是一次 RunAsync。
///
/// 生命周期（Open / Close / Shutdown）仍由 <see cref="IBrowserCapability"/> 管；
/// DisposeAsync 不关浏览器，只释放这层包装。
/// </summary>
public interface IBrowserSession : IAsyncDisposable
{
    /// <summary>
    /// 在串行窗口里拿到一个页面并连续操作。
    /// wantSite 非空时优先选已分类为该站点的页面，找不到就退回最后一个页面；
    /// inject 为 true 时先注入页面工具脚本（window.__U）。
    /// </summary>
    Task<T> RunAsync<T>(Func<IBrowserPage, Task<T>> fn, string? wantSite = null, bool inject = false);

    /// <summary>执行页面脚本（便捷原语）。</summary>
    Task<T?> EvalAsync<T>(string script, object? arg = null, string? wantSite = null,
        bool inject = false, int timeoutMs = 0);

    /// <summary>执行返回 JSON 字符串的脚本并解析（便捷原语）。</summary>
    Task<JsonNode?> EvalJsonAsync(string script, object? arg = null, string? wantSite = null,
        bool inject = false, int timeoutMs = 0);

    Task<string?> GotoAsync(string url, string? wantSite = null, int timeoutMs = 60000);
    Task<string?> TitleAsync(string? wantSite = null);
    Task<string?> UrlAsync(string? wantSite = null);

    /// <summary>当前上下文的 Cookie 快照（不暴露 Playwright 类型）。</summary>
    Task<JsonArray> CookiesAsync();

    Task ShotAsync(string path, string? selector = null, string? wantSite = null);
    Task<int> DownloadImagesAsync(string selector, string outDir, string? wantSite = null);
    Task WaitForAsync(string selector, int timeoutMs = 30000, string? wantSite = null);
}

#if !DX_MINIMAL
/// <summary>
/// 默认实现：薄薄一层，包裹 <see cref="ToolboxSession"/> 的页面访问窗口。
/// Playwright 的细节（上下文、注入、串行锁）都留在 ToolboxSession 内部。
/// </summary>
internal sealed class BrowserSession : IBrowserSession
{
    private readonly ToolboxSession _core;

    public BrowserSession(ToolboxSession core) => _core = core;

    public Task<T> RunAsync<T>(Func<IBrowserPage, Task<T>> fn, string? wantSite = null, bool inject = false)
        => _core.RunWithPageAsync(page => fn(new BrowserPage(page)), wantSite, inject);

    public Task<T?> EvalAsync<T>(string script, object? arg = null, string? wantSite = null,
        bool inject = false, int timeoutMs = 0)
        => RunAsync(page => page.EvalAsync<T>(script, arg, timeoutMs), wantSite, inject);

    public Task<JsonNode?> EvalJsonAsync(string script, object? arg = null, string? wantSite = null,
        bool inject = false, int timeoutMs = 0)
        => RunAsync(page => page.EvalJsonAsync(script, arg, timeoutMs), wantSite, inject);

    public Task<string?> GotoAsync(string url, string? wantSite = null, int timeoutMs = 60000)
        => RunAsync(page => page.GotoAsync(url, timeoutMs), wantSite);

    public Task<string?> TitleAsync(string? wantSite = null)
        => RunAsync(page => page.TitleAsync(), wantSite);

    public Task<string?> UrlAsync(string? wantSite = null)
        => RunAsync(page => page.UrlAsync(), wantSite);

    public Task<JsonArray> CookiesAsync() => RunAsync(page => page.CookiesAsync());

    public Task ShotAsync(string path, string? selector = null, string? wantSite = null)
        => RunAsync(async page =>
        {
            await page.ShotAsync(path, selector).ConfigureAwait(false);
            return true;
        }, wantSite);

    public Task<int> DownloadImagesAsync(string selector, string outDir, string? wantSite = null)
        => RunAsync(page => page.DownloadImagesAsync(selector, outDir), wantSite);

    public Task WaitForAsync(string selector, int timeoutMs = 30000, string? wantSite = null)
        => RunAsync(async page =>
        {
            await page.WaitForAsync(selector, timeoutMs).ConfigureAwait(false);
            return true;
        }, wantSite);

    /// <summary>共享上下文归能力管，这里只放弃包装引用；真正关闭请调 IBrowserCapability.CloseAsync。</summary>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>IBrowserPage 的默认实现，持有单个 IPage。</summary>
internal sealed class BrowserPage : IBrowserPage
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    private readonly IPage _page;

    public BrowserPage(IPage page) => _page = page;

    public Task<string?> UrlAsync() => Task.FromResult<string?>(_page.Url);

    public async Task<string?> TitleAsync() => await _page.TitleAsync().ConfigureAwait(false);

    public async Task<T?> EvalAsync<T>(string script, object? arg = null, int timeoutMs = 0)
    {
        var task = arg is null
            ? _page.EvaluateAsync<T>(script)
            : _page.EvaluateAsync<T>(script, arg);
        return timeoutMs > 0
            ? await task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs)).ConfigureAwait(false)
            : await task.ConfigureAwait(false);
    }

    public async Task<JsonNode?> EvalJsonAsync(string script, object? arg = null, int timeoutMs = 0)
    {
        var json = await EvalAsync<string>(script, arg, timeoutMs).ConfigureAwait(false);
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonNode.Parse(json); }
        catch { return null; }
    }

    public async Task<string?> GotoAsync(string url, int timeoutMs = 60000)
    {
        await _page.GotoAsync(url, new PageGotoOptions
        {
            WaitUntil = WaitUntilState.DOMContentLoaded,
            Timeout = timeoutMs,
        }).ConfigureAwait(false);
        return _page.Url;
    }

    public async Task ShotAsync(string path, string? selector = null)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        if (string.IsNullOrEmpty(selector))
            await _page.ScreenshotAsync(new PageScreenshotOptions { Path = path }).ConfigureAwait(false);
        else
            await _page.Locator(selector).ScreenshotAsync(new LocatorScreenshotOptions { Path = path })
                .ConfigureAwait(false);
    }

    public async Task<int> DownloadImagesAsync(string selector, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var json = await EvalAsync<string>(
            "(s) => JSON.stringify(Array.from(document.querySelectorAll(s))"
            + ".map(e => e.getAttribute('src') || e.getAttribute('data-src') || '')"
            + ".filter(u => !!u))", selector).ConfigureAwait(false);
        var arr = string.IsNullOrEmpty(json) ? null : JsonNode.Parse(json) as JsonArray;
        if (arr is null) return 0;

        var saved = 0;
        foreach (var node in arr)
        {
            var src = node?.GetValue<string>();
            if (string.IsNullOrEmpty(src)) continue;
            Uri uri;
            try { uri = new Uri(new Uri(_page.Url ?? "about:blank"), src); }
            catch { continue; }
            if (!uri.IsAbsoluteUri || uri.Scheme is not ("http" or "https")) continue;

            try
            {
                using var resp = await Http.GetAsync(uri).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) continue;
                var bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                var name = SafeName(uri, saved);
                File.WriteAllBytes(Path.Combine(outDir, name), bytes);
                saved++;
            }
            catch (Exception) { /* 单张失败不影响其他图片 */ }
        }
        return saved;
    }

    public async Task WaitForAsync(string selector, int timeoutMs = 30000)
    {
        await _page.WaitForSelectorAsync(selector, new PageWaitForSelectorOptions
        {
            State = WaitForSelectorState.Visible,
            Timeout = timeoutMs,
        }).ConfigureAwait(false);
    }

    public async Task<JsonArray> CookiesAsync()
    {
        var arr = new JsonArray();
        foreach (var c in await _page.Context.CookiesAsync().ConfigureAwait(false))
        {
            arr.Add(new JsonObject
            {
                ["name"] = c.Name,
                ["value"] = c.Value,
                ["domain"] = c.Domain,
                ["path"] = c.Path,
                ["expires"] = Convert.ToString(c.Expires) ?? "",
                ["http_only"] = c.HttpOnly,
                ["secure"] = c.Secure,
                ["same_site"] = Convert.ToString(c.SameSite) ?? "",
            });
        }
        return arr;
    }

    private static string SafeName(Uri uri, int index)
    {
        var name = Path.GetFileName(uri.AbsolutePath);
        if (string.IsNullOrEmpty(name)) name = $"image_{index + 1}";
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        if (!Path.HasExtension(name)) name += ".png";
        return $"{index + 1:000}_{name}";
    }
}

#endif
