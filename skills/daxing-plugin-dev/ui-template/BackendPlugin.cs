using DxCore.Plugins;

namespace MyUiTool;

public sealed record EchoRequest(string Text);

public sealed record EchoResult(string Echo, int Length, string Plugin);

/// <summary>UI 插件后端：注册给页面调用的 RPC（方法名必须以插件名.开头）。</summary>
public sealed class MyBackendPlugin : IDxPlugin
{
    public string Name => "my-ui-tool";
    public string Version => "1.0.0";
    public string Description => "示例原生 UI 插件的后端方法";

    public void Register(IPluginContext ctx)
    {
        ctx.Map.Handle<EchoRequest, EchoResult>("my-ui-tool.echo", request =>
        {
            var text = request.Text ?? "";
            return new EchoResult(text, text.Length, Name);
        });
    }
}