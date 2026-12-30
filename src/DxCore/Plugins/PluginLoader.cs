using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using DxCore.Capabilities;
using DxCore.Contracts;
using DxCore.Modules;
using DxCore.Schedules;

namespace DxCore.Plugins;

/// <summary>
/// 插件契约。二开者实现这个接口、编译成 dll、丢进 plugins 目录就能给内核加 RPC 方法，
/// 不需要重新打包 626MB 的整包。
///
/// 约束（刻意的）：
///   * 插件扩展后端 RPC，也能声明通用配置驱动的页面（plugin.json 的 pages
///     或 ctx.RegisterPage）—— 页面配置经 plugin.pages 交给前端渲染；
///   * 不能覆盖已存在的方法名，冲突直接注册失败，避免插件把内置功能顶掉；
///   * 页面 key 冲突/声明坏掉只让这一条页面带 Error，不影响插件的 RPC；
///   * Register 抛异常只会让这一个插件失效，不影响主程序和其它插件。
/// </summary>
public interface IDxPlugin
{
    /// <summary>插件名，用于日志与 sys.plugins 展示。</summary>
    string Name { get; }

    string Version { get; }

    string Description => "";

    /// <summary>注册入口。只在这里登记 RPC，不要做耗时初始化。</summary>
    void Register(IPluginContext ctx);
}

/// <summary>插件能拿到的东西。刻意收窄：只给注册口、容器和日志。</summary>
public interface IPluginContext
{
    /// <summary>RPC 注册口。方法名建议用 "插件名.动作"，避免和内置前缀撞车。</summary>
    IRpcMap Map { get; }

    /// <summary>服务容器（按插件声明权限门控：配置、任务器、三大能力）。</summary>
    DxServices Services { get; }

    /// <summary>插件自己的目录，放资源文件用。</summary>
    string PluginDir { get; }

    /// <summary>插件专属数据目录（&lt;数据目录&gt;/plugin-data/&lt;插件名&gt;/backend），可读写。</summary>
    string DataDir { get; }

    /// <summary>是否声明了某项权限；旧权限 business 视为包含 business.read / business.write。</summary>
    bool HasPermission(string permission);

    /// <summary>写日志（会进 app.log，并带 [plugin:名字] 前缀）。</summary>
    void Log(string message);

    /// <summary>
    /// 登记一个配置驱动的页面。key 全局唯一且不能撞内置页面；冲突只记录错误页，
    /// 不抛异常、不影响本插件已经注册的 RPC（前端 plugin.pages 里能看到 Error）。
    /// </summary>
    void RegisterPage(PluginPageDescriptor page);
}

/// <summary>插件加载结果，给 sys.plugins 和 --mode plugins 用。</summary>
public sealed record PluginInfoDto(
    string Name,
    string Version,
    string Description,
    string Dir,
    string Assembly,
    bool Ok,
    string Error,
    IReadOnlyList<string> Methods);

/// <summary>
/// 扫描并加载插件。目录：&lt;数据目录&gt;\plugins\&lt;插件名&gt;\
///
/// 每个插件目录可以放一个可选的 plugin.json：
///   { "assembly": "MyPlugin.dll", "enabled": true, "name": "显示名",
///     "pages": [{ "key": "runs", "title": "运行记录", "kind": "table", "rpc": "my.list" }] }
/// 仅开发模式可加载，必须声明入口。
///
/// 关于 AssemblyLoadContext：内核是 PublishSingleFile 发布的，主程序集已经在
/// Default 上下文里。这里给每个插件单独开一个上下文，Load 返回 null 时回落到
/// Default —— 于是插件引用 DxCore 的类型能解析到已加载的那一份，不会出现
/// 「两份 DxCore、接口类型不相等」的经典坑。
/// </summary>
public static class PluginLoader
{
    private static readonly List<PluginInfoDto> Results = new();
    private static readonly List<PluginUiEntry> UiEntries = new();
    private static readonly object Gate = new();

    public static IReadOnlyList<PluginInfoDto> Loaded
    {
        get { lock (Gate) return Results.ToList(); }
    }

    public static IReadOnlyList<PluginUiEntry> LoadedUi
    {
        get { lock (Gate) return UiEntries.ToList(); }
    }

