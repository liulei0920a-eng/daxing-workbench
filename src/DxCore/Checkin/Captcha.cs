using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace DxCore.Checkin;

/// <summary>验证码识别组件缺失/损坏：这不是「认不出来」，重试再多次也没用。</summary>
public sealed class OcrUnavailable : Exception
{
    public OcrUnavailable(string message) : base(message) { }
}

/// <summary>
/// 验证码识别（对应 Python 侧 engine.py 里的 ddddocr + 预处理 + 投票）。
///
/// 推理直接跑 ddddocr 自带的 common_old.onnx（ONNX Runtime），字符集来自同版本的
/// charsets（见 models/charset_old.json）。为了和 Python 版给出完全一样的识别结果，
/// 图像预处理按 Pillow 的行为逐条对齐：
///   · 高度固定 64，宽度按原图比例算（int(w * 64 / h)），LANCZOS 两遍缩放（中间结果按 uint8 截断）
///   · 模式 "1"/"P" 强制 NEAREST；"LA"/"RGBA" 先预乘 alpha 再缩放，缩放完再反预乘
///   · 灰度用 ITU-R 601-2：L = (R*19595 + G*38470 + B*7471 + 0x8000) &gt;&gt; 16，忽略 alpha
///   · 张量 = 灰度 / 255，形状 (1, 1, 64, 宽)
/// 解码用 CTC：去掉连续重复与 blank（索引 0），再查字符集。
/// </summary>
public static class Captcha
{
    private const int TargetHeight = 64;
    private const int ResamplePrecision = 22;
    private const string ModelFileName = "common_old.onnx";

    private static readonly string[] Ops = { "+", "-", "*", "/", "×", "÷", "x", "X" };

    private static InferenceSession? _session;
    private static string[]? _charset;
    private static readonly object Gate = new();

