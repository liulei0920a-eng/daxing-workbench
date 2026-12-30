using System.Security.Cryptography;
using Xunit;

namespace DxCore.Tests;

public sealed class MacMasterKeyTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("dx-mac-key-").FullName;
    private readonly string? _original = Environment.GetEnvironmentVariable("DXB_DATA_DIR");
    private string FilePath => Path.Combine(_directory, ".secret.key");

    public MacMasterKeyTests() => Environment.SetEnvironmentVariable("DXB_DATA_DIR", _directory);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("DXB_DATA_DIR", _original);
        Directory.Delete(_directory, true);
    }

    private sealed class FakeKeychain : IMacKeychain
    {
        public byte[]? Value;
        public bool Locked;
        public bool FailReadback;
        public int Writes;
        public byte[]? Read() => Locked || (Writes > 0 && FailReadback)
            ? throw new CryptographicException("locked") : Value;
        public void Add(byte[] key)
        {
            Writes++;
            Assert.Null(Value);
            Value = key.ToArray();
        }
    }

    [Fact]
    public void IsolatedDirectoriesDoNotShareKeysOrCache()
    {
        var first = MacPlatform.Encrypt("first");
        Assert.True(File.Exists(FilePath));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(FilePath));
        var other = Path.Combine(_directory, "second");
        Environment.SetEnvironmentVariable("DXB_DATA_DIR", other);
        Assert.Throws<CryptographicException>(() => MacPlatform.Decrypt(first));
        Assert.False(File.Exists(Path.Combine(other, ".secret.key")));
        var second = MacPlatform.Encrypt("second");
        Assert.Equal("second", MacPlatform.Decrypt(second));
        Assert.Throws<AuthenticationTagMismatchException>(() => MacPlatform.Decrypt(first));
        Environment.SetEnvironmentVariable("DXB_DATA_DIR", _directory);
        Assert.Equal("first", MacPlatform.Decrypt(first));
    }

    [Fact]
    public void ConflictingLegacyAndKeychainValuesReadBothWithoutOverwriting()
    {
        var old = MacPlatform.Encrypt("old");
        var legacy = File.ReadAllBytes(FilePath);
        Environment.SetEnvironmentVariable("DXB_DATA_DIR", Path.Combine(_directory, "other"));
        var recent = MacPlatform.Encrypt("recent");
        var chain = new FakeKeychain { Value = File.ReadAllBytes(Path.Combine(_directory, "other", ".secret.key")) };
        var keys = MacMasterKeys.Load(_directory, chain, true);
        Assert.Equal("old", MacPlatform.Decrypt(old, keys));
        Assert.Equal("recent", MacPlatform.Decrypt(recent, keys));
        Assert.Equal(legacy, keys.Primary);
        Assert.Equal(legacy, File.ReadAllBytes(FilePath));
        Assert.Equal(0, chain.Writes);
    }

    [Fact]
    public void MigrationCleansUpOnlyAfterVerifiedReadback()
    {
        var text = MacPlatform.Encrypt("original");
        var chain = new FakeKeychain { FailReadback = true };
        var pending = MacMasterKeys.Load(_directory, chain, false);
        Assert.Equal("original", MacPlatform.Decrypt(text, pending));
        Assert.True(File.Exists(FilePath));
        chain.FailReadback = false;
        var verified = MacMasterKeys.Load(_directory, chain, false);
        Assert.False(File.Exists(FilePath));
        Assert.Equal("original", MacPlatform.Decrypt(text, verified));
        Assert.Equal("original", MacPlatform.Decrypt(text, MacMasterKeys.Load(_directory, chain, true)));
        Assert.Equal(1, chain.Writes);
    }

    [Fact]
    public void LockedOrMissingKeychainDoesNotReplaceLostKeys()
    {
        var chain = new FakeKeychain();
        Assert.Throws<CryptographicException>(() => MacMasterKeys.Load(_directory, chain, false));
        chain.Locked = true;
        Assert.Throws<CryptographicException>(() => MacMasterKeys.Load(_directory, chain, true));
        Assert.False(File.Exists(FilePath));
        var text = MacPlatform.Encrypt("still here");
        Assert.Equal("still here", MacPlatform.Decrypt(text, MacMasterKeys.Load(_directory, chain, false)));
        Assert.True(File.Exists(FilePath));
        Assert.Equal(0, chain.Writes);
    }

    [Fact]
    public void MalformedLegacyKeyIsPreserved()
    {
        File.WriteAllText(FilePath, "partial");
        var chain = new FakeKeychain();
        Assert.Throws<CryptographicException>(() => MacMasterKeys.Load(_directory, chain, true));
        Assert.Equal("partial", File.ReadAllText(FilePath));
        Assert.Equal(0, chain.Writes);
    }
}
