using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace DxCore;

/// <summary>
/// 商战网络（www.qqkami.com）商品图批量下载引擎。
///
/// 流程：登录（自动 / 手动一次） → 逐个关键词搜索
///      → 下载该关键词下【全部 SKU】的商品主图
///      → 点第 1 个 SKU 的「立即购买」进入 /category/detail/&lt;编号&gt; 商品页
///      → 点「商品详情」标签 → 点开详情长图预览弹窗 → 只下载【1 份】详情页图片
///      → 全部存进「以关键词命名」的同一个文件夹。
///
/// 注意：点「立即购买」只是进入商品页，不会提交订单；从不点提交/支付按钮。
/// 与每日打卡完全独立：单独的浏览器 profile、单独的配置段、单独的入口。
/// </summary>
public static partial class ShopScraper
{
    public const string Site = "https://www.qqkami.com/";
    private const string SearchInput = "input[placeholder=\"搜索商品名称或关键词\"]";
    private const string SearchButton = "button.searchEntry_searchButton__DxD2u";
    private const string LoginButton = "button:has-text(\"登录/注册\")";
    private const string PhoneInput = "input[placeholder=\"请输入手机号码\"]";
    private const string PasswordInput = "input[placeholder=\"请输入登录密码\"]";

    private static volatile bool _stop;

    public static void RequestStop() => _stop = true;
    public static void ClearStop() => _stop = false;
    public static bool Stopping => _stop;

    public static string ProfileDir()
    {
        var d = Path.Combine(Store.AppDir(), "shop_profile");
        Directory.CreateDirectory(d);
        return d;
    }

    public static string DebugDir()
    {
        var d = Path.Combine(Store.AppDir(), "shop_debug");
        Directory.CreateDirectory(d);
        return d;
    }

    // ------------------------------------------------------------ helpers
    [GeneratedRegex(@"[\\/:*?""<>|\r\n\t]")]
    private static partial Regex UnsafeChars();

    [GeneratedRegex(@"_{2,}")]
    private static partial Regex MultiUnderscore();

