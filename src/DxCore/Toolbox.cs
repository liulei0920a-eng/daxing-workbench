using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Microsoft.Playwright;

namespace DxCore;

/// <summary>全能助手域的业务错误（对应 Python 侧 BrowserError）。</summary>
public sealed class ToolboxError : Exception
{
    public ToolboxError(string message) : base(message) { }
}

/// <summary>
/// 全能助手（原「全能助手」Chrome 插件的本地版）。对应 Python 侧 toolbox.py。
///
/// 三件事：
///   1. 兑换码查询：读 Excel 里的兑换码 → 在已登录的网页上逐条查 → 回填状态 → 导出 Excel
///   2. 闲鱼订单：把「我买的」列表全部翻页抓下来 → CSV
///   3. 半方数卡：把「数卡订单管理」按订单分组抓下来 → Excel
///
/// 浏览器用 Playwright 持久化窗口（toolbox_profile），登录一次就会记住；
/// 页面里的 DOM 操作由 <see cref="ToolboxJs.Js"/> 注入执行，与原插件 content.js 一致。
/// </summary>
public static class Toolbox
{
    public static readonly IReadOnlyDictionary<string, string> SiteNames = new Dictionary<string, string>
    {
        ["qianku"] = "千库网",
        ["qiantu"] = "千图网",
        ["baotu"] = "包图网",
        ["xianyu"] = "闲鱼",
        ["banfang"] = "半方数卡",
        ["generic"] = "通用站点",
    };

    /// <summary>每个功能的推荐入口（用户可在界面里改成自己收藏的后台地址）。</summary>
    public static readonly IReadOnlyDictionary<string, string> DefaultUrls = new Dictionary<string, string>
    {
        ["redeem"] = "https://www.588ku.com/",
        ["xianyu"] = "https://buyertrade.taobao.com/trade/itemlist/list_bought_items.htm",
        ["banfang"] = "https://www.bfsup.com/",
    };

    public static string SiteName(string site)
        => SiteNames.TryGetValue(site, out var n) ? n : site;

    public static string ProfileDir()
    {
        var d = Path.Combine(Store.AppDir(), "toolbox_profile");
        Directory.CreateDirectory(d);
        return d;
    }

    /// <summary>按网址判断站点，和插件 content.js 的 getSiteType 保持一致。</summary>
    public static string ClassifySite(string url)
    {
        var h = (url ?? "").ToLowerInvariant();
        if (h.Contains("588ku.com")) return "qianku";
        if (h.Contains("58pic.com") || h.Contains("chaopx.com") || h.Contains("chaotucdn.com")) return "qiantu";
        if (h.Contains("ibaotu.com")) return "baotu";
        if (h.Contains("2.taobao.com") || h.Contains("taobao.com")) return "xianyu";
        if (h.Contains("bfsup.com")) return "banfang";
        return "generic";
    }

    // ------------------------------------------------------------ Excel / CSV
    /// <summary>读 xlsx / csv，返回二维字符串数组（第一行表头）。</summary>
    public static List<List<string>> ReadTable(string path)
    {
        var suffix = Path.GetExtension(path).ToLowerInvariant();
        if (suffix == ".csv")
        {
            var rows = new List<List<string>>();
            using var sr = new StreamReader(path, new UTF8Encoding(true), detectEncodingFromByteOrderMarks: true);
            // csv.reader 默认按逗号切分；这里自己切，行为与 Python csv 模块一致（不处理引号内换行）
            foreach (var line in ReadCsvLines(sr))
                rows.Add(line.Select(c => c.Trim()).ToList());
            return rows;
        }
        if (suffix == ".xls")
            throw new ArgumentException("不支持旧版 .xls，请在 Excel 里另存为 .xlsx 再导入");

        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheets.First();
        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 0;
        var lastCol = ws.LastColumnUsed()?.ColumnNumber() ?? 0;
        var outRows = new List<List<string>>();
        for (var r = 1; r <= lastRow; r++)
        {
            var row = new List<string>(lastCol);
            for (var c = 1; c <= lastCol; c++) row.Add(CellText(ws.Cell(r, c)));
            outRows.Add(row);
        }
        // 末尾整行空的丢掉（openpyxl 侧也是这么做的）
        while (outRows.Count > 0 && outRows[^1].All(string.IsNullOrEmpty))
            outRows.RemoveAt(outRows.Count - 1);
        return outRows;
    }

