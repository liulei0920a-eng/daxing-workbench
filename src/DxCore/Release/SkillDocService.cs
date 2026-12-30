using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DxCore.Release;

/// <summary>
/// 把仓库 <c>skills/</c> 下的技能文档整理成**一份**《大星网络工作台-开发手册.md》。
///
/// 只是「取文档」，**不往 ~/.workbuddy/skills 安装技能**——安装会改用户环境，
/// 且文档更新后还得重新装一遍；拼成一份既可随时看，也不怕把本机技能搞乱。
/// </summary>
internal sealed class SkillDocService
{
    public const string ManualFileName = "大星网络工作台-开发手册.md";

    /// <summary>手册里的章节顺序：Windows 在前，macOS 在后，其余按名字跟在末尾。</summary>
    private static readonly string[] SkillOrder = { "daxing-win-dev", "daxing-mac-dev" };

    /// <summary>把 root 下所有技能 md 拼进 target 的一份手册，返回 (输出路径, 来源清单, 文件数, 字节数)。</summary>
    public (string Output, JsonArray Sources, int Files, long Bytes) Build(string root, string target)
    {
        var outPath = Path.Combine(target, ManualFileName);
        var (sources, files, bytes) = Merge(root, target, outPath);
        return (outPath, sources, files, bytes);
    }

    private static string GroupName(string skill) => skill switch
    {
        "daxing-win-dev" => "Windows 版",
        "daxing-mac-dev" => "macOS 版",
        _ => skill,
    };

    /// <summary>
    /// 把 skills/ 下所有 md 拼成一份手册：一个 H1 做封面 + 目录 + 各章正文。
    /// 每份文档自己的 H1 变成章节标题（##），其余标题整体降一级，层级不会乱。
    /// </summary>
    private static (JsonArray sources, int files, long bytes) Merge(
        string root, string target, string outPath)
    {
        var dirs = Directory.GetDirectories(root)
            .Select(d => Path.GetFileName(d))
            .Where(n => !n.StartsWith(".") && File.Exists(Path.Combine(root, n, "SKILL.md")))
            .OrderBy(n => { var i = Array.IndexOf(SkillOrder, n); return i < 0 ? 99 : i; })
            .ThenBy(n => n, StringComparer.Ordinal)
            .ToList();
        if (dirs.Count == 0) throw new InvalidOperationException("skills 目录里没有带 SKILL.md 的技能文档");

        var groups = new List<(string group, string name, List<(string title, List<string> lines)> parts)>();
        var sources = new JsonArray();
        var files = 0;

        foreach (var name in dirs)
        {
            var dir = Path.Combine(root, name);
            var list = new List<string> { Path.Combine(dir, "SKILL.md") };
            var refDir = Path.Combine(dir, "references");
            if (Directory.Exists(refDir))
                list.AddRange(Directory.GetFiles(refDir, "*.md").OrderBy(f => f, StringComparer.Ordinal));

            var parts = new List<(string title, List<string> lines)>();
            foreach (var f in list)
            {
                var part = LoadPart(f);
                if (part.lines.Count == 0) continue;
                parts.Add(part);
                files++;
            }
            if (parts.Count == 0) continue;

            var group = GroupName(name);
            groups.Add((group, name, parts));
            sources.Add(new JsonObject { ["name"] = name, ["group"] = group, ["files"] = parts.Count });
        }

        var sb = new StringBuilder();
        sb.AppendLine("# 大星网络工作台 · 开发手册");
        sb.AppendLine();
        sb.AppendLine("> Windows 与 macOS 两套开发、打包、发版经验合成的一份。");
        sb.AppendLine("> 源码参考合并版，仅用于导入/导出。正式开发文档在独立本地资料库维护，本合并操作不会覆盖资料库。");
        sb.AppendLine();
        sb.AppendLine($"> 工作台源码（main） · [GitHub](https://github.com/{Update.PublicUpdates.Mac}) · [Gitee](https://gitee.com/{Update.PublicUpdates.Windows})");
        sb.AppendLine($"> [插件开发 Skill](https://github.com/{Update.PublicUpdates.Mac}/tree/plugin-skill)");
        sb.AppendLine();
        sb.AppendLine("## 目录");
        sb.AppendLine();
        foreach (var g in groups)
        {
            sb.AppendLine($"**{g.group}**");
            sb.AppendLine();
            foreach (var (title, _) in g.parts) sb.AppendLine($"- {title}");
            sb.AppendLine();
        }

        foreach (var g in groups)
        {
            foreach (var (title, lines) in g.parts)
            {
                sb.AppendLine("---");
                sb.AppendLine();
                sb.AppendLine("## " + title);
                sb.AppendLine();
                foreach (var l in lines) sb.AppendLine(l);
                sb.AppendLine();
            }
        }

        var text = sb.ToString();
        try { File.WriteAllText(outPath, text, new UTF8Encoding(false)); }
        catch (Exception e) { throw new InvalidOperationException($"写不了 {outPath}：{e.Message}"); }
        return (sources, files, Encoding.UTF8.GetByteCount(text));
    }

    /// <summary>
    /// 读一份 md：去掉 YAML frontmatter，第一个 H1 当章节标题抽走，其余标题降一级。
    /// 代码块里的 `# 1)` 这类注释不能动，所以要跟踪 ``` / ~~~ 围栏。
    /// </summary>
    private static (string title, List<string> lines) LoadPart(string path)
    {
        var raw = File.ReadAllLines(path, Encoding.UTF8).ToList();
        if (raw.Count > 0 && raw[0].Trim() == "---")
        {
            var end = -1;
            for (var i = 1; i < raw.Count; i++) if (raw[i].Trim() == "---") { end = i; break; }
            if (end > 0) raw.RemoveRange(0, end + 1);
        }

        var title = Path.GetFileNameWithoutExtension(path);
        var outp = new List<string>();
        var taken = false;
        var inCode = false;
        foreach (var line in raw)
        {
            var t = line.TrimStart();
            if (t.StartsWith("```") || t.StartsWith("~~~")) { inCode = !inCode; outp.Add(line); continue; }
            if (!inCode && Regex.IsMatch(line, "^#{1,6} "))
            {
                if (!taken && line.StartsWith("# "))
                {
                    title = line[2..].Trim();
                    taken = true;
                    continue;
                }
                outp.Add("#" + line);
                continue;
            }
            outp.Add(line);
        }
        while (outp.Count > 0 && outp[0].Trim().Length == 0) outp.RemoveAt(0);
        while (outp.Count > 0 && outp[^1].Trim().Length == 0) outp.RemoveAt(outp.Count - 1);
        return (title, outp);
    }
}
