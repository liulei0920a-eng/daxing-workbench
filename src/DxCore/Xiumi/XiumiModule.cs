using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Xiumi;

public sealed record XiumiAccountView(string Label, string Username, bool Enabled, bool PasswordSet);
public sealed record XiumiAccountInput(string? Label, string? Username, bool Enabled, string? Password);
public sealed record PortalAccountView(string Label, string Portal, string Username, bool Enabled,
    bool PasswordSet, string Lang, string Account, string Category);
public sealed record PortalAccountInput(string? Label, string? Portal, string? Username, bool Enabled,
    string? Password, string? Lang, string? Account, string? Category);
public sealed record XiumiSettings(string Portal, string Account, string Category,
    string PortalUsername = "", bool PortalPasswordSet = false, string PortalLang = "zh",
    bool Headless = false, IReadOnlyList<XiumiAccountView>? Accounts = null,
    IReadOnlyList<PortalAccountView>? PortalAccounts = null,
    string Message = "", bool Ok = true);
public sealed record XiumiSaveRequest(string? Portal, string? Account, string? Category,
    string? PortalUsername = null, string? PortalPassword = null, string? PortalLang = null,
    bool Headless = false, IReadOnlyList<XiumiAccountInput>? Accounts = null,
    IReadOnlyList<PortalAccountInput>? PortalAccounts = null);
public sealed record XiumiRequest(string Action, string? Query, string? ArticleUrl,
    string? Account, string? Portal, string? Title, string? Category, string? Block,
    string? LoginAccount = null, string? PortalLoginAccount = null, string? PortalLoginLabel = null);
public sealed record XiumiArticle(string Title, string Url);
public sealed record XiumiResult(string Message, IReadOnlyList<XiumiArticle>? Articles = null);
public sealed record XiumiTransferRequest(string? Path, bool IncludeSecrets = true);
public sealed record XiumiExportResult(string Path, bool IncludesSecrets, int Accounts, int PortalAccounts, long Bytes);
public sealed record XiumiImportPreview(string File, string ExportedAt, bool IncludesSecrets, int Accounts,
    int PortalAccounts, int MissingPasswords, IReadOnlyList<string>? Warnings = null);

public sealed class XiumiModule(IConfigStore config, ITaskRunner tasks, IXiumiWorkflow workflow) : IDxModule
{
    public XiumiModule(IConfigStore config, ITaskRunner tasks) : this(config,tasks,new XiumiWorkflow(config)) { }
    private const string TransferKind = "xiumi-settings";
    private const int TransferFormat = 1;

    public string Name => "xiumi";

    public void Register(IRpcMap map)
    {
        map.Handle<EmptyRequest, XiumiSettings>("xiumi.get", _ => Read());
        map.Handle<XiumiSaveRequest, XiumiSettings>("xiumi.save", Save);
        map.Handle<XiumiTransferRequest, XiumiExportResult>("xiumi.export", Export);
        map.Handle<XiumiTransferRequest, XiumiImportPreview>("xiumi.previewImport", PreviewImport);
        map.Handle<XiumiTransferRequest, XiumiSettings>("xiumi.import", Import);
        map.HandleJob<XiumiRequest>("xiumi.run", Run);
    }

    private JsonObject Run(XiumiRequest request)
    {
        if (request.Action is not ("openXiumi" or "search" or "openArticle" or "locateBlock" or "prepareSync" or
            "verifySync" or "openPortal" or "loginPortal" or "openNews" or "prepareImport" or "confirmImport" or
            "verifyImport" or "prepareCategory" or "close" or "closePortal" or "closeAll"))
            throw RpcException.Invalid("未知图文操作");
        return tasks.Start("xiumi-" + request.Action, job =>
        {
            job.Check();
            var result = workflow.RunAsync(request, job).GetAwaiter().GetResult();
            return JsonSerializer.SerializeToNode(result, RpcMap.Out);
        });
    }

    internal XiumiSettings Read()
    {
        var root = config.Load();
        var section = root["xiumi"] as JsonObject;
        return new XiumiSettings(
            AiApp.Str(section?["portal"]), AiApp.Str(section?["account"]), AiApp.Str(section?["category"]),
            AiApp.Str(section?["portalUsername"]),
            !string.IsNullOrWhiteSpace(AiApp.Str(section?["portalPassword"])),
            AiApp.Str(section?["portalLang"]) == "en" ? "en" : "zh",
            section?["headless"]?.GetValue<bool>() ?? false,
            ReadAccounts(section?["accounts"] as JsonArray),
            ReadPortalAccounts(section));
    }

