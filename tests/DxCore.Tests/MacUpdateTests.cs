using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DxCore.MacUpdate;
using DxCore.Update;
using Xunit;

namespace DxCore.Tests;

public class MacUpdateTests
{
    [Fact]
    public void ReleaseSelectsTheDmgAndBuildsAnAuthenticatedAssetApiUrl()
    {
        const string repo = "owner/private-workbench";
        var prefix = $"DailyCheckin-1.9.59-{MacUpdateFeed.Arch}";
        JsonObject Asset(string name, long id, long size) => new()
        {
            ["name"] = name,
            ["id"] = id,
            ["size"] = size,
            ["browser_download_url"] = $"https://github.com/{repo}/releases/download/v1.9.59/{name}",
            ["digest"] = "sha256:" + new string('a', 64)
        };
        var release = new JsonObject
        {
            ["assets"] = new JsonArray(Asset(prefix + ".zip", 10, 100),
                Asset(prefix + ".dmg", 20, 200), Asset(prefix + ".dmg.backup", 30, 300))
        };
        var (assets, pick, size) = MacUpdateCheck.PickAssets(release, "1.9.59", repo);
        Assert.Equal(2, assets.Count);
        Assert.Equal(prefix + ".dmg", pick!["name"]!.GetValue<string>());
        Assert.Equal($"https://api.github.com/repos/{repo}/releases/assets/20",
            pick["url"]!.GetValue<string>());
        Assert.Equal(200, size);
        using var request = new HttpRequestMessage(HttpMethod.Get, pick["url"]!.GetValue<string>());
        MacUpdateFeed.ConfigureAssetRequest(request);
        Assert.Equal("application/octet-stream", Assert.Single(request.Headers.Accept).MediaType);
        using var wrongHost = new HttpRequestMessage(HttpMethod.Get, "https://github.com/owner/repo");
        Assert.Throws<UpdateMacError>(() => MacUpdateFeed.ConfigureAssetRequest(wrongHost));
    }

    [Theory]
    [InlineData(PublicUpdates.Mac, "api.github.com")]
    [InlineData(PublicUpdates.Windows, "gitee.com")]
    public void EmptyChannelMustBeReachableAndNeverSendsOldCredentials(string repo, string host)
    {
        foreach (var legacy in new[] { "", "ldaxing/win", "duolexing/daxing-workbench", PublicUpdates.Windows, PublicUpdates.Mac })
            Assert.Equal(repo, PublicUpdates.Resolve(legacy, repo));
        Assert.Equal("custom/project", PublicUpdates.Resolve("custom/project", repo));
        int calls = 0;
        using var client = new HttpClient(new ResponseHandler(request =>
        {
            Assert.Null(request.Headers.Authorization);
            Assert.Equal(host, request.RequestUri!.Host);
            Assert.DoesNotContain("token", request.RequestUri.Query);
            Assert.Contains(repo + "/releases", request.RequestUri.AbsolutePath);
            return ++calls == 1 ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
        }));
        Assert.Null(PublicUpdates.Latest(client, repo));
        Assert.Equal(2, calls);
        using var asset = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{PublicUpdates.Mac}/releases/assets/12");
        MacUpdateFeed.ConfigureAssetRequest(asset);
        Assert.Null(asset.Headers.Authorization);
        Assert.Equal("application/octet-stream", asset.Headers.Accept.Single().MediaType);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(429)]
    [InlineData(500)]
    public void FailedRequestsAreNotReportedAsEmptyChannels(int status)
    {
        using var client = new HttpClient(new ResponseHandler(_ => new HttpResponseMessage((HttpStatusCode)status)));
        var error = Assert.Throws<UpdateException>(() => PublicUpdates.Latest(client, PublicUpdates.Mac));
        Assert.DoesNotContain("令牌", error.Message);
        Assert.Equal("network", error.Kind);
    }

    private sealed class LegacySettings : DxCore.Modules.IConfigStore
    {
        public string AppDir => Path.GetTempPath();
        public JsonObject Load() => new()
        {
            ["update"] = new JsonObject { ["repo"] = "ldaxing/win", ["token"] = "expired", ["auto_check"] = false }
        };
        public void Save(JsonObject value) => throw new NotSupportedException();
    }

