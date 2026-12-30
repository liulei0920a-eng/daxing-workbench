using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

/// <summary>
/// 开发文档页：持久本地资料库优先，原有源码文档作为回退。
/// </summary>
public partial class DocsPageViewModel : PageViewModel
{
    /// <summary>资料库里的文档目录（在线查看 / 搜索 / 改）。</summary>


    public const string ManualName = "大星网络工作台-开发手册.md";

    public sealed record DocEntry(string Title, string Path, bool IsManual, string Id = "", string Kind = "document");

    // 左侧清单显示友好中文名，不再露 daxing-win-dev / architecture 这类源码文件名
    private static readonly Dictionary<string, string> PlatformNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["daxing-win-dev"] = "Windows",
        ["daxing-mac-dev"] = "macOS",
    };
    private static readonly Dictionary<string, string> DocNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SKILL.md"] = "开发发版手册",
        ["architecture.md"] = "底层架构",
        ["build-release.md"] = "构建发版命令",
        ["extension.md"] = "二次开发指南",
        ["pitfalls.md"] = "踩坑档案",
        ["build-mac.md"] = "构建与产物结构",
        ["platform-parity.md"] = "平台差异与排错",
    };
    // 同一平台内按「手册 → 架构 → 命令 → 二开 → 踩坑」排，和手册目录顺序一致
    private static readonly Dictionary<string, int> DocOrder = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SKILL.md"] = 0,
        ["architecture.md"] = 10,
        ["build-release.md"] = 20,
        ["extension.md"] = 30,
        ["pitfalls.md"] = 40,
        ["build-mac.md"] = 10,
        ["platform-parity.md"] = 20,
    };

    private static string PlatformOf(string skill) =>
        PlatformNames.TryGetValue(skill, out var p) ? p : skill;

    private static string FriendlyName(string skill, string file)
    {
        if (file.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
            return skill.Contains("mac", StringComparison.OrdinalIgnoreCase) ? "打包发版手册" : "开发发版手册";
        return DocNames.TryGetValue(file, out var n) ? n : Path.GetFileNameWithoutExtension(file);
    }

    [ObservableProperty] private ObservableCollection<DocEntry> _docs = new();
    [ObservableProperty] private DocEntry? _selectedDoc;
    [ObservableProperty] private string _content = "";
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _docDir = "";
    [ObservableProperty] private string _sourceDir = "";
    [ObservableProperty] private int _lineCount;
    [ObservableProperty] private int _matchCount;
    [ObservableProperty] private int _matchIndex;

    private string _manualPath = "";
    private string _raw = "";

    public DocsPageViewModel(Rpc rpc) : base(rpc)
    {
        Title = "开发文档";
        Subtitle = "本地文档、图片与附件管理";
    }

    public bool HasDoc => SelectedDoc is not null && Content.Length > 0;
    public bool HasHits => MatchCount > 0;
    public string HitText => MatchCount == 0 ? "没有匹配" : $"第 {MatchIndex + 1} / {MatchCount} 处";

    partial void OnSelectedDocChanged(DocEntry? value)
    {
        _ = LoadDocAsync(value);
    }

    protected override async Task LoadCoreAsync()
    {
        await FlushEditorAsync();
        Docs.Clear();
        SelectedDoc = null;
        Content = "";
        RawMarkdown="";ResourcePaths=new Dictionary<string,string>();VersionText="";
        _raw = "";
        _manualPath = "";

        try { if (await LoadLocalLibraryAsync()) return; } catch (Exception e) { Status = "本地资料库读取失败，显示原有文档：" + e.Message; }

        string skillsDir = "";
        try
        {
            var info = await Rpc.CallAsync("release.info", null, 20000);
            skillsDir = Str(info, "skills_dir");
            SourceDir = Str(info, "source_dir");
        }
        catch (Exception e)
        {
            Status = "读取发版信息失败：" + e.Message;
        }

        // 1) 合并手册：设置页「skill 文档」生成的那份，新机器可能还没生成
        if (skillsDir.Length > 0)
        {
            DocDir = skillsDir;
            var manual = Path.Combine(skillsDir, ManualName);
            if (File.Exists(manual))
            {
                _manualPath = manual;
                Docs.Add(new DocEntry("开发手册（合并版）", manual, true));
            }
        }

        // 2) 分文档：源码目录存在就直接列出来，方便导入和查阅
        if (SourceDir.Length > 0)
        {
            var root = Path.Combine(SourceDir, "skills");
            if (Directory.Exists(root))
            {
                var dirs = Directory.GetDirectories(root)
                    .OrderBy(d => PlatformOf(Path.GetFileName(d)) == "macOS" ? 1 : 0)
                    .ThenBy(d => PlatformOf(Path.GetFileName(d)), StringComparer.Ordinal);
                foreach (var dir in dirs)
                {
                    var skill = Path.GetFileName(dir);
                    var platform = PlatformOf(skill);
                    var skillFile = Path.Combine(dir, "SKILL.md");
                    if (File.Exists(skillFile))
                        Docs.Add(new DocEntry(platform + " · " + FriendlyName(skill, "SKILL.md"), skillFile, false));

                    var refDir = Path.Combine(dir, "references");
                    if (!Directory.Exists(refDir)) continue;
                    var refs = Directory.GetFiles(refDir, "*.md")
                        .OrderBy(f => DocOrder.TryGetValue(Path.GetFileName(f), out var o) ? o : 99)
                        .ThenBy(f => f, StringComparer.Ordinal);
                    foreach (var f in refs)
                        Docs.Add(new DocEntry(platform + " · " + FriendlyName(skill, Path.GetFileName(f)), f, false));
                }
            }
        }

        if (Docs.Count > 0)
            SelectedDoc = Docs[0];
        else
            Content = "本地还没有手册。\n\n请到「设置与更新 → 提交发布」点一次「skill 文档」生成合并手册；"
                      + "可新建文档、导入 Markdown 或离线资料包。";
    }

    private async Task LoadDocAsync(DocEntry? entry)
    {
        var generation=++_selectionGeneration;
        if (entry is null) return;
        try
        {
            _autoSave?.Cancel();
            await FlushEditorAsync();
            if(generation!=_selectionGeneration)return;
            if (entry.Id.Length > 0) { await LoadLibraryDocumentAsync(entry,generation); return; }
            var raw = await File.ReadAllTextAsync(entry.Path, Encoding.UTF8);if(generation!=_selectionGeneration)return;
            _editorId="";_editorDirty=false;EditingDocument=false;_raw=raw;
            RawMarkdown = _raw;
            ResourcePaths = new Dictionary<string, string>();
            VersionText = "本机原有文档 · 可导入资料库后编辑";
            Content = Render(_raw);
            LineCount = Content.Count(c => c == '\n') + 1;
            RunSearch();
            OnPropertyChanged(nameof(HasDoc));
            Status = "";
        }
        catch (Exception e)
        {
            if(generation!=_selectionGeneration)return;
            Content = "读取失败：" + e.Message;
            Status = "读取失败：" + e.Message;
        }
    }

    private static readonly Regex WholeBold = new(@"^\*\*(.+)\*\*$", RegexOptions.Compiled);
    private static readonly Regex InlineCode = new(@"`([^`]+)`", RegexOptions.Compiled);
    private static readonly Regex MdLink = new(@"\[([^\]]+)\]\([^)]+\)", RegexOptions.Compiled);
    private static readonly Regex ListLine = new(@"^([-*+]|\d+[.)])\s+(.*)$", RegexOptions.Compiled);
    private const int MaxCellWidth = 44;   // 表格单元格最宽显示列数，超了在格内折行

    /// <summary>轻量渲染：标题层级、表格、列表、引用、代码块都转成纯文本友好样式。</summary>
    private static string Render(string md)
    {
        var lines = md.Replace("\r\n", "\n").Split('\n');
        var start = 0;

        // 分文档开头的 YAML frontmatter（name/description/agent_created）不展示
        if (lines.Length > 0 && lines[0].Trim() == "---")
        {
            for (var k = 1; k < lines.Length; k++)
            {
                if (lines[k].Trim() != "---") continue;
                start = k + 1;
                break;
            }
        }

        var sb = new StringBuilder();
        var inFence = false;
        for (var i = start; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd();
            var t = line.TrimStart();

            if (t.StartsWith("```", StringComparison.Ordinal))
            {
                if (!inFence)
                {
                    var lang = t[3..].Trim();
                    sb.AppendLine(lang.Length > 0 ? "┌ 代码 · " + lang : "┌ 代码");
                }
                else sb.AppendLine("└");
                inFence = !inFence;
                continue;
            }
            if (inFence)
            {
                sb.AppendLine("│ " + line);
                continue;
            }

            // 表格：连续的 |...| 行，中间的 |---|---| 当表头分隔线
            if (t.StartsWith('|') && t.EndsWith('|'))
            {
                var rows = new List<string>();
                var hasHeaderSep = false;
                var j = i;
                while (j < lines.Length)
                {
                    var row = lines[j].TrimEnd().TrimStart();
                    if (!row.StartsWith('|') || !row.EndsWith('|')) break;
                    if (IsTableSeparator(row)) hasHeaderSep = true;
                    else rows.Add(row);
                    j++;
                }
                if (rows.Count > 0)
                {
                    sb.Append(RenderTable(rows, hasHeaderSep));
                    i = j - 1;
                    continue;
                }
            }

            var body = t switch
            {
                _ when t.StartsWith("#### ", StringComparison.Ordinal) => "    " + CleanInline(t[5..]),
                _ when t.StartsWith("### ", StringComparison.Ordinal) => "   " + CleanInline(t[4..]),
                _ when t.StartsWith("## ", StringComparison.Ordinal) => "  " + CleanInline(t[3..]),
                _ when t.StartsWith("# ", StringComparison.Ordinal) => CleanInline(t[2..]),
                _ when t.StartsWith("---", StringComparison.Ordinal) => "────────",
                _ => RenderOther(line, t),
            };
            sb.AppendLine(body);
        }
        return sb.ToString();
    }

    /// <summary>引用画竖线，无序列表换圆点，有序列表保留序号；缩进原样保留。</summary>
    private static string RenderOther(string line, string t)
    {
        var indent = line[..(line.Length - t.Length)];

        var quote = 0;
        while (quote < t.Length && t[quote] == '>') quote++;
        if (quote > 0 && quote < t.Length && t[quote] == ' ')
            return indent + new string('│', quote) + " " + CleanInline(t[(quote + 1)..]);

        var m = ListLine.Match(t);
        if (m.Success)
        {
            var mark = m.Groups[1].Value;
            if (!char.IsDigit(mark[0])) mark = "•";
            return indent + mark + " " + CleanInline(m.Groups[2].Value);
        }
        return CleanInline(line);
    }

    private static bool IsTableSeparator(string row)
    {
        var s = row.Trim().Trim('|');
        return s.Length > 0 && s.Contains('-') && s.All(c => c is '-' or ':' or ' ');
    }

    private static string RenderTable(List<string> rows, bool hasHeaderSep)
    {
        var cells = rows.Select(r => r.Trim('|').Split('|').Select(c => CleanCell(c.Trim())).ToArray()).ToArray();
        var cols = cells.Max(r => r.Length);
        var widths = new int[cols];
        for (var c = 0; c < cols; c++)
            widths[c] = Math.Min(MaxCellWidth, cells.Where(r => c < r.Length).Max(r => DisplayWidth(r[c])));

        string Border(string left, string mid, string right) =>
            left + string.Join(mid, widths.Select(w => new string('─', w + 2))) + right;

        var sb = new StringBuilder();
        sb.AppendLine(Border("┌", "┬", "┐"));
        for (var r = 0; r < cells.Length; r++)
        {
            var wrapped = new List<string>[cols];
            var height = 1;
            for (var c = 0; c < cols; c++)
            {
                wrapped[c] = WrapCell(c < cells[r].Length ? cells[r][c] : "", widths[c]);
                height = Math.Max(height, wrapped[c].Count);
            }
            for (var k = 0; k < height; k++)
            {
                var parts = new string[cols];
                for (var c = 0; c < cols; c++)
                {
                    var s = k < wrapped[c].Count ? wrapped[c][k] : "";
                    parts[c] = " " + s + new string(' ', widths[c] - DisplayWidth(s)) + " ";
                }
                sb.AppendLine("│" + string.Join("│", parts) + "│");
            }
            if (r == 0 && hasHeaderSep) sb.AppendLine(Border("├", "┼", "┤"));
        }
        sb.AppendLine(Border("└", "┴", "┘"));
        return sb.ToString();
    }

    private static List<string> WrapCell(string text, int max)
    {
        var result = new List<string>();
        var cur = new StringBuilder();
        var w = 0;
        foreach (var ch in text)
        {
            var cw = CharWidth(ch);
            if (w + cw > max && cur.Length > 0)
            {
                result.Add(cur.ToString());
                cur.Clear();
                w = 0;
            }
            cur.Append(ch);
            w += cw;
        }
        result.Add(cur.ToString());
        return result;
    }

    private static int DisplayWidth(string s) => s.Sum(CharWidth);

    // 中日韩全角字符占两列，等宽字体下这样才能对齐
    private static int CharWidth(char c) =>
        c is >= '\u2E80' and <= '\uA4CF' or >= '\uAC00' and <= '\uD7A3'
            or >= '\uF900' and <= '\uFAFF' or >= '\uFE30' and <= '\uFE6F'
            or >= '\uFF01' and <= '\uFF60' or >= '\uFFE0' and <= '\uFFE6' ? 2 : 1;
    // emoji 是代理对，两个 char 各算 1 列，合计正好 2 列，无需单独处理

    /// <summary>整行加粗当小标题（▍），行内加粗/代码/链接只去标记保留文字。</summary>
    private static string CleanInline(string s)
    {
        var whole = WholeBold.Match(s.Trim());
        if (whole.Success) return "▍ " + CleanCell(whole.Groups[1].Value.Trim());
        return CleanCell(s);
    }

    private static string CleanCell(string s)
    {
        s = InlineCode.Replace(s, "$1");   // 先处理代码，保护里面的 ** 不被误删
        s = s.Replace("**", "");
        return MdLink.Replace(s, "$1");
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (DocDir.Length > 0 && Directory.Exists(DocDir)) Open(DocDir);
        else Status = "文档目录还不存在";
    }

    [RelayCommand]
    private async Task OpenFileAsync()
    {
        if (SelectedDoc is { Id.Length: > 0 } local) { try{await FlushEditorAsync();var doc=await Rpc.LibraryDocumentAsync(local.Id);Open(doc.FilePath);}catch(Exception e){Status="打开本地文件失败："+e.Message;}return; }
        if (SelectedDoc is null || !File.Exists(SelectedDoc.Path)) { Status = "文件不存在"; return; }
        Open(SelectedDoc.Path);
    }

    private static void Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            CrashLog.Write("[UI] 打开目标失败：" + e.Message + " -> " + target);
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        RunSearch();
        OnPropertyChanged(nameof(Content));   // 让视图滚动到第一处命中
    }

    private void RunSearch()
    {
        MatchCount = 0;
        MatchIndex = 0;
        OnPropertyChanged(nameof(HitText));
        OnPropertyChanged(nameof(HasHits));
        if (SearchText.Length == 0 || Content.Length == 0) return;

        var needle = SearchText.Trim();
        if (needle.Length == 0) return;
        for (var i = 0; i + needle.Length <= Content.Length; i++)
            if (string.Compare(Content, i, needle, 0, needle.Length, StringComparison.OrdinalIgnoreCase) == 0)
                MatchCount++;
        OnPropertyChanged(nameof(HitText));
        OnPropertyChanged(nameof(HasHits));
    }

    private static int IndexOfFrom(string hay, string needle, int from)
    {
        if (from < 0) from = 0;
        for (var i = from; i + needle.Length <= hay.Length; i++)
            if (string.Compare(hay, i, needle, 0, needle.Length, StringComparison.OrdinalIgnoreCase) == 0)
                return i;
        return -1;
    }

    /// <summary>由视图调用：第 N 处命中的字符位置，视图据此滚动。</summary>
    public (int Start, int Length) CurrentHit()
    {
        var needle = SearchText.Trim();
        if (needle.Length == 0 || Content.Length == 0) return (-1, 0);
        var at = -1;
        for (var n = 0; n <= MatchIndex; n++)
        {
            at = IndexOfFrom(Content, needle, at + 1);
            if (at < 0) return (-1, 0);
        }
        return (at, needle.Length);
    }

    [RelayCommand]
    private void NextHit()
    {
        if (MatchCount == 0) return;
        MatchIndex = (MatchIndex + 1) % MatchCount;
        OnPropertyChanged(nameof(HitText));
    }

}
