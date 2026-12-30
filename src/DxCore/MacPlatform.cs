using System.Security.Cryptography;
using System.Text;

namespace DxCore;

/// <summary>
/// macOS 上替代那批 Win32 调用的最小实现。Windows 分支完全不受影响——
/// 所有调用点都先判平台，走不到这里。
///
///   配置加密  DPAPI(crypt32)      → AES-256-GCM + 系统钥匙串（隔离目录使用 0600 文件）
///   回收站    SHFileOperationW    → 移到 ~/.Trash（重名自动加时间戳）
///   剪贴板    user32 剪贴板 API   → 不支持，返回失败而不是抛异常
///   计划任务  schtasks            → ~/Library/LaunchAgents/*.plist（见 Scheduler.cs）
/// </summary>
internal static class MacPlatform
{
    private const string AesPrefix = "mac1:";
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private static string Home =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    // ------------------------------------------------------------ 密钥
    private static readonly object KeyGate = new();
    private static (string Directory, MacMasterKeys Keys)? _production;

    private static MacMasterKeys MasterKeys(bool create)
    {
        var directory = Store.AppDir();
        // Overrides are separate profiles, including dev.py, UI probes and worker smoke tests.
        if (!OperatingSystem.IsMacOS() || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DXB_DATA_DIR")))
            return MacMasterKeys.Load(directory, null, create);
        if (Environment.GetEnvironmentVariable("DXB_SCHEDULER_TEST") == "1")
            throw new InvalidOperationException("测试模式必须指定隔离的 DXB_DATA_DIR");

        lock (KeyGate)
        {
            if (_production is { } cached && cached.Directory == directory) return cached.Keys;
            var keys = MacMasterKeys.Load(directory, new SystemMacKeychain(), create);
            _production = (directory, keys);
            return keys;
        }
    }

    // ------------------------------------------------------------ 加解密
    /// <summary>DPAPI 的替代品。输出带 "mac1:" 前缀，便于跟 Windows 的裸 base64 区分。</summary>
    public static string Encrypt(string text)
    {
        var key = MasterKeys(create: true).Primary;
        var plain = Encoding.UTF8.GetBytes(text);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var cipher = new byte[plain.Length];
        var tag = new byte[TagSize];

        using (var aes = new AesGcm(key, TagSize))
            aes.Encrypt(nonce, plain, cipher, tag);

        var blob = new byte[NonceSize + TagSize + cipher.Length];
        Buffer.BlockCopy(nonce, 0, blob, 0, NonceSize);
        Buffer.BlockCopy(tag, 0, blob, NonceSize, TagSize);
        Buffer.BlockCopy(cipher, 0, blob, NonceSize + TagSize, cipher.Length);

        return AesPrefix + Convert.ToBase64String(blob);
    }

    /// <summary>
    /// 解密。拿到的不是 "mac1:" 前缀（例如从 Windows 带过来的 DPAPI 密文）时抛异常，
    /// 由上层 TryConvert 兜成空串——跟"解不出来就当没填"的既有行为一致。
    /// </summary>
    public static string Decrypt(string value) => Decrypt(value, null);

    internal static string Decrypt(string value, MacMasterKeys? keys)
    {
        if (!value.StartsWith(AesPrefix, StringComparison.Ordinal))
            throw new CryptographicException("不是本机加密的数据，需要重新填写");

        var blob = Convert.FromBase64String(value[AesPrefix.Length..]);
        if (blob.Length < NonceSize + TagSize)
            throw new CryptographicException("密文长度不对");

        var nonce = blob.AsSpan(0, NonceSize);
        var tag = blob.AsSpan(NonceSize, TagSize);
        var cipher = blob.AsSpan(NonceSize + TagSize);
        var plain = new byte[cipher.Length];

        keys ??= MasterKeys(create: false);
        try
        {
            using var aes = new AesGcm(keys.Primary, TagSize);
            aes.Decrypt(nonce, cipher, tag, plain);
        }
        catch (AuthenticationTagMismatchException) when (keys.Alternate is not null)
        {
            using var alternate = new AesGcm(keys.Alternate, TagSize);
            alternate.Decrypt(nonce, cipher, tag, plain);
        }

        return Encoding.UTF8.GetString(plain);
    }

    // ------------------------------------------------------------ 废纸篓
    /// <summary>
    /// 移到 ~/.Trash，保留"能还原"的语义。Finder 的「放回原处」对直接 mv 进去的
    /// 文件不生效（缺 .DS_Store 里的记录），但用户仍能手动拖回去。
    /// </summary>
    public static (bool Ok, string Error) MoveToTrash(IEnumerable<string> paths)
    {
        var trash = Path.Combine(Home, ".Trash");
        var failed = new List<string>();

        try { Directory.CreateDirectory(trash); }
        catch (Exception e) { return (false, "找不到废纸篓：" + e.Message); }

        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var path = Path.GetFullPath(raw);
            if (!File.Exists(path) && !Directory.Exists(path)) continue;

            try
            {
                var dest = Path.Combine(trash, Path.GetFileName(path));
                if (File.Exists(dest) || Directory.Exists(dest))
                {
                    var name = Path.GetFileNameWithoutExtension(path);
                    var ext = Path.GetExtension(path);
                    dest = Path.Combine(trash, $"{name} {DateTime.Now:yyyyMMdd-HHmmss}{ext}");
                }

                if (Directory.Exists(path)) Directory.Move(path, dest);
                else File.Move(path, dest);
            }
            catch (Exception e)
            {
                failed.Add($"{Path.GetFileName(path)}: {e.Message}");
            }
        }

        return failed.Count == 0
            ? (true, "")
            : (false, "以下文件没能删除：" + string.Join("；", failed));
    }
}