    private static IReadOnlyList<XiumiAccountView> ReadAccounts(JsonArray? accounts)
    {
        var list = new List<XiumiAccountView>();
        if (accounts is null) return list;
        foreach (var node in accounts)
        {
            if (node is not JsonObject ao) continue;
            var username = AiApp.Str(ao["username"]).Trim();
            if (username.Length == 0) continue;
            var label = AiApp.Str(ao["label"]).Trim();
            list.Add(new XiumiAccountView(label.Length > 0 ? label : username, username,
                ao["enabled"] is null || ao["enabled"]!.GetValue<bool>(),
                !string.IsNullOrWhiteSpace(AiApp.Str(ao["password"]))));
        }
        return list;
    }

    private static IReadOnlyList<PortalAccountView> ReadPortalAccounts(JsonObject? section)
    {
        var list = new List<PortalAccountView>();
        if (section?["portalAccounts"] is JsonArray accounts)
        {
            foreach (var node in accounts)
            {
                if (node is not JsonObject ao) continue;
                var username = AiApp.Str(ao["username"]).Trim();
                if (username.Length == 0) continue;
                var label = AiApp.Str(ao["label"]).Trim();
                var lang = AiApp.Str(ao["lang"]) == "en" ? "en" : "zh";
                list.Add(new PortalAccountView(
                    label.Length > 0 ? label : username,
                    AiApp.Str(ao["portal"]).Trim(),
                    username,
                    ao["enabled"] is null || ao["enabled"]!.GetValue<bool>(),
                    !string.IsNullOrWhiteSpace(AiApp.Str(ao["password"])),
                    lang,
                    AiApp.Str(ao["account"]).Trim(),
                    AiApp.Str(ao["category"]).Trim()));
            }
            return list;
        }
        if (section is null) return list;
        var legacyPortal = AiApp.Str(section["portal"]).Trim();
        var legacyUser = AiApp.Str(section["portalUsername"]).Trim();
        var legacyPassword = AiApp.Str(section["portalPassword"]);
        var legacyAccount = AiApp.Str(section["account"]).Trim();
        var legacyCategory = AiApp.Str(section["category"]).Trim();
        var legacyLang = AiApp.Str(section["portalLang"]) == "en" ? "en" : "zh";
        if (legacyPortal.Length > 0 || legacyUser.Length > 0 || legacyPassword.Length > 0 ||
            legacyAccount.Length > 0 || legacyCategory.Length > 0 || legacyLang == "en")
        {
            list.Add(new PortalAccountView(
                legacyUser.Length > 0 ? legacyUser : "默认网站",
                legacyPortal, legacyUser, true, legacyPassword.Length > 0,
                legacyLang, legacyAccount, legacyCategory));
        }
        return list;
    }