    [Fact]
    public void BothPlatformsKeepPreferencesButIgnoreLegacyToken()
    {
        var config = new LegacySettings();
        var mac = new MacUpdateSettings(config).Cfg();
        var win = new PackageService(config).UpdateCfg();
        Assert.Equal(PublicUpdates.Mac, mac["repo"]!.GetValue<string>());
        Assert.Equal(PublicUpdates.Windows, win["repo"]!.GetValue<string>());
        foreach (var cfg in new[] { mac, win })
        {
            Assert.Equal("", cfg["token"]!.GetValue<string>());
            Assert.False(cfg["auto_check"]!.GetValue<bool>());
        }
    }

    [Fact]
    public void OnlyPublishedStableReleasesCanBeOffered()
    {
        JsonObject? Read(string json)
        {
            using var client = new HttpClient(new ResponseHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) }));
            return PublicUpdates.Latest(client, PublicUpdates.Windows);
        }
        Assert.Null(Read("""{"tag_name":"v3","prerelease":true}"""));
        Assert.Null(Read("""{"tag_name":"v3","draft":true}"""));
        Assert.Equal("v3", Read("""{"tag_name":"v3"}""")!["tag_name"]!.GetValue<string>());
        Assert.Throws<UpdateException>(() => Read("{}"));
    }

    [Fact]
    public void CacheVerificationRejectsSameSizeCorruption()
    {
        var path = Path.GetTempFileName();
        try
        {
            byte[] good = [1, 2, 3];
            var digest = "sha256:" + Convert.ToHexString(SHA256.HashData(good)).ToLowerInvariant();
            File.WriteAllBytes(path, good);
            Assert.True(MacUpdateCheck.IsValidAsset(path, 3, digest));
            File.WriteAllBytes(path, [1, 2, 4]);
            Assert.False(MacUpdateCheck.IsValidAsset(path, 3, digest));
            Assert.False(MacUpdateCheck.IsValidAsset(path, 4, ""));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResumedDownloadHandlesBothPartialAndFullResponses(bool partial)
    {
        var target = Path.Combine(Path.GetTempPath(), "dx-mac-asset-" + Guid.NewGuid());
        File.WriteAllBytes(target + ".part", [1, 2]);
        try
        {
            using var client = new HttpClient(new ResponseHandler(request =>
            {
                Assert.Equal(2, Assert.Single(request.Headers.Range!.Ranges).From);
                Assert.Equal("application/octet-stream", Assert.Single(request.Headers.Accept).MediaType);
                var response = new HttpResponseMessage(partial ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(partial ? new byte[] { 3, 4 } : new byte[] { 1, 2, 3, 4 })
                };
                if (partial) response.Content.Headers.ContentRange = new ContentRangeHeaderValue(2, 3, 4);
                return response;
            }));
            var count = await new StreamDownloader(client).DownloadAsync(
                "https://api.github.com/repos/owner/repo/releases/assets/20", target, 4,
                configureRequest: MacUpdateFeed.ConfigureAssetRequest, resume: true);
            Assert.Equal(4, count);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(target));
            Assert.False(File.Exists(target + ".part"));
        }
        finally { File.Delete(target); File.Delete(target + ".part"); }
    }

    [Fact]
    public async Task InvalidContentRangeDiscardsBrokenCheckpoint()
    {
        var target = Path.Combine(Path.GetTempPath(), "dx-mac-range-" + Guid.NewGuid());
        File.WriteAllBytes(target + ".part", [1, 2]);
        try
        {
            using var client = new HttpClient(new ResponseHandler(_ =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent([2, 3, 4])
                };
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(1, 3, 4);
                return response;
            }));
            await Assert.ThrowsAsync<UpdateException>(() => new StreamDownloader(client)
                .DownloadAsync("https://api.github.com/repos/owner/repo/releases/assets/20", target, 4, resume: true));
            Assert.False(File.Exists(target + ".part"));
            Assert.False(File.Exists(target));
        }
        finally { File.Delete(target); File.Delete(target + ".part"); }
    }

    private sealed class ResponseHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }
}
