using System.Text.Json.Nodes;

namespace DxCore.Gallery;

/// <summary>
/// 单张（或一小批）图片的文件操作：改名、进回收站、复制到剪贴板、另存、读属性。
///
/// 删除只走回收站，不做物理删除 —— 产品图目录里往往是客户的原始素材，
/// 误删要能捞回来。
/// </summary>
internal static class GalleryFileOps
{
    /// <summary>
    /// 重命名。name 没带扩展名时沿用原扩展名；同名文件已存在直接拒绝，不覆盖。
    /// 返回的 From / To 供调用方挪备注。
    /// </summary>
    public static (JsonObject Result, string From, string To) Rename(string path, string name)
    {
        if (!File.Exists(path)) throw new ArgumentException($"文件不存在：{path}");
        if (name.Length == 0) throw new ArgumentException("新文件名不能为空");

        var dir = Path.GetDirectoryName(path)!;
        var suffix = Path.GetExtension(path);
        var target = name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(dir, name)
            : Path.Combine(dir, name + suffix);
        if (!string.Equals(target, path, StringComparison.Ordinal) && File.Exists(target))
            throw new ArgumentException($"「{Path.GetFileName(target)}」已存在");

        File.Move(path, target);
        Store.Log($"[产品图] 重命名：{Path.GetFileName(path)} → {Path.GetFileName(target)}");

        return (new JsonObject
        {
            ["ok"] = true,
            ["path"] = target,
            ["name"] = Path.GetFileName(target),
        }, path, target);
    }

    /// <summary>批量移入回收站。任一条失败就整体报错（部分成功会让界面状态对不上）。</summary>
    public static JsonObject Delete(IReadOnlyList<string> paths)
    {
        var (ok, err) = ImgUtil.SendToRecycleBin(paths);
        if (!ok) throw new InvalidOperationException(err.Length > 0 ? err : "移入回收站失败");

        Store.Log($"[产品图] 已移入回收站：{string.Join("、", paths.Select(Path.GetFileName))}");
        var deleted = new JsonArray();
        foreach (var p in paths) deleted.Add(p);
        return new JsonObject { ["ok"] = true, ["deleted"] = deleted };
    }

    /// <summary>把图片本身（不是路径）放进剪贴板，方便直接粘到聊天窗口。</summary>
    public static JsonObject Copy(string path)
    {
        var (ok, err) = ImgUtil.CopyImageToClipboard(path);
        if (!ok) throw new InvalidOperationException(err.Length > 0 ? err : "复制失败");
        Store.Log($"[产品图] 已复制到剪贴板：{path}");
        return new JsonObject { ["ok"] = true };
    }

    /// <summary>另存为，覆盖同名目标（界面上已经问过用户）。</summary>
    public static JsonObject SaveAs(string path, string dest)
    {
        File.Copy(path, dest, overwrite: true);
        Store.Log($"[产品图] 另存为：{dest}");
        return new JsonObject { ["ok"] = true, ["path"] = dest };
    }

    /// <summary>文件属性 + 尺寸 + 备注。尺寸靠 <see cref="ImgUtil.ReadImageInfo"/> 读文件头。</summary>
    public static JsonObject Info(string path, IReadOnlyDictionary<string, string> notes)
    {
        if (!File.Exists(path)) throw new ArgumentException($"文件不存在：{path}");

        var st = new FileInfo(path);
        var (w, h, fmt) = ImgUtil.ReadImageInfo(path);
        return new JsonObject
        {
            ["path"] = path,
            ["name"] = Path.GetFileName(path),
            ["width"] = w,
            ["height"] = h,
            ["format"] = fmt,
            ["size"] = st.Length,
            ["mtime"] = new DateTimeOffset(st.LastWriteTimeUtc).ToUnixTimeSeconds(),
            ["folder"] = Path.GetDirectoryName(path) ?? "",
            ["note"] = notes.TryGetValue(path, out var n) ? n : "",
        };
    }
}
