using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DxCore.Update;

/// <summary>
/// 发布清单验签：客户端内置公钥校验发行版附带的签名清单，
/// 清单绑定版本、平台、架构与每个发行包的长度、SHA-256。
/// 清单文件格式（DailyCheckin-&lt;ver&gt;-manifest.json）：
/// { "schema": 1, "payload": "&lt;base64(canonical json bytes)&gt;", "signature": { "alg", "key_id", "value" } }
/// 签名算法：RSA-PSS + SHA-256（盐长度 = 摘要长度），签名对象为 payload 解码后的原始字节。
/// </summary>
internal static class ReleaseSignature
{
    internal const int Schema = 1;
    internal const string Algorithm = "rsa-pss-sha256";
    internal const string KeyId = "dx-release-2026-12-open";

    // 对应 %USERPROFILE%\.workbuddy\dx-release-signing-key.pem（私钥不进仓库）。
    internal const string PublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEAs3ELsypf3k1QJLksejpQ
        JthBtKvlF8cW2wf4+8ts0v0PjMaPRl7mtIMEQcNeFumQCrgxGgKFwy4XO33EsTm7
        +oMvvbxSaj4qs7ctIDOiEGkZcoP0/GMWb3rUxs0i0wNABMJmidqRSNR7L0k9kphD
        LZ2ICuvEewO4ebBG+FepHUeGHMixD4mtPeJqUf/ezgjvxjTfl2wtFzTcJ9MZjINS
        J8KpVsuDWmVuNvVf+BDeejjvxbOIB1cowzfeF4us2sLyqWn2Wl44rWZU0fkp1geH
        w26cq1qHA71/eZH05oeG1fCysCxoaudhQ/wx9lR2JT7P2APF+sL2hM+f/giIwIhp
        Spd2tB2KvhSNkojDoxX/KIIRKGI37Nilee5mPwnXVIdA5It2/dh9tCVp3PFSzJiH
        bt4przZTjTJQmryeh0JTs8NOMJuF1fdTs+qDOP3sAppV6Kn0UCPxRZsuuhF8NzNq
        Xi+dvY8/GxQ7m3k3ooO9kshFxvKVHQ7JjNl9C6h0mC0fAgMBAAE=
        -----END PUBLIC KEY-----
        """;

    private static readonly Regex Sha256Re = new("^[0-9a-f]{64}$", RegexOptions.Compiled);

    internal sealed record ReleaseFile(string Name, long Size, string Sha256);

    internal sealed record ReleasePayload(int Schema, string Version, string Platform, string Rid, IReadOnlyList<ReleaseFile> Files)
    {
        public ReleaseFile? Find(string name) =>
            Files.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));
    }

    internal static ReleasePayload VerifyEnvelope(string envelopeJson, string expectedVersion,
        string expectedPlatform, string expectedRid, string? publicKeyPem = null)
    {
        JsonObject? env;
        try { env = JsonNode.Parse(envelopeJson) as JsonObject; }
        catch (JsonException e) { throw new UpdateException("更新校验清单不是合法 JSON：" + e.Message, "format"); }
        if (env is null || Int(env["schema"]) != Schema)
            throw new UpdateException("更新校验清单格式不支持。", "format");
        var sig = env["signature"] as JsonObject;
        if (sig is null || GiteeApi.Str(sig["alg"]) != Algorithm)
            throw new UpdateException("更新校验清单缺少受支持的签名。", "format");
        if (GiteeApi.Str(sig["key_id"]) != KeyId)
            throw new UpdateException("更新校验清单的签名密钥不受信任。", "format");
        byte[] payloadBytes;
        byte[] sigBytes;
        try
        {
            payloadBytes = Convert.FromBase64String(GiteeApi.Str(env["payload"]));
            sigBytes = Convert.FromBase64String(GiteeApi.Str(sig["value"]));
        }
        catch (FormatException)
        {
            throw new UpdateException("更新校验清单签名编码无效。", "format");
        }
        if (payloadBytes.Length == 0 || sigBytes.Length == 0)
            throw new UpdateException("更新校验清单缺少签名内容。", "format");
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(publicKeyPem ?? PublicKeyPem);
            if (!rsa.VerifyData(payloadBytes, sigBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                throw new UpdateException("更新校验清单签名验证失败，已停止更新。", "format");
        }
        catch (UpdateException) { throw; }
        catch (Exception e)
        {
            throw new UpdateException("更新校验清单签名验证失败：" + e.Message, "format");
        }

        JsonObject? doc;
        try { doc = JsonNode.Parse(Encoding.UTF8.GetString(payloadBytes)) as JsonObject; }
        catch (JsonException)
        {
            throw new UpdateException("更新校验清单内容不是合法 JSON。", "format");
        }
        if (doc is null || Int(doc["schema"]) != Schema)
            throw new UpdateException("更新校验清单内容格式不支持。", "format");
        var version = GiteeApi.Str(doc["version"]);
        if (!string.Equals(version, expectedVersion, StringComparison.Ordinal))
            throw new UpdateException($"更新校验清单版本不匹配（{version}，期望 {expectedVersion}）。", "format");
        if (!string.Equals(GiteeApi.Str(doc["platform"]), expectedPlatform, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(GiteeApi.Str(doc["rid"]), expectedRid, StringComparison.OrdinalIgnoreCase))
            throw new UpdateException("更新校验清单与当前平台/架构不匹配，已停止更新。", "format");

        var files = new List<ReleaseFile>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in doc["files"] as JsonArray ?? new JsonArray())
        {
            if (node is not JsonObject f) continue;
            var name = GiteeApi.Str(f["name"]);
            var sha = GiteeApi.Str(f["sha256"]).ToLowerInvariant();
            var size = GiteeApi.Long(f["size"]);
            if (name.Length == 0 || Path.GetFileName(name) != name || name is "." or ".." ||
                size <= 0 || !Sha256Re.IsMatch(sha) || !seen.Add(name))
                throw new UpdateException("更新校验清单的文件条目无效。", "format");
            files.Add(new ReleaseFile(name, size, sha));
        }
        if (files.Count == 0)
            throw new UpdateException("更新校验清单没有绑定任何文件。", "format");
        return new ReleasePayload(Schema, version, GiteeApi.Str(doc["platform"]), GiteeApi.Str(doc["rid"]), files);
    }

    internal static void VerifyFile(string path, ReleaseFile expected)
    {
        if (!File.Exists(path))
            throw new UpdateException($"更新文件不存在：{expected.Name}", "format");
        if (new FileInfo(path).Length != expected.Size)
            throw new UpdateException($"更新文件大小与签名清单不一致：{expected.Name}", "format");
        using var stream = File.OpenRead(path);
        var actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        if (!string.Equals(actual, expected.Sha256, StringComparison.Ordinal))
            throw new UpdateException($"更新文件 SHA-256 与签名清单不一致：{expected.Name}", "format");
    }

    private static int Int(JsonNode? node)
    {
        try { return node is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0; }
        catch { return 0; }
    }
}