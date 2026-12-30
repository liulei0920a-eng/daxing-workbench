using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using DailyCheckin.Shared;
using DxCore.Capabilities;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Storage;

/// <summary>
/// 存储目录的查询与迁移。
///
/// 迁移是这个域里唯一危险的动作：要跨盘复制上百 MB、逐文件校验哈希、失败回滚、
/// 还要把配置里指向旧目录的绝对路径改到新目录。所有校验都放在复制之前，
/// 一旦开始写就保证「要么全成、要么把写过的文件删干净」。
///
/// 互斥闸门（同一时刻只允许一次迁移）在 <see cref="StorageModule"/>，这里只负责干活。
/// </summary>
internal static class StorageMigrator
{
    private static readonly string[] CacheFolders = { "update", "thumbnails", "temp", "diagnostics" };

    public static StorageInfoResponse Info() => new(
        DataDir: Store.AppDir(),
        CacheDir: StoragePaths.CacheDir(),
        ConfigPath: Store.ConfigPath(),
        LogPath: Store.LogPath(),
        CacheBytes: Size(StoragePaths.CacheDir()),
        DataBytes: Size(Store.AppDir()));

    /// <summary>
    /// move / clearCache 仍返回旧形状（在 Info 之上附加 message / freed），
    /// 这两个方法不在本轮 DTO 化范围内，单独保留一份 JsonObject 视图。
    /// </summary>
    private static JsonObject InfoNode() => new()
    {
        ["data_dir"] = Store.AppDir(),
        ["cache_dir"] = StoragePaths.CacheDir(),
        ["config_path"] = Store.ConfigPath(),
        ["log_path"] = Store.LogPath(),
        ["cache_bytes"] = Size(StoragePaths.CacheDir()),
        ["data_bytes"] = Size(Store.AppDir()),
    };

    /// <summary>清空缓存子目录（update / thumbnails / temp / diagnostics），返回释放的字节数。</summary>
    public static JsonObject ClearCache()
    {
        long freed = 0;
        foreach (var name in CacheFolders)
        {
            var path = Path.Combine(StoragePaths.CacheDir(), name);
            if (!Directory.Exists(path)) continue;
            RejectLinks(path);
            freed += Size(path);
            Directory.Delete(path, true);
        }
        var result = InfoNode();
        result["freed"] = freed;
        return result;
    }

    /// <summary>
    /// 迁移数据目录 / 缓存目录。
    /// 顺序要紧：先全部校验 → 关掉占用 profile 的浏览器 → 建空目录 → 复制校验 →
    /// 改配置里的绝对路径 → 写 storage.json。任何一步抛异常都把已写文件回滚。
    /// </summary>
    public static JsonObject Move(string dataValue, string cacheValue, Job job)
    {
        if (Jobs.HasRunningExcept("storage")) throw new ArgumentException("还有任务正在运行，请稍后再迁移");

        var oldData = Store.AppDir();
        var oldCache = StoragePaths.CacheDir();
        var data = Validate(dataValue);
        var cache = Validate(cacheValue);
        foreach (var name in new[] { "library", "business" })
        {
            var persistent = Path.Combine(data, name);
            if (Same(cache, persistent) || Inside(cache, persistent) || Inside(persistent, cache))
                throw new ArgumentException("本地资料库或业务数据库不能作为缓存目录");
        }
        GuardOverlap(data, cache, oldData, oldCache);

        // 迁移数据目录前必须先关掉常驻浏览器：profile 目录正在被 Edge 占用
        ModuleHost.Find<IBrowserCapability>()?.Shutdown();
        ModuleHost.All.FirstOrDefault(m=>m.Name=="xiumi")?.Shutdown();

        var written = new List<string>();
        lock (Store.SyncRoot)
        {
            try
            {
                if (!Same(data, oldData)) EmptyDestination(data);
                if (!Same(cache, oldCache)) EmptyDestination(cache);
                if (!Same(data, oldData)) Copy(oldData, data, written, job, oldCache, data: true);
                if (!Same(cache, oldCache)) Copy(oldCache, cache, written, job);
                if (!Same(data, oldData)) UpdateInternalOutputPaths(oldData, data);
                StoragePaths.Save(data, cache);
                Market.MarketStore.Current.Relocate(data);
            }
            catch
            {
                Rollback(written, data, cache, oldData, oldCache);
                throw;
            }
        }

        Store.Log("存储位置已修改，原目录保留为备份");
        RpcHost.Emit("storage.changed", new JsonObject());

        var result = InfoNode();
        result["message"] = "新位置已启用，原目录保留为备份";
        return result;
    }

    // ------------------------------------------------------------ 校验

    /// <summary>四个目录两两不能相同、不能互相包含 —— 否则复制会自己套自己。</summary>
    private static void GuardOverlap(string data, string cache, string oldData, string oldCache)
    {
        if (Same(data, cache) || Inside(data, cache))
            throw new ArgumentException("数据目录与缓存目录不能相同，缓存也不能包含数据目录");
        if (!Same(data, oldData) && (Inside(data, oldData) || Inside(oldData, data)))
            throw new ArgumentException("新旧数据目录不能互相包含");
        if (!Same(cache, oldCache) && (Inside(cache, oldCache) || Inside(oldCache, cache)))
            throw new ArgumentException("新旧缓存目录不能互相包含");
        if (!Same(data, oldData) && (Same(data, oldCache) || Inside(data, oldCache) || Inside(oldCache, data)))
            throw new ArgumentException("新数据目录不能与原缓存目录重叠");
        if (!Same(cache, oldCache) &&
            (Same(cache, oldData) || Inside(oldData, cache) || !Same(data, oldData) && Inside(cache, oldData)))
            throw new ArgumentException("新缓存目录不能与原数据目录重叠");
    }

