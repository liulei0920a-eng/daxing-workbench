using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DxCore.Market;

namespace DxCore.Plugins;

public sealed record PluginSkuLookup(string Product,string Sku,string? Currency,decimal? Cost,decimal? Shipping,decimal? Packing);
public sealed record PluginProduct(string Id,string Code,string Name,bool Archived,string Revision);
public sealed record PluginProductPage(IReadOnlyList<PluginProduct> Items,int Total);
public sealed record PluginProductQuery(string? Query=null,int Offset=0,int Limit=50);
public sealed record PluginProductSave(string Code,string Name,bool Archived=false,string? Id=null,string? ExpectedRevision=null);

/// <summary>受信任本地原生插件可用的业务库能力（需声明 business 权限并经用户确认安装）。</summary>
public interface IBusinessCapability
{
    PluginSkuLookup Lookup(string code,bool includeCost);
    PluginProductPage List(PluginProductQuery request);
    PluginProduct Save(PluginProductSave request);
}

public sealed record LocalNativeInspectRequest(string Path);
public sealed record LocalNativeImportRequest(string Path,string Digest,bool Confirmed = false);
public sealed record LocalNativeInspectResult(string Digest,string Name,string Version,string Description,string Assembly,
    string[] Permissions,string Summary,int Files,bool Trusted,string UiAssembly="",string Trust="full",
    string[]? NewPermissions=null,bool RequiresReconfirmation=false,string Execution="inproc");
public sealed record LocalNativeImportResult(string Name,string Version,string[] Permissions,bool RestartRequired,string Message);
public sealed record TrustedNativePlugin(string Name,string Version,string Assembly,string Description,
    Dictionary<string,string> Files,string[] Permissions,string TrustedAt,string? UiAssembly=null,
    string Execution="inproc");

/// <summary>已安装目录 plugin.json 的轻量解析结果，供 worker 启动与校验使用。</summary>
public sealed record InstalledNativeManifest(string Name,string Version,string Assembly,string[] Permissions,
    bool Enabled,string Description="",string? UiAssembly=null,string Execution="inproc",JsonArray? Pages=null);

internal sealed record NativeManifest(string Name,string Version,string Assembly,string? UiAssembly=null,
    string Description="",string[]? Permissions=null,JsonArray? Pages=null,bool Enabled=true,string? Execution=null);

internal static class NativePluginStore
{
    public static readonly string[] AllowedPermissions=
        ["network","business","business.read","business.write","automation","ui","ai","browser","image"];
    public const int MaxPermissions=9;
    public static string PermissionLabel(string permission)=>permission switch
    {
        "network"=>"网络访问",
        "business"=>"业务库读写（兼容旧权限）",
        "business.read"=>"业务库只读（商品与 SKU 查询）",
        "business.write"=>"业务库写入（新增/修改商品）",
        "automation"=>"流程与任务自动化",
        "ui"=>"自定义界面（完全信任）",
        "ai"=>"宿主 AI 能力",
        "browser"=>"宿主浏览器会话",
        "image"=>"图片处理能力",
        _=>permission,
    };

    /// <summary>旧权限 business 视为同时包含 business.read / business.write。</summary>
    public static bool HasPermission(IEnumerable<string>? permissions,string required)
    {
        if(permissions is null) return false;
        var list=permissions as ICollection<string> ?? permissions.ToList();
        if(list.Contains(required)) return true;
        return required.StartsWith("business.",StringComparison.Ordinal) && list.Contains("business");
    }

