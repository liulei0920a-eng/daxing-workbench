using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DxCore.Contracts;
using DxCore.Modules;
using Microsoft.Playwright;

namespace DxCore.Xiumi;

public interface IXiumiWorkflow
{
    Task<XiumiResult> RunAsync(XiumiRequest request, Job job);
    void Shutdown();
}

/// <summary>持久浏览器中操作已知页面；自动登录只填已保存凭据，验证码、授权和公众号发送仍由人工确认。</summary>
internal sealed class XiumiWorkflow : IXiumiWorkflow
{
    private const string Papers = "https://xiumi.us/#/studio/papers";
    private const string XiumiHome = "https://xiumi.us/";
    private const string XiumiAuth = "https://xiumi.us/auth";
    private const string PapersSearch = "input[placeholder='输入标题或描述']:visible";
    private const string News = "https://i.vip.webportal.top/?siteId=0&_item=manageFrameNewsManage&_lcid=2052";
    private const string NewsWithoutLang = "https://i.vip.webportal.top/?siteId=0&_item=manageFrameNewsManage";
    private const string Cards = "div.my-show-mask.show-preview.paper:visible";
    private const string EditorToolbar = "header nav button.op-btn:visible";
    private const string WxPanel = "div.wx-user-panel:visible";
    private const string AccountsDialog = "#newsWechatOfficialAccounts_container:visible";
    private const string ImportDialog = "#newsImportFromWechatOfficialAccount_container >> visible=true";
    private const string ArticleRows = "li.jz-table-dd-item[data-id]:visible";
    private const int WaitMs = 12000;
    private readonly IConfigStore? _config;
    private readonly ToolboxSession _manualBrowser = new(() => Path.Combine(Store.AppDir(), "xiumi_profile"), "图文同步");
    private readonly Dictionary<string, ToolboxSession> _xiumiSessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<IBrowserContext, ContextState> _states = new();
    private ToolboxSession? _portalSession;
    private string _portalKey = "";
    private string _activeXiumiUser = "";

    public XiumiWorkflow() { }

    internal XiumiWorkflow(IConfigStore config) => _config = config;

    /// <summary>测试用：在会话首次创建上下文后注册拦截路由。</summary>
    internal Func<IBrowserContext, Task>? ConfigureContext { get; set; }
    private readonly HashSet<IBrowserContext> _configuredContexts = new();

    private sealed class ContextState
    {
        public readonly HashSet<string> SyncAttempts = new(StringComparer.Ordinal);
        public string? SyncArticle;
        public Dictionary<IPage, string>? SyncBefore;
        public string? ImportTitle;
        public string? ImportSite;
        public string? ImportAccount;
        public PreparedImport? PreparedImport;
    }

    private sealed record PreparedImport(IFrame Frame, string Url, string Account, string Title, string Category, string RowId);
    private sealed record LoginAccount(string Label, string Username, string Password, bool Enabled);
    internal sealed record PortalLogin(string Label, string Portal, string Username, string RawPassword,
        bool Enabled, string Lang, string TargetAccount, string Category);
    private sealed record LoginOutcome(bool Ok, bool NoCredentials, string Message);

    public async Task<XiumiResult> RunAsync(XiumiRequest request, Job job)
    {
        if (request.Action == "close")
        {
            await CloseXiumiSessionsAsync();
            return new("已关闭秀米浏览器，各账号登录状态已分别保存在本机。");
        }
        if (request.Action == "closePortal")
        {
            await ClosePortalAsync();
            return new("已关闭网站后台浏览器。");
        }
        if (request.Action == "closeAll")
        {
            await CloseXiumiSessionsAsync();
            await ClosePortalAsync();
            return new("已关闭图文同步浏览器，登录状态已保存在本机。");
        }
        try
        {
            if (IsXiumiAction(request.Action))
            {
                var session = await ResolveXiumiSessionAsync(request.LoginAccount);
                return await session.RunWithContextAsync(context => RunConfiguredAsync(context, request, job));
            }
            var portalAccount = ResolvePortalLogin(request);
            var portal = await ResolvePortalSessionAsync(request, portalAccount);
            return await portal.RunWithContextAsync(context => RunConfiguredAsync(context, request, job, portalAccount));
        }
        catch (TimeoutException)
        {
            throw new RpcException("page_timeout", "网页元素未在预期时间内出现。请检查浏览器中的登录、网络和页面状态，再从当前步骤继续。");
        }
        catch (PlaywrightException)
        {
            throw new RpcException("browser_error", "浏览器操作未完成。请检查浏览器窗口是否已关闭、Edge/Chromium 是否可用，以及网页是否出现授权或提示。");
        }
    }

    private static bool IsXiumiAction(string action)
        => action is "openXiumi" or "search" or "openArticle" or "locateBlock" or "prepareSync" or "verifySync";

    private JsonObject? Section() => _config?.Load()["xiumi"] as JsonObject;

    private static string Str(JsonNode? node)
        => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    private bool IsHeadless()
    {
        var headless = Section()?["headless"];
        return headless is JsonValue value && value.TryGetValue<bool>(out var b) && b;
    }

