using System.Text.Json.Nodes;

namespace DxCore.Schedules;

/// <summary>定时任务列表请求。includeDisabled 默认 true。</summary>
public sealed record ScheduleListRequest(bool? IncludeDisabled = null);

/// <summary>单条定时任务查询请求。</summary>
public sealed record ScheduleGetRequest(string? Id = null);

/// <summary>新建定时任务。params 必须是 JSON 对象。</summary>
public sealed record ScheduleCreateRequest(
    string? Name = null,
    string? Method = null,
    JsonObject? Params = null,
    string? Frequency = null,
    string? Time = null,
    int? IntervalMinutes = null,
    string? RunAt = null,
    bool? Enabled = null);

/// <summary>修改定时任务；未传或传 null 的字段保留原值。</summary>
public sealed record ScheduleUpdateRequest(
    string? Id = null,
    string? Name = null,
    string? Method = null,
    JsonObject? Params = null,
    string? Frequency = null,
    string? Time = null,
    int? IntervalMinutes = null,
    string? RunAt = null,
    bool? Enabled = null);

/// <summary>删除定时任务。</summary>
public sealed record ScheduleDeleteRequest(string? Id = null);

/// <summary>立即执行一次定时任务（不影响下次计划时间）。</summary>
public sealed record ScheduleRunRequest(string? Id = null);

/// <summary>删除结果。</summary>
public sealed record ScheduleDeleteResult(bool Ok, string Message);

/// <summary>定时任务对外视图。时间统一为本地时间字符串 yyyy-MM-dd HH:mm。</summary>
public sealed record ScheduleTaskDto(
    string Id,
    string Name,
    string Method,
    string MethodLabel,
    JsonObject Params,
    string Frequency,
    string Time,
    int IntervalMinutes,
    string RunAt,
    bool Enabled,
    string ScheduleText,
    string NextRun,
    string LastRun,
    string LastStatus,
    string LastError,
    string LastResult,
    string CreatedAt,
    string UpdatedAt,
    string Risk = "",
    string Owner = "");

/// <summary>可被定时调用的插件接口。Risk 为 read / write / irreversible。</summary>
public sealed record ScheduleMethodDto(
    string Method, string Label, string Plugin, string Source, string Description, string Risk = "");

/// <summary>定时任务列表及可用接口。</summary>
public sealed record ScheduleListResult(
    IReadOnlyList<ScheduleTaskDto> Tasks,
    int Count,
    IReadOnlyList<ScheduleMethodDto> Methods,
    string ServerTime);

/// <summary>可用插件接口列表。</summary>
public sealed record ScheduleMethodListResult(IReadOnlyList<ScheduleMethodDto> Methods, int Count);

/// <summary>
/// 供原生插件通过 ctx.Services 调用的定时任务能力（需要 automation 权限）。
/// 插件可用它查询、创建、修改、删除定时任务，并立即执行。
/// </summary>
public interface IScheduleCapability
{
    IReadOnlyList<ScheduleTaskDto> List(bool includeDisabled = true);
    ScheduleTaskDto? Get(string id);
    IReadOnlyList<ScheduleMethodDto> Methods();
    ScheduleTaskDto Create(ScheduleCreateRequest request);
    ScheduleTaskDto Update(ScheduleUpdateRequest request);
    ScheduleDeleteResult Delete(string id);
    ScheduleTaskDto Run(string id);
}
