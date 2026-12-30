using Avalonia.Controls;
using Avalonia.Media;
using DxWorkbench.UiContracts;

namespace DxUi.TestUi;

/// <summary>供 DxUi.Tests 验证前端 PluginUiLoader 真实加载路径的最小 UI 插件。</summary>
public sealed class TestUiPlugin : IPluginUi
{
    public string Name => "dxui-test-ui";
    public string Version => "1.0.0";

    public void Register(IPluginUiContext ctx)
    {
        ctx.Navigation.RegisterPage(new PluginUiPage(
            "main", "测试主页", "真实加载", "", 77,
            _ => new Border
            {
                Background = new SolidColorBrush(Color.Parse("#123456")),
                Child = new TextBlock { Text = "来自测试 UI 插件" },
            }));
        ctx.Navigation.RegisterPage(new PluginUiPage(
            "about", "测试关于", "子页面", "", 78,
            _ => new TextBlock { Text = "关于页" }));
    }
}