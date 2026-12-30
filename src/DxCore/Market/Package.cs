using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace DxCore.Market;

// Packages contain data only. An action is selected from this closed set; never
// interpret a method name, expression, URL, path or assembly from a package.
public sealed record Package(string Id, string Version, string Name, string Category,
    string Description, string Author, int Api, string Action, string Permission, int Limit)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FormSpec? Form { get; init; }

    internal static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true, MaxDepth = 12
    };
    internal string Digest() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this, Strict)));
    internal bool Native() => Action == "native";
    internal static bool ValidId(string? id) => id is {Length: <= 64} &&
        Regex.IsMatch(id, @"\A[a-z][a-z0-9-]{1,30}\.[a-z][a-z0-9-]{1,30}\z");
    internal void Validate(bool community)
    {
        if (!ValidId(Id))
            throw new ArgumentException("id 必须是两段 a.b，每段 2–31 位、小写字母开头，仅含小写字母、数字或短横线");
        if (community && Id.StartsWith("daxing.", StringComparison.Ordinal))
            throw new ArgumentException("id 不能使用保留的 daxing. 前缀");
        if (Version is null || !Regex.IsMatch(Version, @"\A(0|[1-9]\d{0,4})(\.(0|[1-9]\d{0,4})){2}\z")
            || !System.Version.TryParse(Version, out _))
            throw new ArgumentException("version 必须是 x.y.z，每段 0–99999 且不能有前导零");
        if (Api is not (1 or 2 or 3))
            throw new ArgumentException("api 只能是整数 1、2 或 3");
        foreach (var (field,value,max) in new[]
        {
            ("name",Name,32),("author",Author,48),("category",Category,12),("description",Description,240)
        })
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > max ||
                value.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format))
                throw new ArgumentException($"{field} 不能为空、不能含控制/格式字符，且最多 {max} 个 UTF-16 单元");
        }
        if (Api is 2 or 3)
        {
            if (Form==null) throw new ArgumentException($"API {Api} 必须提供 form 对象");
            if (Action!="form.calculate" || Permission!="form.input" || Limit!=0)
                throw new ArgumentException($"API {Api} 必须使用 action=form.calculate、permission=form.input、limit=0");
            Form.Validate(Api);
            return;
        }
        if (Form!=null) throw new ArgumentException("只有 API 2 或 API 3 可以包含 form 对象");
        var required = Action switch
        {
            "images.inspect" => "images.metadata.selected",
            "text.check" or "text.count" => "text.input",
            "price.quote" => "numbers.input",
            _ => throw new ArgumentException("未开放的 action，只能是 images.inspect、text.check、text.count 或 price.quote")
        };
        if (required != Permission)
            throw new ArgumentException($"permission 与 action 不匹配：{Action} 需要 {required}");
        if (Action == "text.check" ? Limit is < 1 or > 500 : Limit != 0)
            throw new ArgumentException("limit 与 action 不匹配：text.check 需要 1–500，其它固定动作需要 0");
    }

    internal MarketResult Run(InvokeRequest req, Job job)
    {
        var text = (req.Text ?? "").Trim();
        if (text.Length > 32000) throw new ArgumentException("每次最多输入 32000 个字符");
        if (Action != "images.inspect" && (req.Files?.Length > 0 || text.Length == 0))
            throw new ArgumentException("请先输入内容，文本工具不接受文件");
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        switch (Action)
        {
            case "form.calculate": return Form!.Evaluate(text,job,Api);
            case "text.count":
                var count = text.Count(c => !char.IsWhiteSpace(c));
                return new([$"共 {count} 个非空白字符，{lines.Length} 行，预计阅读 {Math.Ceiling(count/400.0)} 分钟"]);
            case "text.check":
                if (lines.Length > 500) throw new ArgumentException("一次最多检查 500 个标题");
                return new(lines.Select((line,i) =>
                {
                    var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var issues = new List<string>();
                    if (line.Length > Limit) issues.Add($"超过 {Limit} 字符");
                    if (line.Contains("  ")) issues.Add("连续空格");
                    if (words.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=words.Length) issues.Add("有重复词");
                    return $"第 {i+1} 行 · {line.Length} 字符 · " + (issues.Count==0 ? "通过" : string.Join("、", issues));
                }).ToArray());
            case "price.quote":
                var parts = text.Split([' ', ',', '，','\t'],StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 2 || !decimal.TryParse(parts[0], NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture,out var cost) || cost is <0 or >1000000000
                    || !decimal.TryParse(parts[1],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,
                        out var rate) || rate is <0 or >99.99m)
                    throw new ArgumentException("请输入进价和毛利率，例如 60 40，毛利率范围 0 至 99.99");
                return new([$"建议售价 {cost*100/(100-rate):F2} 元"]);
            case "images.inspect":
                if (req.Files is not {Length: >0 and <=200}) throw new ArgumentException("请选择 1 至 200 张图片");
                var result = new List<string>();
                foreach (var path in req.Files)
                {
                    job.Check();
                    var file = new FileInfo(path);
                    if (!Path.IsPathFullyQualified(path) || !file.Exists || file.Length > 64*1024*1024 ||
                        file.LinkTarget != null || file.Extension.ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".webp"))
                        throw new ArgumentException("请选择不超过 64 MB 的本地 PNG、JPEG 或 WebP 图片");
                    using var stream = file.OpenRead();
                    using var codec = SKCodec.Create(stream);
                    result.Add(codec is null ? $"{file.Name} · 无法识别" :
                        $"{file.Name}　{codec.Info.Width} × {codec.Info.Height}　{(codec.Info.Width==codec.Info.Height?"正方形":"非正方形")}");
                    job.Progress("inspect", result.Count, req.Files.Length, $"已检查 {result.Count} 张");
                }
                return new(result.ToArray());
            default: throw new ArgumentException("原生功能请从对应工作区打开");
        }
    }
}
public sealed record InvokeRequest(string Id, string Digest, string? Text = null, string[]? Files = null);
public sealed record MarketResult(string[] Lines);
public sealed record MarketRequest(string Id, string Operation, string Digest);
public sealed record MarketSource(string Location);
public sealed record MarketItem(Package Package, string Digest, bool Installed, bool Enabled,
    string? Available, string? Previous, bool Revoked, string? Origin=null);
