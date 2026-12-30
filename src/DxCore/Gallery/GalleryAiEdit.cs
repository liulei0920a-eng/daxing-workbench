using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DxCore.Capabilities;
using DxCore.Modules;
using SkiaSharp;

namespace DxCore.Gallery;

/// <summary>
/// gallery.aiEdit：把选中的产品图 + 标记图发给 AI 修图，结果存回原图目录。
/// marks 的点由前端换算成 0~1 比例，这里乘回原图像素，跟界面缩放无关。
/// </summary>
public sealed record GalleryAiEditRequest(
    [property: JsonPropertyName("path")] string? Path,
    [property: JsonPropertyName("prompt")] string? Prompt,
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("size")] string? Size,
    [property: JsonPropertyName("marks")] JsonArray? Marks);

/// <summary>
/// 旧 Python 内核 rpc_gallery.py 的 AI 修图移植版。
/// 图像处理用 SkiaSharp（与 Avalonia 同源，不引入新原生依赖），
/// 接口调用与任务轮询复用 AI 能力层，不在业务域里重复写 HTTP。
/// </summary>
internal static class GalleryAiEdit
{
    private const long MaxRefBytes = 9 * 1024 * 1024;

    public static JsonObject Run(GalleryAiEditRequest req, Job job, IConfigStore config)
    {
        job.Check();
        var src = (req.Path ?? "").Trim();
        var prompt = (req.Prompt ?? "").Trim();
        if (src.Length == 0) throw new ArgumentException("缺少 path");
        if (!File.Exists(src)) throw new ArgumentException($"文件不存在：{src}");
        if (prompt.Length == 0)
            throw new ArgumentException("先写清楚要改成什么（例如：把价格改成 9.9 元，背景换成纯白）");

        var gal = config.Load()["gallery"] as JsonObject ?? new JsonObject();
        var aiCfg = gal["ai"] as JsonObject ?? new JsonObject();
        var model = (req.Model ?? "").Trim();
        if (model.Length == 0) model = AiApp.Str(aiCfg["model"]);
        if (model.Length == 0) throw new ArgumentException("先选修图模型（点「模型设置」）");

        var size = (req.Size ?? "").Trim();
        if (size.Length == 0) size = AiApp.Str(aiCfg["size"]);
        if (size.Length == 0 || size == "原图尺寸") size = "";

        var marks = req.Marks;
        job.Status("读取图片…");
        using var original = SKBitmap.Decode(src)
            ?? throw new InvalidOperationException($"无法解码图片：{Path.GetFileName(src)}");

        var composed = ComposePrompt(prompt, marks);
        var sizeText = size.Length > 0 ? size : "按原图";

        job.Status("准备参考图…");
        var refs = new JsonArray();
        refs.Add(RefDataUrl(original, "ref1"));
        if (marks is { Count: > 0 })
        {
            using var marked = DrawMarks(original, marks);
            refs.Add(RefDataUrl(marked, "ref2"));
        }

        job.Status($"提交修图任务（模型 {model}，尺寸 {sizeText}）…");
        Store.Log($"[产品图] AI 修图：{Path.GetFileName(src)} → 模型 {model}，尺寸 {sizeText}，" +
                  $"标记 {marks?.Count ?? 0} 处，参考图 {refs.Count} 张");

        var prms = new JsonObject
        {
            ["prompt"] = composed,
            ["image"] = refs,
        };
        if (size.Length > 0) prms["size"] = size;

        var tmpOut = Path.Combine(Path.GetTempPath(), "DailyCheckin_ai_edit", Guid.NewGuid().ToString("N"));
        var files = Caps.Ai.GenerateAsync("image", model, prms, tmpOut,
                status: job.Status,
                stop: () => job.Stopping,
                checkpoint: job.Check,
                onBalance: text => RpcHost.Emit("ai.balance", new JsonObject { ["text"] = text }))
            .GetAwaiter().GetResult();
        if (files.Count == 0) throw new InvalidOperationException("生成完成但没有拿到文件");

        job.Status("保存结果…");
        job.Check();
        var folder = Path.GetDirectoryName(src) ?? "";
        var ext = Path.GetExtension(files[0]);
        if (ext.Length == 0) ext = ".png";
        var dest = ImgUtil.UniquePath(folder, $"{Path.GetFileNameWithoutExtension(src)}_AI{ext}");
        File.Copy(files[0], dest, overwrite: false);
        try { Directory.Delete(tmpOut, recursive: true); } catch { /* 临时目录清理失败不影响结果 */ }

        Store.Log($"[产品图] AI 修图完成：{dest}");
        return new JsonObject
        {
            ["path"] = dest,
            ["name"] = Path.GetFileName(dest),
            ["folder"] = folder,
        };
    }

