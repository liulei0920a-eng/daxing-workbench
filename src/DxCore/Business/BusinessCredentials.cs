using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;


namespace DxCore.Business;
public interface IBusinessCredentialStore { bool HasKey { get; } string Read(string address); void Save(string address, string key); void Clear(); }
/// <summary>Business secrets never enter config exports, library archives or RPC settings results.</summary>
public sealed class BusinessCredentialStore : IBusinessCredentialStore
{
    private readonly string _path;
    private readonly string _service;
    public BusinessCredentialStore(string dataDir)
    {
        _path = Path.Combine(dataDir, "credentials", "business-db.key");
        _service = "cn.daxing.businessdb." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataDir)))).ToLowerInvariant()[..24];
    }
    public bool HasKey => File.Exists(_path);
    private string ServiceName
    {
        get { if (OperatingSystem.IsMacOS() && HasKey) { var marker=File.ReadAllText(_path); if (System.Text.RegularExpressions.Regex.IsMatch(marker,"^keychain:cn\\.daxing\\.businessdb\\.[a-f0-9]{24}$")) return marker[9..]; } return _service; }
    }
    public string Read(string address)
    {
        var saved = ReadSecret();
        var prefix = address + "\n";
        return saved.StartsWith(prefix, StringComparison.Ordinal) ? saved[prefix.Length..] : "";
    }
    private string ReadSecret()
    {
        if (!HasKey) return "";
        if (!OperatingSystem.IsMacOS()) return Store.Decrypt(File.ReadAllText(_path));
        var service = Encoding.UTF8.GetBytes(ServiceName); var account = Encoding.UTF8.GetBytes("workbench");
        var rc = Find(IntPtr.Zero, (uint)service.Length, service, (uint)account.Length, account, out var n, out var data, out var item);
        if (rc != 0) throw new InvalidOperationException("无法读取系统钥匙串，请重新配置数据库密码");
        try { if (n > 4096) throw new InvalidDataException("数据库凭据长度异常"); var bytes = new byte[n]; Marshal.Copy(data, bytes, 0, (int)n); return Encoding.UTF8.GetString(bytes); }
        finally { Free(IntPtr.Zero, data); if (item != IntPtr.Zero) Release(item); }
    }
    public void Save(string address, string key)
    {
        if (key.Length > 2048 || key.Contains('\0')) throw new ArgumentException("数据库密码长度或格式无效");
        key = address + "\n" + key;
        if (Encoding.UTF8.GetByteCount(key) > 4096) throw new ArgumentException("数据库凭据长度异常");
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        if (!OperatingSystem.IsMacOS()) { AtomicFile.AtomicWrite(_path, Encoding.UTF8.GetBytes(Store.Encrypt(key))); return; }
        var service = Encoding.UTF8.GetBytes(ServiceName); var account = Encoding.UTF8.GetBytes("workbench"); var bytes = Encoding.UTF8.GetBytes(key);
        var rc = Find(IntPtr.Zero, (uint)service.Length, service, (uint)account.Length, account, out _, out var old, out var item);
        if (rc == 0) { Free(IntPtr.Zero, old); try { rc = Modify(item, IntPtr.Zero, (uint)bytes.Length, bytes); } finally { Release(item); } }
        else if (rc == -25300) { rc = Add(IntPtr.Zero, (uint)service.Length, service, (uint)account.Length, account, (uint)bytes.Length, bytes, out item); if (item != IntPtr.Zero) Release(item); }
        if (rc != 0) throw new InvalidOperationException("保存系统钥匙串失败，请检查钥匙串访问权限");
        AtomicFile.AtomicWrite(_path, Encoding.UTF8.GetBytes("keychain:" + ServiceName));
    }
    public void Clear()
    {
        if (OperatingSystem.IsMacOS() && HasKey)
        {
            var service = Encoding.UTF8.GetBytes(ServiceName); var account = Encoding.UTF8.GetBytes("workbench");
            if (Find(IntPtr.Zero, (uint)service.Length, service, (uint)account.Length, account, out _, out var data, out var item) == 0)
            { Free(IntPtr.Zero, data); try { if (Delete(item) != 0) throw new InvalidOperationException("系统钥匙串删除失败；请检查钥匙串权限"); } finally { Release(item); } }
        }
        if (File.Exists(_path)) File.Delete(_path);
    }
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    [DllImport(Security, EntryPoint = "SecKeychainFindGenericPassword")] private static extern int Find(IntPtr keychain, uint serviceLength, byte[] service, uint accountLength, byte[] account, out uint length, out IntPtr password, out IntPtr item);
    [DllImport(Security, EntryPoint = "SecKeychainAddGenericPassword")] private static extern int Add(IntPtr keychain, uint serviceLength, byte[] service, uint accountLength, byte[] account, uint length, byte[] password, out IntPtr item);
    [DllImport(Security, EntryPoint = "SecKeychainItemModifyAttributesAndData")] private static extern int Modify(IntPtr item, IntPtr attrs, uint length, byte[] data);
    [DllImport(Security, EntryPoint = "SecKeychainItemDelete")] private static extern int Delete(IntPtr item);
    [DllImport(Security, EntryPoint = "SecKeychainItemFreeContent")] private static extern int Free(IntPtr attrs, IntPtr data);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation", EntryPoint = "CFRelease")] private static extern void Release(IntPtr obj);
}
