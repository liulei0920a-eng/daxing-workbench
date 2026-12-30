using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DxCore.ImageBatch;
using SkiaSharp;
using Xunit;

namespace DxCore.Tests;

public class ImageBatchTests
{
    private sealed class Fixture : IDisposable
    {
        // /var is a system symlink on macOS; use its real path for link-protection tests.
        public string Root { get; } = Path.Combine(OperatingSystem.IsMacOS()
            ? Path.GetTempPath().Replace("/var/", "/private/var/") : Path.GetTempPath(), "dx-batch-" + Guid.NewGuid().ToString("N"));
        public Fixture() => Directory.CreateDirectory(Root);
        public string File(string relative, int w = 240, int h = 160, bool noise = false)
        {
            var path = Path.Combine(Root, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var bitmap = new SKBitmap(w, h);
            if (noise)
            {
                var random = new Random(42);
                for (var y = 0; y < h; y++) for (var x = 0; x < w; x++)
                    bitmap.SetPixel(x, y, new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
            }
            else bitmap.Erase(SKColors.Transparent);
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(Path.GetExtension(path) == ".jpg" ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 95);
            using var stream = System.IO.File.Create(path); data.SaveTo(stream);
            return path;
        }
        public void Dispose() => Directory.Delete(Root, true);
    }

    private static Job Job() => new("test-batch-" + Guid.NewGuid().ToString("N"), "imagebatch-compress");
    private static byte[] Hash(string path) => SHA256.HashData(System.IO.File.ReadAllBytes(path));

    [Fact]
    public void CompressionResizesFlattensTransparencyAndKeepsOriginal()
    {
        using var f = new Fixture(); var source = f.File("source/透明.png", 400, 200); var before = Hash(source);
        var result = ImageBatchProcessor.Run(new([source], Path.Combine(f.Root, "out"), MaxEdge: 100), Job());
        var item = Assert.Single(result.Items); Assert.Equal(1, result.Succeeded);
        Assert.Equal(100, item.Width); Assert.Equal(50, item.Height); Assert.Equal(before, Hash(source));
        using var decoded = SKBitmap.Decode(item.Destination);
        var corner = decoded.GetPixel(0, 0);
        Assert.True(corner.Red > 245 && corner.Green > 245 && corner.Blue > 245);
        Assert.Equal(new FileInfo(item.Destination).Length, item.AfterBytes);
        Assert.True(System.IO.File.Exists(result.ReportPath));
        // Frontend and backend consume one shared wire-contract source.
        var client = JsonSerializer.Deserialize<DxWorkbench.App.Services.ImageBatchResult>(
            System.IO.File.ReadAllText(result.ReportPath), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(item.AfterBytes, Assert.Single(client.Items).AfterBytes);
    }

    [Theory]
    [InlineData(1, "RGBY")]
    [InlineData(2, "GRYB")]
    [InlineData(3, "YBGR")]
    [InlineData(4, "BYRG")]
    [InlineData(5, "RBGY")]
    [InlineData(6, "BRYG")]
    [InlineData(7, "YGBR")]
    [InlineData(8, "GYRB")]
    public void AllExifOrientationsPreserveCornerPositions(int origin, string expected)
    {
        using var source = new SKBitmap(3, 2);
        var colors = new Dictionary<char, SKColor> { ['R'] = SKColors.Red, ['G'] = SKColors.Green, ['B'] = SKColors.Blue, ['Y'] = SKColors.Yellow };
        source.SetPixel(0, 0, colors['R']); source.SetPixel(2, 0, colors['G']);
        source.SetPixel(0, 1, colors['B']); source.SetPixel(2, 1, colors['Y']);
        using var result = ImageBatchProcessor.OrientAndFlatten(source, (SKEncodedOrigin)origin);
        Assert.Equal(origin >= 5 ? 2 : 3, result.Width);
        var corners = new[] { result.GetPixel(0, 0), result.GetPixel(result.Width - 1, 0),
            result.GetPixel(0, result.Height - 1), result.GetPixel(result.Width - 1, result.Height - 1) };
        Assert.Equal(expected.Select(c => colors[c]), corners);
    }

    [Fact]
    public void ActualExifMetadataIsCorrectedAndRemovedFromJpegOutput()
    {
        using var f = new Fixture(); var source = f.File("rotated.jpg", 120, 80);
        var jpeg = System.IO.File.ReadAllBytes(source);
        using var exif = new MemoryStream(); using (var writer = new BinaryWriter(exif, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(Encoding.ASCII.GetBytes("Exif\0\0II")); writer.Write((ushort)42); writer.Write(8u);
            writer.Write((ushort)1); writer.Write((ushort)0x112); writer.Write((ushort)3); writer.Write(1u);
            writer.Write((ushort)6); writer.Write((ushort)0); writer.Write(0u);
        }
        var payload = exif.ToArray(); var length = payload.Length + 2;
        System.IO.File.WriteAllBytes(source, jpeg[..2].Concat(new byte[] { 0xff, 0xe1, (byte)(length >> 8), (byte)length })
            .Concat(payload).Concat(jpeg[2..]).ToArray());
        var preview = ImageBatchFiles.Preview(new([source]), Job());
        Assert.Equal(80, Assert.Single(preview.Items).Width);
        var result = ImageBatchProcessor.Run(new([source], Path.Combine(f.Root, "out")), Job());
        var item = Assert.Single(result.Items); Assert.Equal(80, item.Width); Assert.Equal(120, item.Height);
        using var codec = SKCodec.Create(item.Destination); Assert.Equal(SKEncodedOrigin.TopLeft, codec.EncodedOrigin);
    }

    [Fact]
    public void AdaptiveQualityHitsTheFloorAndReportsSoftTargetWithoutUpscaling()
    {
        using var f = new Fixture(); var source = f.File("noise.png", 400, 300, true);
        var result = ImageBatchProcessor.Run(new([source], f.Root, MaxEdge: 2000, Quality: 85, MinQuality: 68, TargetKb: 1), Job());
        var item = Assert.Single(result.Items);
        Assert.True(item.OverTarget); Assert.Equal(68, item.Quality); Assert.Equal(400, item.Width);
        Assert.Equal(1, result.OverTarget); Assert.True(item.AfterBytes > 1024);
    }

    [Fact]
    public void FolderStructureCollisionsDuplicatesAndPreviousOutputsAreHandled()
    {
        using var f = new Fixture(); var first = f.File("a/photos/same.jpg"); var second = f.File("a/photos/same.png");
        f.File("a/photos/_素材/sub.png"); f.File("a/photos/child/nested.png"); f.File("b/photos/same.jpg");
        f.File("a/photos/_压缩版_素材/keep.png");
        var roots = new[] { Path.Combine(f.Root, "a/photos"), Path.Combine(f.Root, "b/photos"), first };
        var request = new ImageBatchRunRequest(roots, Path.Combine(f.Root, "a/photos"));
        var before = Hash(first); var result = ImageBatchProcessor.Run(request, Job());
        Assert.Equal(6, result.Succeeded); Assert.Equal(6, result.Items.Select(i => i.Destination).Distinct().Count());
        Assert.All(result.Items, i => Assert.StartsWith(result.OutputDir + Path.DirectorySeparatorChar, i.Destination));
        Assert.Contains(result.Items, i => i.Destination.EndsWith(Path.Combine("photos", "_素材", "sub.jpg")));
        Assert.Contains(result.Items, i => i.Destination.EndsWith(Path.Combine("photos", "_压缩版_素材", "keep.jpg")));
        Assert.Contains(result.Items, i => i.Destination.EndsWith(Path.Combine("photos_2", "same.jpg")));
        Assert.Equal(before, Hash(first)); Assert.True(System.IO.File.Exists(second));
        Assert.Equal(6, ImageBatchFiles.Preview(new(roots), Job()).Count);
        var next = ImageBatchProcessor.Run(request, Job()); Assert.NotEqual(result.OutputDir, next.OutputDir);
        Assert.Equal(3, ImageBatchFiles.Preview(new(roots, Recursive: false), Job()).Count);
    }

    [Fact]
    public void BadImagesDoNotStopOtherFilesAndSmallImagesCanBeSkipped()
    {
        using var f = new Fixture(); var good = f.File("good.png"); var bad = Path.Combine(f.Root, "bad.jpg");
        System.IO.File.WriteAllText(bad, "broken-image");
        var result = ImageBatchProcessor.Run(new([bad, good], Path.Combine(f.Root, "out")), Job());
        Assert.Equal(1, result.Succeeded); Assert.Equal(1, result.Failed);
        var skipped = ImageBatchProcessor.Run(new([good], Path.Combine(f.Root, "out"), SkipSmallerKb: 1024), Job());
        Assert.Equal(1, skipped.Skipped); Assert.Equal(0, skipped.Succeeded);
        Assert.Empty(Directory.GetFiles(skipped.OutputDir, "*.jpg"));
    }

    [Fact]
    public void CancellationAndValidationCreateNoOutputsAndLinksAreRejected()
    {
        using var f = new Fixture(); var source = f.File("good.png"); var output = Path.Combine(f.Root, "out");
        var job = Job(); job.Cancel();
        Assert.Throws<JobCancelledException>(() => ImageBatchProcessor.Run(new([source], output), job));
        Assert.False(Directory.Exists(output));
        Assert.Throws<ArgumentException>(() => ImageBatchProcessor.Validate(new([source], output, Quality: 50, MinQuality: 68)));
        if (!OperatingSystem.IsWindows())
        {
            var link = Path.Combine(f.Root, "linked"); Directory.CreateSymbolicLink(link, f.Root);
            Assert.Throws<IOException>(() => ImageBatchProcessor.Validate(new([source], link)));
            Assert.Empty(ImageBatchFiles.Collect([link], true, Job()).Files);
            Directory.Delete(link);
        }
    }
}
