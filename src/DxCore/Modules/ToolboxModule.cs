using System.Text.Json.Nodes;
using DxCore.Capabilities;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Domains;

// ---------------------------------------------------------------- 请求契约
// 字段名即前端 JSON 参数名（大小写不敏感），可空表示「没传」。
// 传 null 与不传等价：save 这类「只写传入字段」的方法靠这一点区分「不改」和「改成空」。

/// <summary>toolbox.save：只写传入的字段。</summary>
public sealed record ToolboxSaveRequest(string? Url, int? Delay, int? PageSize, string? LastDir);

/// <summary>toolbox.open：url 为空表示「聚焦已有窗口」。</summary>
public sealed record ToolboxOpenRequest(string? Url, string? LastDir);

public sealed record ToolboxTestRequest(string? Kind);

/// <summary>带文件路径的方法（导入 / 导出）。</summary>
public sealed record ToolboxPathRequest(string Path);

/// <summary>toolbox.start：列号与间隔。</summary>
public sealed record ToolboxStartRequest(int? CodeCol, int? StatusCol, int? Delay);

/// <summary>toolbox.banfangScan：每页条数。</summary>
public sealed record ToolboxScanRequest(int? PageSize);

/// <summary>
/// 全能助手模块（P1 首个从 static 域迁到 IDxModule 的模块）。
///
/// 与老写法相比只变了三件事，业务代码逐行保持原样：
///   1. 状态（浏览器会话、兑换码表、闲鱼/半方结果）挂在实例上，不再是静态字段；
///   2. 浏览器操作走 <see cref="IBrowserCapability"/>，本模块不认识 Playwright；
///   3. 配置与任务通过 <see cref="IConfigStore"/> / <see cref="ITaskRunner"/> 注入。
/// </summary>
public sealed class ToolboxModule : IDxModule
{
    private readonly IBrowserCapability _browser;
    private readonly IConfigStore _config;
    private readonly ITaskRunner _tasks;
    private ToolboxTasks? _browserTasks;

    private RedeemSheet? _sheet;
    private string _sheetPath = "";
    private List<string>? _xyHeaders;
    private List<List<string>>? _xyRows;
    private List<string>? _bfHeaders;
    private List<List<string>>? _bfRows;

    public ToolboxModule(IBrowserCapability browser, IConfigStore config, ITaskRunner tasks)
    {
        _browser = browser;
        _config = config;
        _tasks = tasks;
    }

    public string Name => "toolbox";

    /// <summary>业务实现放在 ToolboxTasks，能力接口只提供生命周期与原语。</summary>
    private ToolboxTasks BrowserTasks => _browserTasks ??= new ToolboxTasks(_browser.Session());

    public void Register(IRpcMap map)
    {
        map.Handle<EmptyRequest, JsonObject>("toolbox.get", _ => Public());
        map.Handle<EmptyRequest, JsonObject>("toolbox.status", _ => Public());
        map.Handle<ToolboxSaveRequest, JsonObject>("toolbox.save", Save);
        map.HandleJob<ToolboxOpenRequest>("toolbox.open", Open);
        map.Handle<EmptyRequest, JsonObject>("toolbox.close", _ => Close());

        map.HandleJob<ToolboxTestRequest>("toolbox.test", Test);

        // --------------------------------------------------------- 兑换码
        map.Handle<ToolboxPathRequest, JsonObject>("toolbox.importTable", Import);
        map.HandleJob<ToolboxStartRequest>("toolbox.start", Start);
        map.Handle<ToolboxPathRequest, JsonObject>("toolbox.exportRedeem", ExportRedeem);

        // --------------------------------------------------------- 闲鱼
        map.HandleJob<EmptyRequest>("toolbox.xianyuScan", _ => XianyuScan());
        map.Handle<ToolboxPathRequest, JsonObject>("toolbox.xianyuExport", ExportXianyu);

        // --------------------------------------------------------- 半方数卡
        map.HandleJob<ToolboxScanRequest>("toolbox.banfangScan", BanfangScan);
        map.HandleJob<EmptyRequest>("toolbox.banfangStop", _ => BanfangStop());
        map.Handle<ToolboxPathRequest, JsonObject>("toolbox.banfangExport", ExportBanfang);
    }

    /// <summary>内核退出时关掉常驻浏览器。</summary>
    public void Shutdown() => _browser.Shutdown();

