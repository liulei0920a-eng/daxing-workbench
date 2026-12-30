using DxCore.Plugins;

namespace HelloUi;

public sealed record EchoRequest(string Text);

public sealed record EchoResult(string Echo, int Length, string Plugin);

public sealed class BackendPlugin : IDxPlugin
{
    public string Name => "hello-ui";
    public string Version => "1.0.0";
    public string Description => "原生 UI 插件示例后端方法";

    public void Register(IPluginContext ctx)
    {
        ctx.Map.Handle<EchoRequest, EchoResult>("hello-ui.echo", request =>
        {
            var text = request.Text ?? "";
            return new EchoResult(text, text.Length, Name);
        });
    }
}