    public static string PluginsDir()
    {
        var dir = Path.Combine(Store.AppDir(), "plugins");
        Directory.CreateDirectory(dir);
        return dir;
    }

    internal static IEnumerable<string> PluginDirectories(string root) =>
        Directory.EnumerateDirectories(root).Where(dir =>
            !Path.GetFileName(dir).StartsWith(".install-", StringComparison.OrdinalIgnoreCase));

    /// <summary>扫描并注册插件。重复调用不会重复加载（进程内只跑一次）。</summary>
    public static void LoadAll(IRpcMap map, bool allowDev = false)
    {
        lock (Gate)
        {
            if (Results.Count > 0) return;
        }
        PluginPageRegistry.Reset();

        var root = PluginsDir();
        var dirs = PluginDirectories(root).ToArray();
        var trusted = allowDev ? null : NativePluginStore.LoadTrusted();
        if (dirs.Length == 0)
        {
            Store.Log($"[插件] 目录为空：{root}");
            return;
        }

        foreach (var dir in dirs.OrderBy(d => d, StringComparer.Ordinal))
        {
            TrustedNativePlugin? trustedEntry = null;
            if (!allowDev)
            {
                var name = Path.GetFileName(dir);
                if (trusted is null || !trusted.TryGetValue(name, out var entry))
                {
                    lock (Gate) Results.Add(new PluginInfoDto(name, "", "", dir, "", false,
                        "未受信任的原生插件，需在「工作区 → 导入原生插件」确认安装", Array.Empty<string>()));
                    continue;
                }
                trustedEntry = entry;
                if (!NativePluginStore.VerifyTrusted(dir, entry, out var error))
                {
                    lock (Gate) Results.Add(new PluginInfoDto(entry.Name, entry.Version, entry.Description, dir,
                        entry.Assembly, false, $"信任校验失败：{error}", Array.Empty<string>()));
                    continue;
                }
            }
            var existingManifest = ReadManifest(dir);
            if (existingManifest?.Execution == "worker") continue; // 由 PluginWorkerManager 启动独立进程
            var loaded = LoadOne(dir, map);
            foreach (var info in loaded)
            {
                lock (Gate) Results.Add(info);
                Store.Log(info.Ok
                    ? $"[插件] {info.Name} {info.Version} 已加载（{info.Methods.Count} 个方法）"
                    : $"[插件] {info.Name} 加载失败：{info.Error}");
            }
            if (loaded.Any(info => info.Ok))
            {
                var manifest = ReadManifest(dir);
                if (manifest?.UiAssembly is { Length: > 0 } uiAssembly &&
                    manifest.Name is { Length: > 0 } pluginName &&
                    Path.GetFileName(uiAssembly) == uiAssembly &&
                    uiAssembly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    var permissions = trustedEntry?.Permissions ?? manifest.Permissions ?? Array.Empty<string>();
                    lock (Gate)
                        UiEntries.Add(new PluginUiEntry(pluginName, manifest.Version ?? "", dir, uiAssembly, permissions));
                }
            }
        }
    }

    internal static void ResetForTests()
    {
        lock (Gate) { Results.Clear(); UiEntries.Clear(); }
        PluginPageRegistry.Reset();
    }

    internal static void AddExternalResult(PluginInfoDto info)
    {
        lock (Gate) Results.Add(info);
    }