    // ------------------------------------------------------------ 浏览器
    private JsonObject Open(ToolboxOpenRequest req)
    {
        var url = (req.Url ?? "").Trim();
        if (url.Length > 0 &&
            !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            url = "https://" + url;
        var lastDir = req.LastDir ?? "";

        return _tasks.Start("toolbox-open", job =>
        {
            job.Check();
            job.Status("正在启动浏览器…（第一次会慢一点）");
            var res = _browser.OpenAsync(url).GetAwaiter().GetResult();
            if (url.Length > 0) SaveConfig(url: url, lastDir: lastDir);
            return res;
        });
    }

    private JsonObject Close()
    {
        _browser.CloseAsync().GetAwaiter().GetResult();
        return new JsonObject
        {
            ["ok"] = true,
            ["browser"] = new JsonObject
            {
                ["open"] = false, ["url"] = "", ["site"] = "", ["title"] = "",
            },
        };
    }

    private JsonObject Test(ToolboxTestRequest req)
    {
        var kind = req.Kind ?? "";
        return _tasks.Start("toolbox-test", job =>
        {
            job.Check();
            job.Status("正在检查页面元素…");
            return BrowserTasks.TestElementsAsync(kind).GetAwaiter().GetResult();
        });
    }

    // ------------------------------------------------------------ 兑换码
    private JsonObject Import(ToolboxPathRequest req)
    {
        var path = req.Path;
        if (path.Length == 0) throw new ArgumentException("缺少 path");

        var rows = Toolbox.ReadTable(path);
        if (rows.Count < 2) throw new ArgumentException("这个表里没有数据行（第一行当作表头）");

        var sheet = new RedeemSheet(rows);
        _sheet = sheet;
        _sheetPath = path;
        SaveConfig(lastDir: Path.GetDirectoryName(path) ?? "");
        Store.Log($"[全能助手] 已导入兑换码表：{path}（{sheet.DataRows} 条）");

        var idx = 1;
        for (var i = 0; i < sheet.Headers.Count; i++)
        {
            if (sheet.Headers[i].Contains("状态")) { idx = i; break; }
        }
        return new JsonObject
        {
            ["path"] = path,
            ["file"] = Path.GetFileName(path),
            ["headers"] = ToArray(sheet.Headers),
            ["rows"] = ToRows(sheet.Rows.Skip(1).Take(300)),
            ["total"] = sheet.DataRows,
            ["code_col"] = 0,
            ["status_col"] = Math.Min(Math.Max(idx, 0), Math.Max(0, sheet.Headers.Count - 1)),
        };
    }

    private JsonObject Start(ToolboxStartRequest req)
    {
        if (_sheet is null) throw new ArgumentException("先导入一个兑换码表");

        var codeCol = req.CodeCol ?? 0;
        var statusCol = req.StatusCol is > 0 ? req.StatusCol.Value : 1;   // 0 与兑换码列冲突，按老逻辑落到 1
        var delay = Pick(req.Delay, 800);

        var sheet = new RedeemSheet(_sheet.Rows, codeCol, statusCol);
        _sheet = sheet;
        var codes = new List<string>(sheet.DataRows);
        for (var i = 0; i < sheet.DataRows; i++) codes.Add(sheet.Code(i));
        if (codes.Count == 0) throw new ArgumentException("表里没有可查询的兑换码");

        return _tasks.Start("toolbox-redeem", job =>
        {
            job.Check();
            var res = BrowserTasks.QueryManyAsync(codes, delay,
                    (done, total, status) => job.Progress("query", done, total, status ?? ""),
                    () => job.Stopping)
                .GetAwaiter().GetResult();
            for (var i = 0; i < res.Count; i++) sheet.SetStatus(i, res[i].Status);
            var stopped = job.Stopping;
            var tally = new Dictionary<string, int>();
            foreach (var item in res)
            {
                var key = string.IsNullOrEmpty(item.Status) ? "空" : item.Status;
                tally[key] = tally.GetValueOrDefault(key) + 1;
            }
            var counts = new JsonObject();
            foreach (var kv in tally) counts[kv.Key] = kv.Value;
            return new JsonObject
            {
                ["stopped"] = stopped,
                ["done"] = res.Count,
                ["total"] = codes.Count,
                ["headers"] = ToArray(sheet.Headers),
                ["rows"] = ToRows(sheet.Rows.Skip(1).Take(300)),
                ["counts"] = counts,
                ["message"] = stopped ? $"已停止：完成 {res.Count} 条" : $"完成：共 {res.Count} 条",
            };
        });
    }

    private JsonObject ExportRedeem(ToolboxPathRequest req)
    {
        if (_sheet is null) throw new ArgumentException("没有可导出的表");
        var path = req.Path;
        if (path.Length == 0) throw new ArgumentException("缺少 path");

        Toolbox.WriteXlsx(path, _sheet.Rows, "兑换码");
        SaveConfig(lastDir: Path.GetDirectoryName(path) ?? "");
        Store.Log($"[全能助手] 导出兑换码表：{path}");
        return new JsonObject { ["ok"] = true, ["path"] = path };
    }

    // ------------------------------------------------------------ 闲鱼
    private JsonObject XianyuScan() => _tasks.Start("toolbox-xianyu", job =>
    {
        job.Check();
        job.Status("正在扫描闲鱼订单，会自动翻页…");
        var data = BrowserTasks.ScanXianyuAsync().GetAwaiter().GetResult();
        var headers = ToCells(data["headers"]);
        var rows = ToGrid(data["rows"]);
        _xyHeaders = headers;
        _xyRows = rows;
        return new JsonObject
        {
            ["headers"] = ToArray(headers),
            ["rows"] = ToRows(rows.Take(500)),
            ["total"] = rows.Count,
        };
    });

    private JsonObject ExportXianyu(ToolboxPathRequest req)
    {
        if (_xyHeaders is null || _xyRows is null) throw new ArgumentException("还没有扫描结果");
        var path = req.Path;
        if (path.Length == 0) throw new ArgumentException("缺少 path");

        var all = new List<IReadOnlyList<string>> { _xyHeaders };
        all.AddRange(_xyRows);
        Toolbox.WriteCsv(path, all);
        SaveConfig(lastDir: Path.GetDirectoryName(path) ?? "");
        Store.Log($"[全能助手] 导出闲鱼订单 {_xyRows.Count} 条：{path}");
        return new JsonObject { ["ok"] = true, ["path"] = path, ["rows"] = _xyRows.Count };
    }

    // ------------------------------------------------------------ 半方数卡
    private JsonObject BanfangScan(ToolboxScanRequest req)
    {
        var pageSize = Pick(req.PageSize, 20);
        return _tasks.Start("toolbox-banfang", job =>
        {
            job.Check();
            job.Status("正在启动扫描…");
            var res = BrowserTasks.BfStartAsync(pageSize).GetAwaiter().GetResult();
            if (res["ok"]?.GetValue<bool>() != true)
                throw new InvalidOperationException(AiApp.Str(res["msg"]) is { Length: > 0 } m ? m : "启动失败");

            JsonObject snap = new();
            while (true)
            {
                snap = BrowserTasks.BfSnapshotAsync().GetAwaiter().GetResult();
                job.Progress("scan", ToInt(snap["count"], 0), 0,
                    $"已扫 {ToInt(snap["pages"], 0)} 页 / {ToInt(snap["count"], 0)} 条");
                if (snap["done"]?.GetValue<bool>() == true || job.Stopping) break;
                Thread.Sleep(600);
            }
            if (snap["error"] is JsonValue ev && AiApp.Str(ev) is { Length: > 0 } err)
                throw new InvalidOperationException(err);
            if (job.Stopping && snap["done"]?.GetValue<bool>() != true)
                throw new JobCancelledException();

            var data = BrowserTasks.BfDataAsync().GetAwaiter().GetResult();
            var headers = ToCells(data["headers"]);
            var rows = ToGrid(data["rows"]);
            _bfHeaders = headers;
            _bfRows = rows;
            return new JsonObject
            {
                ["headers"] = ToArray(headers),
                ["rows"] = ToRows(rows.Take(500)),
                ["total"] = rows.Count,
            };
        });
    }

    private JsonObject BanfangStop() => _tasks.Start("toolbox-bf-stop", job =>
    {
        job.Check();
        try { BrowserTasks.BfStopAsync().GetAwaiter().GetResult(); }
        catch (Exception) { /* 页面已刷新等情况，忽略 */ }
        return new JsonObject { ["ok"] = true };
    });

    private JsonObject ExportBanfang(ToolboxPathRequest req)
    {
        if (_bfHeaders is null || _bfRows is null) throw new ArgumentException("还没有扫描结果");
        var path = req.Path;
        if (path.Length == 0) throw new ArgumentException("缺少 path");

        var all = new List<IReadOnlyList<string>> { _bfHeaders };
        all.AddRange(_bfRows);
        Toolbox.WriteXlsx(path, all, "数卡订单", null, Enumerable.Range(0, _bfHeaders.Count));
        SaveConfig(lastDir: Path.GetDirectoryName(path) ?? "");
        Store.Log($"[全能助手] 导出半方数卡订单 {_bfRows.Count} 条：{path}");
        return new JsonObject { ["ok"] = true, ["path"] = path, ["rows"] = _bfRows.Count };
    }

    // ------------------------------------------------------------ 内部
    /// <summary>只写传入的字段（前端会把三个输入框一起发过来）。</summary>
    private JsonObject Save(ToolboxSaveRequest req)
    {
        _config.Update(cfg =>
        {
            var tc = Cfg(cfg);

            if (req.Url is not null) tc["url"] = req.Url.Trim();
            if (req.Delay is not null) tc["delay"] = Math.Max(300, Pick(req.Delay, 800));
            if (req.PageSize is not null) tc["page_size"] = Pick(req.PageSize, 20);
            if (req.LastDir is not null) tc["last_dir"] = req.LastDir;

            cfg["toolbox"] = tc;
        });
        return new JsonObject { ["ok"] = true };
    }

    private JsonObject Cfg(JsonObject cfg) => cfg["toolbox"] as JsonObject ?? new JsonObject();

    /// <summary>只写传入的字段，其余保持原样（对应 Python 侧 rpc_toolbox._save）。</summary>
    private void SaveConfig(string? url = null, string? lastDir = null)
    {
        _config.Update(cfg =>
        {
            var tc = Cfg(cfg);
            if (url is not null) tc["url"] = url;
            if (lastDir is not null) tc["last_dir"] = lastDir;
            cfg["toolbox"] = tc;
        });
    }

    /// <summary>老逻辑把 0 当作「没传」；这里保持一致，避免界面清空输入框时跳到 0。</summary>
    private static int Pick(int? value, int fallback) => value is > 0 ? value.Value : fallback;

    private JsonObject Public()
    {
        var tc = Cfg(_config.Load());
        var status = new JsonObject { ["open"] = false, ["url"] = "", ["site"] = "", ["title"] = "" };
        try { status = _browser.StatusAsync().GetAwaiter().GetResult(); }
        catch (Exception e) { status["error"] = $"{e.GetType().Name}: {e.Message}"; }

        var urls = new JsonObject();
        foreach (var kv in Toolbox.DefaultUrls) urls[kv.Key] = kv.Value;
        var sites = new JsonObject();
        foreach (var kv in Toolbox.SiteNames) sites[kv.Key] = kv.Value;

        JsonNode? sheet = null;
        if (_sheet is not null)
        {
            sheet = new JsonObject
            {
                ["path"] = _sheetPath,
                ["rows"] = _sheet.DataRows,
                ["headers"] = ToArray(_sheet.Headers),
            };
        }

        var url = AiApp.Str(tc["url"]);
        return new JsonObject
        {
            ["url"] = url.Length > 0 ? url : Toolbox.DefaultUrls["redeem"],
            ["delay"] = ToIntOr(tc["delay"], 800),
            ["page_size"] = ToIntOr(tc["page_size"], 20),
            ["last_dir"] = AiApp.Str(tc["last_dir"]),
            ["browser"] = status,
            ["sheet"] = sheet,
            ["xianyu_ready"] = _xyRows is not null,
            ["banfang_ready"] = _bfRows is not null,
            ["default_urls"] = urls,
            ["sites"] = sites,
        };
    }

    private static int ToIntOr(JsonNode? n, int fallback)
        => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : fallback;

    /// <summary>页面脚本返回的数字可能是字符串，这里按老逻辑都兼容一遍。</summary>
    private static int ToInt(JsonNode? n, int fallback)
    {
        if (n is null) return fallback;
        if (n is not JsonValue v) throw new ArgumentException($"不是整数：{n}");
        try
        {
            if (v.TryGetValue<bool>(out var b)) return b ? 1 : fallback;
            if (v.TryGetValue<int>(out var i)) return i == 0 ? fallback : i;
            if (v.TryGetValue<double>(out var d)) return d == 0 ? fallback : (int)d;
            if (v.TryGetValue<long>(out var l)) return l == 0 ? fallback : (int)l;
        }
        catch (InvalidOperationException) { /* 非元素型节点，走字符串解析 */ }

        var s = AiApp.Str(v);
        if (s.Length == 0) return fallback;
        if (int.TryParse(s, out var parsed)) return parsed == 0 ? fallback : parsed;
        throw new ArgumentException($"不是整数：{s}");
    }

    private static JsonArray ToArray(IEnumerable<string> cells)
    {
        var arr = new JsonArray();
        foreach (var c in cells) arr.Add(c);
        return arr;
    }

    private static JsonArray ToRows(IEnumerable<IEnumerable<string>> rows)
    {
        var arr = new JsonArray();
        foreach (var r in rows) arr.Add(ToArray(r));
        return arr;
    }

    private static List<string> ToCells(JsonNode? n)
    {
        var outp = new List<string>();
        if (n is JsonArray arr)
        {
            foreach (var c in arr) outp.Add(AiApp.Str(c));
        }
        else if (n is not null)
        {
            outp.Add(AiApp.Str(n));
        }
        return outp;
    }

    private static List<List<string>> ToGrid(JsonNode? n)
    {
        var outp = new List<List<string>>();
        if (n is JsonArray arr)
        {
            foreach (var r in arr) outp.Add(ToCells(r));
        }
        return outp;
    }
}
