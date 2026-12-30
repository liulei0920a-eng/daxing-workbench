using System.Diagnostics;
using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Ai;

// ---------------------------------------------------------------- 请求契约
// 字段名即前端 JSON 参数名（大小写不敏感，snake_case 也认）；全部可空 = 老界面不传也能跑。
// null 表示「这次不改」，与老接口的 ContainsKey 判定等价。

/// <summary>ai.save：key 传空串表示沿用本机已保存的密文。</summary>
public sealed record AiSaveRequest(
    string? Base,
    string? Key,
    string? OutputDir,
    string? SystemPrompt,
    double? Temperature,
    string? ChatModel,
    string? ImageModel,
    string? VideoModel,
    string? AudioModel);

/// <summary>ai.models：kind 为空表示拉全部类型。</summary>
public sealed record AiModelsRequest(string? Kind);

/// <summary>ai.chat：messages 是前端已经分好 role 的数组，原样透传给平台。</summary>
public sealed record AiChatRequest(JsonArray? Messages, string? Model, double? Temperature);

/// <summary>
/// ai.generate：三类生成的字段合一，按 kind 各取所需。
/// kind 为空按 image；duration 为秒（界面原来传的是字符串，现已在前端解析成数字）。
/// </summary>
public sealed record AiGenerateRequest(
    string? Kind,
    string? Model,
    string? OutputDir,
    string? Prompt,
    string? Size,
    int? N,
    string? Negative,
    string? Ref,
    double? Duration,
    string? Resolution,
    string? Text,
    string? Voice,
    string? Format);

/// <summary>ai.openDir / openResult：path 为空时 openDir 回落到配置的输出目录。</summary>
public sealed record AiPathRequest(string? Path);

/// <summary>ai.feedback：question 必填，其余是给平台定位问题的上下文。</summary>
public sealed record AiFeedbackRequest(string Question, string? Kind, string? Endpoint, string? Context);

/// <summary>ai.prompt.get：按 id 取模板完整内容（含 prompt / variables）。</summary>
public sealed record AiPromptIdRequest(string? Id);

/// <summary>ai.prompt.save：template 是一个完整的模板 JSON 对象。</summary>
public sealed record AiPromptSaveRequest(JsonObject? Template);

/// <summary>ai.prompt.run：variables 的键对应模板里声明的变量名。</summary>
public sealed record AiPromptRunRequest(string? Id, JsonObject? Variables, string? OutputDir);

/// <summary>
/// ai.* —— 聚合 AI 应用（两端都注册）。
///
/// 分工：
///   * <see cref="AiSettings"/> —— ai 节的读写、模型缓存、余额文本；
///   * <see cref="AiJobs"/>     —— 测试 / 拉模型 / 余额 / 能力说明 / 反馈；
///   * <see cref="AiGenerate"/> —— 对话与出图 / 出视频 / 出语音。
///
/// 本类只管协议形状、参数校验和「用哪个作业名起任务」。
/// </summary>
public sealed class AiModule : IDxModule, IPromptReload
{
    private readonly AiSettings _settings;
    private readonly ITaskRunner _tasks;
    private readonly IConfigStore _config;
    private readonly PromptTemplateStore _prompts;

    public AiModule(IConfigStore config, ITaskRunner tasks)
    {
        _config = config;
        _settings = new AiSettings(config);
        _tasks = tasks;
        _prompts = new PromptTemplateStore(config.AppDir);
    }

    public string Name => "ai";

    public void ReloadPrompts() => _prompts.Reload();

    public void Register(IRpcMap map)
    {
        map.Handle<EmptyRequest, AiGetResponse>("ai.get", _ => _settings.View());
        map.Handle<AiSaveRequest, AiGetResponse>("ai.save", _settings.Save);

        map.HandleJob<EmptyRequest>("ai.test",
            _ => _tasks.Start("ai-test", job => AiJobs.Test(job, _settings)));
        map.HandleJob<AiModelsRequest>("ai.models",
            r => _tasks.Start("ai-models", job => AiJobs.Models(r.Kind ?? "", job, _settings)));
        map.HandleJob<EmptyRequest>("ai.balance",
            _ => _tasks.Start("ai-balance", job => AiJobs.Balance(job, _settings)));
        map.HandleJob<EmptyRequest>("ai.capabilities",
            _ => _tasks.Start("ai-capabilities", job => AiJobs.Capabilities(job)));

        map.HandleJob<AiChatRequest>("ai.chat", Chat);
        map.HandleJob<AiGenerateRequest>("ai.generate", Generate);
        map.HandleJob<AiFeedbackRequest>("ai.feedback", Feedback);

        map.Handle<AiPathRequest, JsonObject>("ai.openResult", r => OpenResult(r.Path ?? ""));
        map.Handle<AiPathRequest, JsonObject>("ai.openDir", r => OpenDir(r.Path ?? ""));

        // 模板层：加一个 AI 小工具 = 写一份 JSON，或调 ai.prompt.save，不用改代码
        map.Handle<EmptyRequest, JsonObject>("ai.prompt.list", _ => _prompts.ListJson());
        map.Handle<AiPromptIdRequest, JsonObject>("ai.prompt.get", r => _prompts.GetJson(r.Id ?? ""));
        map.Handle<AiPromptSaveRequest, JsonObject>("ai.prompt.save",
            r => _prompts.SaveJson(r.Template ?? throw new ArgumentException("template 不能为空")));
        map.HandleJob<AiPromptRunRequest>("ai.prompt.run", RunPrompt);
    }

