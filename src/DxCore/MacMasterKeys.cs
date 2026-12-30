using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace DxCore;

/// <summary>Read returns null only for a missing item. Add never replaces a saved key.</summary>
internal interface IMacKeychain
{
    byte[]? Read();
    void Add(byte[] key);
}

internal sealed class SystemMacKeychain : IMacKeychain
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const int NotFound = -25300, Duplicate = -25299;
    private static readonly byte[] Service = Encoding.UTF8.GetBytes("com.daxing.dailycheckin");
    private static readonly byte[] Account = Encoding.UTF8.GetBytes("master-key");

    // Preserve the Base64 format written by v2.4.16 without passing secrets on a command line.
    public byte[]? Read()
    {
        var status = Find(IntPtr.Zero, (uint)Service.Length, Service, (uint)Account.Length, Account,
            out var length, out var data, IntPtr.Zero);
        if (status == NotFound) return null;
        if (status != 0) throw new CryptographicException($"无法读取系统钥匙串，请解锁并允许访问（{status}）");
        try
        {
            if (length != 44) throw new CryptographicException("钥匙串主密钥长度异常");
            var encoded = new byte[length];
            Marshal.Copy(data, encoded, 0, encoded.Length);
            var key = new byte[32];
            if (!Convert.TryFromBase64String(Encoding.ASCII.GetString(encoded), key, out var written) || written != 32)
                throw new CryptographicException("钥匙串主密钥格式错误");
            return key;
        }
        finally { Free(IntPtr.Zero, data); }
    }

    public void Add(byte[] key)
    {
        var encoded = Encoding.ASCII.GetBytes(Convert.ToBase64String(key));
        var status = Insert(IntPtr.Zero, (uint)Service.Length, Service, (uint)Account.Length, Account,
            (uint)encoded.Length, encoded, IntPtr.Zero);
        // A concurrent first launch may have created the item. Always read back the winner.
        if (status != 0 && status != Duplicate)
            throw new CryptographicException($"无法保存主密钥，请检查系统钥匙串权限（{status}）");
    }

    [DllImport(Security, EntryPoint = "SecKeychainFindGenericPassword")]
    private static extern int Find(IntPtr keychain, uint sl, byte[] service, uint al, byte[] account,
        out uint length, out IntPtr data, IntPtr item);
    [DllImport(Security, EntryPoint = "SecKeychainAddGenericPassword")]
    private static extern int Insert(IntPtr keychain, uint sl, byte[] service, uint al, byte[] account,
        uint length, byte[] data, IntPtr item);
    [DllImport(Security, EntryPoint = "SecKeychainItemFreeContent")]
    private static extern int Free(IntPtr attrs, IntPtr data);
}

internal sealed record MacMasterKeys(byte[] Primary, byte[]? Alternate = null)
{
    internal static MacMasterKeys Load(string directory, IMacKeychain? keychain, bool create)
    {
        var path = Path.Combine(directory, ".secret.key");
        var legacy = ReadFile(path);
        if (keychain is null)
            return new(legacy ?? (create ? CreateFile(path) : throw Missing()));

        byte[]? saved;
        try
        {
            saved = keychain.Read();
            if (saved is null)
            {
                if (legacy is null && !create) throw Missing();
                keychain.Add(legacy ?? RandomNumberGenerator.GetBytes(32));
                saved = keychain.Read() ?? throw Missing();
            }
        }
        catch (CryptographicException) when (legacy is not null)
        {
            // Access denied, locked or interrupted migration. Keep using the existing file.
            return new(legacy);
        }

        if (legacy is null) return new(saved);
        // v2.4.16 could create an unrelated key from an isolated test profile.
        // Keep both, including any values already written under the Keychain key.
        if (!CryptographicOperations.FixedTimeEquals(legacy, saved)) return new(legacy, saved);
        try
        {
            if (ReadFile(path) is { } current && CryptographicOperations.FixedTimeEquals(current, saved))
                File.Delete(path);
        }
        catch (IOException) { /* Retry cleanup on next launch. */ }
        catch (UnauthorizedAccessException) { }
        return new(saved);
    }

    private static CryptographicException Missing() => new("找不到本机主密钥，请检查数据目录和系统钥匙串");

    private static byte[]? ReadFile(string path)
    {
        try
        {
            var key = File.ReadAllBytes(path);
            if (key.Length != 32) throw new CryptographicException("本地主密钥文件损坏，已保留原文件");
            return key;
        }
        catch (FileNotFoundException) { return null; }
    }

    private static byte[] CreateFile(string path)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temp, options))
                stream.Write(RandomNumberGenerator.GetBytes(32));
            try { File.Move(temp, path); }
            catch (IOException) when (File.Exists(path)) { /* Another process won. */ }
            return ReadFile(path) ?? throw Missing();
        }
        finally { File.Delete(temp); }
    }
}
