using System.Text;
using System.Text.Json.Nodes;
using DxCore.Capabilities;

namespace DxCore.Ai;

/// <summary>
/// 模板编排器：把「提示词模板 + 变量」翻译成一次能力层调用。
/// 不碰 RPC 形状，也不碰 Job 生命周期；取消、进度、事件都与现有 ai.chat / ai.generate 一致。
/// </summary>
internal static class AiWorkflow
{
    /// <summary>
    /// 跑一个模板。chat 走流式对话（delta 累积后作为 text 返回），
    /// image / video / audio 走媒体生成，返回本地文件列表。
    /// </summary>
    public static JsonObject Run(
        PromptTemplate tpl, Dictionary<string, string> variables, Job job,
        string? outputDir, string fallbackModel = "")
    {
        var resolved = tpl.Resolve(variables);
        var prompt = tpl.Render(resolved);
        job.Status($"正在运行模板「{tpl.Name}」…");

        var result = tpl.Kind == "chat"
            ? Chat(tpl, prompt, resolved, job, fallbackModel)
            : Media(tpl, prompt, resolved, job, outputDir, fallbackModel);

        result["template"] = tpl.Id;
        result["name"] = tpl.Name;
        result["kind"] = tpl.Kind;
        return result;
    }

    private static JsonObject Chat(
        PromptTemplate tpl, string prompt, Dictionary<string, string> vars,
        Job job, string fallbackModel)
    {
        var model = Model(tpl, vars, fallbackModel);
        if (model.Length == 0)
            throw new ArgumentException($"模板「{tpl.Name}」没配置模型，也没有可用的默认模型");

        var messages = new JsonArray();
        var system = PromptTemplate.Expand(tpl.System, vars).Trim();
        if (system.Length > 0) messages.Add(new JsonObject { ["role"] = "system", ["content"] = system });
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = prompt });

        var buffer = new StringBuilder();
        var count = 0;
        var (content, usage) = Caps.Ai.ChatAsync(messages, model, tpl.Temperature,
                onDelta: piece =>
                {
                    buffer.Append(piece);
                    count++;
                    RpcHost.Emit("ai.delta", new JsonObject { ["job"] = job.Id, ["delta"] = piece });
                    // 每 4 段报一次字数，既不丢进度也不把事件流刷爆
                    if (count % 4 == 0)
                        job.Progress(phase: "生成中", done: buffer.Length, text: tpl.Name);
                },
                stop: () => job.Stopping)
            .GetAwaiter().GetResult();

        job.Progress(phase: "完成", done: content.Length, text: tpl.Name);
        var files = new JsonArray();
        return new JsonObject
        {
            ["text"] = content,
            // content 是 ai.chat 的老字段名，模板结果同时给一份，前端不用分两套处理
            ["content"] = content,
            ["files"] = files,
            ["model"] = model,
            ["usage"] = usage?.DeepClone() ?? new JsonObject(),
            ["usage_text"] = AiApp.UsageText(usage),
        };
    }

    private static JsonObject Media(
        PromptTemplate tpl, string prompt, Dictionary<string, string> vars,
        Job job, string? outputDir, string fallbackModel)
    {
        var kind = tpl.Kind;
        var model = Model(tpl, vars, fallbackModel);
        if (model.Length == 0)
            throw new ArgumentException($"模板「{tpl.Name}」没配置模型，也没有可用的默认模型");

        var baseDir = (outputDir ?? "").Trim();
        if (baseDir.Length == 0) baseDir = Caps.Ai.DefaultOutputDir;
        var sub = SafeSubDir(tpl.Output);
        var outdir = sub.Length == 0 ? baseDir : Path.Combine(baseDir, sub);

        var prms = BuildParams(kind, prompt, vars);
        var files = Caps.Ai.GenerateAsync(kind, model, prms, outdir,
                status: job.Status,
                stop: () => job.Stopping,
                checkpoint: job.Check,
                onBalance: text => RpcHost.Emit("ai.balance", new JsonObject { ["text"] = text }))
            .GetAwaiter().GetResult();

        var arr = new JsonArray();
        foreach (var f in files) arr.Add(f);
        job.Progress(phase: "完成", done: files.Count, total: files.Count, text: tpl.Name);

        return new JsonObject
        {
            ["text"] = prompt,
            ["files"] = arr,
            ["model"] = model,
            ["output_dir"] = outdir,
        };
    }

    /// <summary>模板 model 字段也支持 {{变量}}，空串回落配置里的同类型模型。</summary>
    private static string Model(PromptTemplate tpl, Dictionary<string, string> vars, string fallback)
    {
        var model = PromptTemplate.Expand(tpl.Model, vars).Trim();
        return model.Length > 0 ? model : (fallback ?? "").Trim();
    }

    /// <summary>output 是输出目录下的子目录名，防一手 ../ 和绝对路径。</summary>
    private static string SafeSubDir(string output)
    {
        var raw = (output ?? "").Trim();
        if (raw.Length == 0 || raw.Contains("..") || Path.IsPathRooted(raw)) return "";
        var invalid = Path.GetInvalidFileNameChars();
        return new string(raw.Select(c => c is '/' or '\\' || invalid.Contains(c) ? '_' : c).ToArray());
    }

    /// <summary>把模板变量翻译成平台参数：键名与前端 ai.generate 保持一致。</summary>
    private static JsonObject BuildParams(string kind, string prompt, Dictionary<string, string> vars)
    {
        string Get(params string[] names)
        {
            foreach (var n in names)
                if (vars.TryGetValue(n, out var v) && !string.IsNullOrWhiteSpace(v)) return v.Trim();
            return "";
        }

        var prms = new JsonObject();
        if (kind == "image" || kind == "video")
        {
            prms["prompt"] = prompt;

            var size = Get("size");
            if (size.Length > 0) prms["size"] = size;

            var n = Get("n");
            if (int.TryParse(n, out var count) && count > 1) prms["n"] = Math.Clamp(count, 2, 4);

            var neg = Get("negative_prompt", "negative");
            if (neg.Length > 0) prms["negative_prompt"] = neg;

            var refPath = Get("image", "ref", "reference");
            if (refPath.Length > 0) prms["image"] = AiApp.DataUrl(refPath);

            if (kind == "video")
            {
                var duration = Get("duration");
                if (double.TryParse(duration, out var sec) && sec > 0) prms["duration"] = (int)sec;
                var resolution = Get("resolution");
                if (resolution.Length > 0) prms["resolution"] = resolution;
            }
        }
        else
        {
            // 音频平台字段是 text，模板里仍然统一叫 prompt
            prms["text"] = prompt;
            foreach (var key in new[] { "voice", "format" })
            {
                var val = Get(key);
                if (val.Length > 0) prms[key] = val;
            }
        }
        return prms;
    }
}
