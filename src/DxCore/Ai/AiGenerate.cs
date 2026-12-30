using System.Text.Json.Nodes;
using DxCore.Capabilities;

namespace DxCore.Ai;

/// <summary>
/// 对话与媒体生成。
///
/// 参数适配（提示词、尺寸、参考图转 data URL、条数 clamp）都在这里；
/// 流式细节、任务轮询、下载在能力层（<see cref="IAiCapability"/>）。
/// 本类只负责把 delta 转成前端事件、把结果包成协议字段。
/// </summary>
internal static class AiGenerate
{
    /// <summary>多轮对话。messages 原样透传，前端已经在里面分好 role。</summary>
    public static JsonObject Chat(AiChatRequest req, Job job)
    {
        job.Check();
        var messages = req.Messages ?? throw new ArgumentException("对话内容为空");
        var model = (req.Model ?? "").Trim();
        if (model.Length == 0) throw new ArgumentException("先选一个对话模型");

        var (content, usage) = Caps.Ai.ChatAsync(messages, model, req.Temperature,
                onDelta: piece => RpcHost.Emit("ai.delta",
                    new JsonObject { ["job"] = job.Id, ["delta"] = piece }),
                stop: () => job.Stopping)
            .GetAwaiter().GetResult();

        return new JsonObject
        {
            ["content"] = content,
            ["usage"] = usage?.DeepClone() ?? new JsonObject(),
            ["usage_text"] = AiApp.UsageText(usage),
        };
    }

    /// <summary>
    /// 出图 / 出视频 / 出语音。output_dir 三级回落：请求 → 配置 → 默认目录。
    /// </summary>
    public static JsonObject Generate(AiGenerateRequest req, Job job, string fallbackOutDir)
    {
        job.Check();
        var kind = req.Kind ?? "image";
        var model = (req.Model ?? "").Trim();
        if (model.Length == 0)
            throw new ArgumentException("先选一个模型（可在「模型与余额」里刷新，或直接手输模型名）");

        var outdir = (req.OutputDir ?? "").Trim();
        if (outdir.Length == 0) outdir = fallbackOutDir;
        if (outdir.Length == 0) outdir = AiApp.DefaultOutputDir();

        var prms = BuildParams(kind, req);
        var files = Caps.Ai.GenerateAsync(kind, model, prms, outdir,
                status: job.Status,
                stop: () => job.Stopping,
                checkpoint: job.Check,
                onBalance: text => RpcHost.Emit("ai.balance", new JsonObject { ["text"] = text }))
            .GetAwaiter().GetResult();

        var arr = new JsonArray();
        foreach (var f in files) arr.Add(f);
        return new JsonObject { ["files"] = arr, ["kind"] = kind, ["output_dir"] = outdir };
    }

    /// <summary>
    /// 把界面字段翻译成平台参数。三类各取所需：
    /// 图像要 prompt/size/n/negative/参考图，视频要 prompt/duration/resolution/参考图，
    /// 音频要 text/voice/format。
    /// </summary>
    private static JsonObject BuildParams(string kind, AiGenerateRequest r)
    {
        var prms = new JsonObject();
        if (kind == "image")
        {
            var text = (r.Prompt ?? "").Trim();
            if (text.Length == 0) throw new ArgumentException("先填提示词");
            prms["prompt"] = text;

            var size = (r.Size ?? "").Trim();
            if (size.Length > 0) prms["size"] = size;

            var n = Math.Clamp(r.N ?? 1, 1, 4);
            if (n > 1) prms["n"] = n;

            var neg = (r.Negative ?? "").Trim();
            if (neg.Length > 0) prms["negative_prompt"] = neg;

            var refPath = r.Ref ?? "";
            if (refPath.Length > 0) prms["image"] = AiApp.DataUrl(refPath);
        }
        else if (kind == "video")
        {
            var text = (r.Prompt ?? "").Trim();
            if (text.Length == 0) throw new ArgumentException("先填提示词");
            prms["prompt"] = text;

            if (r.Duration is { } d) prms["duration"] = (int)d;

            var res = (r.Resolution ?? "").Trim();
            if (res.Length > 0) prms["resolution"] = res;

            var refPath = r.Ref ?? "";
            if (refPath.Length > 0) prms["image"] = AiApp.DataUrl(refPath);
        }
        else
        {
            var text = (r.Text ?? "").Trim();
            // 上传了参考音频时可以不带文本（音色克隆 / 音频处理）；都没填才报错。
            var refPath = r.Ref ?? "";
            var hasRef = refPath.Length > 0;
            if (text.Length == 0 && !hasRef)
                throw new ArgumentException("先填要朗读的文本，或选一个参考音频文件");
            if (text.Length > 0) prms["text"] = text;

            foreach (var (key, value) in new[] { ("voice", r.Voice), ("format", r.Format) })
            {
                var val = (value ?? "").Trim();
                if (val.Length > 0) prms[key] = val;
            }
            // 平台通用字段 audio：参考音频 DataUrl；模型不认时由平台忽略，不影响纯文本生成。
            if (hasRef) prms["audio"] = AiApp.DataUrl(refPath);
        }
        return prms;
    }
}