    [GeneratedRegex(@"\.(png|jpe?g|webp|gif|bmp)(\?|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ImageExtInUrl();

    [GeneratedRegex(@"(img|image|pic|picture|cover|thumb|photo|logo|icon|url)", RegexOptions.IgnoreCase)]
    private static partial Regex ImgKey();

    [GeneratedRegex(@"(name|title|goods|product|subject|sku|spu)", RegexOptions.IgnoreCase)]
    private static partial Regex TitleKey();

    public static string Safe(string? name, int limit = 60)
    {
        var s = UnsafeChars().Replace(name ?? "", "_").Trim(' ', '.');
        s = MultiUnderscore().Replace(s, "_");
        return s.Length > limit ? s[..limit] : (s.Length > 0 ? s : "未命名");
    }

    public static string AbsUrl(string? u)
    {
        u = (u ?? "").Trim();
        if (u.Length == 0 || u.StartsWith("data:", StringComparison.Ordinal)) return "";
        if (u.StartsWith("//", StringComparison.Ordinal)) return "https:" + u;
        if (u.StartsWith("http", StringComparison.Ordinal)) return u;
        try { return new Uri(new Uri(Site), u).ToString(); }
        catch { return ""; }
    }

    public static bool LooksLikeImage(string? u)
    {
        if (string.IsNullOrEmpty(u)) return false;
        var low = u.ToLowerInvariant();
        if (low.Contains("qrcode") || low.Contains("wechat")) return false;
        if (ImageExtInUrl().IsMatch(u)) return true;
        return new[] { "imgcdn", "360buyimg", "mzstatic", "pddpic", "/Uploads/", "/image/" }
            .Any(u.Contains);
    }

    public static string Ext(string url, string contentType = "")
    {
        var ct = (contentType ?? "").ToLowerInvariant();
        foreach (var (k, v) in new[] { ("png", ".png"), ("jpeg", ".jpg"), ("jpg", ".jpg"),
                                      ("webp", ".webp"), ("gif", ".gif"), ("bmp", ".bmp") })
            if (ct.Contains(k)) return v;

        var m = ImageExtInUrl().Match(url);
        return m.Success ? "." + m.Groups[1].Value.ToLowerInvariant().Replace("jpeg", "jpg") : ".jpg";
    }

    public static string Unique(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 2; i < 1000; i++)
        {
            var p = Path.Combine(dir, $"{stem}_{i}{ext}");
            if (!File.Exists(p)) return p;
        }
        return path;
    }

    private static string DecryptPassword(System.Text.Json.Nodes.JsonObject sc)
    {
        var raw = AiApp.Str(sc["password"]);
        if (raw.Length == 0) return "";
        try { return Store.Decrypt(raw); }
        catch { return ""; }
    }

    // ------------------------------------------------------------ browser
    private static Task<IBrowserContext> LaunchAsync(bool headless)
        => Browser.LaunchPersistentAsync(ProfileDir(), headless, 1440, 900);

    /// <summary>登录态判断：首页右侧的「登录/注册」按钮消失即视为已登录。</summary>
    public static async Task<bool> LoggedInAsync(IPage page)
    {
        try
        {
            var btn = page.Locator(LoginButton);
            if (await btn.CountAsync().ConfigureAwait(false) > 0 &&
                await btn.First.IsVisibleAsync().ConfigureAwait(false))
                return false;
        }
        catch (Exception) { /* 元素不存在视为已登录 */ }

        try
        {
            // 登录弹窗可见也说明未登录
            var phone = page.Locator(PhoneInput);
            if (await phone.CountAsync().ConfigureAwait(false) > 0 &&
                await phone.First.IsVisibleAsync().ConfigureAwait(false))
                return false;
        }
        catch (Exception) { /* ignore */ }
        return true;
    }

    public static async Task<bool> AutoLoginAsync(IPage page, System.Text.Json.Nodes.JsonObject sc)
    {
        if (await LoggedInAsync(page).ConfigureAwait(false))
        {
            Store.Log("[商战] 复用已保存的登录态");
            return true;
        }

        var user = (AiApp.Str(sc["username"]) ?? "").Trim();
        var pw = DecryptPassword(sc);
        if (user.Length == 0 || pw.Length == 0)
        {
            Store.Log("[商战] 未登录，且未填写账号密码（可用「手动登录一次」）");
            return false;
        }

        Store.Log($"[商战] 自动登录：{user}");
        try
        {
            await page.Locator(LoginButton).First
                .ClickAsync(new LocatorClickOptions { Timeout = 8000 }).ConfigureAwait(false);
            await page.WaitForTimeoutAsync(600).ConfigureAwait(false);

            var tab = page.GetByText("密码登录", new PageGetByTextOptions { Exact = true });
            if (await tab.CountAsync().ConfigureAwait(false) > 0)
            {
                try
                {
                    await tab.First.ClickAsync(new LocatorClickOptions { Timeout = 4000 }).ConfigureAwait(false);
                    await page.WaitForTimeoutAsync(400).ConfigureAwait(false);
                }
                catch (Exception) { /* 有些版本没有这个页签 */ }
            }

            await page.Locator(PhoneInput).FillAsync(user,
                new LocatorFillOptions { Timeout = 8000 }).ConfigureAwait(false);
            await page.Locator(PasswordInput).FillAsync(pw,
                new LocatorFillOptions { Timeout = 8000 }).ConfigureAwait(false);

            // 有些版本会加协议勾选框，出现就勾上
            try
            {
                var cbs = page.Locator("input[type=\"checkbox\"]");
                var count = await cbs.CountAsync().ConfigureAwait(false);
                for (var i = 0; i < count; i++)
                {
                    var cb = cbs.Nth(i);
                    if (await cb.IsVisibleAsync().ConfigureAwait(false) &&
                        !await cb.IsCheckedAsync().ConfigureAwait(false))
                        await cb.ClickAsync().ConfigureAwait(false);
                }
            }
            catch (Exception) { /* 没有勾选框 */ }

            await page.Locator("button[type=\"submit\"]:has-text(\"登 录\")").First
                .ClickAsync(new LocatorClickOptions { Timeout = 8000 }).ConfigureAwait(false);
            await page.WaitForTimeoutAsync(3000).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Store.Log($"[商战] 登录操作异常：{e.GetType().Name}: {e.Message}");
            return false;
        }

        if (await LoggedInAsync(page).ConfigureAwait(false))
        {
            Store.Log("[商战] 登录成功");
            return true;
        }
        try
        {
            var text = await page.Locator("body").InnerTextAsync().ConfigureAwait(false);
            var tail = text.Length > 500 ? text[^500..] : text;
            Store.Log($"[商战] 登录未通过，页面提示：{tail.Replace("\n", " | ")}");
        }
        catch (Exception) { /* ignore */ }
        return false;
    }

    public static async Task OpenHomeAsync(IPage page)
    {
        await page.GotoAsync(Site, new PageGotoOptions
        {
            WaitUntil = WaitUntilState.DOMContentLoaded,
            Timeout = 60000,
        }).ConfigureAwait(false);
        await page.WaitForTimeoutAsync(2500).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ collect
    public sealed record ShopItem(string Title, List<string> Images);

    /// <summary>
    /// DOM 兜底：以「立即购买」按钮定位每一行商品，取商品图和标题。
    /// 接口响应是加密字符串（不是 JSON），因此页面 DOM 才是稳定的数据来源。
    /// </summary>
    public static async Task<List<ShopItem>> DomItemsAsync(IPage page)
    {
        try
        {
            var raw = await page.EvaluateAsync<string>("""
                () => {
                    const buys = [...document.querySelectorAll('button')]
                        .filter(b => (b.innerText || '').includes('立即购买'));
                    const bigImgs = root => [...root.querySelectorAll('img')]
                        .map(i => ({src: i.currentSrc || i.src || '', w: i.naturalWidth, h: i.naturalHeight}))
                        .filter(x => x.src && x.w >= 60 && x.h >= 60 && !x.src.includes('qrcode'))
                        .map(x => x.src);
                    const out = [];
                    for (const b of buys) {
                        let row = b, best = null;
                        for (let i = 0; i < 9 && row; i++, row = row.parentElement) {
                            const imgs = bigImgs(row);
                            const t = (row.innerText || '').trim();
                            if (imgs.length && t.length > 40) {
                                best = row;
                                if (t.includes('商品编号') || t.includes('面') || t.length > 140) break;
                            }
                        }
                        if (!best) best = b.parentElement || b;
                        const imgs = bigImgs(best);
                        const texts = [...best.querySelectorAll('*')]
                            .filter(e => e.children.length === 0)
                            .map(e => (e.innerText || '').trim())
                            .filter(t => t.length >= 10 && !t.includes('立即购买')
                                        && !/^[0-9., 元：:]+$/.test(t));
                        texts.sort((a, b) => b.length - a.length);
                        const title = texts[0] || '';
                        if (imgs.length || title) out.push({title, images: imgs});
                    }
                    return JSON.stringify(out);
                }
                """).ConfigureAwait(false);
            return ParseItems(raw);
        }
        catch (Exception e)
        {
            Store.Log($"[商战] DOM 解析失败：{e.GetType().Name}: {e.Message}");
            return new List<ShopItem>();
        }
    }

    private static List<ShopItem> ParseItems(string json)
    {
        var list = new List<ShopItem>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(json) is not System.Text.Json.Nodes.JsonArray arr)
                return list;
            foreach (var node in arr)
            {
                if (node is not System.Text.Json.Nodes.JsonObject o) continue;
                var imgs = new List<string>();
                if (o["images"] is System.Text.Json.Nodes.JsonArray ia)
                    foreach (var x in ia)
                    {
                        var s = AiApp.Str(x);
                        if (s.Length > 0) imgs.Add(s);
                    }
                list.Add(new ShopItem(AiApp.Str(o["title"]), imgs));
            }
        }
        catch (Exception) { /* 解析失败按空处理 */ }
        return list;
    }