    // ------------------------------------------------------------ 提示词

    private static string ComposePrompt(string text, JsonArray? marks)
    {
        if (marks is null || marks.Count == 0)
            return text + "\n\n请以参考图为基础修改，除上述要求外保持原样。";

        var prompt = text +
            $"\n\n我用彩色方框/圆圈/箭头/线条在图上标了 {marks.Count} 处，标出的位置就是需要修改的地方；" +
            "模型支持多图时还会附上未标记的原始图作为画面基准。那些彩色线条只是我指示位置的记号，" +
            "不是图片内容，成品里不能出现任何彩色框线，其余画面请保持原样。" +
            "需要替换文字的地方，请先把原有文字彻底擦掉再写新的，不要残留旧字或叠影。" +
            "不要改变商品本身和文字排版，输出尺寸尽量与原图一致。";
        var where = MarkSummary(marks);
        if (where.Length > 0)
            prompt += $"\n标记位置（占整幅画面的百分比）：{where}。";
        return prompt;
    }

    private static string MarkSummary(JsonArray marks)
    {
        var parts = new List<string>();
        var i = 0;
        foreach (var node in marks)
        {
            if (++i > 4 || node is not JsonObject m) continue;
            var pts = Points(m["points"], 1, 1);
            if (pts.Count < 2) continue;
            var xs = pts.Select(p => p.X).ToList();
            var ys = pts.Select(p => p.Y).ToList();
            parts.Add($"第{i}处：左 {xs.Min() * 100:F0}%、上 {ys.Min() * 100:F0}%、" +
                      $"右 {xs.Max() * 100:F0}%、下 {ys.Max() * 100:F0}%");
        }
        return string.Join("；", parts);
    }

    // ------------------------------------------------------------ 标记绘制

    private static SKBitmap DrawMarks(SKBitmap original, JsonArray marks)
    {
        var copy = new SKBitmap(original.Width, original.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(copy);
        canvas.DrawBitmap(original, 0, 0);
        var stroke = Math.Max(3, (int)Math.Round(3.0 * original.Width / 800));

        foreach (var node in marks)
        {
            if (node is not JsonObject m) continue;
            var pts = Points(m["points"], original.Width, original.Height);
            if (pts.Count < 2) continue;

            var colorText = AiApp.Str(m["color"]);
            if (colorText.Length == 0) colorText = "#ff2d55";
            if (!SKColor.TryParse(colorText, out var color)) color = SKColors.Red;
            var kind = AiApp.Str(m["kind"]);
            var a = pts[0];
            var b = pts[^1];

            using var paint = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                Color = color,
                StrokeWidth = stroke,
                IsAntialias = true,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
            };
            switch (kind)
            {
                case "rect":
                    canvas.DrawRect(Norm(a, b), paint);
                    break;
                case "circle":
                    canvas.DrawOval(Norm(a, b), paint);
                    break;
                case "arrow":
                    DrawArrow(canvas, a, b, color, stroke);
                    break;
                default:
                    for (var i = 1; i < pts.Count; i++) canvas.DrawLine(pts[i - 1], pts[i], paint);
                    break;
            }
        }
        canvas.Flush();
        return copy;
    }

