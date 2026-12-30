using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using DailyCheckin.Shared;
using DxWorkbench.UiContracts;

namespace DxWorkbench.App.Services;

internal sealed record PluginUiPluginEntry(
    string Name,
    string Version,
    string Dir,
    string UiAssembly,
    string[] Permissions);

internal sealed record PluginUiRegistration(
    string PluginName,
    string PageKey,
    string FullKey,
    string Title,
    string Subtitle,
    string IconPath,
    int Order,
    Func<IPluginUiContext, Control> CreateView,
    Func<Task>? Refresh,
    Action? Dispose,
    PluginUiContext Context);

internal sealed class PluginUiLoadResult
{
    public List<PluginUiRegistration> Pages { get; } = new();
    public List<PluginUiContext> Contexts { get; } = new();
    public List<string> Errors { get; } = new();
    public List<string> Logs { get; } = new();

    public void Dispose()
    {
        foreach (var context in Contexts)
        {
            try { context.Dispose(); } catch { /* 插件清理失败不影响宿主 */ }
        }
        Contexts.Clear();
        Pages.Clear();
    }
}

/// <summary>
/// 加载经内核校验过的原生 UI 插件（plugin.uiList）。
/// UI 插件运行在前端进程内，属于完全信任插件；这里再次校验 trusted.json 哈希，
/// 并为每个插件创建独立 AssemblyLoadContext，共享宿主的 Avalonia / 契约程序集。
/// </summary>
internal static class PluginUiLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly char[] KeyBadChars = [':', '.', '/', '\\', ' '];

    public static async Task<PluginUiLoadResult> LoadAsync(
        Func<Rpc> rpcProvider,
        string? dataDir = null,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        var result = new PluginUiLoadResult();
        if (Environment.GetEnvironmentVariable("DXB_SAFE_MODE") == "1")
        {
            result.Logs.Add("[插件界面] 安全模式：跳过加载 UI 插件");
            return result;
        }
        try
        {
            var rpc = rpcProvider();
            var json = await rpc.CallAsync("plugin.uiList", new { }, timeoutMs: 15000, ct).ConfigureAwait(true);
            var entries = ParseEntries(json);
            return LoadEntries(entries, rpcProvider, dataDir, log);
        }
        catch (Exception e)
        {
            result.Errors.Add("读取 UI 插件清单失败：" + e.Message);
            log?.Invoke("[插件界面] 读取 UI 插件清单失败：" + e.Message);
            return result;
        }
    }

    internal static IReadOnlyList<PluginUiPluginEntry> ParseEntries(JsonElement root)
    {
        var list = new List<PluginUiPluginEntry>();
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("plugins", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var name = Str(item, "name");
            var dir = Str(item, "dir");
            var uiAssembly = Str(item, "uiAssembly");
            if (name.Length == 0 || dir.Length == 0 || uiAssembly.Length == 0) continue;
            var permissions = new List<string>();
            if (item.TryGetProperty("permissions", out var pv) && pv.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in pv.EnumerateArray())
                {
                    if (p.ValueKind == JsonValueKind.String && p.GetString() is { Length: > 0 } s)
                        permissions.Add(s);
                }
            }
            list.Add(new PluginUiPluginEntry(name, Str(item, "version"), dir, uiAssembly, permissions.ToArray()));
        }
        return list;
    }

    internal static PluginUiLoadResult LoadEntries(
        IReadOnlyList<PluginUiPluginEntry> entries,
        Func<Rpc> rpcProvider,
        string? dataDir = null,
        Action<string>? log = null)
    {
        var result = new PluginUiLoadResult();
        if (Environment.GetEnvironmentVariable("DXB_SAFE_MODE") == "1")
        {
            result.Logs.Add("[插件界面] 安全模式：跳过加载 UI 插件");
            return result;
        }

        dataDir ??= StoragePaths.DataDir();
        var devMode = Environment.GetEnvironmentVariable("DXB_DEV_PLUGINS") == "1" &&
                      Environment.GetEnvironmentVariable("DXB_SCHEDULER_TEST") == "1";
        foreach (var entry in entries)
        {
            try
            {
                if (!devMode)
                {
                    var trustError = VerifyTrusted(entry, dataDir);
                    if (trustError.Length > 0)
                    {
                        result.Errors.Add($"{entry.Name}: {trustError}");
                        log?.Invoke($"[插件界面:{entry.Name}] 拒绝加载：{trustError}");
                        continue;
                    }
                }
                LoadOne(entry, rpcProvider, dataDir, result, log);
            }
            catch (Exception e)
            {
                var message = $"{entry.Name}: {e.GetType().Name}: {e.Message}";
                result.Errors.Add(message);
                log?.Invoke($"[插件界面:{entry.Name}] 加载失败：{e.Message}");
            }
        }
        return result;
    }

    private static void LoadOne(
        PluginUiPluginEntry entry,
        Func<Rpc> rpcProvider,
        string dataDir,
        PluginUiLoadResult result,
        Action<string>? log)
    {
        if (!IsSafeFile(entry.UiAssembly) || Path.GetFileName(entry.Dir) != entry.Name)
        {
            result.Errors.Add($"{entry.Name}: UI 插件文件名或目录无效");
            return;
        }
        var uiPath = Path.Combine(entry.Dir, entry.UiAssembly);
        if (!File.Exists(uiPath))
        {
            result.Errors.Add($"{entry.Name}: 找不到界面程序集 {entry.UiAssembly}");
            return;
        }

        var context = (PluginUiLoadContext?)null;
        Assembly assembly;
        try
        {
            context = new PluginUiLoadContext(uiPath, "ui:" + entry.Name);
            assembly = context.LoadFromAssemblyPath(uiPath);
        }
        catch (Exception e)
        {
            // 加载上下文不可回收：单个插件加载失败时只需记录错误，其他插件继续加载。
            result.Errors.Add($"{entry.Name}: 加载界面程序集失败：{e.GetType().Name}: {e.Message}");
            log?.Invoke($"[插件界面:{entry.Name}] 加载界面程序集失败：{e.Message}");
            return;
        }

        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            types = e.Types.Where(t => t is not null).Cast<Type>().ToArray();
            if (types.Length == 0)
            {
                var detail = string.Join("; ", e.LoaderExceptions.Where(x => x is not null)
                    .Select(x => x!.Message).Distinct().Take(3));
                result.Errors.Add($"{entry.Name}: 读取界面类型失败：{detail}");
                return;
            }
        }

        var uiTypes = types.Where(t => t is { IsAbstract: false, IsInterface: false } &&
                                       typeof(IPluginUi).IsAssignableFrom(t)).ToList();
        if (uiTypes.Count == 0)
        {
            result.Errors.Add($"{entry.Name}: 未找到实现 IPluginUi 的类型");
            log?.Invoke($"[插件界面:{entry.Name}] 未找到实现 IPluginUi 的类型");
            return;
        }

        foreach (var type in uiTypes)
        {
            IPluginUi plugin;
            try
            {
                plugin = (IPluginUi)Activator.CreateInstance(type)!;
            }
            catch (Exception e)
            {
                result.Errors.Add($"{entry.Name}: 创建界面插件实例失败：{e.GetType().Name}: {e.Message}");
                continue;
            }
            if (!string.Equals(plugin.Name, entry.Name, StringComparison.Ordinal))
            {
                result.Errors.Add($"{entry.Name}: 界面插件 Name「{plugin.Name}」与包名不一致");
                log?.Invoke($"[插件界面:{entry.Name}] 界面插件 Name「{plugin.Name}」与包名不一致");
                continue;
            }

            var dataDirectory = Path.Combine(dataDir, "plugin-data", entry.Name, "ui");
            try { Directory.CreateDirectory(dataDirectory); } catch { /* 目录不可写时由插件按需处理 */ }
            var registerContext = new PluginUiContext(entry, dataDirectory, rpcProvider, log);
            try
            {
                plugin.Register(registerContext);
            }
            catch (Exception e)
            {
                registerContext.Dispose();
                result.Errors.Add($"{entry.Name}: Register 抛异常：{e.GetType().Name}: {e.Message}");
                log?.Invoke($"[插件界面:{entry.Name}] Register 抛异常：{e.Message}");
                continue;
            }

            var pages = registerContext.Navigation.Pages;
            if (pages.Count == 0)
            {
                result.Logs.Add($"[插件界面:{entry.Name}] 已加载但未注册页面");
                log?.Invoke($"[插件界面:{entry.Name}] 已加载但未注册页面");
                registerContext.Dispose();
                continue;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var added = 0;
            foreach (var page in pages)
            {
                var key = (page.Key ?? "").Trim();
                if (!IsValidPageKey(key))
                {
                    result.Errors.Add($"{entry.Name}: 页面 key 无效：{key}");
                    continue;
                }
                if (!seen.Add(key))
                {
                    result.Errors.Add($"{entry.Name}: 页面 key 重复：{key}");
                    continue;
                }
                if (page.CreateView is null)
                {
                    result.Errors.Add($"{entry.Name}: 页面 {key} 缺少 CreateView");
                    continue;
                }
                var fullKey = $"pluginui.{entry.Name}.{key}";
                if (PageCatalog.Find(fullKey) is not null)
                {
                    result.Errors.Add($"{entry.Name}: 页面 key 与已有页面冲突：{fullKey}");
                    continue;
                }
                var title = (page.Title ?? "").Trim();
                if (title.Length == 0) title = entry.Name;
                var icon = NormalizeIcon(page.IconPath);
                result.Pages.Add(new PluginUiRegistration(
                    entry.Name, key, fullKey, title, (page.Subtitle ?? "").Trim(), icon,
                    page.Order > 0 ? page.Order : 100, page.CreateView, page.Refresh, page.Dispose, registerContext));
                added++;
            }
            if (added == 0)
            {
                registerContext.Dispose();
                continue;
            }
            result.Contexts.Add(registerContext);
            result.Logs.Add($"[插件界面:{entry.Name}] 已加载 {added} 个页面");
            log?.Invoke($"[插件界面:{entry.Name}] 已加载 {added} 个页面");
        }
    }

    private static string NormalizeIcon(string? iconPath)
    {
        var text = (iconPath ?? "").Trim();
        if (text.Length == 0) return Icons.Toolbox;
        try
        {
            _ = StreamGeometry.Parse(text);
            return text;
        }
        catch
        {
            return Icons.Toolbox;
        }
    }

    private static bool IsSafeFile(string value) =>
        value.Length > 0 && value.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileName(value) == value && !value.Contains('/') && !value.Contains('\\');

    private static bool IsValidPageKey(string key)
    {
        if (key.Length is < 1 or > 32) return false;
        if (key.Any(c => !(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_'))) return false;
        return !key.Contains('.') && !KeyBadChars.Any(c => key.Contains(c));
    }

    private static string VerifyTrusted(PluginUiPluginEntry entry, string dataDir)
    {
        if (!IsSafeFile(entry.UiAssembly)) return "界面程序集文件名无效";
        if (Path.GetFileName(entry.Name) != entry.Name) return "插件名无效";
        var expectedDir = Path.GetFullPath(Path.Combine(dataDir, "plugins", entry.Name));
        var actualDir = Path.GetFullPath(entry.Dir);
        if (!string.Equals(expectedDir, actualDir, StringComparison.OrdinalIgnoreCase))
            return "插件目录不在受信任位置";
        var trustPath = Path.Combine(dataDir, "plugins", "trusted.json");
        if (!File.Exists(trustPath)) return "缺少 plugins/trusted.json";
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(trustPath));
            if (document.RootElement.ValueKind != JsonValueKind.Array) return "信任清单格式无效";
            JsonElement? match = null;
            foreach (var trustItem in document.RootElement.EnumerateArray())
            {
                if (trustItem.ValueKind == JsonValueKind.Object &&
                    string.Equals(Str(trustItem, "name"), entry.Name, StringComparison.Ordinal))
                {
                    match = trustItem;
                    break;
                }
            }
            if (match is null) return "信任清单中没有该插件";
            var item = match.Value;
            if (!string.Equals(Str(item, "uiAssembly"), entry.UiAssembly, StringComparison.Ordinal))
                return "界面程序集与信任清单不一致";
            if (!HasUiPermission(item)) return "信任清单未记录 ui 权限";
            if (!item.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Object ||
                !files.TryGetProperty(entry.UiAssembly, out var hashValue) ||
                hashValue.ValueKind != JsonValueKind.String)
                return "信任清单缺少界面程序集哈希";
            var expectedHash = hashValue.GetString() ?? "";
            var uiPath = Path.Combine(actualDir, entry.UiAssembly);
            if (!File.Exists(uiPath)) return "找不到界面程序集";
            var actualHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(uiPath)));
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                return "界面程序集哈希不一致";
            return "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return "读取信任清单失败：" + e.Message;
        }
    }

    private static bool HasUiPermission(JsonElement item)
    {
        if (!item.TryGetProperty("permissions", out var permissions) ||
            permissions.ValueKind != JsonValueKind.Array) return false;
        foreach (var p in permissions.EnumerateArray())
            if (p.ValueKind == JsonValueKind.String && p.GetString() == "ui") return true;
        return false;
    }

    private static string Str(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) &&
        v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private sealed class PluginUiLoadContext : AssemblyLoadContext
    {
        private static readonly string[] SharedPrefixes =
            ["Avalonia", "DxWorkbench", "SkiaSharp", "System", "Microsoft", "CommunityToolkit"];

        private readonly string _dir;
        private readonly AssemblyDependencyResolver? _resolver;

        public PluginUiLoadContext(string mainAssemblyPath, string name) : base(name, isCollectible: false)
        {
            _dir = Path.GetDirectoryName(mainAssemblyPath)!;
            try { _resolver = new AssemblyDependencyResolver(mainAssemblyPath); }
            catch { _resolver = null; }
        }

        protected override Assembly? Load(AssemblyName name)
        {
            var simple = name.Name ?? "";
            if (simple.Length == 0) return null;
            if (SharedPrefixes.Any(p => simple.Equals(p, StringComparison.OrdinalIgnoreCase) ||
                                        simple.StartsWith(p + ".", StringComparison.OrdinalIgnoreCase)))
                return null;
            if (Default.Assemblies.Any(a => string.Equals(a.GetName().Name, simple, StringComparison.OrdinalIgnoreCase)))
                return null;
            var path = _resolver?.ResolveAssemblyToPath(name);
            if (path is null)
            {
                var candidate = Path.Combine(_dir, simple + ".dll");
                if (File.Exists(candidate)) path = candidate;
            }
            return path is null ? null : LoadFromAssemblyPath(path);
        }
    }
}

