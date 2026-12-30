namespace DxCore.Capabilities;

/// <summary>
/// 本地图片能力：识别、读尺寸、去重命名、回收站、剪贴板。
///
/// 这些都是「容易出错但已经调通」的活（Windows 回收站要 COM、剪贴板要 STA），
/// 二开者调接口就行，不用重复踩坑。
/// </summary>
public interface IImageCapability
{
    bool IsImage(string path);
    (int Width, int Height, string Format) ReadInfo(string path);

    /// <summary>在 folder 里给 name 找一个不冲突的路径（同名时自动加 (1)(2)）。</summary>
    string UniquePath(string folder, string name);

    (bool Ok, string Error) SendToRecycleBin(IEnumerable<string> paths);
    (bool Ok, string Error) CopyToClipboard(string path);
}

internal sealed class ImageCapability : IImageCapability
{
    public bool IsImage(string path) => ImgUtil.IsImage(path);
    public (int Width, int Height, string Format) ReadInfo(string path) => ImgUtil.ReadImageInfo(path);
    public string UniquePath(string folder, string name) => ImgUtil.UniquePath(folder, name);
    public (bool Ok, string Error) SendToRecycleBin(IEnumerable<string> paths) => ImgUtil.SendToRecycleBin(paths);
    public (bool Ok, string Error) CopyToClipboard(string path) => ImgUtil.CopyImageToClipboard(path);
}
