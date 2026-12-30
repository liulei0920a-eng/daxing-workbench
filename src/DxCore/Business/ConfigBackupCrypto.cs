using System.Security.Cryptography;
using System.Text.Json;

namespace DxCore.Business;

internal static class ConfigBackupCrypto
{
    private const byte Format = 1;
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int Iterations = 600_000;
    private const int HeaderSize = 1 + SaltSize + NonceSize + TagSize;
    internal const int MaxBytes = 32 * 1024 * 1024;

    private static byte[] AssociatedData(ConfigBackupEntry entry) =>
        JsonSerializer.SerializeToUtf8Bytes(new[] { entry.Id, entry.CreatedAt, entry.Device, entry.Platform, entry.Version });

    private static byte[] Derive(string password, ReadOnlySpan<byte> salt)
    {
        if (password.Length < 8 || password.Length > 1024 || string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("请使用至少 8 个字符的配置备份密码");
        return Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
    }

    internal static byte[] Seal(ReadOnlySpan<byte> plaintext, string password, ConfigBackupEntry entry)
    {
        if (plaintext.Length == 0 || plaintext.Length > MaxBytes - HeaderSize)
            throw new InvalidDataException("配置备份超过大小限制（32 MB）");
        var data = new byte[HeaderSize + plaintext.Length];
        data[0] = Format;
        var salt = data.AsSpan(1, SaltSize);
        var nonce = data.AsSpan(1 + SaltSize, NonceSize);
        var tag = data.AsSpan(1 + SaltSize + NonceSize, TagSize);
        RandomNumberGenerator.Fill(salt);
        RandomNumberGenerator.Fill(nonce);
        var key = Derive(password, salt);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plaintext, data.AsSpan(HeaderSize), tag, AssociatedData(entry));
            return data;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    internal static byte[] Open(ReadOnlySpan<byte> data, string password, ConfigBackupEntry entry)
    {
        if (data.Length <= HeaderSize || data.Length > MaxBytes || data[0] != Format)
            throw new InvalidDataException("配置备份格式或大小无效");
        var key = Derive(password, data.Slice(1, SaltSize));
        var plaintext = new byte[data.Length - HeaderSize];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(data.Slice(1 + SaltSize, NonceSize), data[HeaderSize..],
                data.Slice(1 + SaltSize + NonceSize, TagSize), plaintext, AssociatedData(entry));
            return plaintext;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new InvalidDataException("备份密码错误，或数据库中的备份内容已损坏");
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
