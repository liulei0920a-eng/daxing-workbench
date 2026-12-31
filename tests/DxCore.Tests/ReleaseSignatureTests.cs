using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DxCore.Business;
using DxCore.Modules;
using DxCore.Update;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DxCore.Tests;

public sealed class ReleaseSignatureTests
{
    private static string HexSha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string Envelope(RSA rsa, string payloadJson)
    {
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(payloadJson));
        var sig = Convert.ToBase64String(rsa.SignData(Encoding.UTF8.GetBytes(payloadJson), HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
        return JsonSerializer.Serialize(new
        {
            schema = 1,
            payload,
            signature = new { alg = "rsa-pss-sha256", key_id = "dx-release-2026-12-open", value = sig }
        });
    }

    [Fact]
    public void VerifiesSignedManifestAndRejectsTamperingPlatformOrVersionMismatch()
    {
        using var rsa = RSA.Create();
        rsa.KeySize = 2048;
        var pub = rsa.ExportSubjectPublicKeyInfoPem();
        var data = Encoding.UTF8.GetBytes("hello");
        var sha = HexSha256(data);
        var payload = JsonSerializer.Serialize(new
        {
            schema = 1,
            version = "9.9.9",
            platform = "windows",
            rid = "win-x64",
            files = new[] { new { name = "DailyCheckin-9.9.9-code.zip", size = data.Length, sha256 = sha } }
        });
        var env = Envelope(rsa, payload);

        var parsed = ReleaseSignature.VerifyEnvelope(env, "9.9.9", "windows", "win-x64", pub);
        Assert.Single(parsed.Files);
        Assert.Equal(sha, parsed.Files[0].Sha256);
        Assert.Equal(data.Length, parsed.Files[0].Size);

        // 篡改 payload 原始字节但保留旧签名，必须验签失败
        var envObj = JsonNode.Parse(env)!.AsObject();
        var rawPayload = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Convert.FromBase64String(envObj["payload"]!.GetValue<string>())).Replace("9.9.9", "9.9.8"));
        envObj["payload"] = Convert.ToBase64String(rawPayload);
        Assert.Throws<UpdateException>(() => ReleaseSignature.VerifyEnvelope(envObj.ToJsonString(), "9.9.8", "windows", "win-x64", pub));
        Assert.Throws<UpdateException>(() => ReleaseSignature.VerifyEnvelope(env, "9.9.8", "windows", "win-x64", pub));
        Assert.Throws<UpdateException>(() => ReleaseSignature.VerifyEnvelope(env, "9.9.9", "macos", "osx-arm64", pub));

