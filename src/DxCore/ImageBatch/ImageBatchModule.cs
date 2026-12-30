using System.Text.Json;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.ImageBatch;

public sealed class ImageBatchModule(ITaskRunner tasks) : IDxModule
{
    public string Name => "imagebatch";
    public void Register(IRpcMap map)
    {
        map.HandleJob<ImageBatchPreviewRequest>("imagebatch.preview", request =>
        {
            ImageBatchFiles.ValidateInputs(request.Inputs);
            return tasks.Start("imagebatch-preview", job => JsonSerializer.SerializeToNode(
                ImageBatchFiles.Preview(request, job), RpcMap.Out));
        });
        map.HandleJob<ImageBatchRunRequest>("imagebatch.run", request =>
        {
            ImageBatchProcessor.Validate(request);
            return tasks.Start("imagebatch-compress", job => JsonSerializer.SerializeToNode(
                ImageBatchProcessor.Run(request, job), RpcMap.Out));
        });
    }
}