    // ------------------------------------------------------------ 模型与字符集
    /// <summary>模型路径：环境变量优先，其次程序目录 / 安装目录下的 models。</summary>
    public static string? ModelPath()
    {
        var env = Environment.GetEnvironmentVariable("DXB_OCR_MODEL");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;

        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "models", ModelFileName),
            // 过渡包复用环境包里的 ddddocr 模型，不往代码包里再塞一份 13.6MB
            Path.Combine(AppContext.BaseDirectory, "_internal", "ddddocr", ModelFileName),
            Path.Combine(Store.AppDir(), "models", ModelFileName),
            Path.Combine(Store.AppDir(), "_internal", "ddddocr", ModelFileName),
        };
        var installed = Environment.GetEnvironmentVariable("DXB_INSTALL_DIR");
        if (!string.IsNullOrWhiteSpace(installed))
            candidates.Add(Path.Combine(installed, "models", ModelFileName));

        return candidates.FirstOrDefault(File.Exists);
    }

    public static string[] Charset()
    {
        lock (Gate)
        {
            if (_charset is not null) return _charset;
            var asm = typeof(Captcha).Assembly;
            var name = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("charset_old.json", StringComparison.OrdinalIgnoreCase));
            if (name is null) throw new OcrUnavailable("字符集资源缺失（charset_old.json）");
            using var s = asm.GetManifestResourceStream(name)!;
            using var sr = new StreamReader(s, Encoding.UTF8);
            var list = JsonSerializer.Deserialize<List<string>>(sr.ReadToEnd());
            if (list is null || list.Count == 0) throw new OcrUnavailable("字符集为空");
            return _charset = list.ToArray();
        }
    }

    private static InferenceSession Session()
    {
        lock (Gate)
        {
            if (_session is not null) return _session;
            var path = ModelPath();
            if (path is null)
                throw new OcrUnavailable(
                    $"验证码识别组件不可用：找不到模型文件 {ModelFileName}（可用环境变量 DXB_OCR_MODEL 指定路径）");
            try
            {
                var opts = new Microsoft.ML.OnnxRuntime.SessionOptions
                {
                    LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
                };
                _session = new InferenceSession(path, opts);
            }
            catch (Exception e)
            {
                throw new OcrUnavailable($"验证码识别组件初始化失败（{e.GetType().Name}: {e.Message}）");
            }
            return _session;
        }
    }

    /// <summary>供启动自检 / 页面提示用：OCR 组件可用返回 true。</summary>
    public static bool Available()
    {
        try { Session(); Charset(); return true; }
        catch (OcrUnavailable) { return false; }
        catch (Exception) { return false; }
    }

    // ------------------------------------------------------------ 纯逻辑
    /// <summary>把 OCR 文本转成要填的答案（1-4 位数字），没把握返回 null。</summary>
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var t = text.Trim().Replace(" ", "");
        t = t.Replace("×", "*").Replace("x", "*").Replace("X", "*");
        t = t.Replace("÷", "/").Replace("−", "-").Replace("—", "-").Replace("–", "-");
        t = t.Replace("?", "").Replace("？", "");
        // 有等号：只保留左边（右边是要填的答案）
        var eq = t.IndexOf('=');
        if (eq >= 0) t = t[..eq];
        t = t.Replace("=", "");

        // 常见 OCR 混淆字（只影响字母，不会破坏已识别的数字与运算符）
        var mp = new Dictionary<char, char>
        {
            ['O'] = '0', ['o'] = '0', ['D'] = '0', ['Q'] = '0',
            ['l'] = '1', ['I'] = '1', ['i'] = '1', ['|'] = '1',
            ['Z'] = '2', ['z'] = '2', ['S'] = '5', ['s'] = '5',
            ['G'] = '9', ['g'] = '9', ['B'] = '8',
        };
        var sb = new StringBuilder(t.Length);
        foreach (var c in t) sb.Append(mp.TryGetValue(c, out var r) ? r : c);
        t = sb.ToString();

        // 算式：a op b [op c ...]，从左到右依次计算
        var m = Regex.Match(t, @"^(\d{1,3})((?:[+\-*/]\d{1,3})+)$");
        if (m.Success)
        {
            long val = long.Parse(m.Groups[1].Value);
            foreach (Match part in Regex.Matches(m.Groups[2].Value, @"([+\-*/])(\d{1,3})"))
            {
                var op = part.Groups[1].Value[0];
                var n = long.Parse(part.Groups[2].Value);
                switch (op)
                {
                    case '+': val += n; break;
                    case '-': val -= n; break;
                    case '*': val *= n; break;
                    default:
                        if (n == 0 || val % n != 0) return null;   // 除不尽说明读错了
                        val /= n;
                        break;
                }
                if (val < 0 || val > 9999) return null;
            }
            return val.ToString();
        }

        // 只带运算符碎片（如「30-」）说明干扰线被当成减号，数字不可信
        if (t.IndexOfAny(new[] { '+', '*', '/', '-' }) >= 0) return null;

        var digits = Regex.Replace(t, @"\D", "");
        if (digits.Length == 0 || digits.Length > 4) return null;
        return digits;
    }

    private static bool HasOp(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        return Ops.Any(text.Contains);
    }

    // ------------------------------------------------------------ 图像
    /// <summary>PNG 头部信息：Pillow 的模式名 + 位深 + 颜色类型。</summary>
    public static (string Mode, int BitDepth, int ColorType) PngInfo(byte[] png)
    {
        if (png.Length < 26) return ("RGB", 8, 2);
        var bitDepth = png[24];
        var colorType = png[25];
        var mode = colorType switch
        {
            0 => bitDepth == 1 ? "1" : (bitDepth == 16 ? "I;16" : "L"),
            2 => "RGB",
            3 => "P",
            4 => "LA",
            6 => "RGBA",
            _ => "RGB",
        };
        return (mode, bitDepth, colorType);
    }

    /// <summary>解码成未预乘的 RGBA（Skia 解码时直接转换，避免预乘丢精度）。</summary>
    private static (byte[] Rgba, int W, int H) DecodeRgba(byte[] png)
    {
        using var ms = new MemoryStream(png);
        using var codec = SKCodec.Create(ms);
        if (codec is null) throw new OcrUnavailable("验证码图片无法解码");
        var w = codec.Info.Width;
        var h = codec.Info.Height;
        var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var buf = new byte[w * h * 4];
        var ptr = Marshal.AllocHGlobal(buf.Length);
        try
        {
            var rc = codec.GetPixels(info, ptr, w * 4, new SKCodecOptions());
            if (rc != SKCodecResult.Success) throw new OcrUnavailable($"验证码图片解码失败（{rc}）");
            Marshal.Copy(ptr, buf, 0, buf.Length);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
        return (buf, w, h);
    }

    private static byte Luma(byte r, byte g, byte b)
        => (byte)((r * 19595 + g * 38470 + b * 7471 + 0x8000) >> 16);

    /// <summary>按 Pillow 的规则把解码结果转成灰度（忽略 alpha）。</summary>
    public static byte[] ToGray(byte[] rgba, int w, int h)
    {
        var gray = new byte[w * h];
        for (var i = 0; i < gray.Length; i++)
        {
            var o = i * 4;
            gray[i] = Luma(rgba[o], rgba[o + 1], rgba[o + 2]);
        }
        return gray;
    }

    // ---- Pillow 兼容缩放
    private static double LanczosFilter(double x)
    {
        if (x < -3.0 || x >= 3.0) return 0.0;
        if (x == 0.0) return 1.0;
        x *= Math.PI;
        return Math.Sin(x) * Math.Sin(x / 3.0) / (x * x / 3.0);
    }

    private static (int[] Xmin, int[] Count, int[][] Coeffs) Precompute(int inSize, int outSize)
    {
        // LANCZOS 这条路用 double（实测与 Pillow 逐字节一致）；NEAREST 那条路才需要 float32 scale
        var scale = (double)inSize / outSize;
        var filterscale = scale < 1.0 ? 1.0 : scale;
        var support = 3.0 * filterscale;
        var ksize = (int)Math.Ceiling(support) * 2 + 1;
        var ss = 1.0 / filterscale;
        var xmin = new int[outSize];
        var count = new int[outSize];
        var coeffs = new int[outSize][];
        for (var xx = 0; xx < outSize; xx++)
        {
            var center = (xx + 0.5) * scale;
            var x0 = (int)(center - support + 0.5);
            if (x0 < 0) x0 = 0;
            var x1 = (int)(center + support + 0.5);
            if (x1 > inSize) x1 = inSize;
            var n = x1 - x0;
            var k = new double[ksize];
            double ww = 0;
            for (var x = 0; x < n; x++)
            {
                var w = LanczosFilter((x + x0 - center + 0.5) * ss);
                k[x] = w;
                ww += w;
            }
            if (ww != 0.0)
                for (var x = 0; x < n; x++) k[x] /= ww;
            xmin[xx] = x0;
            count[xx] = n;
            // Pillow normalizes 8-bit resampling weights to signed 22-bit fixed point.
            // https://github.com/python-pillow/Pillow/blob/13.0.0/src/libImaging/Resample.c
            coeffs[xx] = k.Select(value => (int)(value * (1 << ResamplePrecision)
                + (value < 0 ? -0.5 : 0.5))).ToArray();
        }
        return (xmin, count, coeffs);
    }

    private static byte Clip8(int v)
        => (byte)Math.Clamp(v >> ResamplePrecision, 0, 255);

    /// <summary>两遍缩放（先水平后垂直，中间结果按 uint8 截断），与 Pillow ImagingResample 一致。</summary>
    private static byte[] Resize(byte[] src, int srcW, int srcH, int dstW, int dstH, int channels, bool nearest)
    {
        // ---- 水平
        var hpass = new byte[dstW * srcH * channels];
        if (nearest)
        {
            var scale = (double)(srcW / (float)dstW);
            for (var y = 0; y < srcH; y++)
            {
                for (var xx = 0; xx < dstW; xx++)
                {
                    var sx = (int)((xx + 0.5) * scale);
                    if (sx > srcW - 1) sx = srcW - 1;
                    for (var c = 0; c < channels; c++)
                        hpass[(y * dstW + xx) * channels + c] = src[(y * srcW + sx) * channels + c];
                }
            }
        }
        else
        {
            var (xmin, cnt, kk) = Precompute(srcW, dstW);
            for (var y = 0; y < srcH; y++)
            {
                for (var xx = 0; xx < dstW; xx++)
                {
                    var k = kk[xx];
                    var n = cnt[xx];
                    var x0 = xmin[xx];
                    for (var c = 0; c < channels; c++)
                    {
                        // 先加半个定点单位，再右移取整；float 累加会在边界像素上产生偏差
                        int ss = 1 << (ResamplePrecision - 1);
                        for (var x = 0; x < n; x++)
                            ss += src[(y * srcW + x0 + x) * channels + c] * k[x];
                        hpass[(y * dstW + xx) * channels + c] = Clip8(ss);
                    }
                }
            }
        }

        // ---- 垂直
        var outp = new byte[dstW * dstH * channels];
        if (nearest)
        {
            var scale = (double)(srcH / (float)dstH);
            for (var yy = 0; yy < dstH; yy++)
            {
                var sy = (int)((yy + 0.5) * scale);
                if (sy > srcH - 1) sy = srcH - 1;
                for (var x = 0; x < dstW * channels; x++)
                    outp[yy * dstW * channels + x] = hpass[sy * dstW * channels + x];
            }
        }
        else
        {
            var (ymin, cnt, kk) = Precompute(srcH, dstH);
            for (var yy = 0; yy < dstH; yy++)
            {
                var k = kk[yy];
                var n = cnt[yy];
                var y0 = ymin[yy];
                for (var i = 0; i < dstW * channels; i++)
                {
                    int ss = 1 << (ResamplePrecision - 1);
                    for (var y = 0; y < n; y++)
                        ss += hpass[(y0 + y) * dstW * channels + i] * k[y];
                    outp[yy * dstW * channels + i] = Clip8(ss);
                }
            }
        }
        return outp;
    }

    /// <summary>预乘 alpha（Pillow: (v*a + 127) / 255）。</summary>
    private static void Premultiply(byte[] rgba)
    {
        for (var i = 0; i < rgba.Length; i += 4)
        {
            var a = rgba[i + 3];
            if (a == 255) continue;
            if (a == 0) { rgba[i] = rgba[i + 1] = rgba[i + 2] = 0; continue; }
            rgba[i] = (byte)((rgba[i] * a + 127) / 255);
            rgba[i + 1] = (byte)((rgba[i + 1] * a + 127) / 255);
            rgba[i + 2] = (byte)((rgba[i + 2] * a + 127) / 255);
        }
    }

    /// <summary>反预乘（Pillow: a==0 原样保留，否则 min(255, v*255/a) 向下取整）。</summary>
    private static void Unpremultiply(byte[] rgba)
    {
        for (var i = 0; i < rgba.Length; i += 4)
        {
            var a = rgba[i + 3];
            if (a == 255 || a == 0) continue;
            rgba[i] = (byte)Math.Min(255, rgba[i] * 255 / a);
            rgba[i + 1] = (byte)Math.Min(255, rgba[i + 1] * 255 / a);
            rgba[i + 2] = (byte)Math.Min(255, rgba[i + 2] * 255 / a);
        }
    }

    /// <summary>原图 → 高度 64 的灰度图（ddddocr 的输入）。</summary>
    public static (byte[] Gray, int W, int H) PrepareGray(byte[] png)
    {
        var (mode, _, _) = PngInfo(png);
        var (rgba, w, h) = DecodeRgba(png);
        var tw = (int)(w * (TargetHeight / (double)h));
        if (tw < 1) tw = 1;

        var nearest = mode is "1" or "P";
        var hasAlpha = mode is "LA" or "RGBA";
        if (hasAlpha) Premultiply(rgba);
        var resized = Resize(rgba, w, h, tw, TargetHeight, 4, nearest);
        if (hasAlpha) Unpremultiply(resized);
        return (ToGray(resized, tw, TargetHeight), tw, TargetHeight);
    }

    /// <summary>灰度图 → 高度 64 的灰度图（预处理变体走这条路）。</summary>
    public static (byte[] Gray, int W, int H) ResizeGray(byte[] gray, int w, int h)
    {
        var tw = (int)(w * (TargetHeight / (double)h));
        if (tw < 1) tw = 1;
        return (Resize(gray, w, h, tw, TargetHeight, 1, false), tw, TargetHeight);
    }

    /// <summary>灰度图缩放到指定尺寸（预处理变体用）。</summary>
    public static byte[] ResizeGrayTo(byte[] gray, int w, int h, int dstW, int dstH)
        => Resize(gray, w, h, dstW, dstH, 1, false);

    public static byte[] Invert(byte[] gray)
    {
        var outp = new byte[gray.Length];
        for (var i = 0; i < gray.Length; i++) outp[i] = (byte)(255 - gray[i]);
        return outp;
    }

    public static byte[] Binarize(byte[] gray, int threshold)
    {
        var outp = new byte[gray.Length];
        for (var i = 0; i < gray.Length; i++) outp[i] = gray[i] > threshold ? (byte)255 : (byte)0;
        return outp;
    }

    // ------------------------------------------------------------ 推理
    private static string RunModel(byte[] gray, int w, int h)
    {
        var session = Session();
        var charset = Charset();
        var tensor = new DenseTensor<float>(new[] { 1, 1, h, w });
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                tensor[0, 0, y, x] = gray[y * w + x] / 255.0f;

        var inputName = session.InputMetadata.Keys.First();
        using var results = session.Run(new[] { NamedOnnxValue.CreateFromTensor(inputName, tensor) });
        var output = results.First().AsTensor<float>();
        var dims = output.Dimensions.ToArray();

        // 输出形状 (1, seqlen, classes)；少数模型给 (seqlen, 1, classes)
        int seq, classes;
        var flat = output.ToArray();
        if (dims.Length == 3)
        {
            if (dims[1] == 1) { seq = dims[0]; classes = dims[2]; }
            else { seq = dims[1]; classes = dims[2]; }
        }
        else if (dims.Length == 2)
        {
            seq = dims[0];
            classes = dims[1];
        }
        else
        {
            throw new OcrUnavailable($"模型输出形状异常：[{string.Join(",", dims)}]");
        }

        var sb = new StringBuilder();
        var prev = -1;
        for (var t = 0; t < seq; t++)
        {
            var best = 0;
            var bestVal = float.NegativeInfinity;
            for (var c = 0; c < classes; c++)
            {
                var v = flat[t * classes + c];
                if (v > bestVal) { bestVal = v; best = c; }
            }
            // CTC：去掉连续重复与 blank（索引 0）
            if (best != prev && best != 0 && best < charset.Length) sb.Append(charset[best]);
            prev = best;
        }
        return sb.ToString();
    }

    /// <summary>识别一张图，返回原始文本。</summary>
    public static string Classify(byte[] png)
    {
        var (gray, w, h) = PrepareGray(png);
        return RunModel(gray, w, h);
    }

    /// <summary>识别一张灰度图（预处理变体）。</summary>
    public static string ClassifyGray(byte[] gray, int w, int h)
    {
        var (g2, w2, h2) = ResizeGray(gray, w, h);
        return RunModel(g2, w2, h2);
    }

    /// <summary>单图识别；4 位数字题读成不足 4 位视为没认出来。</summary>
    public static string? OcrOne(byte[] png)
    {
        var txt = Classify(png);
        var ans = Normalize(txt);
        var hasOp = HasOp(txt);
        if (ans is not null && ans.Length < 4 && !hasOp) return null;
        return ans;
    }

    /// <summary>同一张验证码的多种预处理版本（灰度数组，不做 PNG 往返——无损，等价）。</summary>
    public static List<(string Name, byte[] Gray, int W, int H)> Variants(byte[] png)
    {
        var outp = new List<(string, byte[], int, int)>();
        var (rgba, w, h) = DecodeRgba(png);
        var baseGray = ToGray(rgba, w, h);
        byte[] main;
        int mw = w, mh = h;
        string name;
        if (w < 240)
        {
            mw = w * 2;
            mh = h * 2;
            main = ResizeGrayTo(baseGray, w, h, mw, mh);
            name = "x2";
        }
        else
        {
            main = baseGray;
            name = "x1";
        }

        // 顺序与 Python 侧 _ocr_variants 一致：raw → 主图(+3 档二值化) → 反色(+3 档二值化)
        var inv = Invert(main);
        foreach (var (tag, im) in new[] { (name, main), ("inv", inv) })
        {
            outp.Add((tag, im, mw, mh));
            foreach (var th in new[] { 120, 165, 200 })
                outp.Add(($"{tag}-bin{th}", Binarize(im, th), mw, mh));
        }
        return outp;
    }

    /// <summary>多版本 OCR 后按题型投票（算式题与数字题分开计票）。</summary>
    public static string? Solve(byte[] png)
    {
        var arith = new Dictionary<string, int>();
        var digits = new Dictionary<string, int>();
        var detail = new List<string>();

        void Vote(string name, string txt)
        {
            var ans = Normalize(txt);
            if (ans is null) return;
            detail.Add($"{name}:{txt}->{ans}");
            if (HasOp(txt)) arith[ans] = arith.GetValueOrDefault(ans) + 1;
            else if (ans.Length == 4) digits[ans] = digits.GetValueOrDefault(ans) + 1;
        }

        try { Vote("raw", Classify(png)); }
        catch (OcrUnavailable) { throw; }
        catch (Exception e) { Store.Log($"  OCR(raw) error: {e.GetType().Name}: {e.Message}"); }

        foreach (var (name, gray, w, h) in Variants(png))
        {
            try { Vote(name, ClassifyGray(gray, w, h)); }
            catch (OcrUnavailable) { throw; }
            catch (Exception e) { Store.Log($"  OCR({name}) error: {e.GetType().Name}: {e.Message}"); }
        }

        if (arith.Count == 0 && digits.Count == 0) return null;
        var bestA = Pick(arith);
        var bestD = Pick(digits);
        string pick;
        if (bestA is not null && bestD is not null)
        {
            if (bestA.Value.Value != bestD.Value.Value)
                pick = bestA.Value.Value > bestD.Value.Value ? bestA.Value.Key : bestD.Value.Key;
            else
                pick = bestA.Value.Key;      // 平票时算式优先：出现运算符本身就是强证据
        }
        else
        {
            pick = (bestA ?? bestD)!.Value.Key;
        }
        if (detail.Count > 1)
            Store.Log("  验证码各版本：" + string.Join(" | ", detail.Take(6)));
        return pick;
    }

    private static KeyValuePair<string, int>? Pick(Dictionary<string, int> d)
    {
        if (d.Count == 0) return null;
        // Python max() 遇平票取先出现的那个，所以按插入顺序找最大值
        var best = default(KeyValuePair<string, int>);
        var first = true;
        foreach (var kv in d)
        {
            if (first || kv.Value > best.Value) { best = kv; first = false; }
        }
        return best;
    }

    /// <summary>供自检：预处理张量的字节哈希（与 Python numpy 结果比对）。</summary>
    public static (string GraySha, string TensorSha, int W, int H) PrepHashes(byte[] png)
    {
        var (gray, w, h) = PrepareGray(png);
        var tensor = new float[gray.Length];
        for (var i = 0; i < gray.Length; i++) tensor[i] = gray[i] / 255.0f;
        var bytes = new byte[tensor.Length * 4];
        Buffer.BlockCopy(tensor, 0, bytes, 0, bytes.Length);
        return (Convert.ToHexString(SHA256.HashData(gray)).ToLowerInvariant(),
                Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), w, h);
    }
}