    internal XiumiSettings Save(XiumiSaveRequest settings)
    {
        var account = settings.Account?.Trim() ?? "";
        var category = settings.Category?.Trim() ?? "";
        var inputs = settings.Accounts ?? Array.Empty<XiumiAccountInput>();
        ValidateXiumiAccounts(inputs);

        var portalPlans = BuildPortalPlans(settings);
        JsonObject? oldSection = null;
        config.Update(cfg =>
        {
            oldSection = cfg["xiumi"] as JsonObject;
            var oldPasswords = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (oldSection?["accounts"] is JsonArray oldAccounts)
            {
                foreach (var node in oldAccounts)
                    if (node is JsonObject ao && AiApp.Str(ao["username"]) is { Length: > 0 } u)
                        oldPasswords[u] = AiApp.Str(ao["password"]);
            }
            var savedAccounts = new JsonArray();
            foreach (var input in inputs)
            {
                var username = input.Username?.Trim() ?? "";
                var label = input.Label?.Trim() ?? "";
                if (label.Length == 0) label = username;
                var incoming = input.Password ?? "";
                var password = incoming.Length > 0
                    ? Store.Encrypt(incoming)
                    : oldPasswords.GetValueOrDefault(username, "");
                savedAccounts.Add(new JsonObject
                {
                    ["label"] = label,
                    ["username"] = username,
                    ["enabled"] = input.Enabled,
                    ["password"] = password,
                });
            }

            var oldPortalPasswords = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (oldSection?["portalAccounts"] is JsonArray oldPortalAccounts)
            {
                foreach (var node in oldPortalAccounts)
                {
                    if (node is not JsonObject ao) continue;
                    var oldUser = AiApp.Str(ao["username"]).Trim();
                    if (oldUser.Length == 0) continue;
                    var oldLabel = AiApp.Str(ao["label"]).Trim();
                    if (oldLabel.Length == 0) oldLabel = oldUser;
                    var oldPassword = AiApp.Str(ao["password"]);
                    oldPortalPasswords.TryAdd(PortalKey(AiApp.Str(ao["portal"]), oldUser), oldPassword);
                    oldPortalPasswords[PortalKey(AiApp.Str(ao["portal"]), oldUser, oldLabel)] = oldPassword;
                }
            }
            var legacyOldUser = AiApp.Str(oldSection?["portalUsername"]).Trim();
            var legacyOldPassword = AiApp.Str(oldSection?["portalPassword"]);
            if (legacyOldUser.Length > 0 && legacyOldPassword.Length > 0)
            {
                oldPortalPasswords.TryAdd(PortalKey(AiApp.Str(oldSection?["portal"]), legacyOldUser), legacyOldPassword);
                oldPortalPasswords[PortalKey(AiApp.Str(oldSection?["portal"]), legacyOldUser, legacyOldUser)] = legacyOldPassword;
            }

            var savedPortalAccounts = new JsonArray();
            foreach (var plan in portalPlans)
            {
                var incoming = plan.Password ?? "";
                var password = incoming.Length > 0 ? Store.Encrypt(incoming) : "";
                if (password.Length == 0)
                {
                    var fullKey = PortalKey(plan.Portal, plan.Username, plan.Label);
                    var baseKey = PortalKey(plan.Portal, plan.Username);
                    oldPortalPasswords.TryGetValue(fullKey, out var saved);
                    if (string.IsNullOrEmpty(saved)) oldPortalPasswords.TryGetValue(baseKey, out saved);
                    password = saved ?? "";
                }
                savedPortalAccounts.Add(new JsonObject
                {
                    ["label"] = plan.Label,
                    ["portal"] = plan.Portal,
                    ["username"] = plan.Username,
                    ["enabled"] = plan.Enabled,
                    ["lang"] = plan.Lang,
                    ["account"] = plan.Account,
                    ["category"] = plan.Category,
                    ["password"] = password,
                });
            }

            JsonObject? mirror = savedPortalAccounts.OfType<JsonObject>()
                .FirstOrDefault(a => a["enabled"]?.GetValue<bool>() != false) ??
                savedPortalAccounts.OfType<JsonObject>().FirstOrDefault();
            cfg["xiumi"] = new JsonObject
            {
                ["portal"] = AiApp.Str(mirror?["portal"]),
                ["account"] = AiApp.Str(mirror?["account"]),
                ["category"] = AiApp.Str(mirror?["category"]),
                ["portalUsername"] = AiApp.Str(mirror?["username"]),
                ["portalPassword"] = AiApp.Str(mirror?["password"]),
                ["portalLang"] = AiApp.Str(mirror?["lang"]) == "en" ? "en" : "zh",
                ["headless"] = settings.Headless,
                ["accounts"] = savedAccounts.DeepClone(),
                ["portalAccounts"] = savedPortalAccounts.DeepClone(),
            };
        });
        return Read();
    }

    private sealed record PortalPlan(string Label, string Portal, string Username, bool Enabled,
        string? Password, string Lang, string Account, string Category);

