using System.Text.Json.Nodes;

namespace DxCore.Checkin;

/// <summary>
/// 打卡设置的读写。只碰配置本身：
///   * <see cref="View"/>  —— 前端拿到的视图（账号只回 password_set，密文不出内核）；
///   * <see cref="Apply"/> —— 把界面传的设置合并进配置对象（只改内存）。
/// 落盘与建计划任务由 <see cref="CheckinModule"/> 编排，这里不碰文件也不碰 schtasks。
/// </summary>
internal static class CheckinConfig
{
    /// <summary>设置页能改的键。白名单之外的字段（accounts / ai / shop…）保存时一律不动。</summary>
    private static readonly string[] EditableKeys =
    {
        "enabled", "hour", "minute", "headless", "max_captcha_retry", "startup_checkin",
    };

    public static JsonObject View(JsonObject cfg)
    {
        var settings = new JsonObject
        {
            ["enabled"] = JsonHelp.Flag(cfg["enabled"], true),
            ["hour"] = JsonHelp.Int(cfg["hour"], 9),
            ["minute"] = JsonHelp.Int(cfg["minute"], 0),
            ["headless"] = JsonHelp.Flag(cfg["headless"], true),
            ["max_captcha_retry"] = JsonHelp.Int(cfg["max_captcha_retry"], 8),
            ["startup_checkin"] = JsonHelp.Flag(cfg["startup_checkin"], true),
        };

        var accounts = new JsonArray();
        if (cfg["accounts"] is JsonArray arr)
        {
            foreach (var a in arr)
            {
                if (a is not JsonObject ao) continue;
                accounts.Add(new JsonObject
                {
                    ["label"] = JsonHelp.Str(ao, "label"),
                    ["username"] = JsonHelp.Str(ao, "username"),
                    ["enabled"] = JsonHelp.Flag(ao["enabled"], true),
                    ["password_set"] = JsonHelp.Str(ao, "password").Length > 0,
                });
            }
        }

        string sched;
        try { sched = Scheduler.ScheduleText(Scheduler.TaskStatus()); }
        catch (Exception e) { sched = $"读取计划任务失败：{e.Message}"; }

        return new JsonObject
        {
            ["settings"] = settings,
            ["accounts"] = accounts,
            ["schedule"] = sched,
            ["state"] = Store.LoadState().DeepClone(),
            ["ocr_ok"] = Captcha.Available(),
            // .NET 内核自带 OCR，不需要源码模式的 pip 自动安装
            ["ocr_installing"] = false,
            ["log_path"] = Store.LogPath(),
            ["data_dir"] = Store.AppDir(),
        };
    }

    /// <summary>
    /// 把界面传来的 settings / accounts 合并进 cfg（只改内存，不落盘）。
    /// 账号按 username 对齐：前端拿不到密文，所以空密码表示「沿用本机已保存的」。
    /// 数值字段统一 clamp，防止前端传 99 点进计划任务。
    /// </summary>
    public static void Apply(JsonObject cfg, JsonNode? settingsNode, JsonNode? accountsNode)
    {
        var settings = settingsNode as JsonObject ?? new JsonObject();

        var oldByUser = new Dictionary<string, JsonObject>();
        if (cfg["accounts"] is JsonArray old)
        {
            foreach (var a in old)
            {
                if (a is not JsonObject ao) continue;
                var u = JsonHelp.Str(ao, "username");
                if (u.Length > 0) oldByUser[u] = ao;
            }
        }

        if (accountsNode is JsonArray accounts)
        {
            var clean = new JsonArray();
            foreach (var a in accounts)
            {
                if (a is not JsonObject ao) continue;
                var username = JsonHelp.Str(ao, "username").Trim();
                if (username.Length == 0) throw new ArgumentException("账号不能为空");
                var prev = oldByUser.TryGetValue(username, out var p) ? p : new JsonObject();
                var entry = new JsonObject
                {
                    ["label"] = JsonHelp.Str(ao, "label").Trim() is { Length: > 0 } l ? l : username,
                    ["username"] = username,
                    ["enabled"] = JsonHelp.Flag(ao["enabled"], true),
                    // 前端拿不到密文：空密码 = 沿用本机已保存的
                    ["password"] = JsonHelp.Str(prev, "password"),
                };
                var fresh = JsonHelp.Str(ao, "password");
                if (fresh.Length > 0) entry["password"] = Store.Encrypt(fresh);
                clean.Add(entry);
            }
            cfg["accounts"] = clean;
        }

        foreach (var key in EditableKeys)
        {
            if (settings.TryGetPropertyValue(key, out var v)) cfg[key] = v?.DeepClone();
        }
        cfg["hour"] = JsonHelp.Clamp(JsonHelp.Int(cfg["hour"], 9), 0, 23);
        cfg["minute"] = JsonHelp.Clamp(JsonHelp.Int(cfg["minute"], 0), 0, 59);
        cfg["max_captcha_retry"] = JsonHelp.Clamp(JsonHelp.Int(cfg["max_captcha_retry"], 8), 1, 30);
    }
}