    private static IEnumerable<List<string>> ReadCsvLines(StreamReader sr)
    {
        // 简易 CSV 解析：支持双引号包裹与 "" 转义（与 Python csv 默认行为对齐）。
        // 空行返回空数组（Python csv.reader 也是 []，不是 [""]）。
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var sawAny = false;
        int ch;
        while ((ch = sr.Read()) >= 0)
        {
            var c = (char)ch;
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (sr.Peek() == '"') { sr.Read(); field.Append('"'); }
                    else inQuotes = false;
                }
                else field.Append(c);
                continue;
            }
            switch (c)
            {
                case '"':
                    inQuotes = true;
                    sawAny = true;
                    break;
                case ',':
                    row.Add(field.ToString());
                    field.Clear();
                    sawAny = true;
                    break;
                case '\r':
                case '\n':
                    if (c == '\r' && sr.Peek() == '\n') sr.Read();
                    if (sawAny) row.Add(field.ToString());
                    yield return sawAny ? row : new List<string>();
                    row = new List<string>();
                    field.Clear();
                    sawAny = false;
                    break;
                default:
                    field.Append(c);
                    sawAny = true;
                    break;
            }
        }
        if (sawAny || row.Count > 0)
        {
            row.Add(field.ToString());
            yield return row;
        }
    }

    /// <summary>
    /// 单元格转文本，规则对齐 Python 侧 <c>str(v).strip()</c>：
    /// 整数不带小数点、布尔用 True/False、日期用 yyyy-MM-dd HH:mm:ss。
    /// </summary>
    private static string CellText(IXLCell cell)
    {
        var v = cell.Value;
        if (v.IsBlank) return "";
        if (v.IsText) return v.GetText().Trim();
        if (v.IsBoolean) return v.GetBoolean() ? "True" : "False";
        if (v.IsNumber)
        {
            var d = v.GetNumber();
            if (Math.Abs(d - Math.Floor(d)) < 1e-10 && Math.Abs(d) < 9.2e18)
                return ((long)d).ToString(CultureInfo.InvariantCulture);
            return d.ToString("R", CultureInfo.InvariantCulture);
        }
        if (v.IsDateTime) return v.GetDateTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        if (v.IsTimeSpan)
        {
            var t = v.GetTimeSpan();
            return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        }
        return v.ToString().Trim();
    }

    /// <summary>写 xlsx：表头加粗 + 浅底色、首行冻结、列宽自适应（对应 openpyxl 版 write_xlsx）。</summary>
    public static string WriteXlsx(string path, IReadOnlyList<IReadOnlyList<string>> rows,
        string sheetName = "Sheet1", IReadOnlyList<double>? widths = null, IEnumerable<int>? wrapCols = null)
    {
        var wrap = wrapCols is null ? new HashSet<int>() : new HashSet<int>(wrapCols);
        var name = sheetName.Length > 31 ? sheetName[..31] : sheetName;
        if (name.Length == 0) name = "Sheet1";

        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet(name);
        for (var ri = 0; ri < rows.Count; ri++)
        {
            var row = rows[ri];
            for (var ci = 0; ci < row.Count; ci++)
            {
                var cell = ws.Cell(ri + 1, ci + 1);
                cell.Value = row[ci] ?? "";
                cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
                if (wrap.Contains(ci)) cell.Style.Alignment.WrapText = true;
                if (ri == 0)
                {
                    cell.Style.Font.Bold = true;
                    cell.Style.Fill.PatternType = XLFillPatternValues.Solid;
                    cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#EEF2F7");
                }
            }
        }

        if (widths is { Count: > 0 })
        {
            for (var i = 0; i < widths.Count; i++) ws.Column(i + 1).Width = widths[i];
        }
        else
        {
            var ncol = 1;
            foreach (var row in rows) ncol = Math.Max(ncol, row.Count);
            for (var ci = 1; ci <= ncol; ci++)
            {
                var longest = 8.0;
                for (var ri = 0; ri < Math.Min(rows.Count, 400); ri++)
                {
                    var row = rows[ri];
                    if (ci > row.Count) continue;
                    var text = row[ci - 1] ?? "";
                    longest = Math.Max(longest, Math.Min(text.Length + 2, 50));
                }
                ws.Column(ci).Width = longest;
            }
        }
        ws.SheetView.FreezeRows(1);
        wb.SaveAs(path);
        return path;
    }

    /// <summary>写 CSV：UTF-8 带 BOM（Excel 直接打开不乱码），行尾 CRLF。</summary>
    public static string WriteCsv(string path, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var sb = new StringBuilder();
        foreach (var row in rows)
        {
            for (var i = 0; i < row.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(CsvField(row[i] ?? ""));
            }
            sb.Append("\r\n");
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        return path;
    }

    private static string CsvField(string s)
    {
        if (s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }
}

/// <summary>兑换码表：第一行是表头，其余每行一个兑换码。</summary>
public sealed class RedeemSheet
{
    public List<List<string>> Rows { get; }
    public int CodeCol { get; }
    public int StatusCol { get; }

    public RedeemSheet(IEnumerable<IEnumerable<string>>? rows, int codeCol = 0, int statusCol = 1)
    {
        Rows = rows?.Select(r => r.ToList()).ToList() ?? new List<List<string>>();
        CodeCol = codeCol;
        StatusCol = statusCol;
        if (Rows.Count > 0) Normalise();
    }

    private void Normalise()
    {
        var head = Rows[0];
        while (head.Count < 2) head.Add("");
        if (head[0].Trim().Length == 0) head[0] = "兑换码";
        if (head[1].Trim().Length == 0) head[1] = "状态";
        for (var i = 1; i < Rows.Count; i++)
        {
            var row = Rows[i];
            while (row.Count < head.Count) row.Add("");
        }
    }

    public List<string> Headers => Rows.Count > 0 ? Rows[0] : new List<string>();

    public int DataRows => Math.Max(0, Rows.Count - 1);

    public string Code(int i)
    {
        var idx = i + 1;
        if (idx < 0 || idx >= Rows.Count) return "";
        var row = Rows[idx];
        if (CodeCol < 0 || CodeCol >= row.Count) return "";
        return (row[CodeCol] ?? "").Trim();
    }

    public void SetStatus(int i, string value)
    {
        var row = Rows[i + 1];
        while (row.Count <= StatusCol) row.Add("");
        row[StatusCol] = value;
    }
}

/// <summary>
/// 常驻的持久化浏览器会话，供界面反复调用（登录态留在 profile 里）。
/// 所有浏览器操作串行执行（Python 侧靠单个 asyncio 线程保序，这里用信号量）。
/// </summary>
public sealed class ToolboxSession
{
    private IBrowserContext? _ctx;
    private readonly Func<string> _profileDir;
    private readonly string _label;
    private readonly Func<bool> _headless;
    private readonly SemaphoreSlim _op = new(1, 1);
    private readonly SemaphoreSlim _launch = new(1, 1);

    public ToolboxSession() : this(Toolbox.ProfileDir, "全能助手") { }

    internal ToolboxSession(Func<string> profileDir, string label, Func<bool>? headless = null)
    {
        _profileDir = profileDir;
        _label = label;
        _headless = headless ?? (() => false);
    }

    public bool Opened => _ctx is not null;

    private async Task<T> SerialAsync<T>(Func<Task<T>> fn)
    {
        await _op.WaitAsync().ConfigureAwait(false);
        try { return await fn().ConfigureAwait(false); }
        finally { _op.Release(); }
    }

    // ------------------------------------------------------------ 生命周期
    private async Task<IBrowserContext> EnsureAsync()
    {
        if (_ctx is not null)
        {
            try
            {
                _ = _ctx.Pages;      // 已关闭的上下文会抛错
                return _ctx;
            }
            catch (Exception) { _ctx = null; }
        }
        await _launch.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_ctx is not null) return _ctx;
            _ctx = await Browser.LaunchPersistentAsync(_profileDir(), headless: _headless(),
                viewportWidth: 1440, viewportHeight: 900, acceptDownloads: true).ConfigureAwait(false);
            var context = _ctx;
            context.Close += (_, _) => { if (ReferenceEquals(_ctx, context)) _ctx = null; };
            Store.Log($"[{_label}] 已启动浏览器（登录态会保存，下次不用重复登录）");
            return _ctx;
        }
        finally { _launch.Release(); }
    }

    private async Task<List<IPage>> PagesAsync()
    {
        var ctx = await EnsureAsync().ConfigureAwait(false);
        var pages = ctx.Pages.Where(p => !p.IsClosed).ToList();
        if (pages.Count == 0) pages.Add(await ctx.NewPageAsync().ConfigureAwait(false));
        return pages;
    }

    private async Task<IPage> PageAsync(string? wantSite = null)
    {
        var pages = await PagesAsync().ConfigureAwait(false);
        if (!string.IsNullOrEmpty(wantSite))
        {
            foreach (var p in pages)
            {
                if (Toolbox.ClassifySite(p.Url ?? "") != wantSite) continue;
                await p.BringToFrontAsync().ConfigureAwait(false);
                return p;
            }
        }
        var page = pages[^1];
        try { await page.BringToFrontAsync().ConfigureAwait(false); } catch { /* 窗口已关 */ }
        return page;
    }

    /// <summary>
    /// 在串行窗口里拿一个页面给调用方连续操作。业务实现放在 ToolboxTasks，
    /// 这里只提供「页面选择 + 工具脚本注入 + 保序」这层通用支撑。
    /// </summary>
    internal Task<T> RunWithPageAsync<T>(Func<IPage, Task<T>> fn, string? wantSite = null, bool inject = false)
        => SerialAsync(async () =>
        {
            var page = await PageAsync(wantSite).ConfigureAwait(false);
            if (inject) await InjectAsync(page).ConfigureAwait(false);
            return await fn(page).ConfigureAwait(false);
        });

    internal Task<T> RunWithContextAsync<T>(Func<IBrowserContext, Task<T>> fn)
        => SerialAsync(async () => await fn(await EnsureAsync().ConfigureAwait(false)).ConfigureAwait(false));

    internal static async Task InjectAsync(IPage page)
    {
        bool ready;
        try
        {
            ready = await page.EvaluateAsync<bool>("() => !!(window.__U && window.__U.__v === 3)")
                .ConfigureAwait(false);
        }
        catch (Exception) { ready = false; }
        if (!ready) await page.EvaluateAsync(ToolboxJs.Js).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ 对外 API
    public Task<JsonObject> OpenAsync(string url = "")
        => SerialAsync(async () =>
        {
            var ctx = await EnsureAsync().ConfigureAwait(false);
            url = (url ?? "").Trim();
            if (url.Length == 0)
            {
                var pages = await PagesAsync().ConfigureAwait(false);
                var last = pages[^1];
                await last.BringToFrontAsync().ConfigureAwait(false);
                return new JsonObject { ["url"] = last.Url, ["site"] = Toolbox.ClassifySite(last.Url) };
            }

            string host;
            try { host = new Uri(url).Authority.ToLowerInvariant(); }
            catch (Exception) { host = ""; }

            foreach (var p in await PagesAsync().ConfigureAwait(false))
            {
                bool same;
                try { same = host.Length > 0 && (p.Url ?? "").ToLowerInvariant().Contains(host); }
                catch (Exception) { same = false; }
                if (!same) continue;
                await p.GotoAsync(url, new PageGotoOptions
                {
                    WaitUntil = WaitUntilState.DOMContentLoaded,
                    Timeout = 60000,
                }).ConfigureAwait(false);
                await p.BringToFrontAsync().ConfigureAwait(false);
                return new JsonObject { ["url"] = p.Url, ["site"] = Toolbox.ClassifySite(p.Url ?? "") };
            }

            var page = await ctx.NewPageAsync().ConfigureAwait(false);
            await page.GotoAsync(url, new PageGotoOptions
            {
                WaitUntil = WaitUntilState.DOMContentLoaded,
                Timeout = 60000,
            }).ConfigureAwait(false);
            await page.BringToFrontAsync().ConfigureAwait(false);
            return new JsonObject { ["url"] = page.Url, ["site"] = Toolbox.ClassifySite(page.Url) };
        });

    public Task<JsonObject> StatusAsync()
        => SerialAsync(async () =>
        {
            if (_ctx is null) return Closed();
            try
            {
                var pages = await PagesAsync().ConfigureAwait(false);
                var page = pages[^1];
                return new JsonObject
                {
                    ["open"] = true,
                    ["url"] = page.Url,
                    ["site"] = Toolbox.ClassifySite(page.Url),
                    ["title"] = await page.TitleAsync().ConfigureAwait(false),
                };
            }
            catch (Exception) { return Closed(); }
        });

    private static JsonObject Closed()
        => new() { ["open"] = false, ["url"] = "", ["site"] = "", ["title"] = "" };

    public async Task CloseAsync()
    {
        await SerialAsync(async () =>
        {
            if (_ctx is not null)
            {
                try { await _ctx.CloseAsync().ConfigureAwait(false); } catch { /* 已关 */ }
                _ctx = null;
                Store.Log($"[{_label}] 浏览器已关闭");
            }
            return true;
        }).ConfigureAwait(false);
    }

    /// <summary>进程退出时收尾（不抛错）。</summary>
    public void Shutdown()
    {
        try { CloseAsync().GetAwaiter().GetResult(); } catch { /* 进程已在退出 */ }
    }

}