    /// <summary>
    /// 对话：空消息和空模型在起任务前就拦掉，
    /// 免得界面看到进度条空转一圈才收到「对话内容为空」。
    /// </summary>
    private JsonObject Chat(AiChatRequest req)
    {
        if (req.Messages is null || req.Messages.Count == 0)
            throw new ArgumentException("对话内容为空");
        if (string.IsNullOrWhiteSpace(req.Model))
            throw new ArgumentException("先选一个对话模型");
        return _tasks.Start("ai-chat", job => AiGenerate.Chat(req, job));
    }

    private JsonObject Generate(AiGenerateRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Model))
            throw new ArgumentException("先选一个模型（可在「模型与余额」里刷新，或直接手输模型名）");

        // 输出目录三级回落：请求 → 配置 → 默认，交给 AiGenerate 统一处理
        var ac = _config.Load()["ai"] as JsonObject ?? new JsonObject();
        var fallback = AiApp.Str(ac["output_dir"]);
        return _tasks.Start("ai-generate", job => AiGenerate.Generate(req, job, fallback));
    }

    /// <summary>
    /// 跑模板：先校验必填变量（同步报错，不让任务空转），再起 ai-workflow 长任务。
    /// 模型三级回落：模板 model（可用 {{变量}}）→ 配置里同类型模型 → chat_model。
    /// 输出目录三级回落：请求 → 配置 → 默认目录；模板 output 作为其下的子目录。
    /// </summary>
    private JsonObject RunPrompt(AiPromptRunRequest req)
    {
        var tpl = _prompts.Get(req.Id ?? "")
                  ?? throw new FileNotFoundException($"找不到模板：{req.Id}");

        var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (req.Variables is not null)
            foreach (var kv in req.Variables)
                variables[kv.Key] = Scalar(kv.Value);
        tpl.Check(variables);

        var ac = _config.Load()["ai"] as JsonObject ?? new JsonObject();
        var fallbackModel = AiApp.Str(ac[$"{tpl.Kind}_model"]);
        if (fallbackModel.Length == 0 && tpl.Kind != "chat")
            fallbackModel = AiApp.Str(ac["chat_model"]);

        var outDir = (req.OutputDir ?? "").Trim();
        if (outDir.Length == 0) outDir = AiApp.Str(ac["output_dir"]);
        if (outDir.Length == 0) outDir = AiApp.DefaultOutputDir();

        var job = _tasks.Start("ai-workflow",
            j => AiWorkflow.Run(tpl, variables, j, outDir, fallbackModel));
        job["template"] = tpl.Id;
        return job;
    }

    /// <summary>变量值允许传数字 / bool，统一转成字符串交给模板替换。</summary>
    private static string Scalar(JsonNode? node) => node switch
    {
        null => "",
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        _ => node.ToJsonString().Trim('"'),
    };

    /// <summary>提交反馈。空问题在起任务前拦掉（前端可能只敲了空格）。</summary>
    private JsonObject Feedback(AiFeedbackRequest req)
    {
        var question = (req.Question ?? "").Trim();
        if (question.Length == 0) throw new ArgumentException("先写清楚问题");
        return _tasks.Start("ai-feedback",
            job => AiJobs.Feedback(req with { Question = question }, job));
    }

    /// <summary>用系统默认程序打开生成结果（图片 / 视频 / 音频）。</summary>
    private static JsonObject OpenResult(string path)
    {
        if (path.Length == 0 || (!File.Exists(path) && !Directory.Exists(path)))
            throw new FileNotFoundException(path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        return new JsonObject { ["ok"] = true };
    }

    /// <summary>打开输出目录。没传 path 就用配置里的，没配就用默认目录，不存在就建。</summary>
    private JsonObject OpenDir(string path)
    {
        if (path.Length == 0)
        {
            var ac = _config.Load()["ai"] as JsonObject ?? new JsonObject();
            path = AiApp.Str(ac["output_dir"]);
            if (path.Length == 0) path = AiApp.DefaultOutputDir();
        }
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        return new JsonObject { ["ok"] = true, ["path"] = path };
    }
}
