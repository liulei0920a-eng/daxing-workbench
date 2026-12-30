using System.Net;
using System.Net.Sockets;
using System.Text;
using DxCore.Update;
using Xunit;

namespace DxCore.Tests;

public class DownloadTests
{
    private static async Task ReadHeaders(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
        while (await reader.ReadLineAsync() is { Length: > 0 }) { }
    }

    [Fact]
    public async Task ProgressArrivesBeforeServerFinishesSending()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var firstProgress = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync();
            await using var stream = socket.GetStream();
            await ReadHeaders(stream);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 8192\r\nConnection: close\r\n\r\n"));
            await Task.Delay(150);
            await stream.WriteAsync(new byte[4096]);
            // A buffered HTTP client cannot report progress until we release the second half.
            await firstProgress.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await stream.WriteAsync(new byte[4096]);
        });
        var path = Path.Combine(Path.GetTempPath(), "dx-download-" + Guid.NewGuid());
        try
        {
            using var client = new HttpClient();
            var count = await new StreamDownloader(client).DownloadAsync($"http://127.0.0.1:{port}/", path, 8192,
                (done, total) => { if (done > 0 && done < total) firstProgress.TrySetResult(); });
            await server;
            Assert.Equal(8192, count);
            Assert.Equal(8192, new FileInfo(path).Length);
            Assert.False(File.Exists(path + ".part"));
        }
        finally { File.Delete(path); File.Delete(path + ".part"); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StalledReadTimesOutOrCancelsWithoutPublishingPartialFile(bool cancel)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var headers = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var finish = new CancellationTokenSource();
        var server = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync();
            await using var stream = socket.GetStream();
            await ReadHeaders(stream);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 8192\r\n\r\n"));
            headers.TrySetResult();
            try { await Task.Delay(10000, finish.Token); } catch (OperationCanceledException) { }
        });
        var path = Path.Combine(Path.GetTempPath(), "dx-stall-" + Guid.NewGuid());
        try
        {
            using var client = new HttpClient();
            var task = new StreamDownloader(client, TimeSpan.FromMilliseconds(500)).DownloadAsync(
                $"http://127.0.0.1:{port}/", path, 8192, cancelled: () => cancel && headers.Task.IsCompleted);
            if (cancel) await Assert.ThrowsAsync<JobCancelledException>(() => task);
            else await Assert.ThrowsAsync<UpdateException>(() => task);
            Assert.False(File.Exists(path));
            Assert.False(File.Exists(path + ".part"));
        }
        finally { finish.Cancel(); await server; File.Delete(path); File.Delete(path + ".part"); }
    }
}