        var path = Path.Combine(Path.GetTempPath(), "dx-sig-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            File.WriteAllBytes(path, data);
            ReleaseSignature.VerifyFile(path, parsed.Files[0]);
            File.WriteAllBytes(path, Encoding.UTF8.GetBytes("hellO"));
            Assert.Throws<UpdateException>(() => ReleaseSignature.VerifyFile(path, parsed.Files[0]));
            File.WriteAllBytes(path, Encoding.UTF8.GetBytes("hell"));
            Assert.Throws<UpdateException>(() => ReleaseSignature.VerifyFile(path, parsed.Files[0]));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void InstallationRechecksOnlyOnlineArchivesAndFailsClosed()
    {
        var dir = Directory.CreateTempSubdirectory("dx-archives-");
        try
        {
            var data = Encoding.UTF8.GetBytes("code");
            ReleaseSignature.ReleaseFile FileEntry(string suffix) =>
                new($"DailyCheckin-2.4.20-{suffix}", data.Length, HexSha256(data));
            void Verify(params ReleaseSignature.ReleaseFile[] files) =>
                PackageService.VerifyCachedArchives(dir.FullName, new(1, "2.4.20", "windows", "win-x64", files));

            var code = FileEntry("code.zip");
            var setup = FileEntry("Setup.exe");
            var first = FileEntry("part1of2.zip");
            var second = FileEntry("part2of2.zip");
            Assert.Throws<UpdateException>(() => Verify(setup));
            Assert.Throws<UpdateException>(() => Verify(setup, code));
            var zip = Path.Combine(dir.FullName, code.Name);
            File.WriteAllBytes(zip, data);
            Verify(setup, code);
            Verify(first, second, code, setup);
            File.WriteAllText(zip, "fake");
            Assert.Throws<UpdateException>(() => Verify(setup, code));

            File.WriteAllBytes(Path.Combine(dir.FullName, first.Name), data);
            Assert.Throws<UpdateException>(() => Verify(first, second, setup));
            File.WriteAllBytes(Path.Combine(dir.FullName, second.Name), data);
            Verify(first, second, setup);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void ProductionSignedFixtureVerifiesWithEmbeddedPublicKey()
    {
        const string env = """{"schema":1,"payload":"eyJmaWxlcyI6W3sibmFtZSI6ImEuemlwIiwic2hhMjU2IjoiMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMCIsInNpemUiOjN9XSwicGxhdGZvcm0iOiJ3aW5kb3dzIiwicmlkIjoid2luLXg2NCIsInNjaGVtYSI6MSwidmVyc2lvbiI6IjkuOS45In0=","signature":{"alg":"rsa-pss-sha256","key_id":"dx-release-2026-12-open","value":"YARbqN4TA9h6LaVRj2G3YPDpm6GJm9ij4bg4+7gNnfH+N0lK9FcqRM13UlzOQj58v31Pc/5SqmvP96qI0IGvwLMRncU+URS2lTuEW0Jp2tgHXMrg0c4FvXrrgbhZau8yvIDvayIc2Hxrhy+PiBAgFU+CkKkVUqhvYfiwWIoeWngBNMqPnJuv6Ce2GatkeS+XE4SFG1e/BLR1oKeAXJZpakfXK8raSd6SGE5a1NjIaRMUO+mVHK/56homlaB1cJ2np9cE8EUSIndrIPFebcc/3leLfWYbE1xQVXUwLILT3gXQblfMoh46/4gbgJ8ejpo2k4nCYIbR4G+g8A8eBF/Lsvnlqc5B2j9s5MSmRcllwECu50DWeh/vNAkLl8tg+Y9BTVOcz2SCDcOHm8ufk1TsqaENWANH4R9HNOG4GWYvLhTa0EOLXyntly9ItgwL6RrGQDdIfDb/hRY7C2pN0UCIBE4CEOzm1wlbt3XbnHYuVwkj6q7FJiZgFXdalTiCCP31"}}""";
        // 该样例由 tools/release_sign.py 用本地发布私钥签出，必须能通过客户端内置公钥（默认参数，不传覆盖公钥）。
        var parsed = ReleaseSignature.VerifyEnvelope(env, "9.9.9", "windows", "win-x64");
        Assert.Equal("a.zip", parsed.Files.Single().Name);
    }

    [Fact]
    public void PackageServiceNoLongerContainsBuiltinToken()
    {
        Assert.Null(typeof(PackageService).GetField("BuiltinToken", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic));
        Assert.Equal("", PackageService.Token(new JsonObject()));
        var user = new JsonObject { ["token"] = "my-own-token" };
        Assert.Equal("my-own-token", PackageService.Token(user));
        Assert.True(PackageService.HasUserToken(user));
        Assert.False(PackageService.HasUserToken(new JsonObject()));
    }
}

public sealed class LocalDataSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dx-localdata-" + Guid.NewGuid().ToString("N"));

    private sealed class FakeConfig(string dir) : IConfigStore
    {
        public JsonObject Cfg { get; } = new()
        {
            ["theme"] = "dark",
            ["ai"] = new JsonObject { ["api_key"] = "sk-super-secret", ["password"] = "hunter2" },
            ["update"] = new JsonObject { ["token"] = "gitee-secret-token" },
        };
        public JsonObject Load() => (JsonObject)Cfg.DeepClone();
        public void Save(JsonObject cfg) { }
        public string AppDir => dir;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public void SaveAllSkipsSensitiveDatasetsAndSingleSensitiveSaveRedactsSecrets()
    {
        Directory.CreateDirectory(_root);
        var config = new FakeConfig(_root);
        using var db = BusinessDatabase.OpenLocal(BusinessDatabase.PathFor(_root));

        var listed = LocalDataStore.List(config, db);
        Assert.Contains(listed.Items, i => i.Key == "config" && i.Sensitive);
        Assert.Contains(listed.Items, i => i.Key == "theme" && !i.Sensitive);

        var all = LocalDataStore.Save(config, db, null);
        Assert.True(all.SkippedSensitive >= 1);
        using (var check = BusinessDatabase.Command(db, null, "SELECT COUNT(*) FROM dxb_local_data WHERE code='config'"))
            Assert.Equal(0L, Convert.ToInt64(check.ExecuteScalar()));

        Assert.Throws<ArgumentException>(() => LocalDataStore.Save(config, db, "config", allowSensitive: false));
        var single = LocalDataStore.Save(config, db, "config", allowSensitive: true);
        Assert.Equal(1, single.Saved);
        using (var check = BusinessDatabase.Command(db, null, "SELECT payload FROM dxb_local_data WHERE code='config'"))
        {
            var payload = check.ExecuteScalar()?.ToString() ?? "";
            Assert.DoesNotContain("sk-super-secret", payload);
            Assert.DoesNotContain("hunter2", payload);
            Assert.DoesNotContain("gitee-secret-token", payload);
        }
    }

    [Fact]
    public void ConfigExportDefaultsToNoSecretsEverywhere()
    {
        var exportConfig = typeof(DxCore.Store).GetMethod("ExportConfig", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        Assert.Equal(false, exportConfig.GetParameters()[1].DefaultValue);
        var export = typeof(DxCore.Config.ConfigIo).GetMethod("Export", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        var req = new DxCore.Config.ConfigExportRequest(Path.Combine(_root, "x.json"), null);
        Assert.Null(req.IncludeSecrets);
        Assert.NotNull(export);
    }
}