internal sealed class PluginUiContext : IPluginUiContext, IDisposable
{
    private readonly Action<string>? _log;
    public PluginUiContext(PluginUiPluginEntry entry, string dataDir, Func<Rpc> rpcProvider, Action<string>? log)
    {
        PluginName = entry.Name;
        PluginDir = entry.Dir;
        DataDir = dataDir;
        _log = log;
        Navigation = new PluginUiNavigation(entry.Name);
        DialogService = new PluginUiDialogs(log);
        Dialogs = DialogService;
        Rpc = new PluginUiRpc(rpcProvider, entry.Name);
        Theme = new PluginUiTheme();
    }

    public string PluginName { get; }
    public string PluginDir { get; }
    public string DataDir { get; }
    public PluginUiNavigation Navigation { get; }
    public PluginUiDialogs DialogService { get; }
    public IPluginNavigation NavInterface => Navigation;
    public IPluginDialogs Dialogs { get; }
    public IPluginRpc Rpc { get; }
    public IPluginTheme Theme { get; }

    IPluginNavigation IPluginUiContext.Navigation => NavInterface;

    public void Log(string message)
    {
        var line = $"[plugin-ui:{PluginName}] {message}";
        CrashLog.Write(line);
        _log?.Invoke(line);
    }

    public void Dispose() => DialogService.CloseAll();
}

