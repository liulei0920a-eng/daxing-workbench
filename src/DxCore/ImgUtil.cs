using System.Runtime.InteropServices;
using System.Text;
using SkiaSharp;

namespace DxCore;

/// <summary>
/// 图片小工具：判断、去重命名、回收站、剪贴板。
/// 逐条对应 Python 侧 imgutil.py。
/// </summary>
public static class ImgUtil
{
    public static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif",
    };

    public static bool IsImage(string path) => ImageExts.Contains(Path.GetExtension(path));

    public static string HumanSize(double n)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        foreach (var unit in units)
        {
            if (n < 1024 || unit == "TB")
                return unit == "B" ? $"{n:F0} {unit}" : $"{n:F1} {unit}";
            n /= 1024.0;
        }
        return $"{n:F1} TB";
    }

    /// <summary>目标已存在时自动加 _1、_2… 后缀。</summary>
    public static string UniquePath(string folder, string name)
    {
        var target = Path.Combine(folder, name);
        if (!File.Exists(target) && !Directory.Exists(target)) return target;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var n = 1; ; n++)
        {
            var cand = Path.Combine(folder, $"{stem}_{n}{ext}");
            if (!File.Exists(cand) && !Directory.Exists(cand)) return cand;
        }
    }

    // ------------------------------------------------------------ 回收站
    private const int FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCTW
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCTW lpFileOp);

    /// <summary>移入回收站（FOF_ALLOWUNDO），用户可以从回收站还原。macOS 上移进 ~/.Trash。</summary>
    public static (bool Ok, string Error) SendToRecycleBin(IEnumerable<string> paths)
    {
        var items = paths.Select(p => Path.GetFullPath(p)).ToList();
        if (items.Count == 0) return (false, "没有可删除的文件");
        if (!OperatingSystem.IsWindows()) return MacPlatform.MoveToTrash(items);

        var buf = string.Join("\0", items) + "\0\0";
        var op = new SHFILEOPSTRUCTW
        {
            hwnd = IntPtr.Zero,
            wFunc = FO_DELETE,
            pFrom = buf,
            pTo = null,
            fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI),
            fAnyOperationsAborted = false,
            hNameMappings = IntPtr.Zero,
            lpszProgressTitle = null,
        };

        var rc = SHFileOperationW(ref op);
        if (rc != 0) return (false, $"移入回收站失败（错误码 {rc}）");
        if (op.fAnyOperationsAborted) return (false, "操作已取消");
        return (true, "");
    }

    // ------------------------------------------------------------ 剪贴板
    private const uint CF_DIB = 8;
    private const uint CF_HDROP = 15;
    private const uint GMEM_MOVEABLE = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct DROPFILES
    {
        public uint pFiles;
        public int x;
        public int y;
        [MarshalAs(UnmanagedType.Bool)] public bool fNC;
        [MarshalAs(UnmanagedType.Bool)] public bool fWide;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    private static byte[] FileDropPayload(IEnumerable<string> paths)
    {
        var names = string.Join("\0", paths.Select(Path.GetFullPath)) + "\0\0";
        var head = new DROPFILES
        {
            pFiles = (uint)Marshal.SizeOf<DROPFILES>(),
            x = 0,
            y = 0,
            fNC = false,
            fWide = true,
        };
        var headBytes = new byte[Marshal.SizeOf<DROPFILES>()];
        var handle = GCHandle.Alloc(headBytes, GCHandleType.Pinned);
        try { Marshal.StructureToPtr(head, handle.AddrOfPinnedObject(), false); }
        finally { handle.Free(); }

        var nameBytes = Encoding.Unicode.GetBytes(names);
        var payload = new byte[headBytes.Length + nameBytes.Length];
        Buffer.BlockCopy(headBytes, 0, payload, 0, headBytes.Length);
        Buffer.BlockCopy(nameBytes, 0, payload, headBytes.Length, nameBytes.Length);
        return payload;
    }

    private static void SetClipboard(IEnumerable<(uint Format, byte[] Payload)> payloads)
    {
        if (!OpenClipboard(IntPtr.Zero))
            throw new IOException("剪贴板正被其他程序占用，请稍后再试");
        try
        {
            EmptyClipboard();
            foreach (var (format, payload) in payloads)
            {
                var h = GlobalAlloc(GMEM_MOVEABLE, (nuint)payload.Length);
                if (h == IntPtr.Zero) throw new OutOfMemoryException("申请剪贴板内存失败");
                var ptr = GlobalLock(h);
                if (ptr == IntPtr.Zero) throw new OutOfMemoryException("锁定剪贴板内存失败");
                try { Marshal.Copy(payload, 0, ptr, payload.Length); }
                finally { GlobalUnlock(h); }
                if (SetClipboardData(format, h) == IntPtr.Zero)
                    throw new IOException($"写入剪贴板失败（format={format}）");
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>一张图同时以「位图」和「文件」两种格式进剪贴板。</summary>
    public static (bool Ok, string Error) CopyImageToClipboard(string path)
    {
        // macOS 版第一版没接 NSPasteboard：直接回失败，别抛 PlatformNotSupported 吓人
        if (!OperatingSystem.IsWindows())
            return (false, "macOS 版暂不支持复制到剪贴板，请用「打开原图」");

        if (!File.Exists(path)) return (false, $"文件不存在：{path}");

        SKBitmap? bitmap;
        try
        {
            bitmap = SKBitmap.Decode(path);
        }
        catch (Exception e)
        {
            return (false, $"无法读取图片：{e.GetType().Name}: {e.Message}");
        }
        if (bitmap is null) return (false, "无法读取图片：解码失败");

        byte[] dib;
        using (bitmap)
        {
            // 透明通道一律垫白底：剪贴板位图不支持 alpha，直接贴会变成黑底
            var info = new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info);
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(bitmap, 0, 0);
            using var flat = surface.Snapshot();
            using var ms = new MemoryStream();
            using var encoded = flat.Encode(SKEncodedImageFormat.Bmp, 100);
            encoded.SaveTo(ms);
            var bmp = ms.ToArray();
            // CF_DIB 要的是去掉 BITMAPFILEHEADER（14 字节）后的内容
            dib = bmp.Length > 14 ? bmp[14..] : bmp;
        }

        try
        {
            SetClipboard(new[] { (CF_DIB, dib), (CF_HDROP, FileDropPayload(new[] { path })) });
        }
        catch (Exception e)
        {
            return (false, $"{e.GetType().Name}: {e.Message}");
        }
        return (true, "");
    }

    /// <summary>读图片宽高与格式；读不出来时宽高为 0、格式退回扩展名。</summary>
    public static (int Width, int Height, string Format) ReadImageInfo(string path)
    {
        try
        {
            using var codec = SKCodec.Create(new SKFileStream(path));
            if (codec is null) return (0, 0, Path.GetExtension(path).TrimStart('.').ToUpperInvariant());
            var info = codec.Info;
            var fmt = codec.EncodedFormat switch
            {
                SKEncodedImageFormat.Png => "PNG",
                SKEncodedImageFormat.Jpeg => "JPEG",
                SKEncodedImageFormat.Webp => "WEBP",
                SKEncodedImageFormat.Bmp => "BMP",
                SKEncodedImageFormat.Gif => "GIF",
                _ => Path.GetExtension(path).TrimStart('.').ToUpperInvariant(),
            };
            return (info.Width, info.Height, fmt);
        }
        catch
        {
            return (0, 0, Path.GetExtension(path).TrimStart('.').ToUpperInvariant());
        }
    }
}
