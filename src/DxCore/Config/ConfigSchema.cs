using System.Text.Json;
using System.Text.Json.Nodes;
using DxCore.Contracts;

namespace DxCore.Config;

/// <summary>配置字段的类型。Secret 表示落盘前会用本机 DPAPI / AES 加密。</summary>
public enum ConfigFieldType
{
    String,
    Int,
    Number,
    Bool,
    Object,
    Array,
    Secret,
    Path,
}

/// <summary>
/// 一个配置字段的声明。二开者看这里就知道某节有哪些键、什么类型、默认值是什么，
/// 不用再翻 Store.DefaultConfig()。
/// </summary>
public sealed record ConfigField(
    string Name,
    ConfigFieldType Type,
    JsonNode? Default,
    string Description = "",
    bool Required = false,
    string[]? Choices = null);

/// <summary>
/// 一个配置节。Owner 是维护它的模块名 —— 「配置分片」指的是这个：
/// 代码上按模块切开，谁的功能谁声明，物理上仍然是同一个 config.json。
///
/// 为什么不真的拆成多个文件：Python 内核和老版本安装包都按单文件读，
/// 拆文件等于单方面改协议，老用户升上来会丢配置。
/// </summary>
public sealed record ConfigSection(
    string Name,
    string Owner,
    int Order,
    JsonObject Defaults,
    IReadOnlyList<ConfigField> Fields,
    string Description = "");

/// <summary>
/// 配置结构总表。三件事：
///   1. 默认值由各节拼出来（取代原来那个 65 行的 DefaultConfig）；
///   2. 给前端 / 二开者一份可读的结构（config.schema）；
///   3. 校验一份配置是否结构正确（config.validate）。
///
/// 注意：内置节全部在静态构造里登记，不依赖任何模块是否已启动 ——
/// 少登记一节，老用户升级就会丢那一节的配置，这个错犯不起。
/// </summary>
public static class ConfigSchema
{
    /// <summary>当前配置结构版本。改结构就 +1，并在 ConfigMigration 里补一步。</summary>
    public const int Version = 8;

    private static readonly List<ConfigSection> Sections = new();

