using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace DxWorkbench.App.Services;

/// <summary>
/// 界面主题：跟随系统 / 浅色 / 深色。
/// 只影响前端外观，不写后端配置——偏好存在自己的小文件里，
/// 换内核或重装都不该把用户的明暗习惯弄丢。
/// </summary>
public static class ThemeService
{
    private const string SystemMode = "system";
    private const string LightMode = "light";
    private const string DarkMode = "dark";

    private static string _mode = SystemMode;

    /// <summary>模式变化（含系统主题变化引起的图标刷新）。</summary>
    public static event Action? Changed;

    public static string Mode => _mode;

    public static void Reload()
    {
        _mode = Normalize(Read());
        Apply();
        Changed?.Invoke();
    }

    public static void Init()
    {
        _mode = Normalize(Read());
        Apply();
        if (Application.Current is { } app)
            app.ActualThemeVariantChanged += (_, _) => Changed?.Invoke();
    }

    public static bool IsDarkNow =>
        Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    public static string Label => _mode switch
    {
        LightMode => "浅色主题",
        DarkMode => "深色主题",
        _ => IsDarkNow ? "跟随系统（深色）" : "跟随系统（浅色）",
    };

    /// <summary>状态栏按钮的图标：系统=显示器，浅色=太阳，深色=月亮。</summary>
    public static Geometry Icon => Lookup(_mode switch
    {
        LightMode => "IconSun",
        DarkMode => "IconMoon",
        _ => "IconMonitor",
    });

    /// <summary>跟随系统 → 浅色 → 深色 → 跟随系统。</summary>
    public static void Cycle()
    {
        _mode = _mode switch
        {
            SystemMode => LightMode,
            LightMode => DarkMode,
            _ => SystemMode,
        };
        Apply();
        Save();
        Changed?.Invoke();
    }

    private static void Apply()
    {
        if (Application.Current is not { } app) return;
        app.RequestedThemeVariant = _mode switch
        {
            LightMode => ThemeVariant.Light,
            DarkMode => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }

    private static Geometry Lookup(string key)
    {
        if (Application.Current is { } app &&
            app.TryGetResource(key, ThemeVariant.Default, out var v) &&
            v is Geometry g)
            return g;
        return Geometry.Parse("M4,4 L20,4 L20,20 L4,20 Z");
    }

    private static string Normalize(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        LightMode => LightMode,
        DarkMode => DarkMode,
        _ => SystemMode,
    };

    public static IBrush Brush(string key)
    {
        if (Application.Current is { } app &&
            app.TryGetResource(key, app.ActualThemeVariant, out var value) && value is IBrush brush)
            return brush;
        return Brushes.Gray;
    }

    private static string PathFile()
    {
        return System.IO.Path.Combine(DailyCheckin.Shared.StoragePaths.DataDir(), "ui_theme.txt");
    }

    private static string Read()
    {
        try
        {
            var p = PathFile();
            return File.Exists(p) ? File.ReadAllText(p) : "";
        }
        catch
        {
            return "";
        }
    }

    private static void Save()
    {
        try
        {
            var p = PathFile();
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
            File.WriteAllText(p, _mode);
        }
        catch
        {
            // 写不进去就只在本次运行生效，不值得为它弹错误
        }
    }
}