    private static string SafeProfile(string prefix, string key)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToLowerInvariant())))[..12].ToLowerInvariant();
        return prefix + "-" + hash;
    }

    private static string ProfilePath(string name)
    {
        var dir = Path.Combine(Store.AppDir(), "profiles", name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private async Task<ToolboxSession> ResolveXiumiSessionAsync(string? requestedAccount)
    {
        var account = FindLoginAccount(requestedAccount);
        if (account is null)
        {
            if (_activeXiumiUser.Length > 0)
            {
                await CloseXiumiSessionsAsync();
                ClearPreparedImports();
            }
            return _manualBrowser;
        }
        if (_activeXiumiUser.Length > 0 && !_activeXiumiUser.Equals(account.Username, StringComparison.OrdinalIgnoreCase))
        {
            await CloseXiumiSessionsAsync();
            ClearPreparedImports();
        }
        _activeXiumiUser = account.Username;
        if (_xiumiSessions.TryGetValue(account.Username, out var existing)) return existing;
        var session = new ToolboxSession(
            () => ProfilePath(SafeProfile("xiumi", account.Username)),
            "图文同步·" + account.Label,
            IsHeadless);
        _xiumiSessions[account.Username] = session;
        return session;
    }

    private void ClearPreparedImports()
    {
        foreach (var state in _states.Values)
        {
            state.PreparedImport = null;
            state.ImportTitle = null;
            state.ImportSite = null;
            state.ImportAccount = null;
        }
    }

    private LoginAccount? FindLoginAccount(string? requested)
    {
        var section = Section();
        if (section?["accounts"] is not JsonArray accounts)
        {
            if (!string.IsNullOrWhiteSpace(requested))
                throw RpcException.Invalid($"未找到秀米账号「{requested.Trim()}」，请先在页面保存账号。");
            return null;
        }
        var available = new List<LoginAccount>();
        foreach (var node in accounts)
        {
            if (node is not JsonObject ao) continue;
            var username = Str(ao["username"]).Trim();
            if (username.Length == 0) continue;
            var enabled = ao["enabled"] is null || ao["enabled"]!.GetValue<bool>();
            var raw = Str(ao["password"]);
            string password;
            try { password = raw.Length > 0 ? Store.Decrypt(raw) : ""; }
            catch (CryptographicException) { throw RpcException.Invalid("秀米账号密码无法解密，请在页面重新填写密码并保存。"); }
            var label = Str(ao["label"]).Trim();
            available.Add(new LoginAccount(label.Length > 0 ? label : username, username, password, enabled));
        }
        if (!string.IsNullOrWhiteSpace(requested))
        {
            var name = requested.Trim();
            var matched = available.Where(a => a.Username.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                a.Label.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matched.Length == 0) throw RpcException.Invalid($"未找到秀米账号「{name}」，请先在页面保存账号。");
            if (matched.Length > 1) throw RpcException.Invalid($"存在多个同名秀米账号「{name}」，请用登录账号区分。");
            return matched[0];
        }
        return available.FirstOrDefault(a => a.Enabled && a.Password.Length > 0);
    }

    private string ConfiguredPortal()
    {
        var section = Section();
        var address = Str(section?["portal"]).Trim();
        if (address.Length == 0 && section?["portalAccounts"] is JsonArray accounts)
        {
            foreach (var node in accounts)
            {
                if (node is not JsonObject ao) continue;
                var candidate = Str(ao["portal"]).Trim();
                if (candidate.Length == 0) continue;
                if (ao["enabled"] is null || ao["enabled"]!.GetValue<bool>()) { address = candidate; break; }
                if (address.Length == 0) address = candidate;
            }
        }
        return address.Length == 0 ? "" : PortalUrl(address);
    }

    private IReadOnlyList<PortalLogin> PortalAccounts()
    {
        var section = Section();
        var list = new List<PortalLogin>();
        if (section?["portalAccounts"] is JsonArray accounts)
        {
            foreach (var node in accounts)
            {
                if (node is not JsonObject ao) continue;
                var username = Str(ao["username"]).Trim();
                if (username.Length == 0) continue;
                var label = Str(ao["label"]).Trim();
                var lang = Str(ao["lang"]) == "en" ? "en" : "zh";
                list.Add(new PortalLogin(
                    label.Length > 0 ? label : username,
                    Str(ao["portal"]).Trim(),
                    username,
                    Str(ao["password"]),
                    ao["enabled"] is null || ao["enabled"]!.GetValue<bool>(),
                    lang,
                    Str(ao["account"]).Trim(),
                    Str(ao["category"]).Trim()));
            }
            return list;
        }
        if (section is null) return list;
        var portal = Str(section["portal"]).Trim();
        var legacyUser = Str(section["portalUsername"]).Trim();
        var legacyPass = Str(section["portalPassword"]);
        var legacyAccount = Str(section["account"]).Trim();
        var legacyCategory = Str(section["category"]).Trim();
        var legacyLang = Str(section["portalLang"]) == "en" ? "en" : "zh";
        if (portal.Length > 0 || legacyUser.Length > 0 || legacyPass.Length > 0 ||
            legacyAccount.Length > 0 || legacyCategory.Length > 0 || legacyLang == "en")
        {
            list.Add(new PortalLogin(
                legacyUser.Length > 0 ? legacyUser : "默认网站",
                portal, legacyUser, legacyPass, true, legacyLang, legacyAccount, legacyCategory));
        }
        return list;
    }

    private PortalLogin? ResolvePortalLogin(XiumiRequest request)
    {
        var accounts = PortalAccounts();
        if (!string.IsNullOrWhiteSpace(request.PortalLoginAccount))
        {
            var requested = request.PortalLoginAccount.Trim();
            var requestedPortal = !string.IsNullOrWhiteSpace(request.Portal) ? PortalUrl(request.Portal) : "";
            var byBase = accounts.Where(a => a.Username.Equals(requested, StringComparison.OrdinalIgnoreCase) &&
                (requestedPortal.Length == 0 || PortalEquals(a.Portal, requestedPortal))).ToArray();
            if (byBase.Length == 0)
                throw RpcException.Invalid($"未找到网站后台账号「{requested}」，请先在页面保存账号。");
            var requestedLabel = request.PortalLoginLabel?.Trim() ?? "";
            var matched = byBase;
            if (requestedLabel.Length > 0)
            {
                var byLabel = byBase.Where(a => a.Label.Equals(requestedLabel, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (byLabel.Length > 0) matched = byLabel;
                else if (byBase.Length > 1) matched = byBase;
            }
            if (matched.Length > 1)
                throw RpcException.Invalid($"存在多个同名网站后台账号「{requested}」，请用备注或会员中心地址区分。");
            return matched[0];
        }
        if (!string.IsNullOrWhiteSpace(request.Portal))
        {
            var requestedPortal = PortalUrl(request.Portal);
            var same = accounts.Where(a => PortalEquals(a.Portal, requestedPortal)).ToArray();
            if (same.Length == 0) return null;
            return same.FirstOrDefault(a => a.Enabled) ?? same[0];
        }
        return accounts.FirstOrDefault(a => a.Enabled && a.RawPassword.Length > 0) ??
               accounts.FirstOrDefault(a => a.Enabled) ?? accounts.FirstOrDefault();
    }

    private static bool PortalEquals(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
        try { return PortalUrl(left).Equals(PortalUrl(right), StringComparison.OrdinalIgnoreCase); }
        catch (RpcException) { return false; }
    }

    private string EffectivePortal(XiumiRequest request, PortalLogin? account)
    {
        if (!string.IsNullOrWhiteSpace(request.Portal)) return PortalUrl(request.Portal);
        if (account is not null && !string.IsNullOrWhiteSpace(account.Portal)) return PortalUrl(account.Portal);
        return ConfiguredPortal();
    }

    private string EffectiveLang(PortalLogin? account)
        => account is not null ? account.Lang : (Str(Section()?["portalLang"]) == "en" ? "en" : "zh");

    private string EffectiveTargetAccount(XiumiRequest request, PortalLogin? account)
    {
        var requested = request.Account?.Trim() ?? "";
        if (requested.Length > 0) return requested;
        if (account is not null && account.TargetAccount.Length > 0) return account.TargetAccount;
        return Str(Section()?["account"]).Trim();
    }

    private string EffectiveCategory(XiumiRequest request, PortalLogin? account)
    {
        var requested = request.Category?.Trim() ?? "";
        if (requested.Length > 0) return requested;
        if (account is not null && account.Category.Length > 0) return account.Category;
        return Str(Section()?["category"]).Trim();
    }

    private async Task<ToolboxSession> ResolvePortalSessionAsync(XiumiRequest request, PortalLogin? account)
    {
        var address = EffectivePortal(request, account);
        var key = account is not null && account.Username.Length > 0
            ? (address.Length > 0 ? PortalUrl(address).ToLowerInvariant() : "") + "|" + account.Username.ToLowerInvariant()
            : (address.Length > 0 ? new Uri(PortalUrl(address)).Host.ToLowerInvariant() : "default");
        if (_portalSession is not null && _portalKey == key) return _portalSession;
        if (_portalSession is not null) await ClosePortalAsync();
        _portalKey = key;
        _portalSession = new ToolboxSession(
            () => ProfilePath(SafeProfile("webportal", key)),
            account is null ? "网站后台" : "网站后台·" + account.Label,
            IsHeadless);
        return _portalSession;
    }

    private async Task CloseXiumiSessionsAsync()
    {
        foreach (var session in _xiumiSessions.Values)
        {
            try { await session.CloseAsync(); } catch (PlaywrightException) { }
        }
        _xiumiSessions.Clear();
        _activeXiumiUser = "";
        try { await _manualBrowser.CloseAsync(); } catch (PlaywrightException) { }
        await RemoveStatesAsync(_states.Keys.Where(c => c.Pages.All(p => IsClosedSafe(p))).ToArray());
    }

    private static bool IsClosedSafe(IPage page)
    {
        try { return page.IsClosed; } catch (PlaywrightException) { return true; }
    }

    private async Task ClosePortalAsync()
    {
        if (_portalSession is not null)
        {
            try { await _portalSession.CloseAsync(); } catch (PlaywrightException) { }
            _portalSession = null;
            _portalKey = "";
        }
        ClearPreparedImports();
    }

    private Task RemoveStatesAsync(IBrowserContext[] contexts)
    {
        foreach (var context in contexts) _states.Remove(context);
        return Task.CompletedTask;
    }

    private ContextState StateFor(IBrowserContext context)
    {
        if (!_states.TryGetValue(context, out var state))
        {
            state = new ContextState();
            _states[context] = state;
        }
        return state;
    }

    private async Task<XiumiResult> RunConfiguredAsync(IBrowserContext context, XiumiRequest request, Job job,
        PortalLogin? portalAccount = null)
    {
        if (ConfigureContext is not null && _configuredContexts.Add(context))
            await ConfigureContext(context);
        return await RunInContextAsync(context, request, job, portalAccount);
    }

    internal async Task<XiumiResult> RunInContextAsync(IBrowserContext context, XiumiRequest request, Job job,
        PortalLogin? portalAccount = null)
    {
        job.Check();
        var state = StateFor(context);
        if (portalAccount is null && !IsXiumiAction(request.Action))
            portalAccount = ResolvePortalLogin(request);
        job.Status("正在操作图文浏览器…");
        return request.Action switch
        {
            "openXiumi" => await OpenXiumi(context, request),
            "search" => await Search(context, request, job),
            "openArticle" => await OpenArticle(context, Required(request.ArticleUrl, "先选择图文")),
            "locateBlock" => await LocateBlock(context, request, job),
            "prepareSync" => await PrepareSync(context, state, request, job),
            "verifySync" => await VerifySync(context, state, request),
            "openPortal" => await OpenPortal(context, state, request, job, false, portalAccount),
            "loginPortal" => await OpenPortal(context, state, request, job, true, portalAccount),
            "openNews" => await OpenNews(context, state, request, job, portalAccount),
            "prepareImport" => await PrepareImport(context, state, request, job, portalAccount),
            "confirmImport" => await ConfirmImport(context, state, request, job, portalAccount),
            "verifyImport" => await VerifyImport(context, request, job, portalAccount),
            "prepareCategory" => await PrepareCategory(context, request, job, portalAccount),
            _ => throw RpcException.Invalid("未知图文操作"),
        };
    }

    public void Shutdown()
    {
        try { _portalSession?.Shutdown(); } catch (Exception) { }
        foreach (var session in _xiumiSessions.Values)
        {
            try { session.Shutdown(); } catch (Exception) { }
        }
        try { _manualBrowser.Shutdown(); } catch (Exception) { }
        _portalSession = null;
        _xiumiSessions.Clear();
        _activeXiumiUser = "";
        _configuredContexts.Clear();
        _states.Clear();
    }

    internal static bool IsHttpsHost(string? address, string host, bool subdomains = false)
        => Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.IsDefaultPort &&
           string.IsNullOrEmpty(uri.UserInfo) && (uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase) ||
               (subdomains && uri.Host.EndsWith("." + host, StringComparison.OrdinalIgnoreCase)));

    internal static string PortalUrl(string? address)
    {
        var value = Required(address, "填写网站会员中心地址（账号.webportal.top）");
        if (!value.Contains("://", StringComparison.Ordinal)) value = "https://" + value;
        if (!IsHttpsHost(value, "webportal.top", true) || new Uri(value).Host == "webportal.top")
            throw RpcException.Invalid("请输入 HTTPS 的 webportal.top 会员中心地址");
        return new Uri(value).GetLeftPart(UriPartial.Authority) + "/portal.jsp";
    }

    internal static string? ArticleKey(string? address)
    {
        if (!IsHttpsHost(address, "xiumi.us") || new Uri(address!).AbsolutePath.TrimEnd('/') != "/studio/v5") return null;
        // 真实站点进入图文后会从 #/paper/for/<id> 重定向到 #/paper/for/<id>/cube/0。
        var match = Regex.Match(new Uri(address!).Fragment, @"^#/paper/for/([^/?#]+)(?:/cube/[^/?#]+)?/?(?:\?[^#]*)?$");
        return match.Success ? match.Groups[1].Value : null;
    }

    internal static bool IsEditor(string? address) => ArticleKey(address) is not null;

    private static bool SameArticle(string? left, string? right)
        => ArticleKey(left) is { } key && key == ArticleKey(right);

    private static string Required(string? value, string message)
        => string.IsNullOrWhiteSpace(value) ? throw RpcException.Invalid(message) : value.Trim();

    private static IPage? Find(IBrowserContext context, Func<string, bool> predicate)
        => context.Pages.LastOrDefault(page => !page.IsClosed && predicate(page.Url));

    private static async Task<IPage> Navigate(IBrowserContext context, string url, IPage? page = null)
    {
        page ??= Find(context, u => u == "about:blank") ?? await context.NewPageAsync();
        await page.GotoAsync(url, new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 30000 });
        await page.BringToFrontAsync();
        return page;
    }

    private static async Task<bool> IsVisibleAsync(ILocator locator, int timeoutMs)
    {
        try
        {
            await locator.First.WaitForAsync(new() { Timeout = timeoutMs, State = WaitForSelectorState.Visible });
            return true;
        }
        catch (TimeoutException) { return false; }
    }

    private async Task<XiumiResult> OpenXiumi(IBrowserContext context, XiumiRequest request)
    {
        var page = Find(context, u => IsHttpsHost(u, "xiumi.us") && !IsEditor(u));
        await Navigate(context, Papers, page);
        var label = FindLoginAccount(request.LoginAccount)?.Label;
        return new(label is null
            ? "已打开秀米。若提示登录，请在浏览器完成登录、协议勾选及验证码，再点击读取图文。"
            : $"已打开秀米（账号「{label}」）。点击「登录并读取图文」可自动填写已保存账号并读取列表；如需验证码请在浏览器手动完成。");
    }

    private async Task<XiumiResult> Search(IBrowserContext context, XiumiRequest request, Job job)
    {
        var query = request.Query?.Trim() ?? "";
        var account = FindLoginAccount(request.LoginAccount);
        var page = Find(context, u => IsHttpsHost(u, "xiumi.us") && !IsEditor(u));
        if (page is null || !IsHttpsHost(page.Url, "xiumi.us"))
            page = await Navigate(context, XiumiHome, page);
        await page.BringToFrontAsync();
        var note = "";

        var search = page.Locator(PapersSearch);
        if (!IsPapersUrl(page.Url) || !await IsVisibleAsync(search, 1200))
        {
            // 登录后站点常停在首页（顶部入口可能异步渲染或点不动），先直接进入文章列表地址；
            // 已登录时列表会直接渲染，未登录时再走账号密码登录流程。
            page = await Navigate(context, Papers, page);
            await WaitForVisibleAsync(search, 4000, job);
        }
        if (account is not null && !await IsXiumiLoggedInAsync(page))
        {
            var login = await EnsureXiumiLoginAsync(page, account, job);
            if (!login.Ok) return new(login.Message, []);
            note = login.Message;
            page = await EnterPapersAsync(context, page, job);
            search = page.Locator(PapersSearch);
        }
        if (!await WaitForVisibleAsync(search, account is null ? 2500 : WaitMs, job))
        {
            return new(SafePrefix(note) + (account is null
                ? "图文列表尚未就绪，请先保存秀米账号密码并点击「登录并读取图文」，或在浏览器完成登录后重试。"
                : "图文列表尚未就绪：请检查秀米登录、验证码或网络后重试。"), []);
        }
        if (!IsHttpsHost(page.Url, "xiumi.us")) throw RpcException.Invalid("秀米已跳转，请完成浏览器登录");
        await search.FillAsync(query, new() { Timeout = WaitMs });
        // 搜索为异步 SPA；等待卡片快照稳定，且只返回符合查询词的当前可见卡片。
        XiumiArticle[] result = [];
        XiumiArticle[] visible = [];
        string? previous = null;
        var stable = 0;
        for (var i = 0; i < 24; i++)
        {
            job.Check();
            var rows = await page.Locator(Cards).EvaluateAllAsync<string[][]>("""
                cards => cards.map(c => {
                    const a = c.querySelector('a[href^="/studio/v5#/paper/for/"]');
                    // 秀米卡片先渲染「预览 / 编辑 / 状态」，标题在下方 .textarea-preview.title；
                    // 直接取整张卡片 innerText 会把操作按钮文字当成标题，列表里反而看不到真正的标题。
                    const titleEl = c.querySelector('.show-desc .title, .textarea-preview.title, .show-title, [ng-bind="sh.title"]');
                    let title = titleEl ? (titleEl.innerText || titleEl.textContent || '').trim() : '';
                    if (!titleEl) {
                        const clone = c.cloneNode(true);
                        clone.querySelectorAll('.spotlight-actions, .show-action-top-bar, .show-action-bottom-bar, .secondary-actions, a, button').forEach(e => e.remove());
                        title = (clone.textContent || '').split(/\n+/).map(s => s.trim())
                            .filter(s => s && !['预览', '编辑', '状态'].includes(s)).join(' ');
                    }
                    return [title.replace(/\s+/g, ' ').trim(), a?.href || ''];
                })
                """);
            visible = rows.Where(r => r.Length == 2 && IsEditor(r[1]) && r[0].Length > 0)
                .Select(r => new XiumiArticle(r[0], r[1])).DistinctBy(a => a.Url).ToArray();
            result = visible.Where(a => a.Title.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            var snapshot = string.Join('\n', result.Select(a => a.Url + a.Title));
            stable = snapshot == previous ? stable + 1 : 0;
            previous = snapshot;
            if (i >= 4 && stable >= 2 && result.Length > 0) break;
            await Task.Delay(250);
        }
        if (result.Length == 0 && visible.Length > 0)
            return new(SafePrefix(note) + $"可见卡片中未找到直接的文字匹配，显示站点当前 {visible.Length} 篇图文供核对描述。", visible);
        return new(SafePrefix(note) + (result.Length == 0
            ? "当前页未找到匹配的图文。可在浏览器分页、检查搜索词后再次读取。"
            : $"读取到 {result.Length} 篇当前可见图文，请选择要处理的文章。"), result);
    }

    private static string SafePrefix(string note) => string.IsNullOrEmpty(note) ? "" : note + " ";

    private static bool IsPapersUrl(string? address)
        => IsHttpsHost(address, "xiumi.us") &&
           new Uri(address!).Fragment.StartsWith("#/studio/papers", StringComparison.OrdinalIgnoreCase);

    private static async Task<bool> WaitForVisibleAsync(ILocator locator, int timeoutMs, Job job)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            job.Check();
            try { if (await locator.First.IsVisibleAsync()) return true; }
            catch (PlaywrightException) { }
            await Task.Delay(150);
        }
        return false;
    }

    /// <summary>进入「我的秀米」文章列表：直接访问列表地址，不依赖站点是否渲染可点击的「我的秀米」入口。</summary>
    private async Task<IPage> EnterPapersAsync(IBrowserContext context, IPage page, Job job)
    {
        var search = page.Locator(PapersSearch);
        if (IsPapersUrl(page.Url) && await WaitForVisibleAsync(search, 1800, job)) return page;
        page = await Navigate(context, Papers, page);
        if (await WaitForVisibleAsync(search, 5000, job)) return page;
        // hash 路由偶发被站点状态带回首页时，在目标地址上强制刷新一次再等列表渲染。
        try { await page.ReloadAsync(new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 30000 }); }
        catch (PlaywrightException) { }
        await page.BringToFrontAsync();
        await WaitForVisibleAsync(search, 5000, job);
        return page;
    }

    private async Task<bool> IsXiumiLoggedInAsync(IPage page)
    {
        if (page.Url.Contains("/auth/success", StringComparison.Ordinal)) return true;
        try
        {
            if (await page.GetByText("退出登录", new() { Exact = true }).First.IsVisibleAsync()) return true;
            if (await page.Locator("form[name=phoneForm]:visible").CountAsync() > 0) return false;
            if (!IsHttpsHost(page.Url, "xiumi.us") || page.Url.Contains("/auth", StringComparison.Ordinal)) return false;
            // 未登录时秀米首页和「我的图文」页顶部都会显示可见的「登录」入口（a.usr-sign-in）；
            // 登录后该入口隐藏并换成账号头像/昵称。旧逻辑只看「退出登录」是否可见，登录态落在首页时会误判未登录。
            if (await page.Locator("a.usr-sign-in:visible, .usr-sign-in:visible").CountAsync() > 0) return false;
            if (await page.Locator(PapersSearch).CountAsync() > 0) return true;
        }
        catch (PlaywrightException) { return false; }
        return false;
    }

    private async Task<LoginOutcome> EnsureXiumiLoginAsync(IPage page, LoginAccount account, Job job)
    {
        if (await IsXiumiLoggedInAsync(page))
            return new(true, false, "已保持秀米登录状态。");
        if (string.IsNullOrEmpty(account.Password))
            return new(false, true, $"秀米账号「{account.Label}」未保存密码，请点击编辑填写密码并保存后再试。");

        var form = page.Locator("form[name=phoneForm]");
        if (!await IsVisibleAsync(form, 800))
        {
            await Navigate(page.Context, XiumiAuth, page);
            form = page.Locator("form[name=phoneForm]");
            if (!await IsVisibleAsync(form, 3000))
            {
                // 已登录时访问 /auth 可能被站点重定向回首页或列表页；再确认一次登录态，避免把已登录误报成找不到表单。
                if (await IsXiumiLoggedInAsync(page))
                    return new(true, false, "已保持秀米登录状态。");
                var papers = await Navigate(page.Context, Papers, page);
                if (await WaitForVisibleAsync(papers.Locator(PapersSearch), 4000, job) && await IsXiumiLoggedInAsync(papers))
                    return new(true, false, "已保持秀米登录状态。");
                return new(false, true, "未找到秀米登录表单，请点击「打开秀米（手动）」在浏览器登录后重试。");
            }
        }
        var email = form.Locator("input[name=email]");
        var password = form.Locator("input[name=password]");
        if (await email.CountAsync() != 1 || await password.CountAsync() != 1)
            return new(false, true, "秀米登录表单不完整，请在浏览器手动登录。");
        job.Check();
        await email.FillAsync(account.Username, new() { Timeout = WaitMs });
        await password.FillAsync(account.Password, new() { Timeout = WaitMs });
        // 秀米登录页是前端响应式表单：Fill 之后补发 input/change，避免页面状态没跟上自动化填入。
        await email.EvaluateAsync("el => { el.dispatchEvent(new Event('input', {bubbles:true})); el.dispatchEvent(new Event('change', {bubbles:true})); }");
        await password.EvaluateAsync("el => { el.dispatchEvent(new Event('input', {bubbles:true})); el.dispatchEvent(new Event('change', {bubbles:true})); }");
        var boxes = form.Locator("input[type=checkbox]");
        for (var i = 0; i < await boxes.CountAsync(); i++)
        {
            var box = boxes.Nth(i);
            if (!await box.IsCheckedAsync())
            {
                try { await box.CheckAsync(new() { Timeout = 3000, Force = true }); }
                catch (PlaywrightException) { await box.ClickAsync(new() { Timeout = 3000, Force = true }); }
            }
            // 强制勾选后主动冒泡 change，确保 Vue/原生表单同步启用登录按钮。
            await box.EvaluateAsync("el => { el.dispatchEvent(new Event('input', {bubbles:true})); el.dispatchEvent(new Event('change', {bubbles:true})); }");
        }
        var submit = form.Locator("button[type=submit]");
        if (await submit.CountAsync() != 1)
        {
            var alternative = form.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("登\\s*录") });
            if (await alternative.CountAsync() == 0)
                return new(false, true, "未找到秀米登录按钮，请在浏览器手动登录。");
            submit = alternative;
        }
        // 按钮启用可能晚于表单事件（防抖/异步校验），不要刚勾完就判死刑。
        var enabled = false;
        for (var i = 0; i < 40; i++)
        {
            job.Check();
            if (await submit.IsVisibleAsync() && !await submit.IsDisabledAsync())
            {
                enabled = true;
                break;
            }
            await Task.Delay(100);
        }
        if (!enabled)
            return new(false, true, "秀米登录按钮不可用，请点击「打开秀米（手动）」在浏览器勾选协议或完成验证码后重试。");
        job.Check();
        await submit.ClickAsync(new() { Timeout = WaitMs });

        for (var i = 0; i < 40; i++)
        {
            job.Check();
            var alert = page.Locator(".alert-danger:visible");
            if (await alert.CountAsync() > 0)
            {
                var text = (await alert.First.InnerTextAsync(new() { Timeout = 3000 })).Trim();
                return new(false, false, $"秀米登录失败：{text}");
            }
            if (await page.Locator("input[name=captcha]:visible, img[src*=captcha]:visible, .captcha:visible, [class*=captcha]:visible, [id*=captcha]:visible, input[name=needCaptcha]").CountAsync() > 0)
                return new(false, true, "秀米登录需要验证码，请在浏览器手动完成验证码后点击「登录并读取图文」。");
            if (await IsXiumiLoggedInAsync(page))
            {
                // 登录成功后站点可能先落在 /auth/success 再跳回首页；等这一跳完成，
                // 避免后续进入文章列表时被迟到的重定向带回首页。
                for (var j = 0; j < 30; j++)
                {
                    job.Check();
                    if (!page.Url.Contains("/auth", StringComparison.Ordinal)) break;
                    var links = 0;
                    try { links = await page.Locator("a[href='#/studio/papers']:visible").CountAsync(); }
                    catch (PlaywrightException) { }
                    if (links > 0) break;
                    await Task.Delay(100);
                }
                await page.BringToFrontAsync();
                return new(true, false, $"已自动登录秀米账号「{account.Label}」。");
            }
            var pageText = "";
            try { pageText = await page.Locator("body").InnerTextAsync(new() { Timeout = 1000 }); }
            catch (PlaywrightException) { }
            catch (TimeoutException) { }
            if (Regex.IsMatch(pageText, @"请输入验证码|验证码错误|需要验证|安全验证|slide captcha", RegexOptions.IgnoreCase))
                return new(false, true, "秀米登录需要验证码或安全校验，请在浏览器手动完成后重试。");
            await Task.Delay(300);
        }
        return new(false, true, "秀米登录未完成，请在浏览器检查验证码、账号密码或网络后重试。");
    }

    private static async Task<XiumiResult> OpenArticle(IBrowserContext context, string url)
    {
        if (!IsEditor(url)) throw RpcException.Invalid("文章地址无效，请从秀米列表选择");
        var page = Find(context, u => SameArticle(u, url));
        if (page is null) page = await Navigate(context, url);
        await page.BringToFrontAsync();
        await page.Locator(EditorToolbar).First.WaitForAsync(new() { Timeout = WaitMs });
        if (!SameArticle(page.Url, url)) throw RpcException.Invalid("未进入选中的秀米编辑器");
        return new("已打开选中的图文编辑器，可以编辑、定位组件或准备公众号同步。");
    }

    private static async Task<IPage> Editor(IBrowserContext context, XiumiRequest request)
    {
        var url = Required(request.ArticleUrl, "先选择并打开图文");
        if (!IsEditor(url)) throw RpcException.Invalid("文章地址无效");
        var page = Find(context, u => SameArticle(u, url));
        if (page is null)
        {
            // 选中列表卡片后直接点「准备公众号同步」「定位组件」时，自动打开该图文的编辑器详情页。
            await OpenArticle(context, url);
            page = Find(context, u => SameArticle(u, url)) ?? throw RpcException.NotFound("已打开的图文编辑器，请先打开选中的文章");
        }
        await page.BringToFrontAsync();
        await page.Locator(EditorToolbar).First.WaitForAsync(new() { Timeout = WaitMs });
        return page;
    }

    private static async Task<XiumiResult> LocateBlock(IBrowserContext context, XiumiRequest request, Job job)
    {
        var text = Required(request.Block, "输入要定位的组件完整文字");
        var page = await Editor(context, request);
        var blocks = page.Locator("div.tn-editing-block:visible");
        var matching = await blocks.EvaluateAllAsync<int[]>("(items, text) => items.map((b,i) => b.innerText.trim() === text ? i : -1).filter(i => i >= 0)", text);
        if (matching.Length != 1) return new("未找到唯一的完全匹配组件，请在浏览器手动选择并确认组件。");
        var block = blocks.Nth(matching[0]);
        if ((await block.InnerTextAsync(new() { Timeout = WaitMs })).Trim() != text) throw RpcException.Invalid("组件已变化，请重新定位");
        job.Check();
        await block.ClickAsync(new() { Timeout = WaitMs });
        await page.Locator("div.op-cp-delete button:visible").First.WaitForAsync(new() { Timeout = WaitMs });
        return new("已定位匹配文字的组件。请在浏览器核对选中的组件，使用编辑器删除按钮并按需保存。");
    }

    private async Task<XiumiResult> PrepareSync(IBrowserContext context, ContextState state, XiumiRequest request, Job job)
    {
        var account = Required(request.Account, "输入要同步的公众号准确名称");
        var page = await Editor(context, request);
        var key = ArticleKey(page.Url) ?? throw RpcException.Invalid("文章地址无效");
        if (state.SyncAttempts.Contains(key))
            return new("此文章已准备过同步。请查看浏览器中的同步结果，避免重复发送。关闭图文浏览器后可重新开始。");
        var panel = page.Locator(WxPanel);
        if (await panel.CountAsync() == 0)
        {
            // 真实编辑器“导出”按钮是 .op-btn.done（没有 .dropdown-toggle），旧版 fixture 另有 .dropdown-toggle，两种都兼容。
            var exportButton = page.Locator("header nav div.op-more > button:visible")
                .Filter(new() { HasTextRegex = new Regex("^\\s*(导出|继续导出)\\s*$") });
            try { await ClickUnique(exportButton, job); }
            catch (TimeoutException) { return new("未找到秀米的导出菜单，请在浏览器确认图文编辑器已加载并保持登录。"); }
            var entry = page.Locator("div.op-more ul.dropdown-menu:visible a:visible").Filter(new() { HasTextRegex = new Regex("^\\s*同步到公众号\\s*$") });
            try { await ClickUnique(entry, job); }
            catch (TimeoutException) { return new("未找到同步到公众号入口，请在秀米确认已绑定微信公众号。"); }
        }
        await panel.First.WaitForAsync(new() { Timeout = WaitMs });
        var names = panel.Locator(".wx-username:visible");
        var accounts = await names.AllInnerTextsAsync();
        if (accounts.Count == 0 || accounts.Count(n => n.Trim() == account) != 1)
            return new("目标公众号未唯一匹配。请在浏览器确认绑定或授权，核对公众号名称。当前账号：" + string.Join("、", accounts.Select(n => n.Trim())));
        var checkboxes = new List<(ILocator Input, bool Target)>();
        for (var i = 0; i < accounts.Count; i++)
        {
            var input = AccountControl(names.Nth(i), "wx-username", "wx-user-check");
            if (await input.CountAsync() != 1) throw RpcException.Invalid("无法识别公众号选择框，请在浏览器手动选择");
            checkboxes.Add((input, accounts[i].Trim() == account));
        }
        foreach (var (input, target) in checkboxes)
        {
            job.Check();
            if (await input.IsCheckedAsync() != target) await input.SetCheckedAsync(target, new() { Timeout = WaitMs });
        }
        foreach (var (input, target) in checkboxes)
            if (await input.IsCheckedAsync() != target) throw RpcException.Invalid("公众号选择状态发生变化，请核对浏览器");
        state.SyncAttempts.Add(key);
        state.SyncArticle = key;
        state.SyncBefore = context.Pages.ToDictionary(p => p, p => p.Url);
        return new($"已选中「{account}」。请在秀米浏览器核对文章和公众号后确认同步，再点击检查同步结果。");
    }

    private async Task<XiumiResult> VerifySync(IBrowserContext context, ContextState state, XiumiRequest request)
    {
        var before = state.SyncBefore;
        var key = ArticleKey(request.ArticleUrl);
        if (before is null || key is null || key != state.SyncArticle)
            return new("请选中最近准备同步的图文，再检查公众号后台结果。");
        var page = context.Pages.LastOrDefault(p => !p.IsClosed && IsWechatPicker(p.Url) &&
            (!before.TryGetValue(p, out var previous) || previous != p.Url));
        if (page is null)
            return new("暂未检测到本次同步打开的公众号后台。请在秀米查看确认结果，避免重复提交。");
        await page.BringToFrontAsync();
        return new("已检测到准备同步后新打开的公众号后台。请在微信页面确认素材，若需要扫码请手动完成。");
    }

    private static bool IsWechatPicker(string url)
    {
        if (!IsHttpsHost(url, "mp.weixin.qq.com")) return false;
        var uri = new Uri(url);
        var query = uri.Query.TrimStart('?').Split('&');
        return uri.AbsolutePath == "/cgi-bin/appmsg" && query.Contains("type=77") && query.Contains("action=list_card");
    }

    private static ILocator AccountControl(ILocator name, string nameClass, string controlClass)
    {
        string HasClass(string value) => $"contains(concat(' ',normalize-space(@class),' '),' {value} ')";
        var row = name.Locator($"xpath=ancestor::*[count(.//*[{HasClass(nameClass)}])=1 and .//*[{HasClass(controlClass)}]][1]");
        return row.Locator("." + controlClass);
    }

    private async Task<(bool Ok, bool NoCredentials, string Note)> EnsurePortalLoginAsync(IPage page, string portalUrl, Job job,
        PortalLogin? account)
    {
        if (account is not null && !account.Enabled)
            return (false, false, $"网站后台账号「{account.Label}」已停用，请在页面启用或切换账号后再操作。");
        var section = Section();
        var username = account is not null ? account.Username : Str(section?["portalUsername"]).Trim();
        var raw = account is not null ? account.RawPassword : Str(section?["portalPassword"]);
        var label = account is not null ? account.Label : username;
        string password = "";
        if (raw.Length > 0)
        {
            try { password = Store.Decrypt(raw); }
            catch (CryptographicException) { return (false, false, $"网站后台账号「{label}」密码无法解密，请在页面重新填写密码并保存。"); }
        }
        var host = new Uri(portalUrl).Host;
        var form = page.Locator("input#regForm_cacct");
        var onPortalHost = IsHttpsHost(page.Url, host);
        var hasForm = onPortalHost && await IsVisibleAsync(form, 800);
        if (onPortalHost && !hasForm)
        {
            if (await page.GetByText("企业网站", new() { Exact = true }).IsVisibleAsync() ||
                await IsXiumiLoggedInAsync(page) ||
                await page.Locator("text=/企业网站|网站管理|控制台|退出登录/").CountAsync() > 0)
                return (true, false, "已保持网站后台登录状态。");
        }
        if (!hasForm && (username.Length == 0 || password.Length == 0))
        {
            // 没有可用的自动登录凭据时不要先打开会员中心登录页：用户只会看到停在登录页、既没填账号也没登录。
            if (account is not null)
                return (false, true, $"网站后台账号「{label}」未保存登录密码，请先点「编辑后台账号」填写密码并保存设置，再点「登录网站后台」。");
            return (false, true, "已打开网站会员中心。未配置网站后台账号或密码，请在浏览器手动登录。");
        }
        if (!hasForm && (!onPortalHost || new Uri(page.Url).AbsolutePath != "/portal.jsp"))
        {
            await Navigate(page.Context, portalUrl, page);
            await page.BringToFrontAsync();
            hasForm = await IsVisibleAsync(form, 3000);
        }
        if (!hasForm)
        {
            if (await page.GetByText("企业网站", new() { Exact = true }).IsVisibleAsync() ||
                await IsXiumiLoggedInAsync(page) ||
                await page.Locator("text=/企业网站|网站管理|控制台|退出登录/").CountAsync() > 0)
                return (true, false, "已保持网站后台登录状态。");
        }
        if (!hasForm && username.Length == 0)
            return (false, true, "已打开网站会员中心。未配置网站后台账号，请在浏览器手动登录。");
        if (!hasForm && password.Length == 0)
            return (false, true, account is not null
                ? $"网站后台账号「{label}」未保存登录密码，请先点「编辑后台账号」填写密码并保存设置，再点「登录网站后台」。"
                : "已打开网站会员中心。未配置网站后台账号或密码，请在浏览器手动登录。");
        if (!hasForm && !await IsVisibleAsync(form, WaitMs))
            return (false, true, "未找到网站会员中心登录表单，请在浏览器核对地址或手动登录。");
        var accountInput = page.Locator("input#regForm_cacct");
        var passwordInput = page.Locator("input#regForm_pwd");
        if (await accountInput.CountAsync() != 1 || await passwordInput.CountAsync() != 1)
            return (false, true, "网站后台登录表单不完整，请在浏览器手动登录。");
        job.Check();
        await accountInput.FillAsync(username, new() { Timeout = WaitMs });
        await passwordInput.FillAsync(password, new() { Timeout = WaitMs });
        // 会员中心登录表单是 Vue 组件：补发 input/change，确保组件状态同步更新。
        await accountInput.EvaluateAsync("el => { el.dispatchEvent(new Event('input', {bubbles:true})); el.dispatchEvent(new Event('change', {bubbles:true})); }");
        await passwordInput.EvaluateAsync("el => { el.dispatchEvent(new Event('input', {bubbles:true})); el.dispatchEvent(new Event('change', {bubbles:true})); }");
        var button = page.Locator("button:visible").Filter(new() { HasTextRegex = new Regex("^\\s*登\\s*录\\s*$") });
        if (await button.CountAsync() != 1)
            button = page.Locator("input[type=submit]:visible");
        if (await button.CountAsync() != 1)
            return (false, true, "未找到网站后台登录按钮，请在浏览器手动登录。");
        job.Check();
        await button.First.ClickAsync(new() { Timeout = WaitMs });

        for (var i = 0; i < 40; i++)
        {
            job.Check();
            var alerts = page.Locator(".alert-danger:visible, .error:visible, .login-error:visible, .error-tip:visible, .fa-message-error:visible");
            var alertCount = await alerts.CountAsync();
            if (alertCount > 0)
            {
                var parts = new List<string>();
                for (var a = 0; a < alertCount; a++)
                {
                    try
                    {
                        var text = (await alerts.Nth(a).InnerTextAsync(new() { Timeout = 1500 })).Trim();
                        if (text.Length > 0) parts.Add(text);
                    }
                    catch (PlaywrightException) { }
                }
                var alertText = string.Join(" ", parts);
                if (alertText.Length > 0)
                {
                    if (Regex.IsMatch(alertText, "验证码|校验码|captcha", RegexOptions.IgnoreCase))
                        return (false, true, "网站后台登录需要验证码，请在浏览器手动完成验证码后点击「登录网站后台」。");
                    return (false, false, $"网站后台登录失败：{alertText}");
                }
            }
            if (await page.Locator("input[name*=captcha]:visible, img[src*=captcha]:visible, .captcha:visible, [class*=captcha]:visible, [id*=captcha]:visible, [class*=faicaptcha]:visible").CountAsync() > 0)
                return (false, true, "网站后台登录需要验证码，请在浏览器手动完成验证码后点击「登录网站后台」。");
            if (!await accountInput.IsVisibleAsync() ||
                await page.GetByText("企业网站", new() { Exact = true }).First.IsVisibleAsync())
                return (true, false, $"已自动登录网站后台账号「{username}」。");
            await Task.Delay(300);
        }
        return (false, true, "网站后台登录未完成，请在浏览器检查验证码、账号密码或网络后重试。");
    }

    private async Task<XiumiResult> OpenPortal(IBrowserContext context, ContextState state, XiumiRequest request, Job job,
        bool explicitLogin, PortalLogin? account)
    {
        state.PreparedImport = null;
        state.ImportTitle = null;
        state.ImportSite = null;
        state.ImportAccount = null;
        if (account is not null && !account.Enabled)
            return new($"网站后台账号「{account.Label}」已停用，请在页面启用或切换账号后再操作。");
        var address = EffectivePortal(request, account);
        if (string.IsNullOrWhiteSpace(address))
        {
            if (explicitLogin) throw RpcException.Invalid("先填写并保存网站会员中心地址");
            await Navigate(context, "https://www.ldaxing.cn/", Find(context, u => IsHttpsHost(u, "www.ldaxing.cn")));
            return new("已打开大星网络官网。请点击会员中心并登录，再进入企业网站。");
        }
        var url = PortalUrl(address);
        var host = new Uri(url).Host;
        var page = Find(context, u => IsHttpsHost(u, host)) ?? await context.NewPageAsync();
        var outcome = await EnsurePortalLoginAsync(page, url, job, account);
        if (!outcome.Ok)
        {
            if (outcome.NoCredentials && !explicitLogin)
                return new(outcome.Note);
            return new(outcome.Note);
        }
        return new(outcome.Note + "已进入网站会员中心，可点击「打开文章管理」继续导入。");
    }

    private static bool IsNews(string url) => IsHttpsHost(url, "webportal.top", true) &&
        (new Uri(url).AbsolutePath.EndsWith("/manage_v2/newsManage.jsp", StringComparison.Ordinal) ||
         (IsHttpsHost(url, "i.vip.webportal.top") && new Uri(url).Query.Contains("_item=manageFrameNewsManage", StringComparison.Ordinal)));

    // 实际站点会把文章管理 iframe 放到 adm.webportal.top，i.vip 只是入口壳页面。
    private static bool IsNewsAdminHost(string url)
    {
        if (!IsHttpsHost(url, "webportal.top", true)) return false;
        var host = new Uri(url).Host;
        return host.Equals("i.vip.webportal.top", StringComparison.OrdinalIgnoreCase) ||
               host.Equals("adm.webportal.top", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNewsPage(IPage page)
    {
        if (page.IsClosed) return false;
        try
        {
            if (IsNews(page.Url)) return true;
            return page.Frames.Any(f => IsNews(f.Url));
        }
        catch (PlaywrightException) { return false; }
    }

    private static IPage? FindNewsPage(IBrowserContext context)
        => context.Pages.LastOrDefault(IsNewsPage);

    private static async Task<IPage?> WaitForNewsPageAsync(IBrowserContext context, Job job, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            job.Check();
            var page = FindNewsPage(context);
            if (page is not null) return page;
            if (Environment.TickCount64 >= deadline) return null;
            await Task.Delay(200);
        }
    }

    /// <summary>按可见文字点击菜单项；真实后台的菜单可能在外层页面或 iframe 中，且层级嵌套不固定。</summary>
    private static async Task<bool> ClickMenuTextAsync(IPage page, Job job, params string[] labels)
    {
        if (page.IsClosed) return false;
        foreach (var frame in page.Frames.ToArray())
        {
            job.Check();
            try
            {
                var clicked = await frame.EvaluateAsync<bool>("""
                    (labels) => {
                        const norm = s => (s || '').replace(/\s+/g, ' ').trim();
                        const visible = el => {
                            const r = el.getBoundingClientRect();
                            const s = getComputedStyle(el);
                            return r.width > 0 && r.height > 0 && s.display !== 'none' && s.visibility !== 'hidden' && s.opacity !== '0';
                        };
                        const selector = 'a, button, li, [role="menuitem"], [role="treeitem"], span, div';
                        const all = [...document.querySelectorAll(selector)];
                        const matched = all.filter(el => visible(el) &&
                            (labels.includes(norm(el.innerText)) ||
                             labels.includes(norm(el.getAttribute('aria-label'))) ||
                             labels.includes(norm(el.getAttribute('title')))));
                        const leaves = matched.filter(el => !matched.some(other => other !== el && el.contains(other)));
                        const targets = leaves.map(el => el.closest('a, button, li, [role="menuitem"], [role="treeitem"]') || el)
                            .filter((el, i, arr) => arr.indexOf(el) === i && visible(el));
                        if (!targets.length) return false;
                        targets.sort((a, b) => {
                            const ra = a.getBoundingClientRect(), rb = b.getBoundingClientRect();
                            const sa = ra.x < 260 ? 0 : 1, sb = rb.x < 260 ? 0 : 1;
                            return sa - sb || ra.x - rb.x || ra.y - rb.y;
                        });
                        const target = targets[0];
                        target.scrollIntoView({ block: 'center' });
                        target.click();
                        return true;
                    }
                    """, labels);
                if (clicked) return true;
            }
            catch (PlaywrightException) { }
            catch (TimeoutException) { }
        }
        return false;
    }

    private static async Task<IPage?> TryOpenNewsViaConsoleAsync(IBrowserContext context, Job job)
    {
        foreach (var console in context.Pages.Where(p => !p.IsClosed).ToArray())
        {
            if (!IsHttpsHost(console.Url, "webportal.top", true)) continue;
            if (!await ClickMenuTextAsync(console, job, "企业网站")) continue;
            var attempts = new Dictionary<string, int>(StringComparer.Ordinal);
            var deadline = Environment.TickCount64 + 8000;
            while (Environment.TickCount64 < deadline)
            {
                job.Check();
                var news = FindNewsPage(context);
                if (news is not null) return news;
                foreach (var candidate in context.Pages.Where(p => !p.IsClosed).ToArray())
                {
                    var key = candidate.GetHashCode() + "|" + candidate.Url;
                    if (attempts.GetValueOrDefault(key) >= 2) continue;
                    attempts[key] = attempts.GetValueOrDefault(key) + 1;
                    try { await candidate.BringToFrontAsync(); }
                    catch (PlaywrightException) { }
                    if (await ClickMenuTextAsync(candidate, job, "文章管理", "文章"))
                    {
                        var opened = await WaitForNewsPageAsync(context, job, 3000);
                        if (opened is not null) return opened;
                    }
                }
                await Task.Delay(350);
            }
        }
        return null;
    }

    private async Task<IPage?> EnterNewsPageAsync(IBrowserContext context, XiumiRequest request, Job job, PortalLogin? account)
    {
        // 登录后页面可能已重定向到 wd98smsc / adm 等 webportal.top 壳页，复用当前后台页面，避免每次另开新页。
        var page = Find(context, u => IsHttpsHost(u, "webportal.top", true)) ?? await context.NewPageAsync();
        await page.BringToFrontAsync();
        await Navigate(context, News, page);
        var news = await WaitForNewsPageAsync(context, job, 10000);
        if (news is not null) return news;

        // 实际站点会把文章管理地址重定向到概况页（manageFrameZAllSiteStat），此时点左侧「文章」菜单进入。
        if (await ClickMenuTextAsync(page, job, "文章管理", "文章"))
        {
            news = await WaitForNewsPageAsync(context, job, 8000);
            if (news is not null) return news;
        }

        // 兜底：在会员中心控制台点击「企业网站」，再点「文章管理 / 文章」。
        news = await TryOpenNewsViaConsoleAsync(context, job);
        if (news is not null) return news;

        // 最后再尝试不带语言参数的地址。
        var fallback = Find(context, u => IsHttpsHost(u, "webportal.top", true)) ?? page;
        await Navigate(context, NewsWithoutLang, fallback);
        news = await WaitForNewsPageAsync(context, job, 3500);
        if (news is not null) return news;
        if (await ClickMenuTextAsync(fallback, job, "文章管理", "文章"))
            return await WaitForNewsPageAsync(context, job, 5000);
        return null;
    }

    private async Task<(IPage? Page, string Note)> EnsureNewsPageAsync(IBrowserContext context, XiumiRequest request, Job job,
        PortalLogin? account)
    {
        var existing = FindNewsPage(context);
        if (existing is not null)
        {
            await existing.BringToFrontAsync();
            return (existing, "");
        }
        var configured = EffectivePortal(request, account);
        var loginNote = "";
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var portalUrl = PortalUrl(configured);
            var portalHost = new Uri(portalUrl).Host;
            var portalPage = Find(context, u => IsHttpsHost(u, portalHost)) ?? await context.NewPageAsync();
            var outcome = await EnsurePortalLoginAsync(portalPage, portalUrl, job, account);
            loginNote = outcome.Note;
            if (!outcome.Ok && !outcome.NoCredentials) return (null, outcome.Note);
        }
        var page = await EnterNewsPageAsync(context, request, job, account);
        if (page is null)
            return (null, SafePrefix(loginNote) + "未能自动进入网站文章管理，请在浏览器点击「企业网站」→「文章管理」（或左侧「文章」）后重试。");
        await page.BringToFrontAsync();
        return (page, loginNote);
    }

    private async Task<XiumiResult> OpenNews(IBrowserContext context, ContextState state, XiumiRequest request, Job job,
        PortalLogin? account)
    {
        state.PreparedImport = null;
        state.ImportTitle = null;
        state.ImportSite = null;
        state.ImportAccount = null;
        if (account is not null && !account.Enabled)
            return new($"网站后台账号「{account.Label}」已停用，请在页面启用或切换账号后再操作。");
        var entry = await EnsureNewsPageAsync(context, request, job, account);
        if (entry.Page is null) return new(entry.Note);
        var page = entry.Page;
        var note = "";
        if (EffectiveLang(account) == "en")
        {
            if (!new Uri(page.Url).Query.Contains("_lcid=2052", StringComparison.Ordinal))
                note = "当前为网站英文版。";
            else
            {
                var switched = await TrySwitchEnglishAsync(page);
                note = switched ? "已切换到网站英文版。" : "未自动切换到英文版，请在浏览器点击语言切换入口后再继续。";
            }
        }
        return new(SafePrefix(entry.Note) + "已打开文章管理。" + note + "确认站点和语言版本后，可准备导入；可在浏览器切换中英文。");
    }

    private async Task<bool> TrySwitchEnglishAsync(IPage page)
    {
        var beforeUrl = page.Url;
        var entry = page.Locator("a:visible, button:visible, span:visible, li:visible")
            .Filter(new() { HasTextRegex = new Regex("^\\s*(English|英文版|English Version)\\s*$", RegexOptions.IgnoreCase) });
        if (await entry.CountAsync() != 1) return false;
        await entry.First.ClickAsync(new() { Timeout = WaitMs });
        for (var i = 0; i < 16; i++)
        {
            await Task.Delay(250);
            if (page.Url != beforeUrl && !new Uri(page.Url).Query.Contains("_lcid=2052", StringComparison.Ordinal))
                return true;
            if (!new Uri(page.Url).Query.Contains("_lcid=2052", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private async Task<IFrame> NewsFrame(IBrowserContext context, XiumiRequest request, Job job, PortalLogin? account)
    {
        var page = FindNewsPage(context);
        if (page is null)
        {
            var entry = await EnsureNewsPageAsync(context, request, job, account);
            if (entry.Page is null)
                throw new RpcException("not_found", string.IsNullOrWhiteSpace(entry.Note)
                    ? "找不到文章管理页面，请先打开网站文章管理"
                    : entry.Note);
            page = entry.Page;
        }
        await page.BringToFrontAsync();
        IFrame? frame = null;
        if (new Uri(page.Url).AbsolutePath.EndsWith("/manage_v2/newsManage.jsp", StringComparison.Ordinal))
            frame = page.MainFrame;
        for (var i = 0; i < 60 && frame is null; i++)
        {
            job.Check();
            // 外层 URL 为 manageFrameNewsManage 时只是壳页面，文章列表在 iframe#manageFramePage 中；优先找子框架。
            frame = page.Frames.FirstOrDefault(f => f != page.MainFrame && IsNews(f.Url));
            if (frame is not null) break;
            if (IsNews(page.Url))
            {
                var locator = page.Locator("iframe#manageFramePage");
                if (await locator.CountAsync() > 0)
                {
                    try
                    {
                        await locator.First.WaitForAsync(new() { Timeout = 1000, State = WaitForSelectorState.Attached });
                        var handle = await locator.First.ElementHandleAsync(new() { Timeout = 1000 });
                        var content = handle is null ? null : await handle.ContentFrameAsync();
                        if (content is not null && IsNews(content.Url)) frame = content;
                    }
                    catch (PlaywrightException) { }
                    catch (TimeoutException) { }
                }
            }
            if (frame is null) await Task.Delay(200);
        }
        if (frame is null) throw RpcException.NotFound("文章管理内容框架");
        await frame.GetByText("批量添加", new() { Exact = true }).First.WaitForAsync(new() { Timeout = WaitMs });
        if (!IsNews(frame.Url)) throw RpcException.Invalid("文章管理已跳转，请核对网站登录和站点");
        var configured = EffectivePortal(request, account);
        if (configured.Length > 0 && !new Uri(frame.Url).Host.Equals(new Uri(configured).Host, StringComparison.OrdinalIgnoreCase) &&
            !IsNewsAdminHost(frame.Url))
            throw RpcException.Invalid("文章管理站点与所选网站后台账号的会员中心不一致，请在浏览器核对站点");
        return frame;
    }

    // 用 DOM 中真实标题文字匹配，避免包含关系命中同名标题或相似文章。
    private static async Task<ILocator?> ExactRow(ILocator rows, string title)
    {
        var matches = new List<ILocator>();
        foreach (var row in await rows.AllAsync())
        {
            var name = row.Locator(".table_tl");
            if (await name.CountAsync() == 1 && (await name.InnerTextAsync(new() { Timeout = WaitMs })).Trim() == title)
                matches.Add(row);
        }
        if (matches.Count > 1) throw RpcException.Invalid("当前列表中存在多个完全同名的文章，请在浏览器辨别后手动操作");
        return matches.SingleOrDefault();
    }

    private async Task<XiumiResult> PrepareImport(IBrowserContext context, ContextState state, XiumiRequest request, Job job,
        PortalLogin? portalAccount)
    {
        state.PreparedImport = null;
        var title = Required(request.Title, "填写要导入的公众号文章完整标题");
        var account = Required(EffectiveTargetAccount(request, portalAccount), "填写网站已授权的公众号准确名称");
        var frame = await NewsFrame(context, request, job, portalAccount);
        var dialog = frame.Locator(ImportDialog);
        if (await dialog.CountAsync() == 0)
        {
            if (await ExactRow(frame.Locator("ol " + ArticleRows), title) is not null)
                return new("当前网站列表已存在完全同名文章，请确认是否已导入，避免重复导入。");
            var accounts = frame.Locator(AccountsDialog);
            if (await accounts.CountAsync() == 0)
            {
                await ClickUnique(frame.GetByRole(AriaRole.Button, new() { Name = "批量添加", Exact = true }), job);
                await ClickUnique(frame.GetByText("公众号导入", new() { Exact = true }), job);
            }
            await accounts.First.WaitForAsync(new() { Timeout = WaitMs });
            var names = accounts.Locator(".oa_name:visible");
            var matching = names.Filter(new() { HasTextRegex = new Regex("^\\s*" + Regex.Escape(account) + "\\s*$") });
            if (await matching.CountAsync() != 1)
                return new("网站后台未找到唯一的目标公众号，请在浏览器核对授权。当前账号：" + string.Join("、", await names.AllInnerTextsAsync()));
            await ClickUnique(AccountControl(matching, "oa_name", "import_btn"), job);
            state.ImportSite = frame.Url;
            state.ImportTitle = title;
            state.ImportAccount = account;
        }
        else if (state.ImportSite != frame.Url || state.ImportTitle != title || state.ImportAccount != account)
            return new("浏览器中已有文章导入窗口，请先取消或完成该窗口，再准备新的导入。");
        await dialog.First.WaitForAsync(new() { Timeout = WaitMs });
        var rows = dialog.Locator(ArticleRows);
        ILocator? selected = null;
        for (var i = 0; i < 24 && selected is null; i++)
        {
            job.Check();
            selected = await ExactRow(rows, title);
            if (selected is null) await Task.Delay(250);
        }
        if (selected is null) return new("当前来源或分页中未找到完全同名文章。请在浏览器切换来源（草稿箱、发布列表等）或翻页，再点击准备导入。");
        // 只勾选准确匹配的行；已有其它选择请用户清除，避免跨页选中未看到的记录。
        var checkedInputs = dialog.Locator("input.jz-checkbox-input:checked");
        var input = selected.Locator("input.jz-checkbox-input");
        if (await input.CountAsync() != 1) throw RpcException.Invalid("未识别到文章复选框");
        if (await checkedInputs.CountAsync() > (await input.IsCheckedAsync() ? 1 : 0))
            return new("导入窗口已选中其他文章。请在浏览器清除其他选择，再继续准备导入。");
        if (!await input.IsCheckedAsync()) await ClickUnique(selected.Locator("label.jz-checkbox-wrapper:visible"), job);
        if (!await input.IsCheckedAsync()) throw RpcException.Invalid("文章勾选未生效，请在浏览器核对");
        var category = EffectiveCategory(request, portalAccount);
        var categoryMessage = "请在浏览器选择目标分类。";
        if (category.Length > 0)
        {
            var picker = dialog.Locator(".target_group_select:visible");
            if (await picker.CountAsync() == 1)
            {
                var select = picker.Locator("select:visible");
                if (await picker.EvaluateAsync<string>("e => e.tagName") == "SELECT") select = picker;
                if (await select.CountAsync() == 1 && await select.Locator("option").Filter(new() { HasTextRegex = new Regex("^\\s*" + Regex.Escape(category) + "\\s*$") }).CountAsync() == 1)
                {
                    job.Check();
                    await select.SelectOptionAsync(new SelectOptionValue { Label = category }, new() { Timeout = WaitMs });
                    categoryMessage = $"已选择分类「{category}」。";
                }
                else
                {
                    job.Check();
                    await picker.ClickAsync(new() { Timeout = WaitMs });
                    var choice = dialog.GetByText(category, new() { Exact = true });
                    try { await choice.First.WaitForAsync(new() { Timeout = 1500, State = WaitForSelectorState.Visible }); }
                    catch (TimeoutException) { /* 分类菜单可能挂载到弹窗外，由用户选择 */ }
                    if (await choice.CountAsync() == 1 && await choice.IsVisibleAsync())
                    {
                        await ClickUnique(choice, job);
                        categoryMessage = $"已点击分类「{category}」，请核对选择结果。";
                    }
                    else categoryMessage = $"请手动选择分类「{category}」，再核对文章。";
                }
            }
        }
        var rowId = await selected.GetAttributeAsync("data-id", new() { Timeout = WaitMs });
        if (!string.IsNullOrWhiteSpace(rowId) && (category.Length == 0 || await SelectedCategory(dialog) == category))
        {
            state.PreparedImport = new PreparedImport(frame, frame.Url, account, title, category, rowId);
            return new($"已选中「{title}」。{categoryMessage} 核对浏览器后，可点击工作台的确认导入或在浏览器提交。");
        }
        return new($"已选中「{title}」。{categoryMessage} 请在浏览器核对分类后直接确认导入。");
    }

    private static async Task<string> SelectedCategory(ILocator dialog)
    {
        var picker = dialog.Locator(".target_group_select:visible");
        if (await picker.CountAsync() != 1) return "";
        var selected = picker.Locator("option:checked");
        return await selected.CountAsync() == 1
            ? (await selected.InnerTextAsync(new() { Timeout = WaitMs })).Trim()
            : (await picker.InnerTextAsync(new() { Timeout = WaitMs })).Trim();
    }

    private async Task<XiumiResult> ConfirmImport(IBrowserContext context, ContextState state, XiumiRequest request, Job job,
        PortalLogin? portalAccount)
    {
        var prepared = state.PreparedImport;
        var targetAccount = EffectiveTargetAccount(request, portalAccount);
        var targetCategory = EffectiveCategory(request, portalAccount);
        if (prepared is null || prepared.Title != request.Title?.Trim() || prepared.Account != targetAccount ||
            prepared.Category != targetCategory)
            return new("请先准备当前文章导入并核对分类。如果已在浏览器提交，请检查导入结果。");
        var frame = await NewsFrame(context, request, job, portalAccount);
        if (!ReferenceEquals(frame, prepared.Frame) || frame.Url != prepared.Url)
            return new("网站或语言版本已变化，请重新准备导入。");
        var dialog = frame.Locator(ImportDialog);
        if (await dialog.CountAsync() != 1) return new("导入窗口已关闭，请检查导入结果。");
        var row = await ExactRow(dialog.Locator(ArticleRows), prepared.Title);
        if (row is null || await row.GetAttributeAsync("data-id", new() { Timeout = WaitMs }) != prepared.RowId)
            return new("文章列表已变化，请重新准备导入。");
        var input = row.Locator("input.jz-checkbox-input");
        if (await input.CountAsync() != 1 || !await input.IsCheckedAsync() || await dialog.Locator("input.jz-checkbox-input:checked").CountAsync() != 1)
            return new("文章选中状态已变化，请重新核对导入窗口。");
        if (prepared.Category.Length > 0 && await SelectedCategory(dialog) != prepared.Category)
            return new("目标分类发生变化，请重新准备导入或直接在浏览器核对确认。");
        job.Check();
        state.PreparedImport = null; // 提交结果不明时也不能直接重试。
        await ClickUnique(dialog.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^导\\s*入$") }), job);
        try { await dialog.WaitForAsync(new() { State = WaitForSelectorState.Hidden, Timeout = WaitMs }); }
        catch (TimeoutException) { return new("导入已提交，窗口仍打开。请查看浏览器结果，避免重复提交。"); }
        for (var i = 0; i < 16; i++)
        {
            job.Check();
            if (await ExactRow(frame.Locator("ol " + ArticleRows), prepared.Title) is not null)
                return new($"已导入并在网站列表找到「{prepared.Title}」。请核对分类。");
            await Task.Delay(250);
        }
        return new("导入窗口已关闭，当前列表暂未找到文章。请检查网站提示、筛选及分页，再检查导入结果。");
    }

    private async Task<XiumiResult> VerifyImport(IBrowserContext context, XiumiRequest request, Job job, PortalLogin? portalAccount)
    {
        var title = Required(request.Title, "填写要检查的完整文章标题");
        var frame = await NewsFrame(context, request, job, portalAccount);
        if (await frame.Locator(ImportDialog).CountAsync() > 0)
            return new("导入窗口仍打开，请在浏览器确认导入或查看错误提示。");
        if (await ExactRow(frame.Locator("ol " + ArticleRows), title) is not null)
            return new($"已在当前网站文章列表找到「{title}」。请核对所属分类；可使用批量操作中的修改分类调整。");
        return new("当前网站列表暂未找到完全同名文章。请检查导入提示、筛选、分类和分页后再检查。");
    }

    private async Task<XiumiResult> PrepareCategory(IBrowserContext context, XiumiRequest request, Job job,
        PortalLogin? portalAccount)
    {
        var title = Required(request.Title, "填写网站文章完整标题");
        var category = Required(EffectiveCategory(request, portalAccount), "填写目标分类名称");
        var frame = await NewsFrame(context, request, job, portalAccount);
        if (await frame.Locator(ImportDialog).CountAsync() > 0) return new("请先完成或取消文章导入窗口。");
        var rows = frame.Locator("ol " + ArticleRows);
        var row = await ExactRow(rows, title);
        if (row is null) return new("当前网站列表未找到该文章，请调整筛选或分页后再操作。");
        var input = row.Locator("input.jz-checkbox-input");
        if (await input.CountAsync() != 1) throw RpcException.Invalid("未识别文章复选框");
        if (await frame.Locator("ol " + ArticleRows + " input.jz-checkbox-input:checked").CountAsync() > (await input.IsCheckedAsync() ? 1 : 0))
            return new("已有其他文章被选中，请在浏览器清除其他选择再继续。");
        if (!await input.IsCheckedAsync()) await ClickUnique(row.Locator("label.jz-checkbox-wrapper:visible"), job);
        if (!await input.IsCheckedAsync()) throw RpcException.Invalid("文章勾选未生效");
        await ClickUnique(frame.GetByRole(AriaRole.Button, new() { Name = "批量操作", Exact = true }), job);
        var modify = frame.GetByText("修改", new() { Exact = true });
        await modify.First.WaitForAsync(new() { Timeout = WaitMs });
        if (await modify.CountAsync() != 1) return new("已选中目标文章，请在批量操作的修改菜单中选择「" + category + "」。");
        job.Check();
        await modify.HoverAsync(new() { Timeout = WaitMs });
        var choices = frame.GetByText(category, new() { Exact = true });
        ILocator? target = null;
        for (var i = 0; i < 12 && target is null; i++)
        {
            var visible = new List<ILocator>();
            foreach (var item in await choices.AllAsync())
            {
                try { if (await item.IsVisibleAsync()) visible.Add(item); }
                catch (PlaywrightException) { }
            }
            if (visible.Count == 1) target = visible[0];
            else if (visible.Count > 1) return new($"修改菜单中分类「{category}」存在多个匹配，请在浏览器手动选择。");
            else await Task.Delay(200);
        }
        if (target is null) return new($"已展开修改菜单，但未找到分类「{category}」，请在浏览器手动选择。");
        job.Check();
        await target.ClickAsync(new() { Timeout = WaitMs });
        return new($"已点击分类「{category}」。网站未提供可确认的分类文本，请在列表核对「{title}」的所属分类。");
    }

    private static async Task ClickUnique(ILocator locator, Job job)
    {
        await locator.First.WaitForAsync(new() { Timeout = WaitMs, State = WaitForSelectorState.Visible });
        if (await locator.CountAsync() != 1) throw RpcException.Invalid("页面元素存在多个匹配项，请在浏览器手动确认");
        job.Check();
        await locator.ClickAsync(new() { Timeout = WaitMs });
    }
}