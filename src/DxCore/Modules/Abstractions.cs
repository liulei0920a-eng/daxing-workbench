using System.Text.Json.Nodes;

namespace DxCore.Modules;

/// <summary>
/// 配置读写。业务模块只依赖这个接口，不再到处 Store.LoadConfig()：
/// 单测时换成内存实现，就不用碰真实用户目录。
/// </summary>
public interface IConfigStore
{
    JsonObject Load();
    void Save(JsonObject cfg);
    string AppDir { get; }
}

public static class ConfigStoreExtensions
{
    /// <summary>在同一把锁内完成读取、局部修改与保存，避免后台缓存覆盖其它模块的新设置。回调不可执行网络/长任务。</summary>
    public static JsonObject Update(this IConfigStore store, Action<JsonObject> change)
    {
        lock (Store.SyncRoot)
        {
            var cfg = store.Load();
            change(cfg);
            store.Save(cfg);
            return cfg;
        }
    }
}

/// <summary>长任务启动器（包装静态 Jobs），便于替换成同步实现做单测。</summary>
public interface ITaskRunner
{
    JsonObject Start(string name, Func<Job, JsonNode?> fn);
    bool HasRunningExcept(string name);
}

internal sealed class StoreConfig : IConfigStore
{
    public JsonObject Load() => Store.LoadConfig();
    public void Save(JsonObject cfg) => Store.SaveConfig(cfg);
    public string AppDir => Store.AppDir();
}

internal sealed class TaskRunner : ITaskRunner
{
    public JsonObject Start(string name, Func<Job, JsonNode?> fn) => Jobs.Start(name, fn);
    public bool HasRunningExcept(string name) => Jobs.HasRunningExcept(name);
}
