using DxCore.Plugins;

namespace MyNativeTool;

public sealed record EchoRequest(string Text);

public sealed record EchoResult(string Echo, int Length);

/// <summary>
/// 最小本地原生插件模板：改 Name/Version/Description 和下方 RPC 方法即可。
/// 需要联网直接用 HttpClient；需要业务库用 ctx.Services.TryGet&lt;IBusinessCapability&gt;；
/// 长任务用 ctx.Services.Get&lt;ITaskRunner&gt;。详见 SKILL.md。
/// </summary>
public sealed class MyToolPlugin : IDxPlugin
{
    public string Name => "my-native-tool";

    public string Version => "1.0.0";

    public string Description => "示例原生插件：回显输入的文本";

    public void Register(IPluginContext ctx)
    {
        ctx.Map.Handle<EchoRequest, EchoResult>("my-native-tool.echo", request =>
        {
            var text = request.Text ?? "";
            return new EchoResult(text, text.Length);
        });
    }
}