    static ConfigSchema()
    {
        Register(new ConfigSection("cloud", "cloud", 80,
            new JsonObject { ["base_url"] = "", ["local_only"] = true, ["allow_http"] = false, ["device_id"] = "", ["server_id"] = "", ["team_name"] = "", ["last_sync"] = "", ["credential_generation"] = "" },
            new ConfigField[] { new("base_url", ConfigFieldType.String, "", "旧版资料连接地址（兼容历史配置）"), new("local_only", ConfigFieldType.Bool, true, "纯本地模式"), new("allow_http", ConfigFieldType.Bool, false, "显式允许开发环境 HTTP"), new("device_id", ConfigFieldType.String, ""), new("server_id", ConfigFieldType.String, ""), new("team_name", ConfigFieldType.String, ""), new("last_sync", ConfigFieldType.String, ""), new("credential_generation", ConfigFieldType.String, "") }, "历史配置保留，仅用于旧版回退"));

        Register(new ConfigSection("business", "business", 81,
            new JsonObject { ["host"] = "", ["port"] = 3306, ["database"] = "", ["username"] = "", ["tls"] = "verify" },
            new ConfigField[] { new("host", ConfigFieldType.String, ""), new("port", ConfigFieldType.Int, 3306), new("database", ConfigFieldType.String, ""), new("username", ConfigFieldType.String, ""), new("tls", ConfigFieldType.String, "verify") }, "远程业务数据库连接，密码独立保存在本机"));

        Register(new ConfigSection("xiumi", "xiumi", 82,
            new JsonObject { ["portal"] = "", ["account"] = "", ["category"] = "",
                ["portalUsername"] = "", ["portalPassword"] = "", ["portalLang"] = "zh",
                ["headless"] = false, ["accounts"] = new JsonArray(), ["portalAccounts"] = new JsonArray() },
            new ConfigField[] {
                new("portal", ConfigFieldType.String, "", "网站会员中心地址（兼容旧单账号配置）"),
                new("portalUsername", ConfigFieldType.String, "", "网站后台登录账号（兼容旧单账号配置）"),
                new("portalPassword", ConfigFieldType.Secret, "", "网站后台登录密码（兼容旧单账号配置，DPAPI 加密）"),
                new("portalLang", ConfigFieldType.String, "zh", "网站后台语言版本（兼容旧单账号配置）", false, new[] { "zh", "en" }),
                new("account", ConfigFieldType.String, "", "目标公众号名称（兼容旧单账号配置）"),
                new("category", ConfigFieldType.String, "", "默认网站文章分类（兼容旧单账号配置）"),
                new("headless", ConfigFieldType.Bool, false, "是否后台静默运行浏览器"),
                new("accounts", ConfigFieldType.Array, new JsonArray(), "秀米账号列表（密码单独加密）"),
                new("portalAccounts", ConfigFieldType.Array, new JsonArray(), "网站后台账号列表（每个账号独立语言、公众号、分类与加密密码）") }, "图文同步"));

        // ---------------------------------------------------------- core
        Register(new ConfigSection(
            "core", "core", 0,
            new JsonObject
            {
                ["enabled"] = true,
                ["hour"] = 9,
                ["minute"] = 0,
                ["headless"] = true,
                ["max_captcha_retry"] = 8,
                ["startup_checkin"] = true,
                ["show_log"] = false,
                ["accounts"] = new JsonArray(),
            },
            new ConfigField[]
            {
                new("enabled", ConfigFieldType.Bool, true, "是否启用定时打卡"),
                new("hour", ConfigFieldType.Int, 9, "定时打卡的小时（0-23）"),
                new("minute", ConfigFieldType.Int, 0, "定时打卡的分钟（0-59）"),
                new("headless", ConfigFieldType.Bool, true, "打卡时是否隐藏浏览器窗口"),
                new("max_captcha_retry", ConfigFieldType.Int, 8, "验证码最多重试次数"),
                new("startup_checkin", ConfigFieldType.Bool, true, "启动软件时补一次打卡"),
                new("show_log", ConfigFieldType.Bool, false, "界面是否默认展开日志"),
                new("accounts", ConfigFieldType.Array, new JsonArray(), "打卡账号列表"),
            },
            "打卡调度与账号，跨模块共用的顶层开关"));

        // ---------------------------------------------------------- shop
        Register(new ConfigSection(
            "shop", "shop", 10,
            new JsonObject
            {
                ["username"] = "",
                ["password"] = "",
                ["keywords"] = new JsonArray(),
                ["output_dir"] = "",
                ["batch_size"] = 3,
                ["batch_gap"] = 3,
                ["max_products"] = 0,
                ["per_keyword_folder"] = true,
                ["per_product_folder"] = false,
                ["click_image"] = true,
                ["headless"] = true,
            },
            new ConfigField[]
            {
                new("username", ConfigFieldType.String, "", "素材站账号"),
                new("password", ConfigFieldType.Secret, "", "素材站密码（DPAPI 加密）"),
                new("keywords", ConfigFieldType.Array, new JsonArray(), "抓取关键词列表"),
                new("output_dir", ConfigFieldType.Path, "", "图片保存目录，空表示用默认目录"),
                new("batch_size", ConfigFieldType.Int, 3, "每批处理多少个商品"),
                new("batch_gap", ConfigFieldType.Int, 3, "批次之间的间隔秒数"),
                new("max_products", ConfigFieldType.Int, 0, "最多抓多少个商品，0 表示不限"),
                new("per_keyword_folder", ConfigFieldType.Bool, true, "按关键词分文件夹"),
                new("per_product_folder", ConfigFieldType.Bool, false, "按商品分文件夹"),
                new("click_image", ConfigFieldType.Bool, true, "是否点开大图再保存"),
                new("headless", ConfigFieldType.Bool, true, "抓图时是否隐藏浏览器窗口"),
            },
            "商品图下载"));

        // ---------------------------------------------------------- gallery
        Register(new ConfigSection(
            "gallery", "gallery", 20,
            new JsonObject
            {
                ["roots"] = new JsonArray(),
                ["workspaces"] = new JsonArray(),
                ["notes"] = new JsonObject(),
                ["ui"] = new JsonObject { ["thumb"] = 128 },
                ["ai"] = new JsonObject
                {
                    ["model"] = "",
                    ["size"] = "800x800",
                    ["hint"] = "",
                },
            },
            new ConfigField[]
            {
                new("roots", ConfigFieldType.Array, new JsonArray(), "产品图根目录列表"),
                new("workspaces", ConfigFieldType.Array, new JsonArray(), "产品图工作区和显示顺序"),
                new("notes", ConfigFieldType.Object, new JsonObject(), "按文件路径记的备注"),
                new("ui", ConfigFieldType.Object, new JsonObject { ["thumb"] = 128 }, "界面偏好（缩略图尺寸等）"),
                new("ai", ConfigFieldType.Object,
                    new JsonObject { ["model"] = "", ["size"] = "800x800", ["hint"] = "" },
                    "产品图 AI 处理的模型与尺寸"),
            },
            "产品图管理"));

        // ---------------------------------------------------------- update
        Register(new ConfigSection(
            "update", "update", 30,
            new JsonObject
            {
                ["auto_check"] = true,
                ["repo"] = "ldaxing/daxing-workbench",
                ["token"] = "",
                ["skipped_version"] = "",
            },
            new ConfigField[]
            {
                new("auto_check", ConfigFieldType.Bool, true, "启动时自动检查更新"),
                new("repo", ConfigFieldType.String, "ldaxing/daxing-workbench", "Gitee 仓库（owner/name）"),
                new("token", ConfigFieldType.Secret, "", "Gitee 私人令牌（DPAPI 加密）"),
                new("skipped_version", ConfigFieldType.String, "", "用户选择跳过的版本号"),
            },
            "在线更新"));

        // ---------------------------------------------------------- ai
        Register(new ConfigSection(
            "ai", "ai", 40,
            new JsonObject
            {
                ["base"] = "https://api.lk888.ai/api",
                ["key"] = "",
                ["chat_model"] = "",
                ["image_model"] = "",
                ["video_model"] = "",
                ["audio_model"] = "",
                ["system_prompt"] = "你是一个严谨、简洁的中文助手，回答尽量直接、可执行。",
                ["temperature"] = 0.7,
                ["output_dir"] = "",
                ["models_cache"] = new JsonArray(),
                ["balance_text"] = "",
            },
            new ConfigField[]
            {
                new("base", ConfigFieldType.String, "https://api.lk888.ai/api", "接口地址"),
                new("key", ConfigFieldType.Secret, "", "API Key（DPAPI 加密）"),
                new("chat_model", ConfigFieldType.String, "", "默认对话模型"),
                new("image_model", ConfigFieldType.String, "", "默认出图模型"),
                new("video_model", ConfigFieldType.String, "", "默认视频模型"),
                new("audio_model", ConfigFieldType.String, "", "默认音频模型"),
                new("system_prompt", ConfigFieldType.String,
                    "你是一个严谨、简洁的中文助手，回答尽量直接、可执行。", "对话的默认系统提示"),
                new("temperature", ConfigFieldType.Number, 0.7, "采样温度（0-2）"),
                new("output_dir", ConfigFieldType.Path, "", "生成结果的保存目录"),
                new("models_cache", ConfigFieldType.Array, new JsonArray(), "模型列表缓存（不跨机器同步）"),
                new("balance_text", ConfigFieldType.String, "", "余额缓存（不跨机器同步）"),
            },
            "AI 应用"));

        // ---------------------------------------------------------- toolbox
        Register(new ConfigSection(
            "toolbox", "toolbox", 50,
            new JsonObject
            {
                ["url"] = "https://www.588ku.com/",
                ["delay"] = 800,
                ["page_size"] = 20,
                ["last_dir"] = "",
            },
            new ConfigField[]
            {
                new("url", ConfigFieldType.String, "https://www.588ku.com/", "默认站点地址"),
                new("delay", ConfigFieldType.Int, 800, "每页之间的等待毫秒数"),
                new("page_size", ConfigFieldType.Int, 20, "每页抓取条数"),
                new("last_dir", ConfigFieldType.Path, "", "上次导入表格的目录"),
            },
            "全能助手"));
    }