    private static List<PluginInfoDto> LoadOne(string dir, IRpcMap map)
    {
        var result = new List<PluginInfoDto>();
        var name = Path.GetFileName(dir);
        var manifest = ReadManifest(dir);

        if (manifest?.Enabled == false)
        {
            result.Add(new PluginInfoDto(manifest.Name ?? name, manifest.Version ?? "",
                "已禁用", dir, "", false, "plugin.json 里 enabled=false", Array.Empty<string>()));
            return result;
        }

        if (manifest?.Assembly is not { Length: > 0 } asm || Path.GetFileName(asm)!=asm ||
            !asm.EndsWith(".dll",StringComparison.OrdinalIgnoreCase))
        {
            result.Add(new PluginInfoDto(name,"","",dir,"",false,"缺少有效的清单或入口",Array.Empty<string>()));
            return result;
        }
        var dlls = new[] { Path.Combine(dir, asm) };

        var found = 0;
        foreach (var dll in dlls)
        {
            if (!File.Exists(dll)) continue;
            var loaded = LoadAssembly(dir, dll, map, manifest);
            found += loaded.Count;
            result.AddRange(loaded);
        }

        if (found == 0)
        {
            result.Add(new PluginInfoDto(manifest?.Name ?? name, manifest?.Version ?? "", "",
                dir, string.Join(", ", dlls.Select(Path.GetFileName)), false,
                "没有找到实现 IDxPlugin 的类型（插件需引用 DxCore 并实现该接口）",
                Array.Empty<string>()));
        }

        // 声明式页面：目录里至少有一个插件成功加载才登记，避免页面指向根本不存在的 RPC。
        // 页面声明坏掉只影响这条页面（plugin.pages 里带 Error），不改变上面的 Ok 判定。
        if (result.Any(r => r.Ok))
        {
            var owner = manifest?.Name ?? name;
            if (manifest?.PagesError is { Length: > 0 } err)
                PluginPageRegistry.AddManifestError(owner, err);
            if (manifest?.Pages is { Count: > 0 })
                PluginPageRegistry.AddFromManifest(owner, manifest.Pages);
        }
        return result;
    }

    private static List<PluginInfoDto> LoadAssembly(string dir, string dll, IRpcMap map, Manifest? manifest)
    {
        var result = new List<PluginInfoDto>();
        var file = Path.GetFileName(dll);
        AssemblyLoadContext? alc = null;
        Assembly asm;
        try
        {
            alc = new PluginLoadContext(dll, Path.GetFileNameWithoutExtension(dll));
            asm = alc.LoadFromAssemblyPath(dll);
        }
        catch (Exception e)
        {
            alc?.Unload();
            result.Add(new PluginInfoDto(manifest?.Name ?? Path.GetFileNameWithoutExtension(dll),
                "", "", dir, file, false, $"加载程序集失败：{e.GetType().Name}: {e.Message}",
                Array.Empty<string>()));
            return result;
        }

        Type[] types;
        try
        {
            types = asm.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            types = e.Types.Where(t => t is not null).Cast<Type>().ToArray();
            if (types.Length == 0)
            {
                result.Add(new PluginInfoDto(manifest?.Name ?? Path.GetFileNameWithoutExtension(dll),
                    "", "", dir, file, false,
                    "反射读类型失败：" + string.Join("; ", e.LoaderExceptions
                        .Where(x => x is not null).Select(x => x!.Message).Distinct().Take(3)),
                    Array.Empty<string>()));
                return result;
            }
        }

        var pluginTypes = types.Where(t => t is { IsAbstract: false, IsInterface: false }
                                           && typeof(IDxPlugin).IsAssignableFrom(t)).ToList();
        if (pluginTypes.Count == 0) return result;

        foreach (var type in pluginTypes)
        {
            IDxPlugin plugin;
            try
            {
                plugin = (IDxPlugin)Activator.CreateInstance(type)!;
            }
            catch (Exception e)
            {
                result.Add(new PluginInfoDto(type.Name, "", "", dir, file, false,
                    $"创建实例失败：{e.GetType().Name}: {e.Message}", Array.Empty<string>()));
                continue;
            }

            var permissions = manifest?.Permissions is { Length: > 0 } declared
                ? declared : ["network", "business", "automation"];
            var ctx = new PluginContext(new GuardedRpcMap(map), dir, manifest?.Name ?? plugin.Name, permissions);
            var before = RpcContracts.Methods().Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
            try
            {
                plugin.Register(ctx);
            }
            catch (Exception e)
            {
                result.Add(new PluginInfoDto(manifest?.Name ?? plugin.Name, plugin.Version,
                    plugin.Description, dir, file, false,
                    $"Register 抛异常：{e.GetType().Name}: {e.Message}", ctx.Registered));
                continue;
            }

            var added = ctx.Registered;
            var clash = added.Where(before.Contains).ToList();
            result.Add(new PluginInfoDto(
                manifest?.Name ?? plugin.Name,
                manifest?.Version is { Length: > 0 } v ? v : plugin.Version,
                plugin.Description, dir, file,
                clash.Count == 0,
                clash.Count == 0 ? "" : "方法名与内置方法冲突，已拒绝：" + string.Join(", ", clash),
                added));
        }
        return result;
    }

