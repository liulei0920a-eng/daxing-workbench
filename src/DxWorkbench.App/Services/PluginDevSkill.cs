using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using DailyCheckin.Shared;

namespace DxWorkbench.App.Services;

// Ship exactly the reviewed Skill, even when no source checkout or network is available.
internal static class PluginDevSkill
{
    public const string Document = "SKILL.md";
    public const string Archive = "daxing-plugin-dev.zip";
    public const string LocalEntry = "workbench.local.json";
    public const string ManifestEntry = "skill-version.json";
    public const string RuntimeEntry = "lib/DxRuntime.dll";
    public const string UiContractsEntry = "lib/DxWorkbench.UiContracts.dll";
    private static readonly (string Name,string Resource)[] ArchiveEntries =
    [
        ("SKILL.md","daxing-plugin-dev/SKILL.md"),
        ("validate_plugin.py","daxing-plugin-dev/validate_plugin.py"),
        ("install_plugin.py","daxing-plugin-dev/install_plugin.py"),
        ("update_skill.py","daxing-plugin-dev/update_skill.py"),
        ("templates/title.json","template.title.json"),
        ("templates/profit.json","template.profit.json"),
        ("templates/stock.json","template.stock.json"),
        ("native-template/MyPlugin.csproj","daxing-plugin-dev/native-template/MyPlugin.csproj"),
        ("native-template/Plugin.cs","daxing-plugin-dev/native-template/Plugin.cs"),
        ("native-template/plugin.json","daxing-plugin-dev/native-template/plugin.json"),
        ("ui-template/MyUi.Backend.csproj","daxing-plugin-dev/ui-template/MyUi.Backend.csproj"),
        ("ui-template/MyUi.Ui.csproj","daxing-plugin-dev/ui-template/MyUi.Ui.csproj"),
        ("ui-template/BackendPlugin.cs","daxing-plugin-dev/ui-template/BackendPlugin.cs"),
        ("ui-template/UiPlugin.cs","daxing-plugin-dev/ui-template/UiPlugin.cs"),
        ("ui-template/plugin.json","daxing-plugin-dev/ui-template/plugin.json"),
        ("worker-template/MyWorker.csproj","daxing-plugin-dev/worker-template/MyWorker.csproj"),
        ("worker-template/Worker.cs","daxing-plugin-dev/worker-template/Worker.cs"),
        ("worker-template/plugin.json","daxing-plugin-dev/worker-template/plugin.json")
    ];

    private static Stream Open(string resource) =>
        typeof(PluginDevSkill).Assembly.GetManifestResourceStream(resource)
        ?? throw new InvalidOperationException("当前安装包缺少插件开发资源：" + resource);

