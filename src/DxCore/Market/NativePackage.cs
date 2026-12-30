using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

namespace DxCore.Market;

public sealed record NativeRequest(string Location, string Digest = "");
internal sealed record NativePayload(string Key,string Host,string Version,string Assembly);

// Native updates have a distinct offline signing key. A registry signature is
// never accepted here. Only a replacement for a known, bundled module is allowed.
internal static class NativePackage
{
    private static readonly Dictionary<string,Assembly> Replacements=new();
    internal static Type Resolve(string key,string name) => Replacements.TryGetValue(key,out var replacement)
        ? replacement.GetType(name,throwOnError:true)!
        : Type.GetType($"{name}, DxTool.{key}",throwOnError:true)!;
    private static readonly HashSet<string> Staged=new();
    private static readonly object Gate=new();
    private static string Root=>Path.Combine(Store.AppDir(),"extensions","native",AppInfo.AppVersion);
    private static string PathFor(string key)=>Path.Combine(Root,key+".dxn");
    private static string Marker(string key)=>PathFor(key)+".starting";
    private static readonly List<string> Notices=new();
    internal static string Message {get{lock(Gate)return string.Join("　",Notices);}}
    internal static string Running(string key)=>Replacements.TryGetValue(key,out var assembly) ? assembly.GetName().Version!.ToString(3) : AppInfo.AppVersion;
    private static byte[] Read(string path)
    {
        if(!Path.IsPathFullyQualified(path) || !path.EndsWith(".dxn",StringComparison.OrdinalIgnoreCase)
           || new FileInfo(path).Length>8_388_608)throw new ArgumentException("请选择 8 MB 以内的官方 .dxn 包");
        return File.ReadAllBytes(path);
    }

    private static (NativePayload Payload,byte[] Code) Verify(byte[] bytes)
    {
        var envelope=JsonSerializer.Deserialize<Envelope>(bytes,Package.Strict)!;
        var data=Convert.FromBase64String(envelope.Payload);
        using var pem=typeof(NativePackage).Assembly.GetManifestResourceStream("native.trust")!;
        using var rsa=RSA.Create();
        rsa.ImportFromPem(new StreamReader(pem).ReadToEnd());
        if(rsa.KeySize<2048 || !rsa.VerifyData(data,Convert.FromBase64String(envelope.Signature),
            HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))throw new ArgumentException("官方签名校验失败");
        var info=JsonSerializer.Deserialize<NativePayload>(data,Package.Strict)!;
        if(!NativeTools.Bundled || info.Host!=AppInfo.AppVersion ||
           !NativeTools.All.Any(e=>e.Key==info.Key) || !Version.TryParse(info.Version,out var version) ||
           version.Build<0 || version.Revision!=-1 || version<=Version.Parse(info.Host))
            throw new ArgumentException("插件或工作台版本不匹配");
        var code=Convert.FromBase64String(info.Assembly);
        using var pe=new PEReader(new MemoryStream(code));
        var metadata=pe.GetMetadataReader();
        var assembly=metadata.GetAssemblyDefinition();
        if(metadata.GetString(assembly.Name)!="DxTool."+info.Key || assembly.Version.ToString(3)!=info.Version)
            throw new ArgumentException("程序集名称或版本与清单不一致");
        return (info,code);
    }

    internal static MarketPlan Inspect(NativeRequest request)
    {
        var bytes=Read(request.Location);
        var (info,_)=Verify(bytes);
        var name=NativeTools.All.Single(e=>e.Key==info.Key).Name;
        if(!MarketStore.Current.Enabled(info.Key))throw new ArgumentException("请先安装并启用「"+name+"」");
        if(Version.Parse(info.Version)<=Version.Parse(Running(info.Key)))
            throw new ArgumentException("请选择比当前插件更新的版本");
        return new(Convert.ToHexString(SHA256.HashData(bytes)),
            $"{name} · v{Running(info.Key)} → v{info.Version}\n官方原生包拥有工作台全部权限，重启后生效。");
    }

    internal static MarketResult Stage(NativeRequest request,Job job)
    {
        var plan=Inspect(request);
        var bytes=Read(request.Location);
        if(request.Digest!=plan.Digest || Convert.ToHexString(SHA256.HashData(bytes))!=request.Digest)
            throw new ArgumentException("文件已更改，请重新确认");
        var (info,_)=Verify(bytes);
        lock(Gate)
        {
            job.Check();
            var path=PathFor(info.Key);
            if(Staged.Contains(info.Key) || File.Exists(Marker(info.Key)))throw new InvalidOperationException("请先重启工作台");
            if(File.Exists(path))File.Copy(path,path+".previous",true);
            AtomicFile.AtomicWrite(path,bytes);
            Staged.Add(info.Key);
            return new(["校验完成，请重启工作台以启用新版。"]);
        }
    }

    internal static bool CanReset(string key)=> File.Exists(PathFor(key)) || Replacements.ContainsKey(key);
    internal static void Reset(string key,bool uninstall)
    {
        lock(Gate)
        {
            if(!NativeTools.All.Any(e=>e.Key==key))throw new ArgumentException("无效插件");
            var path=PathFor(key);
            if(!uninstall&&File.Exists(path+".previous"))File.Move(path+".previous",path,true);
            else File.Delete(path);
            if(uninstall)File.Delete(path+".previous");
            File.Delete(Marker(key));
            Staged.Add(key);
        }
    }

    // Called once, before any optional module is resolved. Incomplete startups
    // are quarantined on the next launch. The original application stays intact.
    internal static void Bootstrap(string? only=null)
    {
        if(!NativeTools.Bundled || Environment.GetEnvironmentVariable("DXB_SAFE_MODE")=="1")return;
        foreach(var item in NativeTools.All)
        {
            if((only!=null && item.Key!=only) || !MarketStore.Current.Enabled(item.Key))continue;
            var path=PathFor(item.Key);
            if(!File.Exists(path))continue;
            try
            {
                if(File.Exists(Marker(item.Key)))throw new InvalidDataException("上次启动未完成");
                var (info,code)=Verify(Read(path));
                if(info.Key!=item.Key)throw new InvalidDataException("编号不匹配");
                AtomicFile.AtomicWrite(Marker(item.Key),[]);
                var context=new AssemblyLoadContext("official."+item.Key);
                var replacement=context.LoadFromStream(new MemoryStream(code));
                var entry=replacement.GetType(item.ClassName,throwOnError:true)!;
                if(!typeof(Modules.IDxModule).IsAssignableFrom(entry))throw new InvalidDataException("模块契约不匹配");
                Replacements.Add(item.Key,replacement);
            }
            catch(Exception ex)
            {
                Store.Log($"[market] {item.Key} update rejected: {ex.GetType().Name} {ex.Message}");
                Notices.Add(item.Name+" 更新异常，已恢复内置版本。");
                try{File.Move(path,path+".failed",true);File.Delete(Marker(item.Key));}catch(IOException){}
            }
        }
    }
    internal static void Healthy()
    {
        foreach(var key in Replacements.Keys) File.Delete(Marker(key));
    }
}