internal sealed class PluginUiNavigation : IPluginNavigation
{
    private readonly string _pluginName;
    public PluginUiNavigation(string pluginName) => _pluginName = pluginName;
    public List<PluginUiPage> Pages { get; } = new();

    public void RegisterPage(PluginUiPage page)
    {
        if (page is null) throw new ArgumentNullException(nameof(page));
        Pages.Add(page);
    }

    public bool Open(string pageKey)
    {
        var key = (pageKey ?? "").Trim();
        if (!Pages.Any(p => string.Equals(p.Key, key, StringComparison.Ordinal))) return false;
        PageNav.Go($"pluginui.{_pluginName}.{key}");
        return true;
    }
}

internal sealed class PluginUiRpc : IPluginRpc
{
    private readonly Func<Rpc> _rpcProvider;
    private readonly string _prefix;
    public PluginUiRpc(Func<Rpc> rpcProvider, string pluginName)
    {
        _rpcProvider = rpcProvider;
        _prefix = pluginName + ".";
    }

    private void CheckMethod(string method)
    {
        if (string.IsNullOrWhiteSpace(method) || !method.StartsWith(_prefix, StringComparison.Ordinal))
            throw new InvalidOperationException($"UI 插件只能调用本插件前缀 RPC：{_prefix}*");
    }

