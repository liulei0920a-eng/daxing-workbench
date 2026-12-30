using DxWorkbench.App.ViewModels;

namespace DxWorkbench.App.Services;

/// <summary>
/// 一个页面的登记信息。新增页面 = 写 VM + 写 axaml + 在这里加一行，
/// 不需要再动 MainWindowViewModel（导航、图标、排序都由登记表驱动）。
/// </summary>
public sealed record PageDescriptor(
    string Key,
    string Title,
    string IconPath,
    int Order,
    Func<Rpc, PageViewModel> Create)
{
    /// <summary>页面副标题/导航提示；插件 UI 页面使用，内置页面可留空。</summary>
    public string Subtitle { get; init; } = "";
}

/// <summary>
/// 页面登记表。Order 决定页面默认顺序（10/20/… 留出插队空间）。
/// 顶部扁平菜单固定只显示 <see cref="TopMenuKeys"/> 四个基础入口，
/// 插件功能页面仍在登记表中，只通过工作区/插件市场等入口打开，不再占用顶部菜单。
///
/// 定制版或插件可以在窗口创建前调用 <see cref="Register"/> 追加页面；
/// 需要更早挂载的话，在 App.OnFrameworkInitializationCompleted 里先注册即可。
/// </summary>
public static class PageCatalog
{
    /// <summary>顶部菜单固定保留的四个基础页面及其默认顺序。</summary>
    public static readonly IReadOnlyList<string> TopMenuKeys =
        new[] { "workspace", "tasks", "plugin-pages", "update" };

    public static bool IsTopMenu(string key)
        => key is "workspace" or "tasks" or "plugin-pages" or "update";

    public static IReadOnlyList<PageDescriptor> TopMenuPages
        => TopMenuKeys.Select(Find).OfType<PageDescriptor>().ToList();

    private static readonly List<PageDescriptor> Items = new()
    {
        new("workspace", "工作区", Icons.Toolbox, 1, rpc => new MarketPageViewModel(rpc,true)),
        new("shop", "商品图下载", Icons.Download, 20, rpc => new ShopPageViewModel(rpc)),
        new("gallery", "产品图管理", Icons.Gallery, 30, rpc => new GalleryPageViewModel(rpc)),
        new("imagebatch", "图片批处理", Icons.Gallery, 35, rpc => new ImageBatchPageViewModel(rpc)),
        new("ai", "AI 应用", Icons.Spark, 50, rpc => new AiPageViewModel(rpc)),
        new("xiumi", "图文同步", Icons.ArticleSync, 60, rpc => new XiumiPageViewModel(rpc)),
        new("tasks", "定时任务", Icons.Tasks, 80, rpc => new TasksPageViewModel(rpc)),
        new("docs", "开发文档", Icons.Book, 85, rpc => new DocsPageViewModel(rpc)),
        new("plugin-pages", "插件市场", Icons.Toolbox, 87, rpc => new MarketPageViewModel(rpc)),
        new("update", "设置与更新", Icons.Settings, 90, rpc => new AboutPageViewModel(rpc)),
    };

    static PageCatalog()
    {
        if (Environment.GetEnvironmentVariable("DXB_DEV_PLUGINS")=="1" && Environment.GetEnvironmentVariable("DXB_SCHEDULER_TEST")=="1")
            Register(new PageDescriptor("dev-pages","调试插件",Icons.Toolbox,95,rpc=>new PluginPagesViewModel(rpc)));
        if (File.Exists(Path.Combine(DailyCheckin.Shared.StoragePaths.DataDir(),"plugins","trusted.json")))
            Register(new PageDescriptor("native-pages","原生插件",Icons.Toolbox,88,rpc=>new PluginPagesViewModel(rpc)));
    }

    /// <summary>按 Order 排好序的页面清单。</summary>
    public static IReadOnlyList<PageDescriptor> All
        => Items.OrderBy(d => d.Order).ThenBy(d => d.Key, StringComparer.Ordinal).ToList();

    /// <summary>追加一个页面。Key 重复直接抛错，避免静默覆盖已有页面。</summary>
    public static void Register(PageDescriptor descriptor)
    {
        if (descriptor.Key.Length == 0)
            throw new ArgumentException("页面 key 不能为空");
        if (Items.Any(d => d.Key == descriptor.Key))
            throw new InvalidOperationException($"页面 key 重复：{descriptor.Key}");
        Items.Add(descriptor);
    }

    public static PageDescriptor? Find(string key)
        => Items.FirstOrDefault(d => d.Key == key);

    /// <summary>注销指定前缀的动态页面（如 pluginui.），返回被移除的 key。</summary>
    public static IReadOnlyList<string> UnregisterPrefix(string prefix)
    {
        var removed = Items.Where(d => d.Key.StartsWith(prefix, StringComparison.Ordinal))
            .Select(d => d.Key).ToList();
        if (removed.Count > 0) Items.RemoveAll(d => d.Key.StartsWith(prefix, StringComparison.Ordinal));
        return removed;
    }
}