    internal static string NormalizeExecution(string? execution)
    {
        var value=(execution??"").Trim().ToLowerInvariant();
        return value.Length==0 ? "inproc" : value;
    }
    private static readonly string[] ReservedAssemblyPrefixes=["Avalonia","DxWorkbench","DxCore","SkiaSharp"];
    private static readonly Regex NamePattern=new(@"\A[a-z][a-z0-9-]{1,30}\z",RegexOptions.CultureInvariant);
    private static readonly Regex VersionPattern=new(@"\A(0|[1-9]\d{0,4})(\.(0|[1-9]\d{0,4})){2}\z",RegexOptions.CultureInvariant);
    private static readonly Regex DllPattern=new(@"\A[A-Za-z0-9._-]+\.dll\z",RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions TrustJson=new(JsonSerializerDefaults.Web){WriteIndented=true};

    private static string TrustPath => Path.Combine(PluginLoader.PluginsDir(),"trusted.json");

    private static bool IsReservedAssembly(string file)
    {
        if(string.Equals(file,"DxRuntime.dll",StringComparison.OrdinalIgnoreCase)) return true;
        return ReservedAssemblyPrefixes.Any(p=>file.StartsWith(p,StringComparison.OrdinalIgnoreCase));
    }

    public static IReadOnlyDictionary<string,TrustedNativePlugin> LoadTrusted()
    {
        var result=new Dictionary<string,TrustedNativePlugin>(StringComparer.Ordinal);
        try
        {
            var path=TrustPath;
            if(!File.Exists(path)) return result;
            var info=new FileInfo(path);
            if(info.Length>512*1024 || info.LinkTarget!=null) return result;
            var list=JsonSerializer.Deserialize<TrustedNativePlugin[]>(File.ReadAllBytes(path),TrustJson) ?? [];
            foreach(var entry in list)
            {
                if(entry==null || !NamePattern.IsMatch(entry.Name) || entry.Files is null ||
                    entry.Permissions is not {Length:>=1} || entry.Permissions.Any(p=>!AllowedPermissions.Contains(p)))
                    continue;
                var ui=entry.UiAssembly ?? "";
                var execution=NormalizeExecution(entry.Execution);
                if(execution is not ("inproc" or "worker")) continue;
                if(execution=="worker" && ui.Length>0) continue;
                if(ui.Length>0)
                {
                    if(!entry.Permissions.Contains("ui") || !DllPattern.IsMatch(ui) || !entry.Files.ContainsKey(ui))
                        continue;
                }
                else if(entry.Permissions.Contains("ui"))
                {
                    continue;
                }
                result[entry.Name]=entry with { Execution=execution };
            }
        }
        catch(Exception e) when(e is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Store.Log("[插件] trusted.json 读取失败："+e.Message);
        }
        return result;
    }

    private static void SaveTrusted(IReadOnlyDictionary<string,TrustedNativePlugin> items)
    {
        var list=items.Values.OrderBy(v=>v.Name,StringComparer.Ordinal).ToArray();
        AtomicFile.AtomicWrite(TrustPath,JsonSerializer.SerializeToUtf8Bytes(list,TrustJson));
    }

    public static bool VerifyTrusted(string dir,TrustedNativePlugin entry,out string error)
    {
        error="";
        try
        {
            var name=Path.GetFileName(dir);
            if(!string.Equals(name,entry.Name,StringComparison.Ordinal)){error="插件目录与信任清单不一致";return false;}
            if(Directory.GetDirectories(dir).Length>0){error="插件目录不能包含子目录";return false;}
            var files=Directory.GetFiles(dir).Select(Path.GetFileName).OfType<string>()
                .ToDictionary(f=>f,StringComparer.OrdinalIgnoreCase);
            if(files.Count!=entry.Files.Count || entry.Files.Keys.Any(k=>!files.ContainsKey(k)))
            {error="文件列表与信任清单不一致，需重新导入确认";return false;}
            foreach(var (file,hash) in entry.Files)
            {
                if(file.Contains('/') || file.Contains('\\') || Path.GetFileName(file)!=file)
                {error="信任清单文件名无效";return false;}
                var actual=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(dir,file))));
                if(!string.Equals(actual,hash,StringComparison.OrdinalIgnoreCase))
                {error=$"{file} 已被修改，需重新导入确认";return false;}
            }
            if(!entry.Files.ContainsKey("plugin.json") || !entry.Files.ContainsKey(entry.Assembly))
            {error="信任清单缺少入口文件";return false;}
            if(entry.UiAssembly is {Length:>0} ui && !entry.Files.ContainsKey(ui))
            {error="信任清单缺少界面程序集";return false;}
            return true;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            error=e.Message;return false;
        }
    }

    private static (LocalNativeInspectResult Info,Dictionary<string,byte[]> Files) ReadPackageWithFiles(string path)
    {
        if(string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("请选择本机原生插件包");
        var file=new FileInfo(path);
        if(!file.Exists || file.LinkTarget!=null) throw new ArgumentException("找不到原生插件包");
        if(file.Length>32*1024*1024) throw new ArgumentException("原生插件包不能超过 32 MB");
        if(file.Extension.ToLowerInvariant() is not (".zip" or ".dxn"))
            throw new ArgumentException("请选择 .zip 或 .dxn 原生插件包");
        var files=new Dictionary<string,byte[]>(StringComparer.Ordinal);
        long total=0;
        using(var archive=ZipFile.OpenRead(path))
        {
            foreach(var entry in archive.Entries)
            {
                if(entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')) continue;
                if(entry.FullName.Contains('/') || entry.FullName.Contains('\\') ||
                    entry.FullName is "." or ".." || entry.FullName != Path.GetFileName(entry.FullName))
                    throw new ArgumentException("插件包只能包含顶层文件，不允许子目录或路径");
                if(files.ContainsKey(entry.FullName)) throw new ArgumentException("插件包包含重名文件："+entry.FullName);
                if(entry.FullName!="plugin.json" && !DllPattern.IsMatch(entry.FullName))
                    throw new ArgumentException("插件包只允许 plugin.json 和根目录 DLL，发现："+entry.FullName);
                if(entry.FullName!="plugin.json" && IsReservedAssembly(entry.FullName))
                    throw new ArgumentException("插件包不能包含宿主共享程序集："+entry.FullName);
                if(entry.Length>24*1024*1024) throw new ArgumentException("单个文件不能超过 24 MB："+entry.FullName);
                total+=entry.Length;
                if(total>48*1024*1024) throw new ArgumentException("插件包解压后不能超过 48 MB");
                if(files.Count>=17) throw new ArgumentException("插件包文件数量过多");
                using var input=entry.Open();
                using var output=new MemoryStream();
                var buffer=new byte[81920];
                int read;
                while((read=input.Read(buffer,0,buffer.Length))>0)
                {
                    output.Write(buffer,0,read);
                    if(output.Length>24*1024*1024) throw new ArgumentException("单个文件不能超过 24 MB："+entry.FullName);
                }
                files[entry.FullName]=output.ToArray();
            }
        }
        if(!files.TryGetValue("plugin.json",out var manifestBytes)) throw new ArgumentException("原生插件包缺少 plugin.json");
        if(manifestBytes.Length>16384) throw new ArgumentException("plugin.json 不能超过 16 KB");
        NativeManifest manifest;
        try
        {
            var text=new UTF8Encoding(false,true).GetString(manifestBytes);
            manifest=JsonSerializer.Deserialize<NativeManifest>(text,Package.Strict) ?? throw new ArgumentException("plugin.json 为空");
        }
        catch(JsonException e)
        {
            throw new ArgumentException($"plugin.json 格式无效：第 {e.LineNumber+1} 行 {e.Path}");
        }
        if(!NamePattern.IsMatch(manifest.Name)) throw new ArgumentException("plugin.json 的 name 需要 2–31 位小写字母、数字或短横线");
        if(!VersionPattern.IsMatch(manifest.Version)) throw new ArgumentException("plugin.json 的 version 必须是 x.y.z");
        if(!DllPattern.IsMatch(manifest.Assembly)) throw new ArgumentException("plugin.json 的 assembly 必须是根目录 .dll 文件名");
        if(!files.ContainsKey(manifest.Assembly)) throw new ArgumentException("插件包缺少声明的程序集："+manifest.Assembly);
        var uiAssembly=(manifest.UiAssembly??"").Trim();
        if(uiAssembly.Length>0)
        {
            if(!DllPattern.IsMatch(uiAssembly)) throw new ArgumentException("plugin.json 的 uiAssembly 必须是根目录 .dll 文件名");
            if(!files.ContainsKey(uiAssembly)) throw new ArgumentException("插件包缺少声明的界面程序集："+uiAssembly);
        }
        var permissions=(manifest.Permissions??[]).Distinct(StringComparer.Ordinal).ToArray();
        if(permissions.Length is <1 || permissions.Length>MaxPermissions || permissions.Any(p=>!AllowedPermissions.Contains(p)))
            throw new ArgumentException("permissions 必须包含 1–9 项："+string.Join("、",AllowedPermissions));
        var execution=NormalizeExecution(manifest.Execution);
        if(execution is not ("inproc" or "worker"))
            throw new ArgumentException("plugin.json 的 execution 只能是 inproc 或 worker");
        if(uiAssembly.Length>0 && !permissions.Contains("ui"))
            throw new ArgumentException("声明 uiAssembly 时 permissions 必须包含 ui");
        if(uiAssembly.Length==0 && permissions.Contains("ui"))
            throw new ArgumentException("声明 ui 权限时必须提供 uiAssembly");
        if(execution=="worker" && uiAssembly.Length>0)
            throw new ArgumentException("worker 插件不能声明 uiAssembly（界面插件只能在宿主前端进程内运行）");
        if(manifest.Pages is {Count:>10}) throw new ArgumentException("pages 最多 10 项");
        var digest=Digest(files);
        var labels=permissions.Select(PermissionLabel);
        var previous=LoadTrusted().TryGetValue(manifest.Name,out var trustedEntry)?trustedEntry:null;
        var newPermissions=previous is null
            ? Array.Empty<string>()
            : permissions.Where(p=>!previous.Permissions.Contains(p)).ToArray();
        var summaryLines=new List<string>{
            $"原生插件：{manifest.Name} v{manifest.Version}",
            $"程序集：{manifest.Assembly}（共 {files.Count} 个文件）",
            execution=="worker" ? "执行方式：独立 worker 进程（权限由宿主逐项校验）" : "执行方式：宿主进程内（不是沙箱）"
        };
        if(uiAssembly.Length>0) summaryLines.Add($"界面程序集：{uiAssembly}（前端进程内加载，完全信任）");
        summaryLines.Add($"声明权限：{string.Join("、",labels)}");
        if(newPermissions.Length>0)
            summaryLines.Add($"新增权限（升级需重新确认）：{string.Join("、",newPermissions.Select(PermissionLabel))}");
        summaryLines.Add($"说明：{manifest.Description}");
        summaryLines.Add(uiAssembly.Length>0
            ? "注意：包含自定义界面程序集，运行时完全信任，可访问本机文件、网络与工作台数据；仅安装可信来源。安装后需重启工作台。"
            : execution=="worker"
                ? "注意：插件在独立 worker 进程中运行，业务库/网络等能力通过宿主权限校验；崩溃只影响该插件进程。安装后需重启工作台，仅安装可信来源。"
                : "注意：原生插件在宿主进程内运行，不是沙箱；安装后需重启工作台，仅安装可信来源。");
        var summary=string.Join("\n",summaryLines);
        var alreadyTrusted=previous is not null &&
            previous.Version==manifest.Version && previous.Files.Count==files.Count &&
            previous.Files.All(kv=>files.TryGetValue(kv.Key,out var bytes) &&
                string.Equals(kv.Value,Convert.ToHexString(SHA256.HashData(bytes)),StringComparison.OrdinalIgnoreCase));
        return (new LocalNativeInspectResult(digest,manifest.Name,manifest.Version,manifest.Description,manifest.Assembly,
            permissions,summary,files.Count,alreadyTrusted,uiAssembly,"full",
            newPermissions,newPermissions.Length>0,execution),files);
    }

    private static string Digest(IReadOnlyDictionary<string,byte[]> files)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(var name in files.Keys.OrderBy(k=>k,StringComparer.Ordinal))
        {
            var nameBytes=Encoding.UTF8.GetBytes(name);
            hash.AppendData(nameBytes);
            hash.AppendData([0]);
            hash.AppendData(files[name]);
            hash.AppendData([0]);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static LocalNativeInspectResult Inspect(string path)=>ReadPackageWithFiles(path).Info;

    /// <summary>读取已安装插件目录的 plugin.json 并做基础校验；无效时抛 ArgumentException。</summary>
    public static InstalledNativeManifest ReadInstalledManifest(string dir)
    {
        var path=Path.Combine(dir,"plugin.json");
        if(!File.Exists(path)) throw new ArgumentException("插件目录缺少 plugin.json");
        var info=new FileInfo(path);
        if(info.Length>16384 || info.LinkTarget!=null) throw new ArgumentException("plugin.json 无效");
        NativeManifest manifest;
        try
        {
            manifest=JsonSerializer.Deserialize<NativeManifest>(File.ReadAllText(path,new UTF8Encoding(false,true)),Package.Strict)
                ?? throw new ArgumentException("plugin.json 为空");
        }
        catch(JsonException e)
        {
            throw new ArgumentException($"plugin.json 格式无效：{e.Message}");
        }
        if(!NamePattern.IsMatch(manifest.Name)) throw new ArgumentException("plugin.json 的 name 无效");
        if(!VersionPattern.IsMatch(manifest.Version)) throw new ArgumentException("plugin.json 的 version 无效");
        if(!DllPattern.IsMatch(manifest.Assembly)) throw new ArgumentException("plugin.json 的 assembly 无效");
        var permissions=(manifest.Permissions??[]).Distinct(StringComparer.Ordinal).ToArray();
        if(permissions.Length is <1 || permissions.Length>MaxPermissions || permissions.Any(p=>!AllowedPermissions.Contains(p)))
            throw new ArgumentException("permissions 无效");
        var execution=NormalizeExecution(manifest.Execution);
        if(execution is not ("inproc" or "worker")) throw new ArgumentException("execution 无效");
        if(execution=="worker" && !string.IsNullOrWhiteSpace(manifest.UiAssembly)) throw new ArgumentException("worker 插件不能声明 uiAssembly");
        if(manifest.Pages is {Count:>10}) throw new ArgumentException("pages 最多 10 项");
        return new InstalledNativeManifest(manifest.Name,manifest.Version,manifest.Assembly,permissions,
            manifest.Enabled,manifest.Description,manifest.UiAssembly,execution,manifest.Pages);
    }

    internal static LocalNativeImportResult Import(string path,string digest,bool confirmed)
    {
        if(!confirmed) throw new ArgumentException("请先确认原生插件权限与风险");
        if(Environment.GetEnvironmentVariable("DXB_SAFE_MODE")=="1")
            throw new InvalidOperationException("安全模式下不可导入原生插件");
        var (inspected,files)=ReadPackageWithFiles(path);
        if(!string.Equals(inspected.Digest,digest,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("插件包已变化，请重新检查并确认");
        var root=PluginLoader.PluginsDir();
        // Directory.Move requires a single volume. The system temp directory may be on C:
        // while the selected plugin directory is on D:. Never load staging or rollback files.
        var temp=Path.Combine(root,".install-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            foreach(var (name,bytes) in files)
                File.WriteAllBytes(Path.Combine(temp,name),bytes);
            var targetDir=Path.Combine(root,inspected.Name);
            var backup=temp+".bak";
            if(Directory.Exists(targetDir)) Directory.Move(targetDir,backup);
            try
            {
                Directory.Move(temp,targetDir);
                var installedFiles=Directory.GetFiles(targetDir).OrderBy(f=>f,StringComparer.Ordinal)
                    .ToDictionary(f=>Path.GetFileName(f),f=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))),StringComparer.Ordinal);
                var trusted=LoadTrusted().ToDictionary(kv=>kv.Key,kv=>kv.Value,StringComparer.Ordinal);
                var previous=trusted.TryGetValue(inspected.Name,out var old)?old:null;
                trusted[inspected.Name]=new TrustedNativePlugin(inspected.Name,inspected.Version,inspected.Assembly,
                    inspected.Description,installedFiles,inspected.Permissions,DateTimeOffset.UtcNow.ToString("O"),
                    inspected.UiAssembly.Length>0?inspected.UiAssembly:null,inspected.Execution);
                SaveTrusted(trusted);
                var added=previous is null?inspected.Permissions:inspected.Permissions.Where(p=>!previous.Permissions.Contains(p)).ToArray();
                PluginAudit.Write(inspected.Name,previous is null?"plugin.import":"plugin.upgrade","ok",
                    $"v{inspected.Version}；权限={string.Join(",",inspected.Permissions)}；新增={string.Join(",",added)}；执行={inspected.Execution}");
                if(Directory.Exists(backup)) Directory.Delete(backup,true);
            }
            catch
            {
                try { if(Directory.Exists(targetDir)) Directory.Delete(targetDir,true); } catch { }
                if(!Directory.Exists(targetDir) && Directory.Exists(backup)) Directory.Move(backup,targetDir);
                throw;
            }
        }
        finally
        {
            if(Directory.Exists(temp)) Directory.Delete(temp,true);
        }
        return new(inspected.Name,inspected.Version,inspected.Permissions,true,
            $"已安装原生插件 {inspected.Name} v{inspected.Version}，重启工作台后加载。");
    }
}