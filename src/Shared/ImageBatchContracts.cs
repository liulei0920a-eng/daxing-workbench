// Share the wire contract source without coupling the UI executable to the backend binary.
#if DX_CORE_BATCH_CONTRACTS
namespace DxCore.ImageBatch;
#else
namespace DxWorkbench.App.Services;
#endif

public sealed record ImageBatchPreviewRequest(string[] Inputs, bool Recursive = true);
public sealed record ImageBatchRunRequest(string[] Inputs, string OutputDir, bool Recursive = true,
    int MaxEdge = 2000, int Quality = 85, int MinQuality = 68, int TargetKb = 700, int SkipSmallerKb = 0);
public sealed record ImageBatchItem(string Source, string Destination, string Status, long BeforeBytes,
    long AfterBytes, int Width, int Height, int Quality, bool OverTarget, string Message);
public sealed record ImageBatchPreview(int Count, long TotalBytes, long MedianBytes,
    IReadOnlyList<ImageBatchItem> Items, IReadOnlyList<string> Warnings);
public sealed record ImageBatchResult(int Total, int Succeeded, int Skipped, int Failed, int OverTarget,
    long BeforeBytes, long AfterBytes, string OutputDir, string ReportPath, bool Cancelled,
    IReadOnlyList<ImageBatchItem> Items, IReadOnlyList<string> Warnings);
