using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DxCore.Modules;

namespace DxCore.Release;

/// <summary>
/// 发版要读写的「本机状态」：源码目录、版本号、产物位置、上传令牌、文档目录。
///
/// 只做读取与解析，不跑任何外部进程 —— 那些在 <see cref="Toolchain"/>。
/// 这样拆的好处是「目录猜错了」「版本号读不出来」这类问题可以单独对着它查，
/// 不用顺着打包流程往下翻。
/// </summary>
public sealed class ProjectSource
{
    private readonly IConfigStore _config;

    public ProjectSource(IConfigStore config) => _config = config;

    public static bool IsWindows => OperatingSystem.IsWindows();

    // ---------------------------------------------------------------- 配置读写
    public JsonObject Cfg()
    {
        try
        {
            var cfg = _config.Load();
            return cfg["release"] as JsonObject ?? new JsonObject();
        }
        catch (Exception)
        {
            return new JsonObject();
        }
    }

    /// <summary>取字符串字段，顺便 trim：配置里的路径常带尾随空格。</summary>
    public static string Str(JsonObject o, string key)
        => (o[key]?.GetValue<string>() ?? "").Trim();

    public void Put(string key, string value)
    {
        lock (Store.SyncRoot)
        {
            var cfg = _config.Load();
            if (cfg["release"] is not JsonObject rel)
            {
                rel = new JsonObject();
                cfg["release"] = rel;
            }
            rel[key] = value;
            _config.Save(cfg);
        }
    }

    /// <summary>删掉一个配置项（skills_dir 传空串时恢复默认）。</summary>
    public bool Remove(string key)
    {
        lock (Store.SyncRoot)
        {
            var cfg = _config.Load();
            if (cfg["release"] is JsonObject rel && rel.Remove(key))
            {
                _config.Save(cfg);
                return true;
            }
            return false;
        }
    }

    // ---------------------------------------------------------------- 源码目录
    public string SourceDir()
    {
        var explicitSource = Environment.GetEnvironmentVariable("DXB_SOURCE_DIR");
        if (!string.IsNullOrWhiteSpace(explicitSource)) return Path.GetFullPath(explicitSource);
        var saved = Str(Cfg(), "source_dir");
        if (saved.Length > 0) return saved;
        return GuessSources().FirstOrDefault() ?? "";
    }

