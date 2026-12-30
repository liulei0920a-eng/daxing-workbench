using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Config;

// ---------------------------------------------------------------- DTO
/// <summary>一个配置字段（给文档 / 前端用的结构描述）。</summary>
public sealed record ConfigFieldDto(
    string Name,
    string Type,
    bool Required,
    string Description,
    JsonNode? Default,
    IReadOnlyList<string>? Choices = null);

/// <summary>一个配置节。</summary>
public sealed record ConfigSectionDto(
    string Name,
    string Owner,
    int Order,
    string Description,
    JsonObject Defaults,
    IReadOnlyList<ConfigFieldDto> Fields);

public sealed record ConfigSchemaQuery(string? Section = null);

public sealed record ConfigSchemaResult(
    int Version,
    int Count,
    IReadOnlyList<ConfigSectionDto> Sections);

public sealed record ConfigValidateResult(bool Ok, int Count, IReadOnlyList<string> Problems);

public sealed record ConfigMigrateQuery(bool DryRun = false);

public sealed record ConfigMigrateResult(
    int From,
    int To,
    bool Changed,
    bool DryRun,
    IReadOnlyList<string> Steps,
    string Backup = "",
    JsonObject? Config = null);

/// <summary>config.save：整份配置回传。密钥位为空表示「没改」，保留本机原值。</summary>
public sealed record ConfigSaveRequest(JsonObject? Config);

/// <summary>config.export：includeSecrets 为 null 时默认 false（仅导出非敏感配置，界面仍可显式勾选明文导出）。</summary>
public sealed record ConfigExportRequest(string? Path, bool? IncludeSecrets);

/// <summary>config.previewImport / import：path 是导出的 JSON 文件，fixPaths 决定是否重映射路径。</summary>
public sealed record ConfigImportRequest(string? Path, bool? FixPaths = null);

/// <summary>
/// config.* —— 配置的读写、结构描述、校验、迁移（两端都注册）。
///
/// 前三个方法不改业务逻辑，只是把「配置长什么样」变成可查询、可校验、可迁移；
/// 读写与导入导出在 <see cref="ConfigIo"/>。
///
/// 二开者加配置项的正确姿势：
///   1. ConfigSchema.Register 一个节（或往已有节里加字段）；
///   2. ConfigSchema.Version +1，ConfigMigration.Steps 补一步；
///   3. 跑 config.validate 确认老配置能升上来。
/// </summary>
public sealed class ConfigModule : IDxModule
{
    public string Name => "config";

    public int Order => 5;   // 配置是其它模块的基础，先注册

    private readonly IConfigStore _store;
    private readonly ConfigIo _io;

    public ConfigModule(IConfigStore store)
    {
        _store = store;
        _io = new ConfigIo(store);
    }

    public void Register(IRpcMap map)
    {
        map.Handle<ConfigSchemaQuery, ConfigSchemaResult>("config.schema", q => Describe(q.Section));

        map.Handle<EmptyRequest, ConfigValidateResult>("config.validate", _ =>
        {
            var problems = ConfigSchema.Validate(_store.Load());
            return new ConfigValidateResult(problems.Count == 0, problems.Count, problems);
        });

        map.Handle<ConfigMigrateQuery, ConfigMigrateResult>("config.migrate", q => Migrate(q.DryRun));

        // 分片状态排查：目录、节数、每节文件是否存在及大小（不读内容，不泄露密钥）
        map.Handle<EmptyRequest, ConfigShardStatusDto>("config.shards", _ => ConfigShards.Describe());
        map.Handle<EmptyRequest, ConfigStorageInfo>("config.storageInfo", _ => ConfigStorage.Info());
        map.Handle<ConfigStorageQuery, ConfigStorageResult>("config.migrateStorage", q => ConfigStorage.Migrate(q.DryRun));
        map.Handle<ConfigStorageQuery, ConfigStorageResult>("config.rollbackStorage", q => ConfigStorage.Rollback(q.DryRun));

        // 读写与导入导出
        map.Handle<EmptyRequest, ConfigValueResponse>("config.get", _ => RpcDto.Read<ConfigValueResponse>(_io.Get()));
        map.Handle<ConfigSaveRequest, ConfigValueResponse>("config.save", r => RpcDto.Read<ConfigValueResponse>(_io.Save(r)));
        map.Handle<ConfigExportRequest, JsonObject>("config.export", _io.Export);
        map.Handle<ConfigImportRequest, JsonObject>("config.previewImport", _io.PreviewImport);
        map.Handle<ConfigImportRequest, JsonObject>("config.import", _io.Import);
    }

    private static ConfigSchemaResult Describe(string? section)
    {
        var list = new List<ConfigSectionDto>();
        foreach (var s in ConfigSchema.All)
        {
            if (section is { Length: > 0 } && !string.Equals(s.Name, section, StringComparison.Ordinal))
                continue;
            var fields = s.Fields.Select(f => new ConfigFieldDto(
                f.Name,
                TypeName(f.Type),
                f.Required,
                f.Description,
                f.Default?.DeepClone(),
                f.Choices)).ToList();
            list.Add(new ConfigSectionDto(s.Name, s.Owner, s.Order, s.Description,
                s.Defaults.DeepClone().AsObject(), fields));
        }
        if (section is { Length: > 0 } && list.Count == 0)
            throw new ArgumentException($"没有这个配置节：{section}（可用：{string.Join(", ", ConfigSchema.All.Select(s => s.Name))}）");
        return new ConfigSchemaResult(ConfigSchema.Version, list.Count, list);
    }

    private ConfigMigrateResult Migrate(bool dryRun)
    {
        lock (Store.SyncRoot)
        {
            var cfg = _store.Load();
            var before = ConfigMigration.VersionOf(cfg);

            // Load 已经自动迁移过，所以这里正常情况下 from == to。
            // 保留这个方法是为了两件事：干跑（看会改什么）、以及迁移逻辑出问题时手动重跑。
            var steps = ConfigMigration.Upgrade(cfg, out var from);
            var changed = from < ConfigSchema.Version;

            if (!changed)
                return new ConfigMigrateResult(from, ConfigSchema.Version, false, dryRun, steps);

            if (dryRun)
                return new ConfigMigrateResult(from, ConfigSchema.Version, true, true, steps);

            var backup = Store.BackupConfig(from);
            _store.Save(cfg);
            Store.Log($"[配置] 手动迁移 v{from}→v{ConfigSchema.Version}（备份：{backup}）");
            return new ConfigMigrateResult(from, ConfigSchema.Version, true, false, steps, backup,
                _store.Load());
        }
    }

    private static string TypeName(ConfigFieldType type) => type switch
    {
        ConfigFieldType.Bool => "bool",
        ConfigFieldType.Int => "int",
        ConfigFieldType.Number => "number",
        ConfigFieldType.Array => "array",
        ConfigFieldType.Object => "object",
        _ => "string",
    };
}
