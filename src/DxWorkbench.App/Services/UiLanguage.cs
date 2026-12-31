using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;
using DailyCheckin.Shared;

namespace DxWorkbench.App.Services;

/// Presentation only. Keep RPC data, filter values and user input unchanged.
public sealed class UiLanguage : INotifyPropertyChanged
{
    private static readonly Dictionary<string, string[]> Labels = JsonSerializer.Deserialize<Dictionary<string, string[]>>(
        typeof(UiLanguage).Assembly.GetManifestResourceStream("DxWorkbench.Strings.json")!)!;
    private static readonly Dictionary<string, string> EnglishLabels =
        Labels.Values.ToDictionary(pair => pair[0], pair => pair[1], StringComparer.Ordinal);

    public static UiLanguage Instance { get; } = new();
    private UiLanguage() { }
    public bool English { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;
    private static string Preference => Path.Combine(StoragePaths.DataDir(), "ui_language.txt");

    internal void Initialize(Application app)
    {
        var english = false;
        try { english = File.Exists(Preference) && File.ReadAllText(Preference).Trim() == "en"; }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        Apply(app, english);
    }

    public void Toggle()
    {
        var next = !English;
        var path = Preference;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, next ? "en" : "zh-CN");
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
        Apply(Application.Current!, next);
    }

    internal void Apply(Application app, bool english)
    {
        English = english;
        var culture = CultureInfo.GetCultureInfo(english ? "en" : "zh-CN");
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
        foreach (var (key, pair) in Labels)
            app.Resources["Loc." + key] = pair[english ? 1 : 0];
        app.Resources["Loc.Switch"] = english ? "简体中文" : "English";
        PropertyChanged?.Invoke(this, new(nameof(English)));
    }

    // Known Chinese phrases grouped by first character, longest first, so a
    // composite status string is translated in one left-to-right pass instead
    // of scanning the whole label dictionary for every binding evaluation.
    private static readonly Dictionary<char, (string Zh, string En)[]> PhrasesByFirstChar =
        EnglishLabels
            .Where(pair => pair.Key.Length >= 2
                && pair.Key.Any(IsCjk)
                && !pair.Key.Contains('{') && !pair.Key.Contains('}')
                && (pair.Key.Trim().Length >= 2 || pair.Key.EndsWith(' ') || pair.Key.EndsWith('：')))
            .GroupBy(pair => pair.Key[0])
            .ToDictionary(group => group.Key,
                group => group.OrderByDescending(pair => pair.Key.Length)
                    .Select(pair => (pair.Key, pair.Value)).ToArray());
    private static readonly ConcurrentDictionary<string, string> TranslatedCache = new(StringComparer.Ordinal);

    private static bool IsCjk(char c) => c is >= '\u4e00' and <= '\u9fff';

    /// <summary>
    /// Display-layer translation only: exact label first, then the known
    /// composite patterns, then longest-first replacement of known Chinese
    /// phrases inside dynamic text (status lines, dialogs, counts), with
    /// Chinese punctuation normalized. Chinese mode and the underlying
    /// values (user drafts, paths, names) are never modified; unknown
    /// Chinese (for example a user-chosen name) is left as-is.
    /// </summary>
    public static string T(string text)
    {
        if (!Instance.English || string.IsNullOrEmpty(text)) return text;
        // Account labels may themselves contain UI phrases, punctuation or counts.
        const string deletePrefix = "删除账号「";
        if (text.StartsWith(deletePrefix, StringComparison.Ordinal) && text.EndsWith("」？", StringComparison.Ordinal))
            return $"Delete account “{text[deletePrefix.Length..^2]}”?";
        if (TranslatedCache.TryGetValue(text, out var cached)) return cached;
        var translated = TranslateUncached(text);
        if (TranslatedCache.Count > 4096) TranslatedCache.Clear();
        TranslatedCache[text] = translated;
        return translated;
    }

