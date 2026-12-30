using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DxWorkbench.App.ViewModels;

namespace DxWorkbench.App.Services;

/// <summary>
/// 无头界面探针：起后端 → 逐页 EnsureLoadedAsync → 导出每页结构化状态 → 退出。
///
/// 给 agent / CI 用来代替「截图 + 认坐标 + 点按钮」：验证的是每页真的能加载、
/// Status 没报错、数据条数正常，全部是文本断言，不依赖窗口和显示。
///
/// 不进 Avalonia 生命周期、不建窗口、不建托盘，只用 Rpc 与 VM——因此不会被
/// 单实例锁、DPI、主题资源影响。失败也写 JSON（每页带 error），便于定位。
/// </summary>
public static class UiProbe
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    /// <summary>可由环境或命令行指定的输出路径；默认落系统临时目录。</summary>
    public static int Run(string[] args)
    {
        var outPath = Arg(args, "--out")
                      ?? Path.Combine(Path.GetTempPath(), "dx-ui-probe.json");
        var only = Arg(args, "--page");
        var timeoutMs = int.TryParse(Arg(args, "--timeout"), out var t) ? t : 120000;

        var result = new JsonObject
        {
            ["probe"] = "ui",
            ["time"] = DateTimeOffset.Now.ToString("o"),
            ["filter"] = only,
            ["pages"] = new JsonArray(),
        };
        var pages = (JsonArray)result["pages"]!;

        BackendClient? backend = null;
        try
        {
            backend = new BackendClient();
            backend.StartAsync(timeoutMs).GetAwaiter().GetResult();
            var rpc = new Rpc(backend);
            result["backend"] = new JsonObject
            {
                ["connected"] = backend.IsRunning,
                ["pid"] = backend.Pid,
            };

            var market=rpc.MarketListAsync().GetAwaiter().GetResult();
            var enabled=market.Items.Where(item=>item.Enabled).Select(item=>item.Package.GetProperty("id").GetString()).ToHashSet();
            foreach (var descriptor in PageCatalog.All.Where(d=>d.Key is "workspace" or "tasks" or "plugin-pages" or "native-pages" or "update" or "dev-pages" || enabled.Contains("daxing."+d.Key)))
            {
                if (!string.IsNullOrWhiteSpace(only) &&
                    !descriptor.Key.Contains(only, StringComparison.OrdinalIgnoreCase) &&
                    !descriptor.Title.Contains(only, StringComparison.OrdinalIgnoreCase))
                    continue;

                pages.Add(ProbePage(descriptor, rpc,enabled));
            }
        }
        catch (Exception e)
        {
            result["error"] = $"{e.GetType().Name}: {e.Message}";
        }
        finally
        {
            try { backend?.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { /* ignore */ }
        }

        var summary = pages.Select(p => (JsonObject)p!).ToList();
        result["summary"] = new JsonObject
        {
            ["count"] = pages.Count,
            ["loaded"] = summary.Count(p => Bool(p, "loaded")),
            ["failed"] = summary.Count(p => !Bool(p, "loaded")),
            ["withStatus"] = summary.Count(p => Str(p, "status").Length > 0),
        };

        var text = result.ToJsonString(JsonOpts);
        var full = Path.GetFullPath(outPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text, new UTF8Encoding(false));
        Console.Error.WriteLine($"UI 探针写入 {full}");
        Console.Error.WriteLine(result["summary"]!.ToJsonString(JsonOpts));

        // 后端错误或任一页面加载失败 → 退出码 1，方便 CI 直接判定
        return ExitCode(result);
    }

    public static int ExitCode(JsonObject result) => result["error"] is not null
        || (result["summary"]?["failed"]?.GetValue<int>() ?? 0) > 0 ? 1 : 0;

    private static bool Bool(JsonObject o, string key)
        => o[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    private static string Str(JsonObject o, string key)
        => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    private static JsonObject ProbePage(PageDescriptor descriptor, Rpc rpc,HashSet<string?> enabled)
    {
        var vm = descriptor.Create(rpc);
        if(vm is AboutPageViewModel about)
        {
            about.HasBusinessPlugin=enabled.Contains("daxing.business");
            about.HasLibraryPlugin=enabled.Contains("daxing.docs");
            about.HasReleasePlugin=enabled.Contains("daxing.release");
        }
        var page = new JsonObject
        {
            ["key"] = descriptor.Key,
            ["title"] = descriptor.Title,
            ["viewmodel"] = vm.GetType().Name,
        };
        try
        {
            vm.EnsureLoadedAsync().GetAwaiter().GetResult();
            page["loaded"] = vm.Loaded;
            page["busy"] = vm.Busy;
            page["implemented"] = vm.IsImplemented;
            page["status"] = vm.Status;
            page["subtitle"] = vm.Subtitle;
            page["properties"] = ExportProperties(vm);
        }
        catch (Exception e)
        {
            page["loaded"] = false;
            page["error"] = $"{e.GetType().Name}: {e.Message}";
        }
        return page;
    }

    /// <summary>
    /// 导出 VM 的公开标量属性（字符串/数字/布尔/枚举/集合条数）。
    /// 跳过 Rpc、命令、Brush/Geometry 等 GUI 类型与缓慢属性。
    /// </summary>
    private static JsonObject ExportProperties(object vm)
    {
        var obj = new JsonObject();
        foreach (var p in vm.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.GetIndexParameters().Length > 0 || !p.CanRead) continue;
            var type = p.PropertyType;
            // 命令、GUI 对象、RPC 句柄都跳过
            if (typeof(System.Windows.Input.ICommand).IsAssignableFrom(type) ||
                type == typeof(Rpc) || type.Namespace?.StartsWith("Avalonia") == true)
                continue;
            object? value;
            try { value = p.GetValue(vm); } catch { continue; }

            JsonNode? node = value switch
            {
                null => null,
                string s => JsonValue.Create(s.Length > 300 ? s[..300] + "…" : s),
                bool b => JsonValue.Create(b),
                int i => JsonValue.Create(i),
                long l => JsonValue.Create(l),
                double d => JsonValue.Create(d),
                decimal m => JsonValue.Create((double)m),
                Enum e => JsonValue.Create(e.ToString()),
                System.Collections.ICollection c => JsonValue.Create(c.Count),
                _ => ScalarFallback(value),
            };
            if (node is not null) obj[p.Name] = node;
        }
        return obj;
    }

    private static JsonNode? ScalarFallback(object value)
    {
        // 只有值类型/简单类型才.ToString，复杂对象跳过，避免把整个 DTO 图都倒出来
        var t = value.GetType();
        if (t.IsPrimitive || t == typeof(Guid) || t == typeof(DateTime) || t == typeof(DateTimeOffset))
            return JsonValue.Create(value.ToString());
        return null;
    }

    private static string? Arg(string[] args, string key)
    {
        for (var i = 0; i < args.Length - 1; i++)
            if (args[i] == key) return args[i + 1];
        return null;
    }
}
