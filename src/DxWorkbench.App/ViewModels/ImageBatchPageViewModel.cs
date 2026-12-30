using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

/// <summary>图片批处理的独立页面：不再用弹窗承载，打开工作区卡片或产品图管理入口都进这里。</summary>
public sealed class ImageBatchPageViewModel : PageViewModel
{
    private static string? _pendingSource;

    public ImageBatchViewModel Batch { get; }

    public ImageBatchPageViewModel(Rpc rpc) : base(rpc)
    {
        Title = "图片批处理";
        Subtitle = "批量缩放、转换格式和压缩图片";
        Batch = new ImageBatchViewModel(rpc);
    }

    protected override void OnRpcChanged(Rpc rpc) => Batch.Rebind(rpc);
    protected override Task LoadCoreAsync() => Task.CompletedTask;

    internal static void QueueSource(string folder)
    {
        if (!string.IsNullOrWhiteSpace(folder)) _pendingSource = folder;
    }

    internal void ConsumePendingSource()
    {
        var folder = _pendingSource;
        _pendingSource = null;
        if (string.IsNullOrWhiteSpace(folder)) return;
        if (Batch.SourceText.Length == 0) Batch.SourceText = folder;
        if (Batch.OutputParent.Length == 0) Batch.OutputParent = folder;
    }
}