    public static IReadOnlyList<ConfigSection> All
        => Sections.OrderBy(s => s.Order).ThenBy(s => s.Name, StringComparer.Ordinal).ToList();

    public static ConfigSection? Find(string name)
        => Sections.FirstOrDefault(s => s.Name == name);

    /// <summary>
    /// 追加一个配置节（插件 / 定制版用）。同名节直接抛错，
    /// 避免插件悄悄改掉内置节的默认值。
    /// </summary>
    public static void Register(ConfigSection section)
    {
        if (section.Name.Length == 0) throw new ArgumentException("配置节名不能为空");
        if (Sections.Any(s => s.Name == section.Name))
            throw new InvalidOperationException($"配置节重复：{section.Name}");
        Sections.Add(section);
    }

    /// <summary>
    /// 拼出完整默认配置。键名、层级、默认值必须与 Python 侧 DEFAULT_CONFIG 完全一致，
    /// 否则老用户升上来会丢字段。
    ///
    /// 只有 core 节的键在顶层（enabled / hour / accounts …），其余节一律是嵌套对象。
    /// 这一点写错会把 shop.username 这类字段平铺到顶层，虽然不影响 Python 读取
    /// （它按 shop 对象取），但配置文件会被垃圾键污染，且 gallery.ai 会混进 cfg.ai。
    /// </summary>
    public static JsonObject Defaults()
    {
        var cfg = new JsonObject();
        foreach (var section in All)
        {
            if (section.Name == "core")
            {
                foreach (var kv in section.Defaults)
                    cfg[kv.Key] = kv.Value?.DeepClone();
            }
            else
            {
                cfg[section.Name] = section.Defaults.DeepClone();
            }
        }
        return cfg;
    }