    public Task<JsonElement> CallAsync(string method, object? parameters = null,
        int timeoutMs = 30000, CancellationToken ct = default)
    {
        CheckMethod(method);
        return _rpcProvider().CallAsync(method, parameters, timeoutMs, ct);
    }

    public Task<JsonElement> RunJobAsync(string method, object? parameters = null,
        Action<PluginJobProgress>? onProgress = null, CancellationToken ct = default)
    {
        CheckMethod(method);
        return _rpcProvider().RunJobAsync(method, parameters,
            onProgress: p => onProgress?.Invoke(new PluginJobProgress(p.Job, p.Phase, p.Done, p.Total, p.Text)),
            ct: ct);
    }
}

internal sealed class PluginUiDialogs : IPluginDialogs
{
    private readonly List<Window> _open = new();
    private readonly Action<string>? _log;

    public PluginUiDialogs(Action<string>? log = null) => _log = log;

    public bool HasOpenWindows { get { lock (_open) return _open.Count > 0; } }

    public Task InfoAsync(string title, string message) => Ui.InfoAsync(title, message);
    public Task<bool> ConfirmAsync(string title, string message, string ok = "确定", string cancel = "取消")
        => Ui.ConfirmAsync(title, message, ok, cancel);

    public Task<string?> PromptAsync(string title, string label, string initial = "",
        bool multiline = false, bool password = false)
        => Ui.PromptAsync(title, label, initial, multiline, password);

