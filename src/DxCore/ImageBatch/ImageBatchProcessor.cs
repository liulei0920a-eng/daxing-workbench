using System.Text.Json;
using DxCore.Contracts;
using SkiaSharp;

namespace DxCore.ImageBatch;

internal static class ImageBatchProcessor
{
    internal static void Validate(ImageBatchRunRequest r)
    {
        ImageBatchFiles.ValidateInputs(r.Inputs);
        if (string.IsNullOrWhiteSpace(r.OutputDir) || !Path.IsPathFullyQualified(r.OutputDir))
            throw new ArgumentException("请选择完整的输出文件夹路径");
        ImageBatchFiles.EnsureNoLinks(r.OutputDir);
        if (r.MaxEdge is < 0 or > 12000 || r.MaxEdge is > 0 and < 100)
            throw new ArgumentException("长边应为 100–12000 像素，0 表示不缩放");
        if (r.MinQuality < 30 || r.Quality > 100 || r.Quality < r.MinQuality)
            throw new ArgumentException("质量范围应为 30–100，起始质量不能低于质量下限");
        if (r.TargetKb is < 1 or > 102400 || r.SkipSmallerKb is < 0 or > 102400)
            throw new ArgumentException("目标体积应为 1–102400 KB，跳过阈值为 0–102400 KB");
    }

    internal static ImageBatchResult Run(ImageBatchRunRequest r, Job job)
    {
        Validate(r); job.Check();
        var plan = ImageBatchFiles.Collect(r.Inputs, r.Recursive, job);
        if (plan.Files.Count == 0) throw new ArgumentException("没有找到支持的图片。支持 JPG、PNG、WebP、BMP；请检查来源及子目录选项");
        ImageBatchFiles.EnsureNoLinks(r.OutputDir);
        var output = Path.Combine(Path.GetFullPath(r.OutputDir), ImageBatchFiles.OutputPrefix +
            DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(output);
        var report = Path.Combine(output, "处理报告.json");
        var items = new List<ImageBatchItem>(); var reserved = new HashSet<string>(ImageBatchFiles.Paths);
        var cancelled = false;
        ImageBatchResult Result() => new(plan.Files.Count, items.Count(i => i.Status == "成功"),
            items.Count(i => i.Status == "跳过"), items.Count(i => i.Status == "失败"), items.Count(i => i.OverTarget),
            items.Where(i => i.Status == "成功").Sum(i => i.BeforeBytes), items.Sum(i => i.AfterBytes),
            output, report, cancelled, items, plan.Warnings);
        try
        {
            job.Progress("output", 0, plan.Files.Count, output);
            foreach (var source in plan.Files)
            {
                job.Check();
                var stem = Path.ChangeExtension(source.Relative, null); var relative = stem + ".jpg";
                for (var n = 2; !reserved.Add(relative); n++) relative = stem + "_" + n + ".jpg";
                var destination = Path.Combine(output, relative);
                try
                {
                    var size = new FileInfo(source.Path).Length;
                    if (r.SkipSmallerKb > 0 && size < r.SkipSmallerKb * 1024L)
                        items.Add(new(source.Path, "", "跳过", size, 0, 0, 0, 0, false, "小于跳过阈值，未复制到输出目录"));
                    else items.Add(Compress(source.Path, destination, r, job));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                { items.Add(new(source.Path, "", "失败", 0, 0, 0, 0, 0, false, e.Message)); }
                var item = items[^1];
                job.Progress("compress", items.Count, plan.Files.Count,
                    $"{items.Count}/{plan.Files.Count} · {Path.GetFileName(source.Path)} · {item.Status}" + (item.OverTarget ? "（超目标体积）" : ""));
            }
            job.Check();
        }
        catch (JobCancelledException) { cancelled = true; throw; }
        finally
        {
            // Cancellation leaves a report for files already committed.
            var temp = report + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(Result(), new JsonSerializerOptions(RpcMap.Out) { WriteIndented = true }));
            File.Move(temp, report, overwrite: false);
        }
        return Result();
    }

    internal static ImageBatchItem Compress(string source, string destination, ImageBatchRunRequest r, Job job)
    {
        job.Check();
        var beforeBytes = new FileInfo(source).Length;
        using var codec = SKCodec.Create(source) ?? throw new IOException("无法识别或图片已损坏");
        if (codec.FrameCount > 1) throw new IOException("动画或多帧图片不处理");
        if ((long)codec.Info.Width * codec.Info.Height > 64_000_000) throw new IOException("图片超过 6400 万像素，请先缩小后处理");
        using var original = SKBitmap.Decode(codec) ?? throw new IOException("图片解码失败");
        job.Check();
        var scale = r.MaxEdge == 0 ? 1 : Math.Min(1, (double)r.MaxEdge / Math.Max(original.Width, original.Height));
        var w = Math.Max(1, (int)Math.Round(original.Width * scale)); var h = Math.Max(1, (int)Math.Round(original.Height * scale));
        using var small = scale < 1 ? original.Resize(new SKImageInfo(w, h), new SKSamplingOptions(SKCubicResampler.Mitchell))
            ?? throw new IOException("缩放图片失败") : null;
        using var flat = OrientAndFlatten(small ?? original, codec.EncodedOrigin);
        using var image = SKImage.FromBitmap(flat);
        byte[]? encoded = null; var used = r.Quality;
        for (var q = r.Quality; ; q = Math.Max(r.MinQuality, q - 5))
        {
            job.Check();
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, q) ?? throw new IOException("JPEG 编码失败");
            encoded = data.ToArray(); used = q;
            if (encoded.LongLength <= r.TargetKb * 1024L || q == r.MinQuality) break;
        }
        using var verified = SKCodec.Create(new SKMemoryStream(encoded));
        if (verified is null || verified.Info.Width != flat.Width || verified.Info.Height != flat.Height)
            throw new IOException("输出图片校验失败");
        job.Check(); Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        ImageBatchFiles.EnsureNoLinks(destination);
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) stream.Write(encoded);
            job.Check(); File.Move(temp, destination, overwrite: false);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return new(source, destination, "成功", beforeBytes, encoded.LongLength,
            flat.Width, flat.Height, used, encoded.LongLength > r.TargetKb * 1024L, "");
    }

    internal static SKBitmap OrientAndFlatten(SKBitmap source, SKEncodedOrigin origin)
    {
        var w = source.Width; var h = source.Height; var swapped = (int)origin >= 5;
        var result = new SKBitmap(swapped ? h : w, swapped ? w : h, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(result); canvas.Clear(SKColors.White);
        var matrix = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity,
        };
        canvas.SetMatrix(matrix); canvas.DrawBitmap(source, 0, 0); canvas.Flush();
        return result;
    }
}