    private static string TranslateUncached(string text)
    {
        if (EnglishLabels.TryGetValue(text, out var label)) return label;
        if (text.StartsWith("共 ", StringComparison.Ordinal) && text.EndsWith(" 行", StringComparison.Ordinal))
            return text[2..^2] + " lines";
        if (text.StartsWith("定时任务（", StringComparison.Ordinal)) return "Scheduled tasks (" + text[5..^1] + ")";
        if (text.StartsWith("环境分卷：", StringComparison.Ordinal)) return "Runtime files: " + text[5..];
        if (text.StartsWith("发布到 ", StringComparison.Ordinal))
            return text.Replace("发布到 ", "Publish to ").Replace("。令牌用本机密钥加密保存，重新打包不会带上它。", ". Tokens are encrypted locally and excluded from packages.");
        if (text.StartsWith("更新失败：", StringComparison.Ordinal)) return "Update failed: " + T(text[5..]);
        if (text.StartsWith("检查失败：", StringComparison.Ordinal)) return "Update check failed: " + T(text[5..]);
        if (text.StartsWith("已是最新版本 v", StringComparison.Ordinal)) return "Up to date " + text[7..];
        if (text.StartsWith("检查用时 ", StringComparison.Ordinal) && text.EndsWith(" 秒", StringComparison.Ordinal)) return "Checked in " + text[5..^2] + " s";
        if (text.StartsWith("上次检查：", StringComparison.Ordinal))
            return text.Replace("上次检查：", "Last check: ").Replace("（暂无正式版）", " (no release yet)").Replace("（已是最新版本）", " (up to date)").Replace("（发现 ", " (found ").Replace("（失败）", " (failed)").Replace("）", ")").Replace("正在检查…", "Checking…");
        if (text.StartsWith("大星网络工作台 v", StringComparison.Ordinal))
            return "Daxing Workbench " + text["大星网络工作台 ".Length..];
        if (text.StartsWith("更新至 ", StringComparison.Ordinal)) return "Update to " + text[4..];
        if (text.EndsWith("（点击切换）", StringComparison.Ordinal)) return T(text[..^6]) + " (click to change)";
        if (text.StartsWith("已验证社区目录 #", StringComparison.Ordinal))
            return text.Replace("已验证社区目录", "Verified catalog").Replace("有效至", "expires ");
        if (text.Contains(" · ", StringComparison.Ordinal))
        {
            var counts = Regex.Match(text, @"^找到 (\d+) 个 · 已安装 (\d+) 个 · 可更新 (\d+) 个$");
            if (counts.Success) return counts.Result("$1 found · $2 installed · $3 available to update");
            return string.Join(" · ", text.Split(" · ").Select(T));
        }
        var category = text.IndexOf("  /  v", StringComparison.Ordinal);
        if (category > 0) return T(text[..category]) + text[category..];
        var enabled = Regex.Match(text, @"^已启用 (\d+) 个工具$");
        if (enabled.Success) return enabled.Groups[1].Value == "1" ? "1 tool enabled" : enabled.Result("$1 tools enabled");
        var lines = Regex.Replace(text, @"^(\d+) 行$", "$1 lines");
        if (lines != text) return lines;
        return TranslatePhrases(text);
    }