    private static string FindDll(string envName, string fileName, string missingMessage)
    {
        var overridePath = Environment.GetEnvironmentVariable(envName);
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(overridePath)) candidates.Add(overridePath);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, fileName));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "backend", fileName));
        var found = candidates.FirstOrDefault(File.Exists);
        return found ?? throw new InvalidOperationException(missingMessage);
    }

    private static string Metadata(string name) =>
        typeof(PluginDevSkill).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>()
            .First(a => a.Key == name).Value ?? "";

    private static async Task WriteEntryAsync(ZipArchive archive, string name, byte[] bytes)
    {
        var entry = archive.CreateEntry(name);
        entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await using var stream = entry.Open();
        await stream.WriteAsync(bytes);
    }

    private static async Task<byte[]> ReadAllAsync(Func<Stream> openSource)
    {
        await using var source = openSource();
        using var buffer = new MemoryStream();
        await source.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    private static string Sha256(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static byte[] BuildManifest(List<(string Name, byte[] Bytes)> entries)
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, bytes) in entries)
            files[name] = Sha256(bytes);
        var payload = new
        {
            schema = 1,
            name = "daxing-plugin-dev",
            version = Metadata("DxVersion"),
            build = Metadata("DxBuild"),
            files
        };
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, new JsonSerializerOptions { WriteIndented = true });
        return [.. json, (byte)'\n'];
    }

    // Resolve at download time. The install directory and the movable user data root are independent.
    private static string LocalPaths()
    {
        var bin = new DirectoryInfo(AppContext.BaseDirectory);
        var root = bin.Name == "MacOS" && bin.Parent?.Name == "Contents" &&
                   bin.Parent.Parent is { } bundle && bundle.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
            ? bundle : bin;
        var app = Path.Combine(bin.FullName, OperatingSystem.IsWindows() ? "DxWorkbench.exe" : "DxWorkbench");
        string? core;
        try { core = BackendLauncher.Resolve().FileName; }
        catch (Exception e) when (e is FileNotFoundException or BackendException) { core = null; }
        var data = StoragePaths.DataDir();
        var extensions = Path.Combine(data, "extensions");
        var version = Metadata("DxVersion");
        return JsonSerializer.Serialize(new
        {
            version,
            platform = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier,
            installDir = root.FullName,
            appExecutable = File.Exists(app) ? app : null,
            coreExecutable = core,
            dataDir = data,
            extensionsDir = extensions,
            personalPluginsDir = Path.Combine(extensions, "personal"),
            nativePluginsDir = Path.Combine(data, "plugins"),
            marketNativeDir = Path.Combine(extensions, "native", version),
            pluginDataDir = Path.Combine(data, "plugin-data")
        }, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) });
    }

    private static byte[] AttachPaths(byte[] template, string paths)
    {
        var text = Encoding.UTF8.GetString(template);
        var firstSection = text.IndexOf("\n## ", StringComparison.Ordinal);
        if (firstSection < 0) throw new InvalidDataException("Skill 文档缺少章节。");
        var section = $$"""

            ## 本机工作台 / Local Workbench

            ```json
            {{paths}}
            ```

            ZIP 内另有同一份 `workbench.local.json`。确认是本机可信安装后，用 `appExecutable` 指定更新脚本的 `--app`，用 `coreExecutable` 指定安装脚本的 `--core`。先运行 `python install_plugin.py --check-core --core "<coreExecutable>"` 核对版本。只有本文档时，可用内核的 `--mode version` 查询。路径失效、换机或数据目录变更后重新下载。
            个人 JSON、原生插件、市场原生包和插件数据目录由工作台管理，首次使用前可能不存在。不要直接写入，也不要把本机路径提交到仓库。

            Local hints only. Verify the installation before using the paths as arguments to `--app` and `--core`. Check the version first. Re-export after moving to another machine or data folder. The host manages plugin folders and creates them on demand. Keep paths private.

            """;
        return Encoding.UTF8.GetBytes(text.Insert(firstSection + 1, section.ReplaceLineEndings("\n") + "\n"));
    }

    public static async Task SaveAsync(string path, bool zip, bool includeLocalPaths = false)
    {
        var extension = zip ? ".zip" : ".md";
        if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"请使用 {extension} 文件扩展名。");

        var paths = includeLocalPaths ? LocalPaths() : null;
        var document = await ReadAllAsync(() => Open(ArchiveEntries[0].Resource));
        if (paths != null) document = AttachPaths(document, paths);

        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, true))
            {
                if (zip)
                {
                    var entries = new List<(string Name, byte[] Bytes)>();
                    foreach (var (name,resource) in ArchiveEntries)
                        entries.Add((name, name == Document ? document : await ReadAllAsync(() => Open(resource))));
                    if (paths != null) entries.Add((LocalEntry, Encoding.UTF8.GetBytes(paths + "\n")));
                    var runtime = FindDll("DXB_DXRUNTIME_DLL", "DxRuntime.dll",
                        "当前安装包缺少 DxRuntime.dll，无法生成包含原生插件开发运行库的 Skill ZIP。");
                    entries.Add((RuntimeEntry, await ReadAllAsync(() => File.OpenRead(runtime))));
                    var contracts = FindDll("DXB_UICONTRACTS_DLL", "DxWorkbench.UiContracts.dll",
                        "当前安装包缺少 DxWorkbench.UiContracts.dll，无法生成包含原生 UI 插件契约的 Skill ZIP。");
                    entries.Add((UiContractsEntry, await ReadAllAsync(() => File.OpenRead(contracts))));
                    var manifest = BuildManifest(entries);
                    entries.Add((ManifestEntry, manifest));
                    using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
                    foreach (var (name, bytes) in entries)
                        await WriteEntryAsync(archive, name, bytes);
                }
                else
                {
                    await output.WriteAsync(document);
                }
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}