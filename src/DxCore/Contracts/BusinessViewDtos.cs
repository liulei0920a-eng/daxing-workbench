using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace DxCore.Contracts;

public sealed record CheckinSettingsDto(bool Enabled, int Hour, int Minute, bool Headless,
    [property: JsonPropertyName("max_captcha_retry")] int MaxCaptchaRetry,
    [property: JsonPropertyName("startup_checkin")] bool StartupCheckin);

public sealed record CheckinAccountDto(string Label, string Username, bool Enabled,
    [property: JsonPropertyName("password_set")] bool PasswordSet);

public sealed record CheckinViewResponse(CheckinSettingsDto Settings, IReadOnlyList<CheckinAccountDto> Accounts,
    string Schedule, JsonObject State,
    [property: JsonPropertyName("ocr_ok")] bool OcrOk,
    [property: JsonPropertyName("ocr_installing")] bool OcrInstalling,
    [property: JsonPropertyName("log_path")] string LogPath,
    [property: JsonPropertyName("data_dir")] string DataDir,
    bool? Ok = null, string? Message = null);

public sealed record ShopViewResponse(string Username,
    [property: JsonPropertyName("password_set")] bool PasswordSet,
    IReadOnlyList<string> Keywords,
    [property: JsonPropertyName("output_dir")] string OutputDir,
    [property: JsonPropertyName("batch_size")] int BatchSize,
    [property: JsonPropertyName("batch_gap")] int BatchGap,
    [property: JsonPropertyName("click_image")] bool ClickImage, bool Headless,
    [property: JsonPropertyName("debug_dir")] string DebugDir);

public sealed record PathOpenedResponse(bool Ok, string Path);
public sealed record OkResponse(bool Ok);

public static class JobContracts
{
    /// <summary>任务启动只有 job/name；任务最终结果仍由事件与 task.snapshot 传递。</summary>
    public static void HandleJob<TRequest>(this IRpcMap map, string name, Func<TRequest, JsonObject> start)
        where TRequest : class
        => map.Handle<TRequest, JobStartedResponse>(name, request => RpcDto.Read<JobStartedResponse>(start(request)));
}
