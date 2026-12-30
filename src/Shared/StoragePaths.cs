using System.Text.Json.Nodes;
namespace DailyCheckin.Shared;

/// <summary>The per-user bootstrap stays discoverable after data is moved.</summary>
public static class StoragePaths
{
    /// <summary>
    /// 每用户配置根目录。
    /// Windows: %APPDATA%\DailyCheckin（保持原样，老用户能继续找到数据）
    /// macOS:   ~/Library/Application Support/DailyCheckin（Apple 对 GUI 程序的推荐位置）
    /// 其它:    SpecialFolder.ApplicationData（Linux 上通常是 ~/.config）
    /// </summary>
    public static string Bootstrap
    {
        get
        {
            if (OperatingSystem.IsMacOS())
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(home))
                    return Path.Combine(home, "Library", "Application Support", "DailyCheckin");
            }
            return Path.Combine(
                Environment.GetEnvironmentVariable("APPDATA")
                ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DailyCheckin");
        }
    }
    public static string Locator => Path.Combine(Bootstrap, "storage.json");

    private static JsonObject Read()
    {
        if (!File.Exists(Locator)) return new JsonObject();
        try { return JsonNode.Parse(File.ReadAllText(Locator)) as JsonObject ?? throw new FormatException(); }
        catch (Exception e) { throw new InvalidOperationException("存储位置设置无法读取，请检查 storage.json", e); }
    }

    public static string DataDir()
    {
        var explicitPath = Environment.GetEnvironmentVariable("DXB_DATA_DIR");
        var value = !string.IsNullOrWhiteSpace(explicitPath) ? explicitPath : Read()["data_dir"]?.GetValue<string>();
        return Path.GetFullPath(string.IsNullOrWhiteSpace(value) ? Bootstrap : value);
    }

    public static string CacheDir()
    {
        var explicitPath = Environment.GetEnvironmentVariable("DXB_CACHE_DIR");
        var value = !string.IsNullOrWhiteSpace(explicitPath) ? explicitPath : Read()["cache_dir"]?.GetValue<string>();
        return Path.GetFullPath(string.IsNullOrWhiteSpace(value) ? Path.Combine(DataDir(), "cache") : value);
    }

    public static void Save(string dataDir, string cacheDir)
    {
        Directory.CreateDirectory(Bootstrap);
        var value = new JsonObject { ["format"] = 1, ["data_dir"] = dataDir, ["cache_dir"] = cacheDir };
        var temp = Locator + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, value.ToJsonString(), new System.Text.UTF8Encoding(false));
            File.Move(temp, Locator, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