    private static Manifest? ReadManifest(string dir)
    {
        var path = Path.Combine(dir, "plugin.json");
        if (!File.Exists(path)) return null;
        try
        {
            var o = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            if (o is null) return null;

            JsonArray? pages = null;
            string? pagesError = null;
            if (o.TryGetPropertyValue("pages", out var pv) && pv is not null)
            {
                if (pv is JsonArray arr) pages = arr.DeepClone() as JsonArray;
                else pagesError = "plugin.json 的 pages 必须是数组";
            }

            var permissions = new List<string>();
            if (o["permissions"] is JsonArray permissionArray)
                foreach (var item in permissionArray)
                    if (item is JsonValue value && value.TryGetValue<string>(out var permission) &&
                        permission.Length > 0 && !permissions.Contains(permission))
                        permissions.Add(permission);
            return new Manifest(
                o["name"]?.GetValue<string>(),
                o["version"]?.GetValue<string>(),
                o["assembly"]?.GetValue<string>(),
                o["uiAssembly"]?.GetValue<string>(),
                o["enabled"] is null || (o["enabled"]!.GetValue<bool>()),
                permissions.ToArray(), pages, pagesError,
                Execution: NativePluginStore.NormalizeExecution(o["execution"]?.GetValue<string>()));
        }
        catch
        {
            return null;   // 清单损坏拒绝加载
        }
    }

    private sealed record Manifest(string? Name, string? Version, string? Assembly, string? UiAssembly, bool Enabled,
        string[]? Permissions, JsonArray? Pages, string? PagesError, string Execution = "inproc");

    // ------------------------------------------------------------ 内部实现
    private sealed class PluginContext : IPluginContext
    {
        private readonly GuardedRpcMap _map;
        private readonly string _prefix;
        private readonly string[] _permissions;

        public PluginContext(GuardedRpcMap map, string dir, string prefix, string[] permissions)
        {
            _map = map;
            _prefix = prefix;
            PluginDir = dir;
            _permissions = permissions;
            DataDir = Path.Combine(Store.AppDir(), "plugin-data", prefix, "backend");
            try { Directory.CreateDirectory(DataDir); } catch { /* 目录不可写时由插件使用处报错 */ }
            Services = BuildScopedServices(prefix, permissions);
        }

        public IRpcMap Map => _map;
        public DxServices Services { get; }
        public string PluginDir { get; }
        public string DataDir { get; }
        public List<string> Registered => _map.Names;
        public bool HasPermission(string permission) => NativePluginStore.HasPermission(_permissions, permission);

        public void Log(string message) => Store.Log($"[plugin:{_prefix}] {message}");

        public void RegisterPage(PluginPageDescriptor page) => PluginPageRegistry.Add(_prefix, page);
    }

    /// <summary>只暴露插件声明权限对应的宿主服务，未声明的能力视为不可用。</summary>
    private static DxServices BuildScopedServices(string plugin, string[] permissions)
    {
        var scoped = new DxServices();
        if (ModuleHost.Services.TryGet<IConfigStore>(out var config)) scoped.Add<IConfigStore>(config);
        if (NativePluginStore.HasPermission(permissions, "automation") &&
            ModuleHost.Services.TryGet<ITaskRunner>(out var tasks))
            scoped.Add<ITaskRunner>(new AuditedTaskRunner(plugin, tasks));
        if (NativePluginStore.HasPermission(permissions, "automation") &&
            ModuleHost.Services.TryGet<IScheduleCapability>(out var schedules))
            scoped.Add<IScheduleCapability>(new GatedScheduleCapability(plugin, schedules));
        var business = new[] { "business", "business.read", "business.write" }.Any(p => NativePluginStore.HasPermission(permissions, p));
        if (business && ModuleHost.Services.TryGet<IBusinessCapability>(out var biz))
            scoped.Add<IBusinessCapability>(new GatedBusinessCapability(plugin, biz, permissions));
        if (NativePluginStore.HasPermission(permissions, "ai") &&
            ModuleHost.Services.TryGet<IAiCapability>(out var ai))
            scoped.Add<IAiCapability>(ai);
        if (NativePluginStore.HasPermission(permissions, "browser") &&
            ModuleHost.Services.TryGet<IBrowserCapability>(out var browser))
            scoped.Add<IBrowserCapability>(browser);
        if (NativePluginStore.HasPermission(permissions, "image") &&
            ModuleHost.Services.TryGet<IImageCapability>(out var image))
            scoped.Add<IImageCapability>(image);
        return scoped;
    }