    private static void DrawArrow(SKCanvas canvas, SKPoint from, SKPoint to, SKColor color, float stroke)
    {
        using var line = new SKPaint { Style = SKPaintStyle.Stroke, Color = color, StrokeWidth = stroke, IsAntialias = true };
        canvas.DrawLine(from, to, line);

        var angle = Math.Atan2(to.Y - from.Y, to.X - from.X);
        var size = Math.Max(10f, stroke * 4);
        var a1 = angle + 158 * Math.PI / 180;
        var a2 = angle - 158 * Math.PI / 180;
        using var fill = new SKPaint { Style = SKPaintStyle.Fill, Color = color, IsAntialias = true };
        using var path = new SKPath();
        path.MoveTo(to);
        path.LineTo(new SKPoint(to.X + size * (float)Math.Cos(a1), to.Y + size * (float)Math.Sin(a1)));
        path.LineTo(new SKPoint(to.X + size * (float)Math.Cos(a2), to.Y + size * (float)Math.Sin(a2)));
        path.Close();
        canvas.DrawPath(path, fill);
    }

    private static SKRect Norm(SKPoint a, SKPoint b) => new(
        Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
        Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    private static List<SKPoint> Points(JsonNode? node, int width, int height)
    {
        var pts = new List<SKPoint>();
        if (node is not JsonArray arr) return pts;
        foreach (var item in arr)
        {
            if (item is not JsonArray pair || pair.Count < 2) continue;
            var x = Num(pair[0]);
            var y = Num(pair[1]);
            // 前端传 0~1 比例；顺手兼容已经传像素的老客户端
            pts.Add(new SKPoint(
                (float)(x <= 1 ? x * width : x),
                (float)(y <= 1 ? y * height : y)));
        }
        return pts;
    }

    private static double Num(JsonNode? node)
    {
        if (node is not JsonValue value) return 0;
        if (value.TryGetValue<double>(out var d)) return d;
        if (value.TryGetValue<int>(out var i)) return i;
        if (value.TryGetValue<string>(out var s) && double.TryParse(s, out var parsed)) return parsed;
        return 0;
    }

    // ------------------------------------------------------------ 参考图编码

    /// <summary>和旧版一致：PNG 优先，超 9MB 转 JPEG，再超就缩到 2048 边长。</summary>
    private static string RefDataUrl(SKBitmap bitmap, string tag)
    {
        var dir = Path.Combine(Path.GetTempPath(), "DailyCheckin_marks");
        Directory.CreateDirectory(dir);
        var stamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        using var flat = Flatten(bitmap);
        var path = Path.Combine(dir, $"{tag}_{stamp}.png");
        var bytes = Encode(flat, SKEncodedImageFormat.Png, 100, path);

        if (bytes.Length > MaxRefBytes)
        {
            path = Path.Combine(dir, $"{tag}_{stamp}.jpg");
            bytes = Encode(flat, SKEncodedImageFormat.Jpeg, 92, path);
        }
        if (bytes.Length > MaxRefBytes)
        {
            using var small = Resize(flat, 2048);
            path = Path.Combine(dir, $"{tag}_{stamp}_s.jpg");
            bytes = Encode(small, SKEncodedImageFormat.Jpeg, 88, path);
        }

        Store.Log($"[产品图] 参考图 {Path.GetFileName(path)}：{bitmap.Width}×{bitmap.Height}，{bytes.Length / 1024}KB");
        return AiApp.DataUrl(path);
    }

    /// <summary>透明像素垫白底，避免模型把透明区域当成黑色画面。</summary>
    private static SKBitmap Flatten(SKBitmap src)
    {
        var dst = new SKBitmap(src.Width, src.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(dst);
        canvas.Clear(SKColors.White);
        canvas.DrawBitmap(src, 0, 0);
        canvas.Flush();
        return dst;
    }

    private static SKBitmap Resize(SKBitmap src, int max)
    {
        var scale = Math.Min(1f, (float)max / Math.Max(src.Width, src.Height));
        var w = Math.Max(1, (int)Math.Round(src.Width * scale));
        var h = Math.Max(1, (int)Math.Round(src.Height * scale));
        var dst = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(dst);
        canvas.DrawBitmap(src, new SKRect(0, 0, w, h));
        canvas.Flush();
        return dst;
    }

    private static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format, int quality, string path)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, quality);
        var bytes = data.ToArray();
        File.WriteAllBytes(path, bytes);
        return bytes;
    }
}
