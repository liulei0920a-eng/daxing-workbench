// ---------------------------------------------------------------------------
// 六个「视图」接口的响应契约。
//
// 这些接口以前直接返回 JsonObject，字段是 snake_case（data_dir / key_set / ...）。
// 改成 record 后必须保持字段名不变——回归脚本、前端旧代码都按 snake_case 读，
// 所以每个属性显式 [JsonPropertyName] 锁住，不能让 RpcMap.Out 的 camelCase 策略改掉。
// RpcSchema.Fields() 也优先读这个特性，保证 schema / 生成代理 / api.md 三处一致。
// ---------------------------------------------------------------------------
using System.Text.Json.Serialization;

namespace DxCore.Contracts;

/// <summary>update.info 的 staged：有已下载包时才有 path / version。</summary>
public sealed record UpdateStagedInfoDto(
    [property: JsonPropertyName("path")] string? Path,
    [property: JsonPropertyName("version")] string? Version);

/// <summary>update.info / update.save 的响应（两个方法同一个形状）。</summary>
public sealed record UpdateInfoResponse(
    [property: JsonPropertyName("version")] string? Version,
    [property: JsonPropertyName("build")] string? Build,
    [property: JsonPropertyName("describe")] string? Describe,
    [property: JsonPropertyName("frozen")] bool? Frozen,
    [property: JsonPropertyName("install_dir")] string? InstallDir,
    [property: JsonPropertyName("release_url")] string? ReleaseUrl,
    [property: JsonPropertyName("repo")] string? Repo,
    [property: JsonPropertyName("token_set")] bool? TokenSet,
    [property: JsonPropertyName("auto_check")] bool? AutoCheck,
    [property: JsonPropertyName("skipped_version")] string? SkippedVersion,
    [property: JsonPropertyName("cache_bytes")] double? CacheBytes,
    [property: JsonPropertyName("staged")] UpdateStagedInfoDto? Staged,
    [property: JsonPropertyName("log_path")] string? LogPath,
    [property: JsonPropertyName("data_dir")] string? DataDir,
    [property: JsonPropertyName("config_path")] string? ConfigPath);

/// <summary>update.envInfo 的 cache：来自最近一次 envCheck 的精简视图。</summary>
public sealed record UpdateEnvInfoCacheDto(
    [property: JsonPropertyName("version")] string? Version,
    [property: JsonPropertyName("newer")] bool? Newer,
    [property: JsonPropertyName("staged")] string? Staged,
    [property: JsonPropertyName("size")] double? Size,
    [property: JsonPropertyName("message")] string? Message);

/// <summary>update.envInfo 的响应（Windows 与 macOS 同形状）。</summary>
public sealed record UpdateEnvInfoResponse(
    [property: JsonPropertyName("local")] string? Local,
    [property: JsonPropertyName("required")] string? Required,
    [property: JsonPropertyName("repo")] string? Repo,
    [property: JsonPropertyName("release_url")] string? ReleaseUrl,
    [property: JsonPropertyName("has_token")] bool? HasToken,
    [property: JsonPropertyName("cache")] UpdateEnvInfoCacheDto Cache,
    [property: JsonPropertyName("staged")] string? Staged);

/// <summary>storage.info 的响应。</summary>
public sealed record StorageInfoResponse(
    [property: JsonPropertyName("data_dir")] string? DataDir,
    [property: JsonPropertyName("cache_dir")] string? CacheDir,
    [property: JsonPropertyName("config_path")] string? ConfigPath,
    [property: JsonPropertyName("log_path")] string? LogPath,
    [property: JsonPropertyName("cache_bytes")] double? CacheBytes,
    [property: JsonPropertyName("data_bytes")] double? DataBytes);

/// <summary>ai.get 的模型条目：name / kind / desc。</summary>
public sealed record AiModelInfoDto(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("kind")] string? Kind,
    [property: JsonPropertyName("desc")] string? Desc);

/// <summary>ai.get 的四个下拉框候选名（按 kind 归类）。</summary>
public sealed record AiGalleryNamesDto(
    [property: JsonPropertyName("image")] List<string> Image,
    [property: JsonPropertyName("video")] List<string> Video,
    [property: JsonPropertyName("audio")] List<string> Audio,
    [property: JsonPropertyName("chat")] List<string> Chat);

/// <summary>ai.get / ai.save 的响应（两个方法同一个形状）。</summary>
public sealed record AiGetResponse(
    [property: JsonPropertyName("base")] string? Base,
    [property: JsonPropertyName("key_set")] bool? KeySet,
    [property: JsonPropertyName("output_dir")] string? OutputDir,
    [property: JsonPropertyName("system_prompt")] string? SystemPrompt,
    [property: JsonPropertyName("temperature")] double? Temperature,
    [property: JsonPropertyName("chat_model")] string? ChatModel,
    [property: JsonPropertyName("image_model")] string? ImageModel,
    [property: JsonPropertyName("video_model")] string? VideoModel,
    [property: JsonPropertyName("audio_model")] string? AudioModel,
    [property: JsonPropertyName("models")] List<AiModelInfoDto>? Models,
    [property: JsonPropertyName("balance_text")] string? BalanceText,
    [property: JsonPropertyName("default_out")] string? DefaultOut,
    [property: JsonPropertyName("galleries")] AiGalleryNamesDto? Galleries);
