using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace DxCore.Contracts;

public sealed record JobStartedResponse(string Job, string Name);
public sealed record ConfigValueResponse(JsonObject Config);
public sealed record JobCancelledResponse(bool Ok, string Job);
public sealed record JobListEntry(string Job, string Name, bool Stopping, double Age);
public sealed record JobListResponse(IReadOnlyList<JobListEntry> Jobs);

// Existing snake_case wire fields stay intact; schema and generated clients share these names.
public sealed record ReleaseArtifactResponse(string Name, string Path,
    long Size, [property: JsonPropertyName("size_text")] string SizeText);
public sealed record ReleaseInfoResponse
{
    public string Platform { get; init; } = "";
    [JsonPropertyName("platform_text")] public string PlatformText { get; init; } = "";
    public string Channel { get; init; } = "";
    [JsonPropertyName("channel_text")] public string ChannelText { get; init; } = "";
    [JsonPropertyName("source_dir")] public string SourceDir { get; init; } = "";
    [JsonPropertyName("source_ok")] public bool SourceOk { get; init; }
    [JsonPropertyName("source_error")] public string SourceError { get; init; } = "";
    [JsonPropertyName("current_version")] public string CurrentVersion { get; init; } = "";
    [JsonPropertyName("current_build")] public string CurrentBuild { get; init; } = "";
    [JsonPropertyName("suggested_version")] public string SuggestedVersion { get; init; } = "";
    public string Python { get; init; } = "";
    [JsonPropertyName("python_note")] public string PythonNote { get; init; } = "";
    public string Nsis { get; init; } = "";
    public string Archives { get; init; } = "";
    public string Arch { get; init; } = "";
    [JsonPropertyName("token_set")] public bool TokenSet { get; init; }
    [JsonPropertyName("build_running")] public bool BuildRunning { get; init; }
    [JsonPropertyName("out_dir")] public string OutDir { get; init; } = "";
    [JsonPropertyName("skills_dir")] public string SkillsDir { get; init; } = "";
    public IReadOnlyList<ReleaseArtifactResponse> Artifacts { get; init; } = [];
    [JsonPropertyName("app_path")] public string? AppPath { get; init; }
}

public sealed record UpdateDownloadResult(string Stage, string Version, string? Mode, string? Env,
    [property: JsonPropertyName("env_downloaded")] bool? EnvDownloaded,
    [property: JsonPropertyName("cache_bytes")] long? CacheBytes,
    string? Path, string? Message);

public static class RpcDto
{
    public static T Read<T>(JsonNode value) => value.Deserialize<T>(RpcMap.In)
        ?? throw new InvalidDataException($"Empty RPC response: {typeof(T).Name}");
}
