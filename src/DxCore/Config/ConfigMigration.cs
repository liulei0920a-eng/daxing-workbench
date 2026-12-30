using System.Text.Json.Nodes;

namespace DxCore.Config;

/// <summary>
/// 配置结构迁移。老配置（没有 _schema_version）读上来先补结构、再逐版本升级，
/// 升完把版本号写回。这样以后再加字段，只要在 <see cref="Steps"/> 里补一步，
/// 不用再写「判断某节是不是对象、不是就回默认」这种散落的补丁。
///
/// 设计约束：
///   * 只补不删 —— 已删除功能留下的旧键原样保留，回滚版本时还能用；
///   * 幂等 —— 同一份配置跑两遍结果一样；
///   * 迁移前由 Store 备份，出问题用户能拿回原文件。
/// </summary>
public static class ConfigMigration
{
    /// <summary>配置里存版本号的键。带下划线，避免和业务字段撞名。</summary>
    public const string VersionKey = "_schema_version";

    /// <summary>一步迁移：from → from+1。</summary>
    private sealed record Step(int From, string Title, Action<JsonObject> Apply);

    private static readonly Step[] Steps =
    {
        new(0, "补全缺失的配置节（0.9.x → 1.x 的老配置）", cfg =>
        {
            // 老配置可能整个缺某一节，也可能把某节写成了数组/null。
            // core 的键在顶层，不能建 cfg["core"] —— 建了就是一个没人读的垃圾对象。
            foreach (var section in ConfigSchema.All)
            {
                if (section.Name == "core") continue;
                if (cfg[section.Name] is JsonObject) continue;
                cfg[section.Name] = section.Defaults.DeepClone();
            }
            if (cfg["accounts"] is not JsonArray) cfg["accounts"] = new JsonArray();

            // 子对象也补齐：gallery.ai 在很老的版本里是字符串
            if (cfg["gallery"] is JsonObject g)
            {
                if (g["ai"] is not JsonObject) g["ai"] = ConfigSchema.Find("gallery")!.Defaults["ai"]!.DeepClone();
                if (g["roots"] is not JsonArray) g["roots"] = new JsonArray();
                if (g["notes"] is not JsonObject) g["notes"] = new JsonObject();
                if (g["ui"] is not JsonObject) g["ui"] = new JsonObject { ["thumb"] = 128 };
            }
            if (cfg["shop"] is JsonObject s && s["keywords"] is not JsonArray)
                s["keywords"] = new JsonArray();
            if (cfg["ai"] is JsonObject a && a["models_cache"] is not JsonArray)
                a["models_cache"] = new JsonArray();
        }),

        new(1, "补 1.9.x 新增字段（toolbox 分页参数、AI 音频模型等）", cfg =>
        {
            Fill(cfg, "toolbox", ("page_size", 20), ("last_dir", ""), ("delay", 800),
                ("url", "https://www.588ku.com/"));
            Fill(cfg, "ai", ("audio_model", ""), ("temperature", 0.7),
                ("system_prompt", "你是一个严谨、简洁的中文助手，回答尽量直接、可执行。"));
            if (cfg["gallery"] is JsonObject g && g["ai"] is JsonObject gai)
            {
                if (gai["size"] is null) gai["size"] = "800x800";
                if (gai["hint"] is null) gai["hint"] = "";
                if (gai["model"] is null) gai["model"] = "";
            }
        }),

        new(2, "清理 v2 平铺到顶层的字段（1.9.15 内测版引入，仅影响已升到 v2 的配置）", cfg =>
        {
            var coreKeys = ConfigSchema.Find("core")!.Fields
                .Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            coreKeys.Add("accounts");

            // 1) 顶层多出来的、属于其它节的字段（shop.username / toolbox.url …）
            var stray = new HashSet<string>(StringComparer.Ordinal);
            foreach (var section in ConfigSchema.All)
            {
                if (section.Name == "core") continue;
                if (cfg[section.Name] is not JsonObject) continue;   // 节本身没落盘就不动
                foreach (var field in section.Fields)
                    if (!coreKeys.Contains(field.Name)) stray.Add(field.Name);
            }
            foreach (var key in stray)
            {
                // 顶层同名的合法节（如 ai）不能删；core 的字段也不能删
                if (ConfigSchema.Find(key) is not null) continue;
                if (coreKeys.Contains(key)) continue;
                cfg.Remove(key);
            }

            // 2) cfg["core"]：v2 的迁移步骤误建，从来没有代码读它
            cfg.Remove("core");

            // 3) gallery.ai 的键被 Merge 混进了 AI 节（cfg.ai.model / size / hint）
            if (cfg["ai"] is JsonObject ai && cfg["gallery"] is JsonObject g
                && g["ai"] is JsonObject gai && ConfigSchema.Find("ai") is { } aiSection)
            {
                foreach (var key in gai.Select(kv => kv.Key).ToList())
                {
                    if (aiSection.Fields.All(f => f.Name != key)) ai.Remove(key);
                }
            }
        }),
        new(3, "添加可选云连接元数据；不切换存储格式、不存放密钥", cfg =>
        {
            if (cfg["cloud"] is not JsonObject) cfg["cloud"] = ConfigSchema.Find("cloud")!.Defaults.DeepClone();
        }),
        new(4, "添加独立业务数据库连接；关闭旧版资料同步", cfg =>
        {
            if (cfg["business"] is not JsonObject) cfg["business"] = ConfigSchema.Find("business")!.Defaults.DeepClone();
            if (cfg["cloud"] is JsonObject legacy) legacy["local_only"] = true;
        }),
        new(5, "添加图文同步偏好", cfg =>
        {
            if (cfg["xiumi"] is not JsonObject) cfg["xiumi"] = ConfigSchema.Find("xiumi")!.Defaults.DeepClone();
        }),
        new(6, "添加秀米账号与网站后台凭据", cfg =>
        {
            if (cfg["xiumi"] is not JsonObject) cfg["xiumi"] = ConfigSchema.Find("xiumi")!.Defaults.DeepClone();
            Fill(cfg, "xiumi", ("portalUsername", ""), ("portalPassword", ""), ("portalLang", "zh"),
                ("headless", false), ("accounts", new JsonArray()));
        }),
        new(7, "添加网站后台多账号列表，并将旧单账号配置迁入首条", cfg =>
        {
            if (cfg["xiumi"] is not JsonObject) cfg["xiumi"] = ConfigSchema.Find("xiumi")!.Defaults.DeepClone();
            var xiumi = cfg["xiumi"]!.AsObject();
            if (xiumi["portalAccounts"] is JsonArray) return;
            var list = new JsonArray();
            var portal = Text(xiumi["portal"]);
            var username = Text(xiumi["portalUsername"]);
            var password = Text(xiumi["portalPassword"]);
            var account = Text(xiumi["account"]);
            var category = Text(xiumi["category"]);
            var lang = Text(xiumi["portalLang"]) == "en" ? "en" : "zh";
            if (portal.Length > 0 || username.Length > 0 || password.Length > 0 ||
                account.Length > 0 || category.Length > 0 || lang == "en")
            {
                list.Add(new JsonObject
                {
                    ["label"] = username.Length > 0 ? username : "默认网站",
                    ["portal"] = portal,
                    ["username"] = username,
                    ["password"] = password,
                    ["enabled"] = true,
                    ["lang"] = lang,
                    ["account"] = account,
                    ["category"] = category,
                });
            }
            xiumi["portalAccounts"] = list;
        }),
    };

