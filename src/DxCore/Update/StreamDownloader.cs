using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace DxCore.Update;

/// <summary>Receives bytes directly from the network; each read has its own idle deadline.</summary>
public sealed class StreamDownloader(HttpClient client, TimeSpan? idleTimeout = null)
{
    public async Task<long> DownloadAsync(string url, string target, long expected,
        Action<long, long>? progress = null, Func<bool>? cancelled = null,
        CancellationToken cancellationToken = default,
        Action<HttpRequestMessage>? configureRequest = null, bool resume = false)
    {
        var idle = idleTimeout ?? TimeSpan.FromSeconds(30);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var watcherStop = new CancellationTokenSource();
        var watcher = Task.Run(async () =>
        {
            try
            {
                while (!watcherStop.IsCancellationRequested)
                {
                    if (cancelled?.Invoke() == true) { stop.Cancel(); return; }
                    await Task.Delay(100, watcherStop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
        });
        var part = target + ".part";
        try
        {
            stop.Token.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            var have = resume && File.Exists(part) ? new FileInfo(part).Length : 0;
            if (expected > 0 && have >= expected) have = 0;
            if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
            configureRequest?.Invoke(request);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            deadline.CancelAfter(idle);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                deadline.Token).ConfigureAwait(false);
            if (have > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                File.Delete(part);
                throw new UpdateException("旧下载断点已失效，请重新下载。", "network");
            }
            response.EnsureSuccessStatusCode();
            var range = response.Content.Headers.ContentRange;
            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                if (have == 0 || range?.From != have ||
                    (expected > 0 && range?.Length != expected))
                {
                    if (resume) File.Delete(part);
                    throw new UpdateException("下载断点与服务器文件不一致，请重试。", "network");
                }
            }
            else
            {
                // 服务器忽略 Range 时返回完整文件，从零写入以免拼接两个文件。
                have = 0;
            }
            var total = range?.Length ?? (response.Content.Headers.ContentLength is long length ? have + length : expected);
            await using var source = await response.Content.ReadAsStreamAsync(stop.Token).ConfigureAwait(false);
            await using (var output = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create,
                FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[262144];
                long done = have;
                var clock = Stopwatch.StartNew();
                progress?.Invoke(done, total);
                while (true)
                {
                    deadline.CancelAfter(idle);
                    var read = await source.ReadAsync(buffer, deadline.Token).ConfigureAwait(false);
                    if (read == 0) break;
                    await output.WriteAsync(buffer.AsMemory(0, read), stop.Token).ConfigureAwait(false);
                    done += read;
                    if (expected > 0 && done > expected)
                        throw new UpdateException("下载文件超过发行版声明的大小。", "network");
                    if (clock.ElapsedMilliseconds >= 100)
                    {
                        progress?.Invoke(done, total);
                        clock.Restart();
                    }
                }
                stop.Token.ThrowIfCancellationRequested();
                if (expected > 0 && done != expected)
                    throw new UpdateException($"下载不完整（{done}/{expected} 字节）", "network");
                progress?.Invoke(done, total);
                await output.FlushAsync(stop.Token).ConfigureAwait(false);
            }
            File.Move(part, target, true);
            return new FileInfo(target).Length;
        }
        catch (OperationCanceledException) when (cancelled?.Invoke() == true)
        {
            throw new JobCancelledException();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UpdateException("下载连接或读取超时，请重试。", "network");
        }
        catch (HttpRequestException e)
        {
            var message = e.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "下载失败：访问令牌无效或没有下载权限。",
                HttpStatusCode.NotFound => "下载失败：附件不存在或没有访问权限（HTTP 404）。请重新检查更新与令牌权限。",
                _ => "下载失败：" + e.Message,
            };
            throw new UpdateException(message, "network");
        }
        finally
        {
            watcherStop.Cancel();
            await watcher.ConfigureAwait(false);
            if (File.Exists(part) && (!resume || expected > 0 && new FileInfo(part).Length >= expected))
                File.Delete(part);
        }
    }
}