    private static string TranslatePhrases(string text)
    {
        if (!text.Any(IsCjk)) return text;
        // Count/step patterns whose unit is a single character phrase
        // replacement intentionally skips.
        var result = Regex.Replace(text, @"第\s*(\d+)\s*步[，,]?\s*共\s*(\d+)\s*步", "Step $1 of $2");
        result = Regex.Replace(result, @"第\s*(\d+)\s*/\s*(\d+)\s*处", "$1 / $2");
        result = Regex.Replace(result, @"共\s*(\d+)\s*(?:个打卡账号|个下载关键词|个图库工作区|个提示词文件|个网站后台账号|个秀米账号|个隐藏页面|个显示页面|个二级菜单|个同名文件|条业务记录|条计算记录|条输入预设|个文件夹|个账号|个启用|个页面|个文件|个模板|个模型|个变量|个分组|个工具|个插件|个任务|个记录|个图片|个商品|个关键词|份备份|条记录|张图片|个字|个|条|张|行|项|篇|次|份)", "$1 in total ");
        result = Regex.Replace(result, @"(\d+)\s*个打卡账号", "$1 check-in accounts");
        result = Regex.Replace(result, @"(\d+)\s*个下载关键词", "$1 download keywords");
        result = Regex.Replace(result, @"(\d+)\s*个图库工作区", "$1 gallery workspaces");
        result = Regex.Replace(result, @"(\d+)\s*个提示词文件", "$1 prompt files");
        result = Regex.Replace(result, @"(\d+)\s*个网站后台账号", "$1 website admin accounts");
        result = Regex.Replace(result, @"(\d+)\s*个秀米账号", "$1 Xiumi accounts");
        result = Regex.Replace(result, @"(\d+)\s*个(?:隐藏页面|显示页面|页面)", "$1 pages");
        result = Regex.Replace(result, @"(\d+)\s*个二级菜单", "$1 submenus");
        result = Regex.Replace(result, @"(\d+)\s*个同名文件", "$1 files with the same name");
        result = Regex.Replace(result, @"(\d+)\s*个文件夹", "$1 folders");
        result = Regex.Replace(result, @"(\d+)\s*个账号", "$1 accounts");
        result = Regex.Replace(result, @"(\d+)\s*个启用", "$1 enabled");
        result = Regex.Replace(result, @"(\d+)\s*个文件", "$1 files");
        result = Regex.Replace(result, @"(\d+)\s*个模板", "$1 templates");
        result = Regex.Replace(result, @"(\d+)\s*个模型", "$1 models");
        result = Regex.Replace(result, @"(\d+)\s*个变量", "$1 variables");
        result = Regex.Replace(result, @"(\d+)\s*个分组", "$1 groups");
        result = Regex.Replace(result, @"(\d+)\s*个工具", "$1 tools");
        result = Regex.Replace(result, @"(\d+)\s*个插件", "$1 plugins");
        result = Regex.Replace(result, @"(\d+)\s*个定时任务", "$1 scheduled tasks");
        result = Regex.Replace(result, @"(\d+)\s*个任务", "$1 tasks");
        result = Regex.Replace(result, @"(\d+)\s*个记录", "$1 records");
        result = Regex.Replace(result, @"(\d+)\s*个图片", "$1 images");
        result = Regex.Replace(result, @"(\d+)\s*个商品", "$1 products");
        result = Regex.Replace(result, @"(\d+)\s*个关键词", "$1 keywords");
        result = Regex.Replace(result, @"(\d+)\s*个产物", "$1 artifacts");
        result = Regex.Replace(result, @"(\d+)\s*个字", "$1 characters");
        result = Regex.Replace(result, @"(\d+)\s*个", "$1");
        result = Regex.Replace(result, @"(\d+)\s*条业务记录", "$1 business records");
        result = Regex.Replace(result, @"(\d+)\s*条计算记录", "$1 calculation records");
        result = Regex.Replace(result, @"(\d+)\s*条输入预设", "$1 input presets");
        result = Regex.Replace(result, @"(\d+)\s*(?:条记录|条|行)", "$1 lines");
        result = Regex.Replace(result, @"(\d+)\s*张(?:图片|图)?", "$1 images");
        result = Regex.Replace(result, @"(\d+)\s*份备份", "$1 backups");
        result = Regex.Replace(result, @"(\d+)\s*份", "$1 copies");
        result = Regex.Replace(result, @"(\d+)\s*项", "$1 items");
        result = Regex.Replace(result, @"(\d+)\s*篇", "$1 articles");
        result = Regex.Replace(result, @"(\d+)\s*次", "$1 times");
        result = Regex.Replace(result, @"(\d+)\s*秒", "$1 s");
        result = Regex.Replace(result, @"(\d+)\s*分钟", "$1 min");
        result = Regex.Replace(result, @"(\d+)\s*分", "$1 min");
        result = Regex.Replace(result, @"(\d+)\s*小时", "$1 h");
        result = Regex.Replace(result, @"(\d+)\s*时", "$1 h");
        result = Regex.Replace(result, @"前\s*(\d+)\s*条", "first $1");
        result = Regex.Replace(result, @"第\s*(\d+)\s*个变量", "Variable $1");
        result = Regex.Replace(result, @"第\s*(\d+)\s*个分组", "Group $1");
        result = Regex.Replace(result, @"(\d+)\s*天", "$1 days");
        result = Regex.Replace(result, @"第\s*(\d+)\s*个", "No. $1");

        var builder = new StringBuilder(result.Length);
        var replaced = result != text;
        for (var i = 0; i < result.Length;)
        {
            var matched = false;
            if (PhrasesByFirstChar.TryGetValue(result[i], out var phrases))
            {
                foreach (var (zh, en) in phrases)
                {
                    if (i + zh.Length <= result.Length
                        && string.CompareOrdinal(result, i, zh, 0, zh.Length) == 0)
                    {
                        if (builder.Length > 0 && en.Length > 0
                            && (char.IsLetterOrDigit(builder[^1]) || builder[^1] is '”' or '"')
                            && char.IsLetterOrDigit(en[0]))
                            builder.Append(' ');
                        builder.Append(en);
                        i += zh.Length;
                        matched = true;
                        replaced = true;
                        break;
                    }
                }
            }
            if (!matched) builder.Append(result[i++]);
        }
        if (!replaced) return text;
        var translated = builder.ToString()
            .Replace("：", ": ").Replace("。", ". ").Replace("，", ", ")
            .Replace("；", "; ").Replace("、", ", ")
            .Replace("（", " (").Replace("）", ")")
            .Replace("「", " “").Replace("」", "”").Replace("吗？", "?").Replace("？", "?").Replace("！", "!")
            .Replace("《", "“").Replace("》", "”");
        // Single-character connectives that phrase replacement skips, only
        // where they sit between already-English/quoted segments.
        translated = Regex.Replace(translated, @"把\s*(\S+)\s*Publish to", "Publish $1 to");
        translated = Regex.Replace(translated, @"(?<=[A-Za-z0-9”"")）])(?:并|和|与)(?=[A-Za-z“""（(])", " and ");
        translated = Regex.Replace(translated, @"(?<=[A-Za-z])到(?=\s|/|$)", " to");
        translated = Regex.Replace(translated, @"”为\s*“", "” as “");
        translated = Regex.Replace(translated, @"”点\s*“", "”. Click “");
        translated = Regex.Replace(translated, @"(?<![A-Za-z])点\s*“", "Click “");
        translated = Regex.Replace(translated, @"给\s*“", "Add a note to “");
        translated = Regex.Replace(translated, @"[ ]{2,}", " ");
        translated = Regex.Replace(translated, @" +([.,;:!?])", "$1");
        return translated.TrimEnd();
    }
}

// Re-evaluate both when the source value changes and when the language changes.
public sealed class TranslateExtension(IBinding value) : MarkupExtension, IMultiValueConverter
{
    // With a placeholder, only the empty state is a translatable UI label.
    public string? EmptyLabel { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider) => new MultiBinding
    {
        Bindings = { value, new Binding(nameof(UiLanguage.English)) { Source = UiLanguage.Instance } },
        Converter = this
    };

    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values[0] is not string text) return values[0]?.ToString() ?? "";
        if (EmptyLabel is null) return UiLanguage.T(text);
        return text.Length == 0 ? UiLanguage.T(EmptyLabel) : text;
    }
}