    private static string Text(JsonNode? node)
        => node is JsonValue value && value.TryGetValue<string>(out var text) ? text.Trim() : "";

    /// <summary>只补缺失的键，已有值（包括用户特意设成空串）一律不动。</summary>
    private static void Fill(JsonObject cfg, string section, params (string Key, JsonNode? Value)[] fields)
    {
        if (cfg[section] is not JsonObject node)
        {
            cfg[section] = ConfigSchema.Find(section)?.Defaults.DeepClone() ?? new JsonObject();
            node = cfg[section]!.AsObject();
        }
        foreach (var (key, value) in fields)
        {
            if (node[key] is null) node[key] = value?.DeepClone();
        }
    }

    /// <summary>配置里的结构版本；没有该键视为 0（迁移前的老格式）。</summary>
    public static int VersionOf(JsonObject cfg)
    {
        if (cfg[VersionKey] is JsonValue v && v.TryGetValue<int>(out var n)) return n;
        if (cfg[VersionKey] is JsonValue l && l.TryGetValue<long>(out var ln)) return (int)ln;
        return 0;
    }

    /// <summary>
    /// 结构规整：把类型明显不对的容器拉回默认。每次读配置都跑，
    /// 不依赖版本号 —— 用户手工编辑把 gallery 写成数组、把 accounts 写成对象，
    /// 这种情况不该让界面拿到 null。
    /// </summary>
    public static void Normalize(JsonObject cfg)
    {
        foreach (var section in ConfigSchema.All)
        {
            if (cfg[section.Name] is JsonObject) continue;
            // core 的键在顶层，其余是子对象
            if (section.Name != "core")
                cfg[section.Name] = section.Defaults.DeepClone();
        }

        if (cfg["accounts"] is not JsonArray) cfg["accounts"] = new JsonArray();

        if (cfg["gallery"] is JsonObject g)
        {
            if (g["ai"] is not JsonObject)
                g["ai"] = ConfigSchema.Find("gallery")!.Defaults["ai"]!.DeepClone();
            if (g["roots"] is not JsonArray) g["roots"] = new JsonArray();
            if (g["notes"] is not JsonObject) g["notes"] = new JsonObject();
            if (g["ui"] is not JsonObject) g["ui"] = new JsonObject { ["thumb"] = 128 };
        }
        if (cfg["shop"] is JsonObject s && s["keywords"] is not JsonArray)
            s["keywords"] = new JsonArray();
        if (cfg["ai"] is JsonObject a && a["models_cache"] is not JsonArray)
            a["models_cache"] = new JsonArray();
    }

    /// <summary>
    /// 把配置升到当前版本。返回执行过的步骤说明；空列表表示本来就是最新结构。
    /// 不负责写盘 —— 调用方（Store.LoadConfig）决定是否备份与保存。
    /// </summary>
    public static List<string> Upgrade(JsonObject cfg, out int from)
    {
        from = VersionOf(cfg);
        var applied = new List<string>();
        if (from >= ConfigSchema.Version)
        {
            cfg[VersionKey] = ConfigSchema.Version;
            return applied;
        }

        foreach (var step in Steps.OrderBy(s => s.From))
        {
            if (step.From < from) continue;
            try
            {
                step.Apply(cfg);
                applied.Add($"v{step.From}→v{step.From + 1}：{step.Title}");
            }
            catch (Exception e)
            {
                // 单步失败不阻断：宁可少补一个字段，也不能让程序起不来
                applied.Add($"v{step.From}→v{step.From + 1} 失败（已跳过）：{e.Message}");
            }
        }

        cfg[VersionKey] = ConfigSchema.Version;
        return applied;
    }
}
