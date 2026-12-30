using System.ComponentModel;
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

    public static string T(string text)
    {
        if (!Instance.English || string.IsNullOrEmpty(text)) return text;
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
        return Regex.Replace(text, @"^(\d+) 行$", "$1 lines");
    }
}

// Re-evaluate both when the source value changes and when the language changes.
public sealed class TranslateExtension(IBinding value) : MarkupExtension, IMultiValueConverter
{
    public override object ProvideValue(IServiceProvider serviceProvider) => new MultiBinding
    {
        Bindings = { value, new Binding(nameof(UiLanguage.English)) { Source = UiLanguage.Instance } },
        Converter = this
    };

    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
        => values[0] is string text ? UiLanguage.T(text) : "";
}