    internal sealed class AuditedTaskRunner : ITaskRunner
    {
        private readonly string _plugin;
        private readonly ITaskRunner _inner;
        public AuditedTaskRunner(string plugin, ITaskRunner inner) { _plugin = plugin; _inner = inner; }
        public JsonObject Start(string name, Func<Job, JsonNode?> fn)
        {
            PluginAudit.Write(_plugin, "task.start", "ok", name);
            return _inner.Start(name, fn);
        }
        public bool HasRunningExcept(string name) => _inner.HasRunningExcept(name);
    }

    /// <summary>业务库读取/写入按权限拆分；每次敏感调用写审计。</summary>
    internal sealed class GatedBusinessCapability : IBusinessCapability
    {
        private readonly string _plugin;
        private readonly IBusinessCapability _inner;
        private readonly string[] _permissions;
        public GatedBusinessCapability(string plugin, IBusinessCapability inner, string[] permissions)
        { _plugin = plugin; _inner = inner; _permissions = permissions; }

        private void Demand(string required, string action, string detail)
        {
            if (NativePluginStore.HasPermission(_permissions, required)) return;
            PluginAudit.Write(_plugin, action, "denied", $"缺少 {required} 权限；{detail}");
            throw new RpcException("permission_denied", $"插件 {_plugin} 未声明 {required} 权限，不能执行 {action}");
        }

        public PluginSkuLookup Lookup(string code, bool includeCost)
        {
            Demand("business.read", "business.lookup", $"code={code}");
            try
            {
                var result = _inner.Lookup(code, includeCost);
                PluginAudit.Write(_plugin, "business.lookup", "ok", $"code={code}");
                return result;
            }
            catch (Exception e)
            {
                PluginAudit.Write(_plugin, "business.lookup", "error", $"code={code}；{e.Message}");
                throw;
            }
        }

        public PluginProductPage List(PluginProductQuery request)
        {
            Demand("business.read", "business.list", $"query={request.Query}");
            try
            {
                var result = _inner.List(request);
                PluginAudit.Write(_plugin, "business.list", "ok", $"total={result.Total}");
                return result;
            }
            catch (Exception e)
            {
                PluginAudit.Write(_plugin, "business.list", "error", e.Message);
                throw;
            }
        }

        public PluginProduct Save(PluginProductSave request)
        {
            Demand("business.write", "business.save", $"code={request.Code}；name={request.Name}");
            try
            {
                var result = _inner.Save(request);
                PluginAudit.Write(_plugin, "business.save", "ok", $"code={request.Code}；id={result.Id}");
                return result;
            }
            catch (Exception e)
            {
                PluginAudit.Write(_plugin, "business.save", "error", $"code={request.Code}；{e.Message}");
                throw;
            }
        }
    }

    /// <summary>定时任务能力：仅在插件声明 automation 权限时暴露，每次增删改查写审计。</summary>
    internal sealed class GatedScheduleCapability : IScheduleCapability
    {
        private readonly string _plugin;
        private readonly IScheduleCapability _inner;
        public GatedScheduleCapability(string plugin, IScheduleCapability inner)
        { _plugin = plugin; _inner = inner; }

        public IReadOnlyList<ScheduleTaskDto> List(bool includeDisabled = true)
        {
            try
            {
                var result = _inner.List(includeDisabled);
                PluginAudit.Write(_plugin, "schedule.list", "ok", $"count={result.Count}");
                return result;
            }
            catch (Exception e)
            {
                PluginAudit.Write(_plugin, "schedule.list", "error", e.Message);
                throw;
            }
        }

        public ScheduleTaskDto? Get(string id)
        {
            try
            {
                var result = _inner.Get(id);
                PluginAudit.Write(_plugin, "schedule.get", "ok", $"id={id}");
                return result;
            }
            catch (Exception e)
            {
                PluginAudit.Write(_plugin, "schedule.get", "error", $"id={id}；{e.Message}");
                throw;
            }
        }

        public IReadOnlyList<ScheduleMethodDto> Methods() => _inner.Methods();

