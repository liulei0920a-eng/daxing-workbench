using SkiaSharp;
using System.Text.RegularExpressions;

namespace DxCore.ImageBatch;

internal sealed record BatchSource(string Path, string Relative);
internal sealed record BatchPlan(List<BatchSource> Files, List<string> Warnings);

internal static class ImageBatchFiles
{
    internal const string OutputPrefix = "_压缩版_";
    internal const int MaxFiles = 10000;
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".webp", ".bmp" };
    internal static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    internal static void ValidateInputs(string[]? inputs)
    {
        if (inputs is null || inputs.Length == 0) throw new ArgumentException("请添加图片或文件夹");
        if (inputs.Length > 256) throw new ArgumentException("单次最多添加 256 个来源，总图片数上限为 10000 张");
        foreach (var path in inputs)
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                throw new ArgumentException("来源必须是完整的本地文件或文件夹路径");
    }

    internal static void EnsureNoLinks(string path)
    {
        for (var p = Path.GetFullPath(path); !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
            if ((File.Exists(p) || Directory.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("不处理符号链接或联接路径：" + path);
    }

    internal static BatchPlan Collect(string[] inputs, bool recursive, Job job)
    {
        ValidateInputs(inputs);
        var files = new List<BatchSource>(); var warnings = new List<string>();
        var seen = new HashSet<string>(Paths);
        var roots = inputs.Select(Path.GetFullPath).Distinct(Paths).ToList();
        var prefixes = new HashSet<string>(Paths);
        var multi = roots.Count(Directory.Exists) > 1;
        var visited = 0;
        void Warn(string message) { if (warnings.Count < 100) warnings.Add(message); }
        void Add(string path, string root, string prefix)
        {
            job.Check();
            if (!Extensions.Contains(Path.GetExtension(path)) || !seen.Add(path)) return;
            if (files.Count >= MaxFiles) throw new ArgumentException("图片超过 10000 张，请分批处理");
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) { Warn("跳过链接：" + path); return; }
            files.Add(new(path, Path.Combine(prefix, Path.GetRelativePath(root, path))));
            if (files.Count % 100 == 0) job.Progress("scan", files.Count, 0, $"已找到 {files.Count} 张图片");
        }
        foreach (var input in roots)
        {
            job.Check();
            try
            {
                EnsureNoLinks(input);
                if (File.Exists(input))
                {
                    if (!Extensions.Contains(Path.GetExtension(input))) Warn("不支持的格式：" + input);
                    else Add(input, Path.GetDirectoryName(input)!, "");
                    continue;
                }
                if (!Directory.Exists(input)) { Warn("来源不存在：" + input); continue; }
                var prefix = "";
                if (multi)
                {
                    var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(input));
                    if (name.Length == 0) name = "图片";
                    prefix = name;
                    for (var i = 2; !prefixes.Add(prefix); i++) prefix = name + "_" + i;
                }
                var stack = new Stack<string>(); stack.Push(input);
                while (stack.TryPop(out var dir))
                {
                    job.Check();
                    if (++visited > 100000) throw new ArgumentException("目录过多，请选择更具体的素材文件夹");
                    try
                    {
                        foreach (var file in Directory.EnumerateFiles(dir).Order(StringComparer.Ordinal)) Add(file, input, prefix);
                        if (!recursive) continue;
                        foreach (var child in Directory.EnumerateDirectories(dir).OrderDescending(StringComparer.Ordinal))
                        {
                            if (Regex.IsMatch(Path.GetFileName(child), "^_压缩版_[0-9]{8}_[0-9]{6}_[a-f0-9]{8}$",
                                RegexOptions.CultureInvariant)) continue;
                            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) { Warn("跳过链接：" + child); continue; }
                            stack.Push(child);
                        }
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Warn(dir + "：" + e.Message); }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Warn(input + "：" + e.Message); }
        }
        return new(files, warnings);
    }

    internal static ImageBatchPreview Preview(ImageBatchPreviewRequest request, Job job)
    {
        var plan = Collect(request.Inputs, request.Recursive, job);
        var items = new List<ImageBatchItem>(); var sizes = new List<long>(); long total = 0;
        foreach (var source in plan.Files)
        {
            job.Check();
            try
            {
                var size = new FileInfo(source.Path).Length;
                sizes.Add(size); total += size;
                using var codec = SKCodec.Create(source.Path) ?? throw new IOException("无法识别或图片已损坏");
                if (codec.FrameCount > 1) throw new IOException("动画或多帧图片不处理");
                var swapped = (int)codec.EncodedOrigin >= 5;
                items.Add(new(source.Path, "", "待处理", size, 0, swapped ? codec.Info.Height : codec.Info.Width,
                    swapped ? codec.Info.Width : codec.Info.Height, 0, false, ""));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { items.Add(new(source.Path, "", "无法读取", 0, 0, 0, 0, 0, false, e.Message)); }
            job.Progress("preview", items.Count, plan.Files.Count, $"统计 {items.Count}/{plan.Files.Count}");
        }
        sizes.Sort();
        var median = sizes.Count == 0 ? 0 : sizes.Count % 2 == 1 ? sizes[sizes.Count / 2]
            : sizes[sizes.Count / 2 - 1] + (sizes[sizes.Count / 2] - sizes[sizes.Count / 2 - 1]) / 2;
        return new(plan.Files.Count, total, median, items, plan.Warnings);
    }
}
