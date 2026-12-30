using System.Diagnostics;
using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Shop;

// ---------------------------------------------------------------- 请求契约

/// <summary>
/// shop.save：password 传空串表示沿用本机已保存的密文；keywords 传 null 表示不改。
///
/// 数值 / 布尔四个字段刻意用 JsonNode 接：界面从文本框取值，可能传 "abc" 这种脏数据，
/// 老接口的做法是「这一个字段跳过、其余照存」。写成 int? 会让整次保存报 invalid_arg，
/// 用户改个输出目录都会失败。取值处逐个 TryGetValue，非法就保持原值。
/// </summary>
public sealed record ShopSaveRequest(
    string? Username,
    string? Password,
    string?[]? Keywords,
    string? OutputDir,
    JsonNode? BatchSize,
    JsonNode? BatchGap,
    JsonNode? ClickImage,
    JsonNode? Headless);

/// <summary>shop.probe：keyword 为空时回落配置里的第一个关键词。</summary>
public sealed record ShopProbeRequest(string? Keyword);

/// <summary>
/// shop.* —— 商品图下载（商战网络，两端都注册）。
///
/// 分工：
///   * <see cref="ShopSettings"/> —— shop 节的读写；
///   * <see cref="ShopJobs"/>     —— 下载 / 诊断 / 手动登录三个长任务。
///
/// 页面级动作全在 <see cref="Shop"/>（Playwright），本类只管协议与前置校验。
/// </summary>
public sealed class ShopModule : IDxModule
{
    private readonly ShopSettings _settings;
    private readonly ITaskRunner _tasks;
    private int _browserBusy;

    private JsonObject StartBrowserJob(string name, Func<Job, JsonNode?> work)
    {
        if (Interlocked.CompareExchange(ref _browserBusy, 1, 0) != 0)
            throw RpcException.Busy("商品下载、登录或诊断正在运行，请先结束当前任务");
        try
        {
            return _tasks.Start(name, job =>
            {
                try { job.Check(); return work(job); }
                finally { Volatile.Write(ref _browserBusy, 0); }
            });
        }
        catch { Volatile.Write(ref _browserBusy, 0); throw; }
    }

    public ShopModule(IConfigStore config, ITaskRunner tasks)
    {
        _settings = new ShopSettings(config);
        _tasks = tasks;
    }

    public string Name => "shop";

    public void Register(IRpcMap map)
    {
        map.Handle<EmptyRequest, ShopViewResponse>("shop.get", _ => RpcDto.Read<ShopViewResponse>(_settings.View()));
        map.Handle<ShopSaveRequest, ShopViewResponse>("shop.save", r => RpcDto.Read<ShopViewResponse>(_settings.Save(r)));

        map.HandleJob<EmptyRequest>("shop.run", _ => Run());
        map.Handle<EmptyRequest, OkResponse>("shop.stop", _ => RpcDto.Read<OkResponse>(Stop()));
        map.HandleJob<ShopProbeRequest>("shop.probe", r => Probe(r.Keyword ?? ""));
        map.HandleJob<EmptyRequest>("shop.manualLogin",
            _ => StartBrowserJob("shop-login", job => ShopJobs.ManualLogin(job)));

        map.Handle<EmptyRequest, PathOpenedResponse>("shop.openOutput", _ => RpcDto.Read<PathOpenedResponse>(OpenOutput()));
        map.Handle<EmptyRequest, PathOpenedResponse>("shop.openDebug", _ => RpcDto.Read<PathOpenedResponse>(OpenDebug()));
    }

    /// <summary>
    /// 批量下载。关键词和输出目录缺一个就在起任务前报错，
    /// 免得用户看到浏览器打开又关掉、什么都没下。
    /// </summary>
    private JsonObject Run()
    {
        var cfg = _settings.Current();
        if (cfg["keywords"] is not JsonArray kws || kws.Count == 0)
            throw new ArgumentException("请先填写至少一个产品关键词");
        if (AiApp.Str(cfg["output_dir"]).Length == 0)
            throw new ArgumentException("请先选择输出文件夹");

        return StartBrowserJob("shop-run", job => ShopJobs.Run(cfg, job));
    }

    /// <summary>当前批次结束后退出（不硬杀进程，让已下载的图能正常落盘）。</summary>
    private static JsonObject Stop()
    {
        ShopScraper.RequestStop();
        Store.Log("[商战] 用户请求停止，当前批次结束后退出");
        return new JsonObject { ["ok"] = true };
    }

    private JsonObject Probe(string keyword)
    {
        var cfg = _settings.Current();
        return StartBrowserJob("shop-probe", job => ShopJobs.Probe(keyword, cfg, job));
    }

    /// <summary>打开输出目录，没配就落到默认目录（与 Python str(Path(...)) 对齐）。</summary>
    private JsonObject OpenOutput()
    {
        var d = AiApp.Str(_settings.Current()["output_dir"]);
        if (d.Length == 0) d = ShopSettings.DefaultOut();
        d = ShopScraper.NormalisePath(d);
        Directory.CreateDirectory(d);
        Process.Start(new ProcessStartInfo(d) { UseShellExecute = true });
        return new JsonObject { ["ok"] = true, ["path"] = d };
    }

    /// <summary>打开诊断目录（失败截图、页面快照都在这里）。</summary>
    private static JsonObject OpenDebug()
    {
        var d = ShopScraper.DebugDir();
        Directory.CreateDirectory(d);
        Process.Start(new ProcessStartInfo(d) { UseShellExecute = true });
        return new JsonObject { ["ok"] = true, ["path"] = d };
    }
}
