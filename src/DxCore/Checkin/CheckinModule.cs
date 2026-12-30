using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Checkin;

// ---------------------------------------------------------------- 请求契约
// 字段名即前端 JSON 参数名（大小写不敏感）；全部可空 = 老界面不传也不会被必填校验拦下。

/// <summary>checkin.save：settings 是设置页那几个开关，accounts 是整份账号列表（含明文新密码）。</summary>
public sealed record CheckinSaveRequest(JsonNode? Settings, JsonNode? Accounts);

/// <summary>checkin.run：headless 为 null 时按 false（手动测试要看得见浏览器）。</summary>
public sealed record CheckinRunRequest(bool? Headless);

/// <summary>
/// checkin.* —— 每日打卡（两端都注册）。
///
/// 这一域只负责「协议形状 + 编排 + 落盘」：
///   * <see cref="CheckinConfig"/> —— 设置视图与合并规则；
///   * <see cref="LoginFlow"/>     —— 登录、协议、验证码、弹窗；
///   * <see cref="SigninFlow"/>    —— 签到面板与结果判定；
///   * <see cref="CheckinRunner"/> —— 单账号 / 全量 / 命令行 / 诊断；
///   * <see cref="Captcha"/>       —— 验证码识别（ONNX）；
///   * <see cref="Scheduler"/>     —— 计划任务（schtasks / launchd）。
/// </summary>
public sealed class CheckinModule : IDxModule
{
    private readonly IConfigStore _config;
    private readonly ITaskRunner _tasks;

    public CheckinModule(IConfigStore config, ITaskRunner tasks)
    {
        _config = config;
        _tasks = tasks;
    }

    public string Name => "checkin";

    public void Register(IRpcMap map)
    {
        map.Handle<EmptyRequest, CheckinViewResponse>("checkin.get", _ => RpcDto.Read<CheckinViewResponse>(View()));
        map.Handle<CheckinSaveRequest, CheckinViewResponse>("checkin.save", r => RpcDto.Read<CheckinViewResponse>(Save(r)));
        map.HandleJob<CheckinRunRequest>("checkin.run", Run);
        map.Handle<EmptyRequest, JsonObject>("checkin.remind", _ => Remind());
    }

    private JsonObject View() => CheckinConfig.View(_config.Load());

    /// <summary>
    /// 启动自检（后台跑，不拖慢界面）：从 1.9.17 及更早版本升上来的机器，
    /// 计划任务还指着已被删掉的 DailyCheckin.exe，得按当前程序重建一次，
    /// 否则每天到点静默失败，用户以为还在打卡。
    /// </summary>
    public void Start()
    {
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try { if (Market.MarketStore.Current.Enabled("ai")) Scheduler.EnsureTaskTarget(_config.Load()); }
            catch (Exception e) { Store.Log($"checkin 启动自检失败：{e.GetType().Name}: {e.Message}"); }
        });
    }

    /// <summary>
    /// 保存设置：改配置 → 落盘 → 重建计划任务 → 回一份新视图。
    /// 计划任务失败不回滚配置（用户至少能看到「保存了但任务没建上」的提示）。
    /// </summary>
    private JsonObject Save(CheckinSaveRequest req)
    {
        var cfg = _config.Update(c => CheckinConfig.Apply(c, req.Settings, req.Accounts));
        Store.Log("打卡设置已保存（来自 Avalonia 界面）");

        var (ok, msg) = Scheduler.CreateTask(cfg);
        var result = CheckinConfig.View(cfg);
        result["ok"] = ok;
        result["message"] = msg;
        return result;
    }

    /// <summary>
    /// 手动跑一次打卡。没有启用账号时在起任务前就报错，
    /// 免得用户看到进度条空转一圈才收到「没有账号」。
    /// </summary>
    private JsonObject Run(CheckinRunRequest req)
    {
        var cfg = _config.Load();
        if (cfg["accounts"] is not JsonArray arr ||
            !arr.Any(a => a is JsonObject ao && JsonHelp.Flag(ao["enabled"], true)))
            throw new ArgumentException("没有启用的账号，先添加并启用一个账号");

        // 手动测试显示浏览器，方便看验证码识别过程
        var workCfg = cfg.DeepClone().AsObject();
        workCfg["headless"] = req.Headless ?? false;
        return _tasks.Start("checkin", job => CheckinRunner.RunAll(workCfg, job));
    }

    /// <summary>「今天已经打过了」的手动标记，只改状态不动配置。</summary>
    private static JsonObject Remind()
    {
        var st = Store.LoadState();
        st["last_success_date"] = DateTime.Now.ToString("yyyy-MM-dd");
        st["last_success_time"] = DateTime.Now.ToString("HH:mm:ss");
        Store.SaveState(st);
        return new JsonObject { ["state"] = st.DeepClone() };
    }
}
