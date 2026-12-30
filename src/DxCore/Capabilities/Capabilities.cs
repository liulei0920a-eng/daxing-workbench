using DxCore.Modules;


namespace DxCore.Capabilities;

/// <summary>
/// 能力注册表。启动时把三大能力装进容器；模块通过构造函数拿到接口，
/// 老域（static）通过 <see cref="Caps"/> 取同一份实例。
/// </summary>
public static class CapabilityRegistry
{
    public static void Register(DxServices services)
    {
#if !DX_MINIMAL
        services.Add<IBrowserCapability>(_ => new BrowserCapability());
#endif
        services.Add<IImageCapability>(_ => new ImageCapability());
        services.Add<IAiCapability>(s => new AiCapability(s.Get<IConfigStore>()));
    }
}

/// <summary>
/// 给老代码用的静态取用口。新模块请走构造函数注入 —— 这里只是迁移期的桥，
/// 等所有域都变成 IDxModule 就可以删掉。
/// </summary>
public static class Caps
{
    public static IBrowserCapability Browser => ModuleHost.Services.Get<IBrowserCapability>();

    /// <summary>取浏览器原语的静态桥，方便老模块迁移；新模块请注入 IBrowserCapability。</summary>
    public static IBrowserSession BrowserSession => Browser.Session();

    public static IImageCapability Image => ModuleHost.Services.Get<IImageCapability>();
    public static IAiCapability Ai => ModuleHost.Services.Get<IAiCapability>();
}
