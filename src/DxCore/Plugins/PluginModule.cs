using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Plugins;

public sealed record PluginListResult(string Dir, int Count, int Failed, IReadOnlyList<PluginInfoDto> Plugins);

/// <summary>已验证并加载、且声明了前端自定义界面的原生插件。</summary>
public sealed record PluginUiEntry(string Name, string Version, string Dir, string UiAssembly, string[] Permissions);
public sealed record PluginUiListResult(int Count, IReadOnlyList<PluginUiEntry> Plugins);

/// <summary>
/// sys.plugins —— 看插件加载情况。排查「为什么我的插件没生效」时先看这里：
/// 目录对不对、dll 有没有被加载、注册了哪些方法、失败原因是什么。
/// plugin.pages —— 单独返回插件声明的页面，sys.plugins 的旧字段保持不变。
/// </summary>
public sealed class PluginModule : IDxModule
{
    public string Name => "plugin";

    public int Order => 900;   // 最后注册，插件清单里能看到前面所有模块的方法

    public void Register(IRpcMap map)
    {
        map.Handle<EmptyRequest, PluginListResult>("sys.plugins", _ =>
        {
            var all = PluginLoader.Loaded;
            return new PluginListResult(
                PluginLoader.PluginsDir(),
                all.Count,
                all.Count(p => !p.Ok),
                all);
        });

        // 页面声明单独走一个方法，sys.plugins 的旧字段一个都不动，老前端解析不受影响。
        map.Handle<EmptyRequest, PluginPageListResult>("plugin.pages", _ => PluginPageRegistry.Snapshot());
        // UI 插件清单：只返回已通过信任/加载校验且声明 uiAssembly 的插件，前端据此加载自定义页面。
        map.Handle<EmptyRequest, PluginUiListResult>("plugin.uiList", _ =>
        {
            var items = PluginLoader.LoadedUi;
            return new PluginUiListResult(items.Count, items);
        });
        map.Handle<LocalNativeInspectRequest, LocalNativeInspectResult>("plugin.inspectLocalNative", request => NativePluginStore.Inspect(request.Path));
        map.Handle<LocalNativeImportRequest, LocalNativeImportResult>("plugin.importLocalNative", request => NativePluginStore.Import(request.Path, request.Digest, request.Confirmed));
    }
}
