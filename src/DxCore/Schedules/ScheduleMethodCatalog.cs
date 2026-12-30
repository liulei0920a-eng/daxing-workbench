using DxCore.Market;
using DxCore.Plugins;

namespace DxCore.Schedules;

/// <summary>
/// 定时任务方法白名单：只允许已启用官方插件模块 + 当前已加载且通过校验的本地插件提供的接口，
/// 并排除不可逆操作。创建/更新时校验一次，执行前再按同一份快照复核归属，插件卸载或停用后任务不会继续调用。
/// </summary>
internal static class ScheduleMethodCatalog
{
    internal static IReadOnlyList<ScheduleMethodDto> Snapshot()
    {
        var methods = new List<ScheduleMethodDto>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var allRpc = RpcHost.MethodNames;

        foreach (var entry in NativeTools.All)
        {
            if (!MarketStore.Current.Enabled(entry.Key)) continue;
            foreach (var method in allRpc
                         .Where(m => NativeTools.Owner(m) == entry.Key && ScheduleRules.IsAllowedMethod(m))
                         .OrderBy(m => m, StringComparer.Ordinal))
            {
                if (!seen.Add(method)) continue;
                methods.Add(new ScheduleMethodDto(
                    method,
                    $"{entry.Name} · {method}",
                    "daxing." + entry.Key,
                    "official",
                    entry.Description,
                    ScheduleRules.ClassifyRisk(method)));
            }
        }

        foreach (var plugin in PluginLoader.Loaded.Where(p => p.Ok))
        {
            var pluginName = string.IsNullOrWhiteSpace(plugin.Name) ? "本地插件" : plugin.Name;
            var description = string.IsNullOrWhiteSpace(plugin.Description) ? "本地插件接口" : plugin.Description;
            foreach (var method in plugin.Methods
                         .Where(ScheduleRules.IsAllowedMethod)
                         .Distinct(StringComparer.Ordinal)
                         .OrderBy(m => m, StringComparer.Ordinal))
            {
                if (!seen.Add(method)) continue;
                methods.Add(new ScheduleMethodDto(
                    method,
                    $"{pluginName} · {method}",
                    pluginName,
                    "plugin",
                    description,
                    ScheduleRules.ClassifyRisk(method)));
            }
        }

        return methods
            .OrderBy(m => m.Source == "official" ? 0 : 1)
            .ThenBy(m => m.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static ScheduleMethodDto? Find(string method, IReadOnlyList<ScheduleMethodDto>? snapshot = null)
        => (snapshot ?? Snapshot()).FirstOrDefault(m => string.Equals(m.Method, method, StringComparison.Ordinal));

    internal static bool IsScheduledMethod(string method) => Find(method) is not null;

    internal static string LabelFor(string method) => Find(method)?.Label ?? method;
}