    /// <summary>常见位置猜一遍，省得每次都手选。只做存在性判断，不递归扫盘。</summary>
    public List<string> GuessSources()
    {
        var list = new List<string>();
        void Add(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            try
            {
                var full = Path.GetFullPath(p);
                if (!Directory.Exists(full)) return;
                if (!File.Exists(Path.Combine(full, "version.json"))) return;
                if (!list.Contains(full, StringComparer.OrdinalIgnoreCase)) list.Add(full);
            }
            catch { }
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add(Path.Combine(home, "Desktop", "大星网络工作台", "daxing-workbench"));
        // 开发期用的 WorkBuddy 工作区
        try
        {
            var spaces = Path.Combine(home, "WorkBuddy", "spaces");
            if (Directory.Exists(spaces))
                foreach (var d in Directory.GetDirectories(spaces))
                    Add(Path.Combine(d, "win_src"));
        }
        catch { }

        foreach (var name in new[] { "win_src", "daxing-workbench", "DailyCheckin" })
        {
            Add(Path.Combine(home, name));
            Add(Path.Combine(home, "Documents", name));
            Add(Path.Combine(home, "Desktop", name));
            Add(Path.Combine(home, "Downloads", name));
        }
        // 中文工程目录（macOS 日常开发常见摆放）
        foreach (var name in new[] { "大星网络工作台", "大星网络工作台/win-master" })
        {
            Add(Path.Combine(home, "Desktop", name));
            Add(Path.Combine(home, "Downloads", name));
            Add(Path.Combine(home, "Documents", name));
        }
        // 本机当前源码副本（git clone / build 输出也常在这附近）
        Add(Path.Combine(home, "Desktop", "大星网络工作台", "gitee-latest"));
        if (IsWindows)
        {
            Add(@"D:\DxBuild\win_src");
            Add(@"D:\大星网络工作台");
        }
        return list;
    }

    /// <summary>源码目录是否像一个可发版的仓库。</summary>
    public string ValidateSource(string src)
    {
        if (src.Length == 0) return "还没有选择源码目录";
        if (!Directory.Exists(src)) return "目录不存在：" + src;
        if (!File.Exists(Path.Combine(src, "version.json"))) return "缺少 version.json，请选择新版源码根目录";
        var need = IsWindows ? "tools/build.py" : "build_mac.sh";
        if (!File.Exists(Path.Combine(src, need.Replace('/', Path.DirectorySeparatorChar))))
            return $"缺少 {need}，不是完整的源码目录";
        if (!File.Exists(Path.Combine(src, "src", "DxCore", "AppInfo.cs")))
            return "缺少 src/DxCore/AppInfo.cs，不是完整的源码目录";
        return "";
    }

    // ---------------------------------------------------------------- 版本号
    public (string Version, string Build) ReadVersion(string src)
    {
        var manifest = Path.Combine(src, "version.json");
        if (File.Exists(manifest))
        {
            var value = JsonNode.Parse(File.ReadAllText(manifest))!.AsObject();
            return (value["version"]!.GetValue<string>(), value["build"]!.GetValue<string>());
        }
        var py = Path.Combine(src, "version.py");
        if (!File.Exists(py)) return ("", "");
        var text = File.ReadAllText(py);
        var ver = Regex.Match(text, @"^APP_VERSION\s*=\s*""([^""]+)""", RegexOptions.Multiline).Groups[1].Value;
        var build = Regex.Match(text, @"^APP_BUILD\s*=\s*""([^""]+)""", RegexOptions.Multiline).Groups[1].Value;
        return (ver, build);
    }

    public static string SuggestNext(string current)
    {
        var m = Regex.Match(current, @"^(\d+)\.(\d+)\.(\d+)$");
        if (!m.Success) return current;
        var major = int.Parse(m.Groups[1].Value);
        var minor = int.Parse(m.Groups[2].Value);
        var patch = int.Parse(m.Groups[3].Value);
        return $"{major}.{minor}.{patch + 1}";
    }

    // ---------------------------------------------------------------- 产物位置
    /// <summary>
    /// 产物根目录，必须和 tools/workdir.py 的 _pick() 一致：脚本把 dist / release_out
    /// 全放在非 C 盘的 &lt;盘符&gt;:\DxBuild，不是仓库目录里。两边不一致就会出现
    /// 「日志说 Installer 已生成，界面却报没找到 Setup.exe」。
    /// 优先级：DXB_WORK 环境变量 → 第一个存在的非 C 盘 → 仓库内 .work。
    /// </summary>
    public static string WorkRoot(string src)
    {
        var env = (Environment.GetEnvironmentVariable("DXB_WORK") ?? "").Trim();
        if (env.Length > 0) return env;
        foreach (var letter in "DEFGHIJ")
        {
            var root = letter + ":\\";
            try { if (Directory.Exists(root)) return Path.Combine(root, "DxBuild"); }
            catch { }
        }
        return Path.Combine(src, ".work");
    }

    /// <summary>发布产物目录：Windows 在产物盘的 release_out，macOS 在仓库的 dist-mac。</summary>
    public static string OutDir(string src)
        => IsWindows ? Path.Combine(WorkRoot(src), "release_out") : Path.Combine(src, "dist-mac");

    /// <summary>已经打好的包（按当前版本号筛），给界面显示体积。</summary>
    public JsonArray Artifacts(string src, string ver)
    {
        var arr = new JsonArray();
        if (src.Length == 0 || ver.Length == 0) return arr;
        foreach (var (dir, pattern) in IsWindows
                     ? new[] { (OutDir(src), $"DailyCheckin-{ver}-*") }
                     : new[] { (Path.Combine(src, "dist-mac"), $"DailyCheckin-{ver}-*.dmg") })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.GetFiles(dir, pattern).OrderBy(x => x))
            {
                var fi = new FileInfo(f);
                arr.Add(new JsonObject
                {
                    ["path"] = fi.FullName,
                    ["name"] = fi.Name,
                    ["size"] = fi.Length,
                    ["size_text"] = SizeText(fi.Length),
                });
            }
        }
        return arr;
    }

    public static string SizeText(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024 / 1024:F1} GB",
        >= 1024 * 1024 => $"{bytes / 1024.0 / 1024:F1} MB",
        >= 1024 => $"{bytes / 1024.0:F0} KB",
        _ => $"{bytes} B",
    };

    // ---------------------------------------------------------------- 令牌
    /// <summary>Windows 用 gitee_token，macOS 用 github_token；都没填就借用「在线更新」里存的那份。</summary>
    public static string Token(JsonObject rel)
    {
        var key = IsWindows ? "gitee_token" : "github_token";
        var enc = Str(rel, key);
        if (enc.Length > 0)
        {
            try { return Store.Decrypt(enc); } catch { }
        }
        // 回退到「在线更新」里已经存过的令牌，避免让用户再填一遍
        try
        {
            var cfg = Store.LoadConfig();
            var enc2 = (cfg["update"] as JsonObject) is { } up ? Str(up, "token") : "";
            if (enc2.Length > 0) return Store.Decrypt(enc2);
        }
        catch { }
        return "";
    }

    // ---------------------------------------------------------------- 文档目录
    /// <summary>
    /// 技能文档的下载目录：配置里存过就用存的，否则默认「桌面\DailyCheckin-skills」。
    /// 桌面上放一份是刻意的——用户点完顺手就能看见，不用再去下载目录翻。
    /// </summary>
    public string SkillsDir()
    {
        var saved = Str(Cfg(), "skills_dir");
        if (saved.Length > 0) return saved;
        return DefaultSkillsDir();
    }

    public static string DefaultSkillsDir()
    {
        var desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (desk.Length == 0) desk = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(desk, "DailyCheckin-skills");
    }

    /// <summary>改文档下载目录；传空串恢复默认（桌面）。</summary>
    public void SetSkillsDir(string dir)
    {
        if (dir.Length == 0)
        {
            Remove("skills_dir");
            return;
        }
        try { Directory.CreateDirectory(dir); }
        catch (Exception e) { throw new InvalidOperationException($"建不了文档目录 {dir}：{e.Message}"); }
        Put("skills_dir", Path.GetFullPath(dir));
    }
}
