using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DxCore.Market;

public sealed record DraftRequest(string Json, string Digest = "", string? Text = null, string[]? Files = null);
public sealed record DraftPlan(Package Package, string Digest, string Summary);
public sealed record ToolRef(string Id, string Digest);
public sealed record PluginDocument(string Json);

internal sealed record Personal(Package Current, bool Enabled, Package? Previous = null);

internal sealed partial class MarketStore
{
    internal const string Local = "local:";
    private string PersonalRoot => Path.Combine(Path.GetDirectoryName(_path)!, "personal");
    private readonly Dictionary<string,Personal> _personal = new(StringComparer.Ordinal);
    private readonly List<string> _warnings = new();
    private static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    private string PersonalPath(string key) => Path.Combine(PersonalRoot, Hash(key) + ".json");
    private static string Ticket<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value,Json)));

    private void LoadPersonal()
    {
        if (!Directory.Exists(PersonalRoot)) return;
        foreach (var path in Directory.EnumerateFiles(PersonalRoot,"*.json"))
        {
            try
            {
                var file = new FileInfo(path);
                if (file.Length > 256 * 1024 || file.LinkTarget != null) throw new InvalidDataException();
                var item = JsonSerializer.Deserialize<Personal>(File.ReadAllBytes(path),Package.Strict)!;
                item.Current.Validate(true);
                item.Previous?.Validate(true);
                var key = Local + item.Current.Id;
                if (path != PersonalPath(key) || item.Previous != null && item.Previous.Id != item.Current.Id)
                    throw new InvalidDataException();
                _personal.Add(key,item);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException or NullReferenceException)
            {
                _warnings.Add("已跳过损坏的个人插件 " + Path.GetFileName(path)[..Math.Min(8,Path.GetFileName(path).Length)] + "，可重新导入。");
            }
        }
    }

    private void SavePersonal(string key, Personal item)
    {
        if (!_personal.ContainsKey(key) && _personal.Count >= 200) throw new ArgumentException("最多安装 200 个个人插件");
        AtomicFile.AtomicWrite(PersonalPath(key),JsonSerializer.SerializeToUtf8Bytes(item,Package.Strict));
        _personal[key] = item;
    }

    private IEnumerable<MarketItem> PersonalItems()
    {
        foreach (var (id, item) in _personal)
        {
            var p = item.Current;
            var revoked = Revoked(p.Digest());
            yield return new(p with {Id=id}, p.Digest(), true, item.Enabled && !_safe && !_broken && !revoked, null,
                item.Previous is { } previous && !Revoked(previous.Digest()) ? previous.Version : null,revoked);
        }
    }

    internal static Package ParseDraft(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || Encoding.UTF8.GetByteCount(json)>65536)
            throw new ArgumentException("请提供不超过 64 KB 的单个插件 JSON");
        try
        {
            using var doc=JsonDocument.Parse(json,new JsonDocumentOptions {MaxDepth=12,AllowDuplicateProperties=false});
            if(doc.RootElement.ValueKind!=JsonValueKind.Object || doc.RootElement.TryGetProperty("form",out var form) && form.ValueKind==JsonValueKind.Null)
                throw new ArgumentException("清单必须是单个对象，未使用的 form 字段请删除");
            var package = JsonSerializer.Deserialize<Package>(json,Package.Strict) ?? throw new ArgumentException("插件内容为空");
            package.Validate(true);
            var bytes=Encoding.UTF8.GetByteCount(json);
            if (package.Api==1 && bytes>8192) throw new ArgumentException("API 1 文件不能超过 8192 字节");
            if (package.Api==2 && bytes>32768) throw new ArgumentException("API 2 文件不能超过 32768 字节");
            return package;
        }
        catch (JsonException e)
        {
            throw new ArgumentException($"插件 JSON 第 {e.LineNumber+1} 行 {e.Path} 不符合协议。请检查必填项、类型、重复或额外字段。");
        }
    }

    private void AllowPersonal()
    {
        if (_safe || _broken) throw new InvalidOperationException("安全模式下不可操作个人插件");
    }

    internal DraftPlan Inspect(DraftRequest req)
    {
        var package = ParseDraft(req.Json);
        lock (_gate)
        {
            AllowPersonal();
            if (Revoked(package.Digest())) throw new ArgumentException("此插件已被撤回");
            var old = _personal.GetValueOrDefault(Local + package.Id);
            var action = old == null ? "新增个人插件" : $"更新个人插件 v{old.Current.Version} → v{package.Version}";
            var note = old != null && old.Current.Permission!=package.Permission ? "\n权限已变化，请检查后确认。" : "";
            if (old!=null)
            {
                if (old.Current.Action!=package.Action) note+=$"\n动作 {old.Current.Action} → {package.Action}";
                if (old.Current.Limit!=package.Limit) note+=$"\n限制 {old.Current.Limit} → {package.Limit}";
                if (package.Form is { } form && old.Current.Form is { } prior)
                {
                    var fields=prior.Fields.ToDictionary(f=>f.Key);
                    var steps=prior.Steps.ToDictionary(s=>s.Key);
                    var changed=form.Fields.Count(f=>!fields.TryGetValue(f.Key,out var before) || Ticket(f)!=Ticket(before));
                    var rules=form.Steps.Count(s=>!steps.TryGetValue(s.Key,out var before) || s!=before);
                    note+=$"\n新增或修改 {changed} 个字段、{rules} 条规则，删除 {fields.Keys.Except(form.Fields.Select(f=>f.Key)).Count()} 个字段、{steps.Keys.Except(form.Steps.Select(s=>s.Key)).Count()} 条规则。";
                }
            }
            return new(package,Ticket(new {req.Json,old}),$"{action} · 未经市场审核\n{package.Name} · {package.Id} · v{package.Version}\n{package.Description}\n{PermissionText(package)}{note}");
        }
    }

    internal MarketResult Preview(DraftRequest request, Job job)
    {
        var draft = Inspect(request);
        if (draft.Digest != request.Digest) throw new ArgumentException("草稿已变化，请重新校验");
        job.Check();
        return draft.Package.Run(new(draft.Package.Id,draft.Package.Digest(),request.Text,request.Files),job);
    }

    internal MarketView Import(DraftRequest req,Job job)
    {
        lock (_gate)
        {
            var draft=Inspect(req);
            if (req.Digest!=draft.Digest) throw new ArgumentException("文件或已安装版本已变化，请重新确认");
            var p=draft.Package;
            var key=Local+p.Id;
            var old=_personal.GetValueOrDefault(key);
            if (old!=null)
            {
                if (old.Current.Digest()==p.Digest()) throw new ArgumentException("相同内容已经安装");
                if (Version.Parse(p.Version)<=Version.Parse(old.Current.Version))
                    throw new ArgumentException("更新个人插件必须提高 version，回退请使用「回退」");
            }
            job.Check();
            SavePersonal(key,new(p,old?.Enabled ?? true,old?.Current));
            return List();
        }
    }

    private (MarketPlan Plan, Personal Item) PersonalPlan(string key,string op)
    {
        AllowPersonal();
        if (!_personal.TryGetValue(key,out var item)) throw new ArgumentException("个人插件不存在");
        var p = op=="rollback" ? item.Previous ?? throw new ArgumentException("没有可回退的版本") : item.Current;
        var note = op switch {
            "disable" when item.Enabled => "停用并保留本地记录",
            "enable" when !item.Enabled => PermissionText(p),
            "rollback" => "回退至上一个版本\n" + PermissionText(p),
            "purge" => "卸载并永久清除该插件的全部历史记录",
            "remove" => "卸载并保留本地数据",
            _ => throw new ArgumentException("操作不可用，更新请重新导入插件")
        };
        if (op is "enable" or "rollback" && Revoked(p.Digest())) throw new ArgumentException("该版本已被撤回");
        return (new(Ticket(new {key,op,item}),$"个人插件 · {p.Name} v{p.Version}\n{note}"),item);
    }

    private MarketView ApplyPersonal(MarketRequest req)
    {
        var (plan,item) = PersonalPlan(req.Id,req.Operation);
        if (plan.Digest != req.Digest) throw new ArgumentException("插件已变化，请重新确认");
        if (req.Operation is "remove" or "purge")
        {
            if(req.Operation=="purge")File.Delete(DataPath(req.Id));
            File.Delete(PersonalPath(req.Id));
            _personal.Remove(req.Id);
        }
        else SavePersonal(req.Id,req.Operation=="rollback" ? new(item.Previous!,item.Enabled) : item with { Enabled=req.Operation=="enable" });
        return List();
    }

    private Package PersonalPackage(string key,string digest,bool needEnabled=true)
    {
        AllowPersonal();
        if (!_personal.TryGetValue(key,out var item) || needEnabled && !item.Enabled ||
            item.Current.Digest()!=digest || Revoked(digest)) throw new ArgumentException("插件不可用或版本已变化");
        return item.Current;
    }

    internal PluginDocument Export(ToolRef req)
    {
        lock (_gate) return new(JsonSerializer.Serialize(PersonalPackage(req.Id,req.Digest,false),Package.Strict));
    }
}