    private static List<PortalPlan> BuildPortalPlans(XiumiSaveRequest settings)
    {
        var plans = new List<PortalPlan>();
        IEnumerable<PortalAccountInput> rawInputs;
        if (settings.PortalAccounts is not null)
            rawInputs = settings.PortalAccounts;
        else
        {
            var legacyPortal = settings.Portal?.Trim() ?? "";
            var legacyUser = settings.PortalUsername?.Trim() ?? "";
            var legacyAccount = settings.Account?.Trim() ?? "";
            var legacyCategory = settings.Category?.Trim() ?? "";
            var legacyLang = string.IsNullOrWhiteSpace(settings.PortalLang) ? "zh" : settings.PortalLang.Trim().ToLowerInvariant();
            var hasLegacy = legacyPortal.Length > 0 || legacyUser.Length > 0 || legacyAccount.Length > 0 ||
                            legacyCategory.Length > 0 || settings.PortalPassword?.Length > 0 || legacyLang == "en";
            rawInputs = hasLegacy
                ? new[]
                {
                    new PortalAccountInput(legacyUser, legacyPortal, legacyUser, true,
                        settings.PortalPassword, legacyLang, legacyAccount, legacyCategory),
                }
                : Array.Empty<PortalAccountInput>();
        }

        var inputs = rawInputs.ToArray();
        if (inputs.Length > 50) throw RpcException.Invalid("网站后台账号最多保存 50 个");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in inputs)
        {
            var username = input.Username?.Trim() ?? "";
            if (username.Length == 0) throw RpcException.Invalid("网站后台登录账号不能为空");
            var rawPortal = input.Portal?.Trim() ?? "";
            var portal = rawPortal.Length > 0 ? XiumiWorkflow.PortalUrl(rawPortal) : "";
            var label = input.Label?.Trim() ?? "";
            if (label.Length == 0) label = username;
            var key = PortalKey(portal, username, label);
            if (!seen.Add(key)) throw RpcException.Invalid($"网站后台账号重复：{label}（会员中心、登录账号与备注都相同）");
            var lang = NormalizeLang(input.Lang);
            plans.Add(new PortalPlan(label, portal, username, input.Enabled, input.Password,
                lang, input.Account?.Trim() ?? "", input.Category?.Trim() ?? ""));
        }
        return plans;
    }

    private static void ValidateXiumiAccounts(IReadOnlyList<XiumiAccountInput> inputs)
    {
        if (inputs.Count > 50) throw RpcException.Invalid("秀米账号最多保存 50 个");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in inputs)
        {
            var username = input.Username?.Trim() ?? "";
            if (username.Length == 0) throw RpcException.Invalid("秀米账号不能为空，请填写手机号或邮箱");
            if (!seen.Add(username)) throw RpcException.Invalid($"秀米账号重复：{username}");
        }
    }

    private static string NormalizeLang(string? value)
    {
        var lang = value?.Trim().ToLowerInvariant() ?? "";
        if (lang.Length == 0) return "zh";
        if (lang is "zh" or "en") return lang;
        throw RpcException.Invalid("网站后台语言版本只支持 zh 或 en");
    }

    private static string PortalKey(string? portal, string username, string? label = null)
    {
        var value = portal?.Trim() ?? "";
        if (value.Length > 0)
        {
            try { value = XiumiWorkflow.PortalUrl(value); }
            catch (RpcException) { }
        }
        var key = value.ToLowerInvariant() + "|" + username.Trim().ToLowerInvariant();
        var labelText = label?.Trim() ?? "";
        return labelText.Length == 0 ? key : key + "|" + labelText.ToLowerInvariant();
    }

    private static bool GetBool(JsonNode? node, bool fallback = false)
        => node is JsonValue value && value.TryGetValue<bool>(out var result) ? result : fallback;

    private static string RevealPassword(string stored, string label)
    {
        if (string.IsNullOrWhiteSpace(stored)) return "";
        try { return Store.Decrypt(stored); }
        catch (Exception)
        {
            throw RpcException.Invalid($"无法导出账号「{label}」的密码：本机保存的密码无法解密，请先在页面重新填写并保存该账号密码后再导出");
        }
    }

    private JsonObject BuildTransferPayload(bool includeSecrets)
    {
        var section = config.Load()["xiumi"] as JsonObject;
        var accounts = new JsonArray();
        if (section?["accounts"] is JsonArray rawAccounts)
        {
            foreach (var node in rawAccounts)
            {
                if (node is not JsonObject ao) continue;
                var username = AiApp.Str(ao["username"]).Trim();
                if (username.Length == 0) continue;
                var label = AiApp.Str(ao["label"]).Trim();
                if (label.Length == 0) label = username;
                var stored = AiApp.Str(ao["password"]);
                accounts.Add(new JsonObject
                {
                    ["label"] = label,
                    ["username"] = username,
                    ["enabled"] = GetBool(ao["enabled"], true),
                    ["password"] = includeSecrets && stored.Length > 0 ? RevealPassword(stored, label) : "",
                });
            }
        }

        var portalAccounts = new JsonArray();
        if (section?["portalAccounts"] is JsonArray rawPortalAccounts)
        {
            foreach (var node in rawPortalAccounts)
            {
                if (node is not JsonObject ao) continue;
                var username = AiApp.Str(ao["username"]).Trim();
                if (username.Length == 0) continue;
                var label = AiApp.Str(ao["label"]).Trim();
                if (label.Length == 0) label = username;
                var stored = AiApp.Str(ao["password"]);
                portalAccounts.Add(new JsonObject
                {
                    ["label"] = label,
                    ["portal"] = AiApp.Str(ao["portal"]).Trim(),
                    ["username"] = username,
                    ["enabled"] = GetBool(ao["enabled"], true),
                    ["lang"] = AiApp.Str(ao["lang"]) == "en" ? "en" : "zh",
                    ["account"] = AiApp.Str(ao["account"]).Trim(),
                    ["category"] = AiApp.Str(ao["category"]).Trim(),
                    ["password"] = includeSecrets && stored.Length > 0 ? RevealPassword(stored, label) : "",
                });
            }
        }
        else if (section is not null)
        {
            var legacyPortal = AiApp.Str(section["portal"]).Trim();
            var legacyUser = AiApp.Str(section["portalUsername"]).Trim();
            var legacyPassword = AiApp.Str(section["portalPassword"]);
            var legacyAccount = AiApp.Str(section["account"]).Trim();
            var legacyCategory = AiApp.Str(section["category"]).Trim();
            var legacyLang = AiApp.Str(section["portalLang"]) == "en" ? "en" : "zh";
            if (legacyUser.Length > 0 && (legacyPortal.Length > 0 || legacyPassword.Length > 0 ||
                legacyAccount.Length > 0 || legacyCategory.Length > 0 || legacyLang == "en"))
            {
                portalAccounts.Add(new JsonObject
                {
                    ["label"] = legacyUser,
                    ["portal"] = legacyPortal,
                    ["username"] = legacyUser,
                    ["enabled"] = true,
                    ["lang"] = legacyLang,
                    ["account"] = legacyAccount,
                    ["category"] = legacyCategory,
                    ["password"] = includeSecrets && legacyPassword.Length > 0 ? RevealPassword(legacyPassword, legacyUser) : "",
                });
            }
        }

        return new JsonObject
        {
            ["_app"] = "大星网络工作台",
            ["_kind"] = TransferKind,
            ["_format"] = TransferFormat,
            ["_exported_at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            ["_includes_secrets"] = includeSecrets,
            ["_note"] = includeSecrets ? "包含账号与密码明文，请妥善保管文件" : "不包含账号密码，导入时相同账号沿用本机已保存的密码",
            ["xiumi"] = new JsonObject
            {
                ["headless"] = GetBool(section?["headless"], false),
                ["accounts"] = accounts,
                ["portalAccounts"] = portalAccounts,
            },
        };
    }

    internal XiumiExportResult Export(XiumiTransferRequest request)
    {
        var rawPath = request.Path?.Trim() ?? "";
        if (rawPath.Length == 0) throw RpcException.Invalid("请选择导出文件保存位置");
        var payload = BuildTransferPayload(request.IncludeSecrets);
        var fullPath = Path.GetFullPath(rawPath);
        try
        {
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var temp = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, payload.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                File.Move(temp, fullPath, true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw RpcException.Invalid("写入导出文件失败：" + ex.Message);
        }
        var xiumi = payload["xiumi"] as JsonObject;
        var accountCount = (xiumi?["accounts"] as JsonArray)?.Count ?? 0;
        var portalCount = (xiumi?["portalAccounts"] as JsonArray)?.Count ?? 0;
        return new XiumiExportResult(fullPath, request.IncludeSecrets, accountCount, portalCount, new FileInfo(fullPath).Length);
    }

    private sealed record ParsedTransfer(XiumiSaveRequest Request, int Accounts, int PortalAccounts,
        bool IncludesSecrets, string ExportedAt, int MissingPasswords);

    private static ParsedTransfer ReadTransfer(string? path)
    {
        var file = path?.Trim() ?? "";
        if (file.Length == 0) throw RpcException.Invalid("请选择要导入的图文同步设置文件");
        if (!File.Exists(file)) throw RpcException.Invalid("找不到图文同步设置文件：" + file);
        JsonNode? root;
        try { root = JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8)); }
        catch (JsonException) { throw RpcException.Invalid("文件不是有效的 JSON，无法导入"); }
        catch (IOException ex) { throw RpcException.Invalid("读取文件失败：" + ex.Message); }
        catch (UnauthorizedAccessException ex) { throw RpcException.Invalid("读取文件失败：" + ex.Message); }
        if (root is not JsonObject obj) throw RpcException.Invalid("图文同步设置文件格式不正确");
        if (!AiApp.Str(obj["_kind"]).Trim().Equals(TransferKind, StringComparison.Ordinal))
            throw RpcException.Invalid("不是图文同步设置导出的文件，请选择本页导出的 JSON 文件");
        var format = obj["_format"] is JsonValue fv && fv.TryGetValue<int>(out var f) ? f : TransferFormat;
        if (format != TransferFormat) throw RpcException.Invalid("图文同步设置文件版本不受支持");
        if (obj["xiumi"] is not JsonObject xiumi) throw RpcException.Invalid("图文同步设置文件缺少 xiumi 内容");

        var includesSecrets = GetBool(obj["_includes_secrets"], false);
        var exportedAt = AiApp.Str(obj["_exported_at"]).Trim();
        var missing = 0;
        var accounts = new List<XiumiAccountInput>();
        if (xiumi["accounts"] is JsonArray rawAccounts)
        {
            foreach (var node in rawAccounts)
            {
                if (node is not JsonObject ao) throw RpcException.Invalid("秀米账号列表格式不正确");
                var username = AiApp.Str(ao["username"]).Trim();
                var label = AiApp.Str(ao["label"]).Trim();
                if (label.Length == 0) label = username;
                var password = AiApp.Str(ao["password"]);
                if (password.Length == 0) missing++;
                accounts.Add(new XiumiAccountInput(label, username, GetBool(ao["enabled"], true), password));
            }
        }
        var portalAccounts = new List<PortalAccountInput>();
        if (xiumi["portalAccounts"] is JsonArray rawPortalAccounts)
        {
            foreach (var node in rawPortalAccounts)
            {
                if (node is not JsonObject ao) throw RpcException.Invalid("网站后台账号列表格式不正确");
                var password = AiApp.Str(ao["password"]);
                if (password.Length == 0) missing++;
                portalAccounts.Add(new PortalAccountInput(
                    AiApp.Str(ao["label"]), AiApp.Str(ao["portal"]), AiApp.Str(ao["username"]),
                    GetBool(ao["enabled"], true), password, AiApp.Str(ao["lang"]),
                    AiApp.Str(ao["account"]), AiApp.Str(ao["category"])));
            }
        }
        var request = new XiumiSaveRequest("", "", "", Headless: GetBool(xiumi["headless"], false),
            Accounts: accounts, PortalAccounts: portalAccounts);
        ValidateXiumiAccounts(accounts);
        BuildPortalPlans(request);
        return new ParsedTransfer(request, accounts.Count, portalAccounts.Count, includesSecrets, exportedAt, missing);
    }

    internal XiumiImportPreview PreviewImport(XiumiTransferRequest request)
    {
        var parsed = ReadTransfer(request.Path);
        var warnings = new List<string>();
        if (!parsed.IncludesSecrets)
            warnings.Add("文件不包含账号密码：导入时相同账号会保留本机已保存的密码，其他账号需手动补填。");
        else if (parsed.MissingPasswords > 0)
            warnings.Add($"文件中有 {parsed.MissingPasswords} 个账号未填写密码，导入后需手动补填。");
        return new XiumiImportPreview(Path.GetFullPath(request.Path!.Trim()), parsed.ExportedAt, parsed.IncludesSecrets,
            parsed.Accounts, parsed.PortalAccounts, parsed.MissingPasswords, warnings);
    }

    internal XiumiSettings Import(XiumiTransferRequest request)
    {
        var parsed = ReadTransfer(request.Path);
        var result = Save(parsed.Request);
        var passwordNote = parsed.IncludesSecrets ? "" : "（文件不含密码，相同账号沿用本机已保存的密码）";
        return result with
        {
            Message = $"已导入 {parsed.Accounts} 个秀米账号、{parsed.PortalAccounts} 个网站后台账号{passwordNote}。",
        };
    }

    public void Shutdown() => workflow.Shutdown();
}