    public static async Task<List<ShopItem>> SearchAsync(IPage page, string keyword,
        System.Text.Json.Nodes.JsonObject sc, bool retried = false)
    {
        Store.Log($"[商战] 搜索关键词：{keyword}");
        try
        {
            var box = page.Locator(SearchInput).First;
            if (await box.CountAsync().ConfigureAwait(false) == 0 ||
                !await box.IsVisibleAsync().ConfigureAwait(false))
            {
                // 点商品图后可能跳走，先回到带搜索框的页面
                await OpenHomeAsync(page).ConfigureAwait(false);
                box = page.Locator(SearchInput).First;
            }
            await box.FillAsync(keyword, new LocatorFillOptions { Timeout = 10000 }).ConfigureAwait(false);
            await page.Locator(SearchButton).First
                .ClickAsync(new LocatorClickOptions { Timeout = 10000 }).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Store.Log($"[商战] 搜索框操作失败：{e.GetType().Name}: {e.Message}");
            return new List<ShopItem>();
        }

        // 商品列表是异步渲染的，等「立即购买」出现（登录态失效时它会一直不出现）
        try
        {
            await page.WaitForSelectorAsync("button:has-text(\"立即购买\")",
                new PageWaitForSelectorOptions { Timeout = 8000 }).ConfigureAwait(false);
        }
        catch (Exception) { /* 超时走下面的登录态检查 */ }
        await page.WaitForTimeoutAsync(900).ConfigureAwait(false);

        if (!retried && !await LoggedInAsync(page).ConfigureAwait(false))
        {
            Store.Log("[商战] 登录态失效，重新登录后再搜一次");
            if (await AutoLoginAsync(page, sc).ConfigureAwait(false))
                return await SearchAsync(page, keyword, sc, true).ConfigureAwait(false);
        }

        var dom = await DomItemsAsync(page).ConfigureAwait(false);
        Store.Log($"[商战] DOM 命中 {dom.Count} 条");

        var merged = new List<ShopItem>();
        foreach (var d in dom)
        {
            var title = (d.Title ?? "").Trim();
            var imgs = d.Images.Where(LooksLikeImage)
                .Select(AbsUrl).Where(u => u.Length > 0).Distinct().ToList();
            if (title.Length == 0 && imgs.Count == 0) continue;
            merged.Add(new ShopItem(title, imgs));
        }

        // 去重（标题 + 首图）
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var outList = new List<ShopItem>();
        foreach (var m in merged)
        {
            var key = $"{m.Title}|{(m.Images.Count > 0 ? m.Images[0] : "")}";
            if (!seen.Add(key)) continue;
            outList.Add(m);
        }
        return outList;
    }