public sealed record MarketView(MarketItem[] Items, string Message, bool Migration, bool SafeMode, long Revision, string? Expires);
public sealed record MarketPlan(string Digest, string Summary);
internal sealed record Envelope(string Payload, string Signature);
internal sealed record Feed(long Revision, DateTimeOffset Expires, Package[] Packages, string[] Revoked, string? Origin=null,int Protocol=1)
{
    internal static Feed Verify(Envelope envelope, string key)
    {
        byte[] payload = Convert.FromBase64String(envelope.Payload);
        using var rsa = RSA.Create();
        rsa.ImportFromPem(key);
        if (rsa.KeySize < 2048 || !rsa.VerifyData(payload, Convert.FromBase64String(envelope.Signature),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new ArgumentException("市场目录签名无效");
        var feed = JsonSerializer.Deserialize<Feed>(payload, Package.Strict) ?? throw new ArgumentException("目录为空");
        if (feed.Origin!=null && !Regex.IsMatch(feed.Origin,@"\A[a-zA-Z0-9_-]{1,40}/[a-zA-Z0-9_-][a-zA-Z0-9_.-]{0,99}@[a-f0-9]{40}\z"))
            throw new ArgumentException("无效的目录来源");
        if(feed.Protocol is not (1 or 2) || feed.Packages.Any(p=>p==null || p.Api>feed.Protocol))
            throw new ArgumentException("目录协议与插件版本不兼容");
        if (feed.Revision < 1 || feed.Packages.Length > 500 || feed.Packages.DistinctBy(p=>p.Id).Count()!=feed.Packages.Length
            || feed.Revoked.Any(x=>x.Length != 64 || !x.All(Uri.IsHexDigit)))
            throw new ArgumentException("目录序号、插件或撤回列表有误");
        foreach (var p in feed.Packages) p.Validate(true);
        return feed;
    }
}