        public ScheduleTaskDto Create(ScheduleCreateRequest request)
        {
            try
            {
                var result = _inner.Create(request);
                PluginAudit.Write(_plugin, "schedule.create", "ok", $"id={result.Id}；method={result.Method}");
                return result;
            }
            catch (Exception e)
            {
                PluginAudit.Write(_plugin, "schedule.create", "error", e.Message);
                throw;
            }
        }

        public ScheduleTaskDto Update(ScheduleUpdateRequest request)
        {
            try
            {
                var result = _inner.Update(request);
                PluginAudit.Write(_plugin, "schedule.update", "ok", $"id={result.Id}");
                return result;
            }
            catch (Exception e)
            {
                PluginAudit.Write(_plugin, "schedule.update", "error", $"id={request.Id}；{e.Message}");
                throw;
            }
        }

        public ScheduleDeleteResult Delete(string id)
        {
            try
            {
                var result = _inner.Delete(id);
                PluginAudit.Write(_plugin, "schedule.delete", result.Ok ? "ok" : "error",
                    $"id={id}；{result.Message}");
                return result;
            }
            catch (Exception e)
            {
                PluginAudit.Write(_plugin, "schedule.delete", "error", $"id={id}；{e.Message}");
                throw;
            }
        }

        public ScheduleTaskDto Run(string id)
        {
            try
            {
                var result = _inner.Run(id);
                PluginAudit.Write(_plugin, "schedule.run", "ok", $"id={id}");
                return result;
            }
            catch (Exception e)
            {
                PluginAudit.Write(_plugin, "schedule.run", "error", $"id={id}；{e.Message}");
                throw;
            }
        }
    }

    /// <summary>
    /// 带冲突检查的 IRpcMap 包装：插件想注册的方法名如果已经存在，直接抛错。
    /// 不这样做的话 RpcHost.Method 会静默覆盖，插件就能顶掉内置方法 —— 这类问题
    /// 事后极难查（现象是「某个功能突然行为变了」）。
    /// </summary>
    private sealed class GuardedRpcMap : IRpcMap
    {
        private readonly IRpcMap _inner;
        public List<string> Names { get; } = new();

        public GuardedRpcMap(IRpcMap inner) => _inner = inner;

        public void Handle<TReq, TRes>(string name, Func<TReq, TRes> handler) where TReq : class
        {
            Claim(name);
            _inner.Handle(name, handler);
        }

        public void Handle<TReq, TRes>(string name, Func<TReq, RpcContext, TRes> handler) where TReq : class
        {
            Claim(name);
            _inner.Handle(name, handler);
        }

        public void HandleAsync<TReq, TRes>(string name,
            Func<TReq, RpcContext, CancellationToken, Task<TRes>> handler) where TReq : class
        {
            Claim(name);
            _inner.HandleAsync(name, handler);
        }

        private void Claim(string name)
        {
            if (name.Length == 0) throw new ArgumentException("方法名不能为空");
            if (RpcHost.HasMethod(name))
                throw new InvalidOperationException($"方法 {name} 已存在，插件不能覆盖内置方法");
            if (!Names.Contains(name)) Names.Add(name);
        }
    }

    /// <summary>
    /// 每个插件一个加载上下文。Load 返回 null 时 .NET 会回落到 Default 上下文，
    /// 于是 DxCore 这种已加载的程序集能共享，插件自带的依赖从插件目录找。
    /// </summary>
    private sealed class PluginLoadContext : AssemblyLoadContext
    {
        private readonly string _dir;
        private readonly AssemblyDependencyResolver? _resolver;

        public PluginLoadContext(string mainAssemblyPath, string name) : base(name, isCollectible: false)
        {
            _dir = Path.GetDirectoryName(mainAssemblyPath)!;
            try { _resolver = new AssemblyDependencyResolver(mainAssemblyPath); }
            catch { _resolver = null; }   // 没有 deps.json 时构造会抛
        }

        protected override Assembly? Load(AssemblyName name)
        {
            var path = _resolver?.ResolveAssemblyToPath(name);
            if (path is null && name.Name is { Length: > 0 } n)
            {
                var cand = Path.Combine(_dir, n + ".dll");
                if (File.Exists(cand)) path = cand;
            }
            // 找不到就交给 Default：DxCore 与系统程序集都在那边
            return path is null ? null : LoadFromAssemblyPath(path);
        }
    }
}
