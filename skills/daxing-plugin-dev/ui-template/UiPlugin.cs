using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DxWorkbench.UiContracts;

namespace MyUiTool;

/// <summary>
/// 原生 UI 插件模板：页面内部布局、颜色、字体、子导航完全由插件自己决定。
/// 把 PageKey 改掉，并替换 BuildMain 里的控件即可。
/// </summary>
public sealed class MyUiPlugin : IPluginUi
{
    public string Name => "my-ui-tool";
    public string Version => "1.0.0";

    public void Register(IPluginUiContext ctx)
    {
        ctx.Navigation.RegisterPage(new PluginUiPage(
            "main", "工具首页", "原生 UI 插件模板", "", 80,
            _ => BuildMain(ctx)));
    }

    private static Control BuildMain(IPluginUiContext ctx)
    {
        var input = new TextBox { Text = "示例输入", MinWidth = 240 };
        var output = new TextBlock { Text = "等待调用", TextWrapping = TextWrapping.Wrap };
        var button = new Button { Content = "调用后端" };
        button.Click += async (_, _) =>
        {
            try
            {
                var res = await ctx.Rpc.CallAsync("my-ui-tool.echo", new { text = input.Text ?? "" });
                var echo = res.TryGetProperty("echo", out var e) &&
                           e.ValueKind == System.Text.Json.JsonValueKind.String ? e.GetString() : "";
                output.Text = "返回：" + echo;
            }
            catch (Exception ex)
            {
                output.Text = "失败：" + ex.Message;
            }
        };

        return new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        Text = "我的自定义页面",
                        FontSize = 20,
                        FontWeight = FontWeight.SemiBold,
                    },
                    input,
                    button,
                    output,
                    new TextBlock
                    {
                        Text = "需要对话框可用 ctx.Dialogs.InfoAsync / ConfirmAsync / ShowDialogAsync；需要子导航可用 ctx.Navigation.Open。",
                        TextWrapping = TextWrapping.Wrap,
                        Opacity = 0.7,
                    },
                },
            },
        };
    }
}