    public static async Task DumpAsync(IPage page, string tag)
    {
        try
        {
            var name = $"{DateTime.Now:yyyyMMdd_HHmmss}_{Safe(tag, 20)}.txt";
            var p = Path.Combine(DebugDir(), name);
            var body = await page.Locator("body").InnerTextAsync().ConfigureAwait(false);
            var html = await page.ContentAsync().ConfigureAwait(false);
            var imgs = await page.EvaluateAsync<string>("""
                () => JSON.stringify([...document.images].map(i => ({
                    src: i.currentSrc || i.src, w: i.naturalWidth, h: i.naturalHeight})))
                """).ConfigureAwait(false);

            var text = $"URL: {page.Url}\n\n--- BODY ---\n{body[..Math.Min(6000, body.Length)]}\n\n" +
                       $"--- IMAGES ---\n{imgs[..Math.Min(12000, imgs.Length)]}\n\n" +
                       $"--- HTML ---\n{html[..Math.Min(20000, html.Length)]}";
            await File.WriteAllTextAsync(p, text, System.Text.Encoding.UTF8).ConfigureAwait(false);
            Store.Log($"[商战] 诊断文件：{p}");
        }
        catch (Exception e)
        {
            Store.Log($"[商战] 诊断输出失败：{e.Message}");
        }
    }

    // ------------------------------------------------------------ detail page
    private static readonly string[] DetailLabels = { "商品编号", "价格", "市场单价", "商品限价", "订单耗时", "商品类型" };

    /// <summary>把商品详情页信息整理成文本（纯函数，方便离线自测）。</summary>
    public static string FormatDetail(string rawText, IReadOnlyList<ShopItem> items, string detailUrl = "")
    {
        var raw = (rawText ?? "").Trim();
        var flat = Regex.Replace(raw, @"\s+", " ");
        var lines = new List<string>
        {
            $"SKU 数量：{items.Count}（全部 SKU 的商品主图均已下载）",
            "商品详情页：只下载 1 份（详情页图片 + 本文件）",
            $"商品详情页地址：{(detailUrl.Length > 0 ? detailUrl : "—")}",
            $"进入商品页所用 SKU：{(items.Count > 0 ? items[0].Title : "—")}",
            "",
        };
        foreach (var label in DetailLabels)
        {
            // 商品页是「价格 ¥ 21.10」这种分行排版，跳过货币符号再取值
            var m = Regex.Match(flat, label + @"\s*[：:]?\s*(?:¥\s*)?([^\s]+)");
            lines.Add($"{label}：{(m.Success ? m.Groups[1].Value : "—")}");
        }
        lines.Add("");
        lines.Add("--- 全部 SKU 标题 ---");
        lines.AddRange(items.Select(it => it.Title.Length > 0 ? it.Title : "—"));
        lines.Add("");
        lines.Add("--- 商品页原文 ---");
        lines.Add(raw.Length > 0 ? raw : "（未读取到）");
        return string.Join("\n", lines) + "\n";
    }

