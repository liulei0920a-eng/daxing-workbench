using System.Text.Json.Nodes;

namespace DxCore.Gallery;

/// <summary>
/// 产品图的只读扫描与拷入。
///
/// 全是「路径进、JSON 出」的纯 IO：目录树、图片清单、批量导入。
/// 坏目录一律吞掉异常返回空结果 —— 产品图目录常挂在移动硬盘或网盘上，
/// 一个断链的根不该让整个界面报错。
/// </summary>
internal static class GalleryScan
{
    /// <summary>目录树：每个根节点带一级子目录（不做递归展开，界面按需再拉）。</summary>
    public static JsonObject Tree(List<string> roots)
    {
        var outRoots = new JsonArray();
        foreach (var r in roots)
        {
            var node = new JsonObject
            {
                ["path"] = r,
                ["name"] = DirName(r),
                ["root"] = true,
                ["count"] = CountImages(r),
                ["exists"] = Directory.Exists(r),
                ["children"] = new JsonArray(),
            };

            string[] subs;
            try
            {
                subs = Directory.GetDirectories(r)
                    .OrderBy(d => Path.GetFileName(d).ToLowerInvariant(), StringComparer.Ordinal)
                    .ToArray();
            }
            catch (Exception) { subs = Array.Empty<string>(); }

            var children = (JsonArray)node["children"]!;
            foreach (var d in subs)
            {
                children.Add(new JsonObject
                {
                    ["path"] = d,
                    ["name"] = Path.GetFileName(d),
                    ["root"] = false,
                    ["count"] = CountImages(d),
                });
            }
            outRoots.Add(node);
        }
        return new JsonObject { ["roots"] = outRoots };
    }

    /// <summary>某个文件夹下的图片清单，按文件名排序，带上备注。</summary>
    public static JsonObject Images(string folder, bool recursive, IReadOnlyDictionary<string, string> notes)
    {
        if (!Directory.Exists(folder)) throw new ArgumentException($"文件夹不存在：{folder}");

        var opt = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        List<string> files;
        try { files = Directory.GetFiles(folder, "*", opt).Where(ImgUtil.IsImage).ToList(); }
        catch (Exception) { files = new List<string>(); }
        files.Sort((a, b) => string.Compare(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase));

        var items = new JsonArray();
        foreach (var f in files)
        {
            FileInfo st;
            try { st = new FileInfo(f); }
            catch (Exception) { continue; }
            if (!st.Exists) continue;
            items.Add(new JsonObject
            {
                ["path"] = f,
                ["name"] = Path.GetFileName(f),
                ["size"] = st.Length,
                ["mtime"] = new DateTimeOffset(st.LastWriteTimeUtc).ToUnixTimeSeconds(),
                ["note"] = notes.TryGetValue(f, out var n) ? n : "",
            });
        }
        return new JsonObject { ["folder"] = folder, ["count"] = items.Count, ["items"] = items };
    }

    /// <summary>把一批文件拷进目标文件夹。重名自动加 -1/-2 后缀，单张失败不影响其余。</summary>
    public static JsonObject Import(string folder, IReadOnlyList<string> files)
    {
        if (!Directory.Exists(folder)) throw new ArgumentException("目标文件夹不存在");

        var ok = 0;
        var fail = new JsonArray();
        foreach (var f in files)
        {
            try
            {
                File.Copy(f, ImgUtil.UniquePath(folder, Path.GetFileName(f)), overwrite: false);
                ok++;
            }
            catch (Exception e) { fail.Add($"{Path.GetFileName(f)}: {e.Message}"); }
        }
        if (ok > 0) Store.Log($"[产品图] 导入 {ok} 张图片到 {folder}");
        return new JsonObject { ["ok"] = ok, ["failed"] = fail };
    }

    /// <summary>整个文件夹拷进来（只看第一层，不递归），返回成功数与总数。</summary>
    public static JsonObject ImportFolder(string folder, string source)
    {
        if (!Directory.Exists(folder)) throw new ArgumentException("目标文件夹不存在");
        if (!Directory.Exists(source)) throw new ArgumentException("源文件夹不存在");
        if (string.Equals(source, folder, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("源文件夹和目标文件夹相同");

        string[] files;
        try { files = Directory.GetFiles(source, "*", SearchOption.TopDirectoryOnly).Where(ImgUtil.IsImage).ToArray(); }
        catch (Exception) { files = Array.Empty<string>(); }

        var ok = 0;
        foreach (var f in files)
        {
            try { File.Copy(f, ImgUtil.UniquePath(folder, Path.GetFileName(f)), overwrite: false); ok++; }
            catch (Exception) { /* 单张失败不中断整批 */ }
        }
        Store.Log($"[产品图] 从 {source} 导入 {ok}/{files.Length} 张图片");
        return new JsonObject { ["ok"] = ok, ["total"] = files.Length };
    }

    /// <summary>只数当前层的图片，不含子目录（与界面上的「N 张」口径一致）。</summary>
    public static int CountImages(string folder)
    {
        try
        {
            return Directory.GetFiles(folder, "*", SearchOption.TopDirectoryOnly).Count(ImgUtil.IsImage);
        }
        catch (Exception) { return 0; }
    }

    /// <summary>取最后一段目录名；根目录（C:\ 这种）取不到就原样返回。</summary>
    public static string DirName(string path)
    {
        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrEmpty(name) ? path : name;
    }
}
