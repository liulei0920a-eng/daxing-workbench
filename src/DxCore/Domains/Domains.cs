using DxCore.Capabilities;
using DxCore.Config;
using DxCore.Contracts;
using DxCore.Files;
using DxCore.Tasks;
using DxCore.Log;
using DxCore.MacUpdate;
using DxCore.Modules;
using DxCore.Plugins;
using DxCore.Storage;
using DxCore.Schedules;
using DxCore.Sys;
using DxCore.Update;

namespace DxCore.Domains;

/// <summary>
/// 组装入口。全部业务域都已是 <see cref="IDxModule"/>：
/// 依赖由容器注入，注册顺序由 <see cref="IDxModule.Order"/> 决定，收尾由宿主逆序调用。
///
/// 加一个域 = 写一个模块类 + 在这里 ModuleHost.Add&lt;T&gt;() 一行。
/// 2026-12 之前那些 static Register() 的老域已全部迁完，这里不再有分支逻辑。
/// </summary>
public static class DomainRegistry
{
    public static void RegisterAll()
    {
        Market.NativePackage.Bootstrap();
        // 1) 容器先就位：配置 / 任务器 → 三大能力
        ModuleHost.Services
            .Add<IConfigStore>(_ => new StoreConfig())
            .Add<ITaskRunner>(_ => new TaskRunner());
        CapabilityRegistry.Register(ModuleHost.Services);

        // 2) 全部业务模块。顺序按 Order 再按名字排，容器注入依赖
        ModuleHost.Add<ConfigModule>();     // config.*：读写、结构、校验、迁移
        ModuleHost.Add<SysModule>();        // sys.*：版本、路径、打开文件、退出
        ModuleHost.Add<LogModule>();        // log.*：日志查看与清空
        ModuleHost.Add<JobModule>();        // job.*：长任务清单与取消
        ModuleHost.Add<TaskModule>();       // task.*：长任务清单（列表/历史/详情/取消）
        ModuleHost.Add<ScheduleModule>();   // schedule.*：定时任务（CRUD / 插件接口 / 立即执行）
        ModuleHost.Add<StorageModule>();    // storage.*：数据/缓存目录迁移与清理
        ModuleHost.Add<FilesModule>();       // files.*：按原结构剪切文件（两页数据转移共用）
        ModuleHost.Add<UpdateModule>();     // P6：update.* 13 个方法，Windows 全 C# 实现
        ModuleHost.Add<MacUpdateModule>();  // macOS 上接管 update.*（GitHub + dmg），Windows 空转
        ModuleHost.Add<PluginModule>();     // sys.plugins
        ModuleHost.Add<Market.MarketModule>();
        foreach (var entry in Market.NativeTools.All)
            if (Market.MarketStore.Current.Enabled(entry.Key))
                ModuleHost.Add((IDxModule)ModuleHost.Services.Create(entry.Module));
        // 每日打卡并入 AI 应用：安装并启用 AI 应用时一并加载打卡模块。
        if (Market.MarketStore.Current.Enabled("ai"))
            Market.NativeTools.RegisterCheckin();
        ModuleHost.Start(RpcContracts.Map);
        foreach (var module in ModuleHost.All)
        {
            if (module is IBusinessCapability business)
                ModuleHost.Services.Add<IBusinessCapability>(business);
            if (module is IScheduleCapability schedule)
                ModuleHost.Services.Add<IScheduleCapability>(schedule);
        }

        Market.NativePackage.Healthy();
        // 3) 插件最后加载：内置方法全部就位后，冲突检查才有意义
        var devPlugins=Environment.GetEnvironmentVariable("DXB_DEV_PLUGINS")=="1"
            && Environment.GetEnvironmentVariable("DXB_SCHEDULER_TEST")=="1"
            && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DXB_DATA_DIR"));
        if (devPlugins && Environment.GetEnvironmentVariable("DXB_SAFE_MODE")!="1")
        {
            PluginLoader.LoadAll(RpcContracts.Map, allowDev: true);
            PluginWorkerManager.StartAll(allowDev: true);
        }
        else if (Environment.GetEnvironmentVariable("DXB_SAFE_MODE")!="1")
        {
            PluginLoader.LoadAll(RpcContracts.Map, allowDev: false);
            PluginWorkerManager.StartAll(allowDev: false);
        }
    }

    public static void Shutdown()
    {
        // 逆序收尾：worker 子进程先停，再关模块与任务表
        PluginWorkerManager.Shutdown();
        Jobs.CancelAll();
        ModuleHost.Shutdown();
        Jobs.Clear();
    }
}
