using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DxWorkbench.UiContracts;

namespace HelloUi;

/// <summary>
/// 最小原生 UI 插件示例：页面布局、颜色、字体、控件完全由插件自己决定；
/// 宿主负责菜单项、页面壳、主题切换通知和日志。
/// </summary>
public sealed class UiPlugin : IPluginUi
{
    public string Name => "hello-ui";
    public string Version => "1.0.0";

    public void Register(IPluginUiContext ctx)
    {
        ctx.Navigation.RegisterPage(new PluginUiPage(
            "main", "自定义首页", "原生 Avalonia 控件示例", "", 75,
            _ => BuildMain(ctx)));
        ctx.Navigation.RegisterPage(new PluginUiPage(
            "about", "关于本页面", "插件内部子导航自由切换", "", 76,
            _ => BuildAbout(ctx)));
    }

    private static Control BuildMain(IPluginUiContext ctx)
    {
        var input = new TextBox
        {
            Text = "你好，原生 UI 插件",
            MinWidth = 260,
        };
        var output = new TextBlock
        {
            Text = "点击按钮调用本插件后端 RPC。",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 14,
        };
        var callButton = new Button { Content = "调用 hello-ui.echo" };
        callButton.Click += async (_, _) =>
        {
            try
            {
                var res = await ctx.Rpc.CallAsync("hello-ui.echo", new { text = input.Text ?? "" });
                var echo = res.TryGetProperty("echo", out var e) && e.ValueKind == System.Text.Json.JsonValueKind.String
                    ? e.GetString() : "";
                output.Text = $"后端返回：{echo}";
            }
            catch (Exception ex)
            {
                output.Text = "调用失败：" + ex.Message;
            }
        };

        var dialogButton = new Button { Content = "打开标准对话框" };
        dialogButton.Click += async (_, _) =>
        {
            await ctx.Dialogs.InfoAsync("原生 UI 插件", "这是宿主提供的标准对话框。");
        };

        var aboutButton = new Button { Content = "打开本插件的「关于」子页面" };
        aboutButton.Click += (_, _) => ctx.Navigation.Open("about");

        var header = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#1E5B4F")),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18, 14),
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock
                    {
                        Text = "这是插件自己画的页面",
                        Foreground = Brushes.White,
                        FontSize = 20,
                        FontWeight = FontWeight.SemiBold,
                    },
                    new TextBlock
                    {
                        Text = "布局、颜色、字体和控件都来自插件自己的 Avalonia 代码。",
                        Foreground = new SolidColorBrush(Color.Parse("#D7EBE5")),
                        FontSize = 13,
                    },
                },
            },
        };

        return new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 14,
                Children =
                {
                    header,
                    input,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        Children = { callButton, dialogButton, aboutButton },
                    },
                    output,
                    new TextBlock
                    {
                        Text = $"插件目录：{ctx.PluginDir}\n数据目录：{ctx.DataDir}",
                        TextWrapping = TextWrapping.Wrap,
                        Opacity = 0.65,
                        FontSize = 12,
                    },
                },
            },
        };
    }

    private static Control BuildAbout(IPluginUiContext ctx)
    {
        var back = new Button { Content = "返回自定义首页" };
        back.Click += (_, _) => ctx.Navigation.Open("main");
        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = "插件页面内部的子导航完全由插件自己控制。",
                    FontSize = 16,
                    FontWeight = FontWeight.SemiBold,
                },
                new TextBlock
                {
                    Text = "这个“关于”页也是插件注册的独立页面，宿主只为它生成一个导航入口。",
                    TextWrapping = TextWrapping.Wrap,
                },
                back,
            },
        };
    }
}