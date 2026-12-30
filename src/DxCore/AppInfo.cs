using System.Text.Json.Nodes;
using System.Reflection;

namespace DxCore;

/// <summary>
/// 版本来源为根目录 version.json，经 MSBuild 生成程序集元数据。
/// 界面标题、注册表 DisplayVersion、在线更新比对、发布脚本都从这里读。
/// </summary>
public static class AppInfo
{
    public const string AppName = "大星网络工作台";
    public const string AppTitle = "大星网络工作台 · 每日打卡 · 商品图下载 · 产品图管理 · 全能助手 · AI 应用";
    public static readonly string AppVersion = Metadata("DxVersion");
    public static readonly string AppBuild = Metadata("DxBuild");

    /// <summary>源码里声明的环境版本；打包后以 build_info.json 里的 env 为准（见 EnvVersion）。</summary>
    public static readonly string EnvVersionDefault = Metadata("DxEnv");

    private static string Metadata(string name) => typeof(AppInfo).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == name).Value!;

    private static readonly Lazy<string> _env = new(ReadEnvVersion);

    /// <summary>
    /// 运行环境包版本（第三方依赖）。优先读程序目录的 build_info.json——
    /// 那里由 tools/build.py 按 version.ENV_VERSION 写入，改一处就够；
    /// 读不到（源码直跑、调试目录）才退回编译期常量。
    /// </summary>
    public static string EnvVersion => _env.Value;

    public static string Describe() => $"v{AppVersion}（{AppBuild}）";

    private static string ReadEnvVersion()
    {
        // 内核可能从 backend\ 子目录启动，所以连上一级也看一眼。
        var dir = AppContext.BaseDirectory;
        foreach (var d in new[] { dir, Path.GetDirectoryName(dir.TrimEnd('\\', '/')) })
        {
            if (string.IsNullOrEmpty(d)) continue;
            var p = Path.Combine(d, "build_info.json");
            if (!File.Exists(p)) continue;
            try
            {
                if (JsonNode.Parse(File.ReadAllText(p)) is JsonObject o
                    && o["env"]?.ToString() is { Length: > 0 } env)
                    return env;
            }
            catch { /* build_info 坏了就当没有 */ }
        }
        return EnvVersionDefault;
    }
}