    private static string Validate(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value))
            throw new ArgumentException("请选择完整的文件夹路径");

        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        if (Same(path, Path.GetPathRoot(path)!))
            throw new ArgumentException("不能把整个磁盘根目录作为存储目录");

        foreach (var system in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     AppContext.BaseDirectory,
                 })
            if (!string.IsNullOrEmpty(system) && (Same(path, system) || Inside(path, system)))
                throw new ArgumentException("请选择程序和系统目录以外的数据文件夹");

        for (var parent = new DirectoryInfo(path); parent is not null; parent = parent.Parent)
            if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("存储位置不能经过目录链接，请选择普通文件夹");

        return path;
    }

    /// <summary>目标目录必须为空，且写一个探针文件确认真的可写。</summary>
    private static void EmptyDestination(string path)
    {
        if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
            throw new ArgumentException("新位置已有文件，请选择空文件夹，避免覆盖原有数据");
        Directory.CreateDirectory(path);
        RejectLinks(path);

        var probe = Path.Combine(path, "." + Guid.NewGuid().ToString("N") + ".tmp");
        File.WriteAllText(probe, "write-test");
        File.Delete(probe);
    }

    /// <summary>目录链接会让「复制」变成「复制到别处」，一律拒绝。</summary>
    private static void RejectLinks(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new ArgumentException("存储目录包含目录链接，请选择普通文件夹");

        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("存储目录包含链接，请先处理后再迁移");
            if (Directory.Exists(entry)) RejectLinks(entry);
        }
    }

    // ------------------------------------------------------------ 复制

    /// <summary>
    /// 逐文件复制并校验哈希。data 模式跳过 storage.json / install_dir.txt，
    /// 因为它们描述的是「当前在哪」，跟着搬过去会指回旧目录。
    /// </summary>
    private static void Copy(string source, string dest, List<string> written, Job job,
        string? excluded = null, bool data = false)
    {
        if (!Directory.Exists(source)) return;
        RejectLinks(source);

        var files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).ToList();
        var done = 0;
        foreach (var file in files)
        {
            job.Check();
            if (excluded is not null && (Same(file, excluded) || Inside(file, excluded))) continue;

            var relative = Path.GetRelativePath(source, file);
            if (data && relative is "storage.json" or "install_dir.txt") continue;

            var target = Path.Combine(dest, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, false);
            written.Add(target);

            using var a = File.OpenRead(file);
            using var b = File.OpenRead(target);
            if (!SHA256.HashData(a).SequenceEqual(SHA256.HashData(b)))
                throw new IOException("迁移校验失败，原目录未改动");

            job.Progress("迁移存储", ++done, files.Count, $"已校验 {done}/{files.Count} 个文件");
        }
    }

    /// <summary>失败时删掉已写的文件，再删空目录（不碰原目录）。</summary>
    private static void Rollback(List<string> written, string data, string cache, string oldData, string oldCache)
    {
        foreach (var file in written.AsEnumerable().Reverse())
            try { File.Delete(file); } catch { }

        foreach (var destination in new[] { data, cache })
        {
            if (Same(destination, oldData) || Same(destination, oldCache) || !Directory.Exists(destination)) continue;
            foreach (var dir in Directory.EnumerateDirectories(destination, "*", SearchOption.AllDirectories)
                         .OrderByDescending(p => p.Length))
                try { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch { }
        }
    }

    /// <summary>
    /// 把 config.json 里指向旧数据目录的绝对路径改到新目录：
    /// shop / ai 的 output_dir 与 gallery 的 roots。改的是磁盘上的文件（不是内存配置）。
    /// </summary>
    private static void UpdateInternalOutputPaths(string oldData, string data)
    {
        var path = Path.Combine(data, "config.json");
        if (!File.Exists(path)) return;

        var cfg = JsonNode.Parse(File.ReadAllText(path))!.AsObject();

        string Adapt(string value)
        {
            try
            {
                if (Path.IsPathFullyQualified(value) && (Same(value, oldData) || Inside(value, oldData)))
                    return Path.GetFullPath(Path.Combine(data, Path.GetRelativePath(oldData, value)));
            }
            catch { }
            return value;
        }

        foreach (var name in new[] { "shop", "ai" })
            if (cfg[name] is JsonObject section && section["output_dir"] is JsonValue output &&
                output.TryGetValue<string>(out var value))
                section["output_dir"] = Adapt(value);

        if (cfg["gallery"]?["roots"] is JsonArray roots)
            for (var i = 0; i < roots.Count; i++)
                if (roots[i] is JsonValue root && root.TryGetValue<string>(out var value))
                    roots[i] = Adapt(value);

        var temp = path + ".migration.tmp";
        try
        {
            File.WriteAllText(temp, cfg.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    // ------------------------------------------------------------ 路径工具

    private static bool Same(string a, string b) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)).Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    private static bool Inside(string child, string parent) =>
        Path.GetFullPath(child).StartsWith(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static long Size(string path)
    {
        if (!Directory.Exists(path)) return 0;
        try
        {
            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                .Sum(p => new FileInfo(p).Length);
        }
        catch { return 0; }
    }
}
