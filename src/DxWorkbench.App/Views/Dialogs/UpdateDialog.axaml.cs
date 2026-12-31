using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.Views.Dialogs;

/// <summary>
/// 「发现新版本」弹窗：版本信息做成摘要条，更新说明按标题/段落/列表渲染，
/// 不再把 Gitee 的 Markdown 原文直接塞进一个居中的纯文本框。
/// </summary>
public partial class UpdateDialog : Window
{
    private static readonly Regex HeadingPattern = new(@"^#{1,6}\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex BulletPattern = new(@"^(?:[-*+]|\d+[.)])\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex RulePattern = new(@"^(?:-{3,}|\*{3,}|_{3,})$", RegexOptions.Compiled);
    private static readonly Regex LinkPattern = new(@"!?\[([^\]]+)\]\([^)]+\)", RegexOptions.Compiled);
    private static readonly Regex BoldPattern = new(@"\*\*(.+?)\*\*", RegexOptions.Compiled);

    public UpdateDialog() => InitializeComponent();

    public bool Confirmed { get; private set; }

    public void Configure(string version, string current, string size, string? notes)
    {
        var next = NormalizeVersion(version);
        var now = NormalizeVersion(current);
        Title = UiLanguage.T("发现新版本");
        HeaderText.Text = UiLanguage.T("发现新版本");
        VersionValue.Text = next;
        CurrentValue.Text = now;
        SizeValue.Text = string.IsNullOrWhiteSpace(size) ? "—" : size.Trim();
        SubtitleText.Text = UiLanguage.Instance.English
            ? $"v{next} is available. Close this dialog and choose “Download update” to get it."
            : $"v{next} 已发布，关闭弹窗后点「下载更新」即可获取。";
        BuildNotes(notes);
    }

    private static string NormalizeVersion(string? value)
    {
        var text = (value ?? "").Trim().TrimStart('v', 'V');
        return text.Length > 0 ? text : "—";
    }

    private void BuildNotes(string? notes)
    {
        NotesPanel.Children.Clear();
        var lines = (notes ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var added = 0;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || RulePattern.IsMatch(line)) continue;
            if (line.StartsWith('|') && line.EndsWith('|'))
            {
                // 简单的 Markdown 表格行：去掉竖线，用间隔排版
                var cells = line.Trim('|').Split('|').Select(cell => cell.Trim()).Where(cell => cell.Length > 0).ToArray();
                if (cells.Length == 0 || cells.All(cell => cell.All(ch => ch is '-' or ':'))) continue;
                line = string.Join(" · ", cells);
            }

            var heading = HeadingPattern.Match(line);
            if (heading.Success)
            {
                var block = MakeText(heading.Groups[1].Value, 13.5, FontWeight.SemiBold);
                block.Margin = new Thickness(0, added > 0 ? 6 : 0, 0, 0);
                NotesPanel.Children.Add(block);
                added++;
                continue;
            }

            var bullet = BulletPattern.Match(line);
            if (bullet.Success)
            {
                var row = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                    ColumnSpacing = 7,
                };
                var dot = MakeText("•", 13, FontWeight.SemiBold);
                dot.Classes.Add("accent");
                dot.VerticalAlignment = VerticalAlignment.Top;
                row.Children.Add(dot);
                var body = MakeRichText(bullet.Groups[1].Value, 13);
                Grid.SetColumn(body, 1);
                row.Children.Add(body);
                NotesPanel.Children.Add(row);
                added++;
                continue;
            }

            NotesPanel.Children.Add(MakeRichText(line, 13));
            added++;
        }

        if (added == 0)
            NotesPanel.Children.Add(MakeText("本次更新没有附带说明，可直接下载安装。", 12.5));
    }

    private static TextBlock MakeText(string text, double fontSize, FontWeight? weight = null)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 21,
        };
        if (weight is not null) block.FontWeight = weight.Value;
        return block;
    }

    private static TextBlock MakeRichText(string text, double fontSize)
    {
        var block = new TextBlock
        {
            FontSize = fontSize,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 21,
        };
        var plain = LinkPattern.Replace(text, "$1");
        var pos = 0;
        foreach (Match match in BoldPattern.Matches(plain))
        {
            if (match.Index > pos)
                block.Inlines!.Add(new Run(plain[pos..match.Index]));
            block.Inlines!.Add(new Run(match.Groups[1].Value) { FontWeight = FontWeight.SemiBold });
            pos = match.Index + match.Length;
        }
        if (pos < plain.Length) block.Inlines!.Add(new Run(plain[pos..]));
        if (block.Inlines is { Count: 0 }) block.Inlines!.Add(new Run(plain));
        return block;
    }

    private void OnConfirm(object? sender, RoutedEventArgs e)
    {
        Confirmed = true;
        Close(true);
    }
}