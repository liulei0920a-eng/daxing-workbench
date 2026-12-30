using DxCore.Modules;
using DxCore.Contracts;

namespace DxCore.Market;

// Only the host maps a native identifier to an implementation. No remote manifest
// can choose a type. Install first, then activate on demand in this backend.
internal static class NativeTools
{
    internal sealed record Entry(string Key, string ClassName, string Name, string Category, string Description)
    {
        internal Type Module => NativePackage.Resolve(Key,ClassName);
    }
    internal static bool Bundled {get;set;}=true;
    // 每日打卡不再是独立插件，随「AI 应用」一起启用；这里保留入口用于运行时激活模块。
    private static readonly Entry CheckinEntry =
        new("checkin","DxCore.Checkin.CheckinModule","每日打卡","效率","AI 应用内的每日打卡功能。");
    internal static void RegisterCheckin()
    {
        ModuleHost.Add((IDxModule)ModuleHost.Services.Create(CheckinEntry.Module));
    }
    internal static void ActivateCheckin() => Activate(CheckinEntry);
    internal static readonly Entry[] All =
    [
        new("shop","DxCore.Shop.ShopModule","商品图下载","图片","登录店铺，选择商品并下载图片。"),
        new("gallery","DxCore.Gallery.GalleryModule","产品图管理","图片","管理多个图片工作区、备注和回收站。"),
        new("imagebatch","DxCore.ImageBatch.ImageBatchModule","图片批处理","图片","批量缩放、转换格式和压缩图片，拥有独立页面。"),
        new("ai","DxCore.Ai.AiModule","AI 应用","效率","配置模型服务，创作文本与图片，内置每日打卡。"),
        new("xiumi","DxCore.Xiumi.XiumiModule","图文同步","内容","管理图文导入、同步和导出。"),
        new("docs","DxCore.Library.LibraryModule","开发文档","内容","在本地资料库整理文档和附件。"),
        new("business","DxCore.Business.BusinessModule","业务数据","数据","在设置中管理本地数据、MySQL 同步和配置备份。"),
        new("release","DxCore.Release.ReleaseModule","提交发布","开发","在设置中管理源码、打包与发布令牌。"),
        new("toolbox","DxCore.Domains.ToolboxModule","全能助手","开发","命令行扩展，提供浏览器和表格处理接口。")
    ];
    internal static IEnumerable<Package> Packages => All.Select(e=>new Package("daxing."+e.Key,
        AppInfo.AppVersion,e.Name,e.Category,e.Description,"大星网络",1,"native","host.full",0));

    internal static string? Owner(string rpc) => rpc.Split('.')[0] switch
    {
        "cloud" or "library" => "docs",
        "checkin" => "ai",
        var key when All.Any(e => e.Key==key) => key,
        _ => null
    };

    internal static void Demand(string method)
    {
        if (Owner(method) is { } key && !MarketStore.Current.Enabled(key))
            throw new ArgumentException("此功能未安装或已停用，请在插件市场启用");
    }

    internal static void Activate(Entry entry)
    {
        if (ModuleHost.All.FirstOrDefault(m=>m.GetType()==entry.Module) is { } existing)
        {
            existing.Start();
            return;
        }
        var module = (IDxModule)ModuleHost.Services.Create(entry.Module);
        module.Register(RpcContracts.Map);
        ModuleHost.Services.Add(entry.Module,module);
        ModuleHost.Add(module);
        module.Start();
    }
}