    public Task<string?> PickFileAsync(string title, bool save = false, string? suggestedName = null,
        params PluginFileFilter[] filters)
        => Ui.PickFileAsync(title, save, suggestedName,
            filters.Select(f => (f.Name, f.Patterns)).ToArray());

    public Task<string?> PickFolderAsync(string title, string? startAt = null)
        => Ui.PickFolderAsync(title, startAt);

    public Task<T?> ShowDialogAsync<T>(Window dialog)
    {
        if (dialog is null) throw new ArgumentNullException(nameof(dialog));
        if (Dispatcher.UIThread.CheckAccess()) return ShowDialogCoreAsync<T>(dialog);
        var tcs = new TaskCompletionSource<T?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(async () =>
        {
            try { tcs.TrySetResult(await ShowDialogCoreAsync<T>(dialog)); }
            catch (Exception e) { tcs.TrySetException(e); }
        });
        return tcs.Task;
    }

    private async Task<T?> ShowDialogCoreAsync<T>(Window dialog)
    {
        lock (_open) _open.Add(dialog);
        try
        {
            if (Ui.Shell is { IsVisible: true } owner)
                return await dialog.ShowDialog<T>(owner);
            var closed = new TaskCompletionSource<T?>();
            dialog.Closed += (_, _) => closed.TrySetResult(default);
            dialog.Show();
            return await closed.Task;
        }
        finally
        {
            lock (_open) _open.Remove(dialog);
        }
    }

    public void CloseAll()
    {
        void Close()
        {
            List<Window> windows;
            lock (_open) windows = _open.ToList();
            foreach (var window in windows)
            {
                try { window.Close(); } catch { /* ignore */ }
            }
            lock (_open) _open.Clear();
        }
        if (Dispatcher.UIThread.CheckAccess()) Close();
        else Dispatcher.UIThread.Post(Close);
    }
}

internal sealed class PluginUiTheme : IPluginTheme
{
    public bool IsDark => ThemeService.IsDarkNow;

    public event Action? Changed
    {
        add => ThemeService.Changed += value;
        remove => ThemeService.Changed -= value;
    }

    public IBrush Brush(string tokenKey) => ThemeService.Brush(tokenKey);

    public Geometry? Icon(string key)
    {
        if (Application.Current is { } app)
        {
            if (app.TryGetResource(key, app.ActualThemeVariant, out var value) && value is Geometry geometry)
                return geometry;
            if (app.TryGetResource(key, ThemeVariant.Default, out value) && value is Geometry fallback)
                return fallback;
        }
        return null;
    }
}