    public sealed record DetailInfo(string Url, string Text, List<string> Images);

    /// <summary>
    /// 点第 1 个 SKU 的「立即购买」→ 商品页 → 「商品详情」→ 详情长图预览弹窗。
    /// 严格只做导航/读取：不点提交订单、支付、确认购买等任何下单按钮。
    /// </summary>
    public static async Task<DetailInfo> OpenDetailPageAsync(IPage page)
    {
        var url = "";
        var text = "";
        var images = new List<string>();

        var buy = page.Locator("button:has-text(\"立即购买\")").First;
        try
        {
            if (await buy.CountAsync().ConfigureAwait(false) == 0)
            {
                Store.Log("[商战] 商品详情页：未找到「立即购买」按钮");
                return new DetailInfo(url, text, images);
            }
            await buy.ClickAsync(new LocatorClickOptions { Timeout = 10000 }).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Store.Log($"[商战] 进入商品页失败：{e.GetType().Name}: {e.Message}");
            return new DetailInfo(url, text, images);
        }

        // Next.js 客户端路由，URL 会变成 /category/detail/<编号>
        for (var i = 0; i < 20; i++)
        {
            if (page.Url.Contains("/category/detail/", StringComparison.Ordinal)) break;
            await page.WaitForTimeoutAsync(500).ConfigureAwait(false);
        }
        await page.WaitForTimeoutAsync(1200).ConfigureAwait(false);
        url = page.Url;

        try
        {
            await page.WaitForSelectorAsync("#dangerously-container img",
                new PageWaitForSelectorOptions { Timeout = 10000 }).ConfigureAwait(false);
        }
        catch (Exception) { /* 没有详情图容器 */ }

        // 按用户流程点一下「商品详情」标签（默认已选中，点一次确保内容渲染）
        try
        {
            var tab = page.Locator(".ant-tabs-tab:has-text(\"商品详情\")");
            if (await tab.CountAsync().ConfigureAwait(false) > 0)
            {
                await tab.First.ClickAsync(new LocatorClickOptions { Timeout = 6000 }).ConfigureAwait(false);
                await page.WaitForTimeoutAsync(800).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            Store.Log($"[商战] 商品详情标签点击失败：{e.GetType().Name}: {e.Message}");
        }

        // 商品页顶部信息文本
        try
        {
            text = await page.EvaluateAsync<string>("""
                () => {
                    const b = [...document.querySelectorAll('button')]
                        .find(x => (x.innerText || '').includes('立即购买'));
                    if (!b) return '';
                    let r = b;
                    for (let i = 0; i < 8 && r.parentElement; i++) {
                        r = r.parentElement;
                        if ((r.innerText || '').includes('商品编号')) break;
                    }
                    return (r.innerText || '').trim().slice(0, 3000);
                }
                """).ConfigureAwait(false) ?? "";
        }
        catch (Exception) { /* ignore */ }

        // 详情区只取 1 张长图；再点开预览弹窗，从弹窗里取原图 URL
        var src = "";
        try
        {
            var srcs = await page.EvaluateAsync<string>("""
                () => {
                    const c = document.querySelector('#dangerously-container');
                    if (!c) return '[]';
                    return JSON.stringify([...c.querySelectorAll('img')]
                        .map(i => i.currentSrc || i.src || '')
                        .filter(s => s && !s.startsWith('data:')));
                }
                """).ConfigureAwait(false);
            if (System.Text.Json.Nodes.JsonNode.Parse(srcs ?? "[]") is System.Text.Json.Nodes.JsonArray arr
                && arr.Count > 0)
                src = AbsUrl(AiApp.Str(arr[0]));
        }
        catch (Exception e)
        {
            Store.Log($"[商战] 详情长图读取失败：{e.GetType().Name}: {e.Message}");
        }

        if (src.Length > 0)
        {
            try
            {
                var idx = await page.EvaluateAsync<int>("""
                    (s) => [...document.images].findIndex(i => (i.currentSrc || i.src) === s)
                    """, src).ConfigureAwait(false);
                if (idx >= 0)
                {
                    await page.Locator("img").Nth(idx)
                        .ClickAsync(new LocatorClickOptions { Timeout = 8000 }).ConfigureAwait(false);
                    await page.WaitForTimeoutAsync(1200).ConfigureAwait(false);
                    var previewJson = await page.EvaluateAsync<string>("""
                        () => JSON.stringify([...document.querySelectorAll('.ant-image-preview-img')]
                            .map(i => i.currentSrc || i.src || ''))
                        """).ConfigureAwait(false);
                    if (System.Text.Json.Nodes.JsonNode.Parse(previewJson ?? "[]") is System.Text.Json.Nodes.JsonArray pa
                        && pa.Count > 0)
                        src = AbsUrl(AiApp.Str(pa[0]));
                    Store.Log("[商战]   已打开商品详情图预览弹窗（1/1）");
                }
            }
            catch (Exception e)
            {
                Store.Log($"[商战] 详情页弹窗打开失败：{e.GetType().Name}: {e.Message}");
            }
            if (src.Length > 0) images.Add(src);
        }

        // 关掉遮罩，避免影响后续关键词
        try
        {
            var close = page.Locator(".ant-image-preview-close");
            if (await close.CountAsync().ConfigureAwait(false) > 0)
                await close.First.ClickAsync(new LocatorClickOptions { Timeout = 3000 }).ConfigureAwait(false);
            await page.Keyboard.PressAsync("Escape").ConfigureAwait(false);
            await page.WaitForTimeoutAsync(300).ConfigureAwait(false);
        }
        catch (Exception) { /* ignore */ }

        return new DetailInfo(url, text, images);
    }

    public static async Task<bool> SaveImageAsync(IBrowserContext ctx, string url, string dest)
    {
        try
        {
            // 走浏览器上下文的请求通道（与 Python 侧 ctx.request.get 一致），带上 Referer 防盗链
            var r = await ctx.APIRequest.GetAsync(url, new APIRequestContextOptions
            {
                Headers = new Dictionary<string, string>
                {
                    ["Referer"] = Site,
                    ["User-Agent"] = "Mozilla/5.0",
                },
                Timeout = 30000,
            }).ConfigureAwait(false);
            if (!r.Ok) return false;
            var data = await r.BodyAsync().ConfigureAwait(false);
            if (data.Length < 512) return false;
            await File.WriteAllBytesAsync(dest, data).ConfigureAwait(false);
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// 关键词对应的文件夹：以关键词命名。
    /// 若用户选的输出根目录本身已叫这个关键词名，直接使用根目录，避免 aippt/aippt 嵌套。
    /// </summary>
    public static string KeywordDir(string root, string keyword)
    {
        var name = Safe(keyword, 50);
        var norm = NormalisePath(root);
        return Path.GetFileName(norm) == name ? norm : Path.Combine(norm, name);
    }

    /// <summary>
    /// 归一化路径：统一分隔符、去掉末尾分隔符。
    /// Python 侧用 pathlib.Path（会整体归一化），这里对齐它的行为，
    /// 保证双内核返回给前端的目录字符串完全一致。
    /// </summary>
    public static string NormalisePath(string p)
    {
        if (p.Length == 0) return p;
        var s = p.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        var trimmed = s.TrimEnd(Path.DirectorySeparatorChar);
        if (trimmed.Length == 0) return s;                       // 只有分隔符，保持原样
        if (trimmed[^1] == ':') return trimmed + Path.DirectorySeparatorChar;  // 盘根 D:\ 不去掉
        return trimmed;
    }

    // ------------------------------------------------------------ 主流程
    public static Task<ShopResult> RunAsync(System.Text.Json.Nodes.JsonObject sc) => RunAsync(sc, null);

    public static async Task<ShopResult> RunAsync(System.Text.Json.Nodes.JsonObject sc, Func<bool>? cancelled)
    {
        bool Stop() => _stop || cancelled?.Invoke() == true;
        if (Stop()) return new ShopResult();
        var kws = new List<string>();
        if (sc["keywords"] is System.Text.Json.Nodes.JsonArray ka)
            foreach (var k in ka)
            {
                var s = (AiApp.Str(k) ?? "").Trim();
                if (s.Length > 0) kws.Add(s);
            }

        var result = new ShopResult();
        var outDir = AiApp.Str(sc["output_dir"]);
        if (kws.Count == 0) { result.Errors.Add("没有填写关键词"); return result; }
        if (outDir.Length == 0) { result.Errors.Add("没有选择输出文件夹"); return result; }

        var root = outDir;
        Directory.CreateDirectory(root);

        var batchSize = Math.Max(1, sc["batch_size"] is System.Text.Json.Nodes.JsonValue bv && bv.TryGetValue<int>(out var b) ? b : 3);
        var gap = Math.Max(0, sc["batch_gap"] is System.Text.Json.Nodes.JsonValue gv && gv.TryGetValue<int>(out var g) ? g : 3);
        var headless = sc["headless"]?.GetValue<bool>() ?? true;
        var clickImage = sc["click_image"]?.GetValue<bool>() ?? true;

        var ctx = await LaunchAsync(headless).ConfigureAwait(false);
        try
        {
            var page = ctx.Pages.Count > 0 ? ctx.Pages[0] : await ctx.NewPageAsync().ConfigureAwait(false);
            await OpenHomeAsync(page).ConfigureAwait(false);

            if (!await AutoLoginAsync(page, sc).ConfigureAwait(false))
            {
                result.Errors.Add("未登录：请填写账号密码，或点「手动登录一次」");
                return result;
            }

            for (var bi = 0; bi < kws.Count; bi += batchSize)
            {
                if (Stop()) { Store.Log("[商战] 已收到停止请求"); break; }
                var batch = kws.Skip(bi).Take(batchSize).ToList();
                Store.Log($"[商战] === 第 {bi / batchSize + 1} 批 / 共 {batch.Count} 个关键词：{string.Join("、", batch)} ===");

                foreach (var kw in batch)
                {
                    if (Stop()) break;
                    result.Keywords++;
                    List<ShopItem> items;
                    try { items = await SearchAsync(page, kw, sc).ConfigureAwait(false); }
                    catch (Exception e)
                    {
                        result.Errors.Add($"{kw}: {e.GetType().Name}: {e.Message}");
                        continue;
                    }
                    if (items.Count == 0)
                    {
                        Store.Log($"[商战] 「{kw}」没有找到商品，已保存诊断信息");
                        await DumpAsync(page, $"empty_{kw}").ConfigureAwait(false);
                        result.Errors.Add($"{kw}: 未找到商品");
                        continue;
                    }

                    // 保留全部 SKU；仅当显式配置了 max_products>0 才截断（默认 0 = 全部）
                    if (sc["max_products"] is System.Text.Json.Nodes.JsonValue mv && mv.TryGetValue<int>(out var limit) && limit > 0)
                        items = items.Take(limit).ToList();

                    var kwDir = KeywordDir(root, kw);
                    Directory.CreateDirectory(kwDir);
                    if (!result.Dirs.Contains(kwDir)) result.Dirs.Add(kwDir);

                    try
                    {
                        await File.WriteAllTextAsync(Path.Combine(kwDir, "商品标题.txt"),
                            string.Join("\n", items.Select(it => it.Title).Where(t => t.Length > 0)),
                            System.Text.Encoding.UTF8).ConfigureAwait(false);
                    }
                    catch (Exception) { /* 清单写不了不影响图片 */ }

                    // ① 下载全部 SKU 的商品主图，全部平铺到同一个关键词文件夹
                    var idx = 0;
                    foreach (var it in items)
                    {
                        if (Stop()) break;
                        result.Products++;
                        var imgs = it.Images.Where(LooksLikeImage).ToList();
                        foreach (var u in imgs)
                        {
                            if (Stop()) break;
                            idx++;
                            var title = it.Title.Length > 0 ? it.Title : kw;
                            var name = $"{idx:D3}_{Safe(title, 40)}";
                            var path = Unique(Path.Combine(kwDir, name + Ext(u)));
                            if (await SaveImageAsync(ctx, u, path).ConfigureAwait(false)) result.Images++;
                            else result.Errors.Add($"{kw}: 图片下载失败 {u[..Math.Min(90, u.Length)]}");
                        }
                        var shown = it.Title.Length > 0 ? it.Title : kw;
                        Store.Log($"[商战]   {shown[..Math.Min(44, shown.Length)]} → {imgs.Count} 张主图 → {kwDir}");
                    }
                    Store.Log($"[商战] 「{kw}」共 {idx} 张 SKU 主图已下载（{items.Count} 个 SKU）");

                    // ② 商品详情页：只点第 1 个 SKU 的「立即购买」，只下载 1 份
                    if (clickImage && !Stop())
                    {
                        var detail = await OpenDetailPageAsync(page).ConfigureAwait(false);
                        try
                        {
                            await File.WriteAllTextAsync(Path.Combine(kwDir, "商品详情.txt"),
                                FormatDetail(detail.Text, items, detail.Url),
                                System.Text.Encoding.UTF8).ConfigureAwait(false);
                        }
                        catch (Exception) { /* ignore */ }

                        if (detail.Images.Count > 0)
                        {
                            var u = detail.Images[0];
                            var path = Unique(Path.Combine(kwDir, "详情页" + Ext(u)));
                            if (await SaveImageAsync(ctx, u, path).ConfigureAwait(false))
                            {
                                result.Images++;
                                Store.Log("[商战]   商品详情页图片已保存（仅 1 份）");
                            }
                            else
                            {
                                result.Errors.Add($"{kw}: 详情页图片下载失败 {u[..Math.Min(90, u.Length)]}");
                            }
                        }
                        else
                        {
                            Store.Log("[商战]   未取到商品详情页图片（已跳过，不影响 SKU 主图）");
                        }

                        // 回到首页，避免详情页/预览遮罩影响下一个关键词
                        try { await OpenHomeAsync(page).ConfigureAwait(false); }
                        catch (Exception) { /* ignore */ }
                    }
                }

                if (gap > 0 && bi + batchSize < kws.Count && !Stop())
                {
                    Store.Log($"[商战] 批次间隔 {gap} 秒…");
                    var until = Environment.TickCount64 + (long)gap * 1000;
                    while (!Stop() && Environment.TickCount64 < until)
                        await Task.Delay((int)Math.Clamp(until - Environment.TickCount64, 1, 250)).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            try { await ctx.CloseAsync().ConfigureAwait(false); }
            catch (Exception) { /* ignore */ }
        }
        return result;
    }

    public sealed class ShopResult
    {
        public int Keywords { get; set; }
        public int Products { get; set; }
        public int Images { get; set; }
        public List<string> Errors { get; } = new();
        public List<string> Dirs { get; } = new();
    }

    // ------------------------------------------------------------ 登录 / 诊断
    public static Task<bool> ManualLoginAsync() => ManualLoginAsync(null);

    public static async Task<bool> ManualLoginAsync(Func<bool>? cancelled)
    {
        bool Stop() => _stop || cancelled?.Invoke() == true;
        if (Stop()) return false;
        var ctx = await LaunchAsync(false).ConfigureAwait(false);
        try
        {
            var page = ctx.Pages.Count > 0 ? ctx.Pages[0] : await ctx.NewPageAsync().ConfigureAwait(false);
            await OpenHomeAsync(page).ConfigureAwait(false);
            Store.Log("[商战] 已打开浏览器，请在窗口里登录（扫码或密码）；登录成功后会自动检测并关闭");

            var ok = false;
            for (var i = 0; i < 150; i++)      // 最多等 5 分钟
            {
                if (Stop()) break;
                try
                {
                    if (await LoggedInAsync(page).ConfigureAwait(false)) { ok = true; break; }
                }
                catch (Exception) { break; }
                await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            Store.Log("[商战] 手动登录：" + (ok ? "成功，登录态已保存" : "未检测到登录（超时或窗口关闭）"));
            return ok;
        }
        finally
        {
            try { await ctx.CloseAsync().ConfigureAwait(false); }
            catch (Exception) { /* ignore */ }
        }
    }

    public sealed record ProbeResult(bool Login, string Keyword, int Products, string Message);

    public static async Task<ProbeResult> ProbeAsync(System.Text.Json.Nodes.JsonObject sc, string keyword)
    {
        var login = false;
        var products = 0;
        var message = "";

        var ctx = await LaunchAsync(false).ConfigureAwait(false);
        try
        {
            var page = ctx.Pages.Count > 0 ? ctx.Pages[0] : await ctx.NewPageAsync().ConfigureAwait(false);
            await OpenHomeAsync(page).ConfigureAwait(false);
            login = await AutoLoginAsync(page, sc).ConfigureAwait(false);
            message = login ? "已登录" : "未登录（需要账号密码或手动登录）";
            if (login && keyword.Length > 0)
            {
                var items = await SearchAsync(page, keyword, sc).ConfigureAwait(false);
                products = items.Count;
                message += $"；搜索「{keyword}」命中 {products} 个商品";
                await DumpAsync(page, $"probe_{keyword}").ConfigureAwait(false);
            }
        }
        finally
        {
            try { await ctx.CloseAsync().ConfigureAwait(false); }
            catch (Exception) { /* ignore */ }
        }
        return new ProbeResult(login, keyword, products, message);
    }
}