    // ------------------------------------------------------------ 校验
    /// <summary>
    /// 检查一份配置的结构：节是否存在、字段类型是否对得上、未知键有多少。
    /// 返回人话描述，空列表表示没问题。未知键只提示不报错 ——
    /// 老版本配置里可能还留着已删除功能的字段，直接判错会让用户起不来。
    /// </summary>
    public static List<string> Validate(JsonObject cfg)
    {
        var problems = new List<string>();
        foreach (var section in All)
        {
            if (cfg[section.Name] is not JsonObject node)
            {
                if (section.Name != "core")
                    problems.Add($"缺少配置节 {section.Name}（应为对象）");
                continue;
            }
            foreach (var field in section.Fields)
            {
                if (field.Name == "accounts") continue;   // 顶层数组，单独处理
                if (node[field.Name] is null)
                {
                    if (field.Required) problems.Add($"{section.Name}.{field.Name} 是必填项，当前缺失");
                    continue;
                }
                if (!TypeMatches(node[field.Name]!, field.Type))
                    problems.Add($"{section.Name}.{field.Name} 应为 {TypeName(field.Type)}");
            }
        }
        if (cfg["accounts"] is not null and not JsonArray)
            problems.Add("accounts 应为数组");
        return problems;
    }

    private static bool TypeMatches(JsonNode node, ConfigFieldType type)
    {
        if (type == ConfigFieldType.Array) return node is JsonArray;
        if (type == ConfigFieldType.Object) return node is JsonObject;
        if (node is not JsonValue v) return false;

        var kind = v.GetValueKind();
        return type switch
        {
            // 注意：不能写 TryGetValue<long>。默认值是 JsonValue<int> 建的，
            // JsonValue<int> 只认 int，用 long 读会得到 false，误报「应为 int」。
            ConfigFieldType.Int or ConfigFieldType.Number => kind == JsonValueKind.Number,
            ConfigFieldType.Bool => kind is JsonValueKind.True or JsonValueKind.False,
            _ => kind is JsonValueKind.String or JsonValueKind.Null,
        };
    }

    private static string TypeName(ConfigFieldType type) => type switch
    {
        ConfigFieldType.Bool => "bool",
        ConfigFieldType.Int => "int",
        ConfigFieldType.Number => "number",
        ConfigFieldType.Array => "array",
        ConfigFieldType.Object => "object",
        _ => "string",
    };

    // ------------------------------------------------------------ 导出结构
    /// <summary>给 config.schema / 文档生成器用的结构描述。</summary>
    public static JsonObject BuildJson(string? section = null)
    {
        var arr = new JsonArray();
        foreach (var s in All)
        {
            if (section is { Length: > 0 } && !string.Equals(s.Name, section, StringComparison.Ordinal))
                continue;
            var fields = new JsonArray();
            foreach (var f in s.Fields)
            {
                var o = new JsonObject
                {
                    ["name"] = f.Name,
                    ["type"] = TypeName(f.Type),
                    ["required"] = f.Required,
                    ["description"] = f.Description,
                    ["default"] = f.Default?.DeepClone(),
                };
                if (f.Choices is { Length: > 0 }) o["choices"] = new JsonArray(f.Choices.Select(c => (JsonNode)c).ToArray());
                fields.Add(o);
            }
            arr.Add(new JsonObject
            {
                ["name"] = s.Name,
                ["owner"] = s.Owner,
                ["order"] = s.Order,
                ["description"] = s.Description,
                ["defaults"] = s.Defaults.DeepClone(),
                ["fields"] = fields,
            });
        }
        return new JsonObject
        {
            ["version"] = Version,
            ["count"] = arr.Count,
            ["sections"] = arr,
        };
    }
}
