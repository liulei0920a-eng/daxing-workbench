using DxCore.Contracts;

namespace DxCore.Modules;

public interface IPromptReload { void ReloadPrompts(); }

/// <summary>
/// 一个业务模块。取代「static class + 静态字段」的老写法：
///   * 状态挂在实例上，同一进程里可以并存多个（测试、多上下文）；
///   * 依赖由容器注入，不再到处 Store.LoadConfig()；
///   * 注册与收尾成对出现，ModuleHost 负责顺序。
///
/// 新增模块 = 写一个类 + 在 DomainRegistry 里 ModuleHost.Add&lt;T&gt;() 一行。
/// </summary>
public interface IDxModule
{
    /// <summary>模块名（也是 RPC 前缀约定，如 toolbox）。</summary>
    string Name { get; }

    /// <summary>注册顺序，小的先注册。默认 100。</summary>
    int Order => 100;

    /// <summary>注册本模块的 RPC 方法。</summary>
    void Register(IRpcMap map);

    /// <summary>
    /// 全部模块注册完之后调一次（可以解析到别的模块）。用来做启动自检、补迁移，
    /// 不适合放长时间阻塞的活。默认什么都不做。
    /// </summary>
    void Start() { }

    /// <summary>进程退出时收尾（关浏览器、落盘等）。默认什么都不做。</summary>
    void Shutdown() { }
}

/// <summary>
/// 模块宿主：持有容器与模块清单，统一启动 / 逆序收尾。
/// 老域（static Register）暂时还在 DomainRegistry 里直接调用，迁移一个少一个。
/// </summary>
public static class ModuleHost
{
    private static readonly List<IDxModule> Modules = new();

    /// <summary>全局容器。能力、配置、任务器都注册在这里。</summary>
    public static DxServices Services { get; } = new();

    public static IReadOnlyList<IDxModule> All => Modules;

    /// <summary>按构造函数注入创建模块并登记（依赖必须先注册好）。</summary>
    public static void Add<T>() where T : IDxModule
        => Modules.Add((IDxModule)Services.Create(typeof(T)));

    public static void Add(IDxModule module) => Modules.Add(module);

    public static void Start(IRpcMap map)
    {
        foreach (var module in Modules.OrderBy(m => m.Order).ThenBy(m => m.Name, StringComparer.Ordinal))
        {
            Services.Add(module.GetType(), module);   // 后面的模块可以解析到它
            module.Register(map);
        }

        // 注册齐了再让模块自检：自检里可能要读别的模块、也可能要按配置补迁移。
        foreach (var module in Modules.OrderBy(m => m.Order).ThenBy(m => m.Name, StringComparer.Ordinal))
        {
            try { module.Start(); }
            catch (Exception e)
            {
                Store.Log($"[模块] {module.Name} 启动自检失败：{e.GetType().Name}: {e.Message}");
            }
        }
    }

    public static void Shutdown()
    {
        // 逆序收尾：后启动的先关，避免「先关浏览器、后关任务」这种倒挂
        var ordered = Modules.OrderBy(m => m.Order).ThenBy(m => m.Name, StringComparer.Ordinal).ToList();
        for (var i = ordered.Count - 1; i >= 0; i--)
        {
            try { ordered[i].Shutdown(); }
            catch (Exception e)
            {
                Store.Log($"[模块] {ordered[i].Name} 收尾失败：{e.GetType().Name}: {e.Message}");
            }
        }
        Modules.Clear();
        Services.Clear();
    }

    /// <summary>按类型找一个已注册的服务；没有就返回 null（用于「可选能力」）。</summary>
    public static T? Find<T>() where T : class
        => Services.TryGet<T>(out var value) ? value : null;
}
