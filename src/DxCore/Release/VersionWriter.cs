using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DxCore.Release;

/// <summary>原子更新 version.json；C# 与 Python 从同一清单读取，发布说明写入 CHANGELOG。</summary>
internal static class VersionWriter
{
    public static void Validate(string version, string date)
    {
        if (!Regex.IsMatch(version, @"^\d+\.\d+\.\d+$"))
            throw new ArgumentException("版本号要写成 x.y.z，比如 1.9.7");
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
            throw new ArgumentException("构建日期要写成 yyyy-MM-dd");
    }

    /// <summary>返回实际写过的文件名清单（给界面显示）。</summary>
    public static JsonArray Write(string src, string version, string date, string note)
    {
        var written = new JsonArray();

        Validate(version, date);
        var path = Path.Combine(src, "version.json");
        var manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        manifest["version"] = version;
        manifest["build"] = date;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, manifest.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n");
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        written.Add("version.json");

        // 3) CHANGELOG：有同名段落就替换正文，没有就插到最前面
        if (note.Length > 0)
        {
            var logPath = Path.Combine(src, "docs", "CHANGELOG.md");
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            var text = File.Exists(logPath) ? File.ReadAllText(logPath) : "# 更新日志\n";
            var section = $"## v{version} · {date}\n\n{note.Trim()}\n\n";

            var m = Regex.Match(text, $@"^##\s*v?{Regex.Escape(version)}\b[^\n]*\n(.*?)(?=^##\s|\Z)",
                RegexOptions.Singleline | RegexOptions.Multiline);
            if (m.Success)
            {
                text = text.Remove(m.Index, m.Length).Insert(m.Index, section);
            }
            else
            {
                var first = Regex.Match(text, @"^##\s", RegexOptions.Multiline);
                var at = first.Success ? first.Index : text.Length;
                text = text.Insert(at, section);
            }
            File.WriteAllText(logPath, text);
            written.Add("CHANGELOG.md");
        }

        return written;
    }
}
