using System.Collections.Concurrent;
using Avalonia.Media.Imaging;

namespace DxWorkbench.App.Services;

/// <summary>
/// 缩略图缓存：只解码到需要的宽度，超出容量后丢最久没用的。
/// 5000 张图的目录也能翻，内存不会一路涨到爆。
/// </summary>
public static class Thumbs
{
    private const int MaxEntries = 900;
    private static readonly SemaphoreSlim Gate = new(4, 4);
    private static readonly ConcurrentDictionary<string, Bitmap> Cache = new();
    private static readonly ConcurrentQueue<string> Order = new();

    public static async Task<Bitmap?> LoadAsync(string path, int width)
    {
        var key = $"{width}|{path}";
        if (Cache.TryGetValue(key, out var hit)) return hit;

        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Cache.TryGetValue(key, out hit)) return hit;
            var bmp = await Task.Run(() =>
            {
                try
                {
                    using var fs = File.OpenRead(path);
                    return Bitmap.DecodeToWidth(fs, width);
                }
                catch
                {
                    return null;
                }
            }).ConfigureAwait(false);
            if (bmp is null) return null;
            Cache[key] = bmp;
            Order.Enqueue(key);
            while (Order.Count > MaxEntries && Order.TryDequeue(out var old))
                Cache.TryRemove(old, out _);
            return bmp;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static void Clear()
    {
        Cache.Clear();
        while (Order.TryDequeue(out _)) { }
    }
}
