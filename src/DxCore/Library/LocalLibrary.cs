using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DxCore.Library;

/// <summary>Immutable content files, followed by one atomic index commit. No network, credentials or TTL.</summary>
public sealed class LocalLibrary
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private sealed record State(int Format, List<LibraryItem> Items, List<LibraryFile> Files);
    private static readonly ConcurrentDictionary<string, object> Locks = new(StringComparer.Ordinal);
    private readonly string _root;
    private object Gate => Locks.GetOrAdd(_root, _ => new object());
    public string Root => _root;
    public LocalLibrary(string dataDir) => _root = System.IO.Path.GetFullPath(System.IO.Path.Combine(dataDir, "library"));
    private string Index => System.IO.Path.Combine(_root, "library.json");
    private State Read()
    {
        if (!File.Exists(Index) && !File.Exists(Index + ".previous")) return new(1, new(), new());
        foreach (var p in new[] { Index, Index + ".previous" })
        {
            try
            {
                if (!File.Exists(p) || new FileInfo(p).Length > 64L * 1024 * 1024) continue;
                var s = JsonSerializer.Deserialize<State>(File.ReadAllText(p), Json);
                if (s is { Format: 1, Items: not null, Files: not null }) return s;
            }
            catch (JsonException) { }
        }
        throw new InvalidDataException("本地资料索引损坏，请从备份恢复；原文件未删除");
    }
    private void Commit(State state)
    {
        Directory.CreateDirectory(_root);
        var text = JsonSerializer.Serialize(state, Json);
        if (Encoding.UTF8.GetByteCount(text) > 64 * 1024 * 1024) throw new InvalidDataException("本地索引超过 64 MB，请分库管理");
        if (File.Exists(Index))
        {
            try{var previous=File.ReadAllBytes(Index);var parsed=JsonSerializer.Deserialize<State>(previous,Json);if(parsed is{Format:1,Items:not null,Files:not null})AtomicWrite(Index+".previous",previous);}
            catch(JsonException){ /* Preserve the last valid backup when Read recovered from a damaged primary index. */ }
        }
        AtomicWrite(Index, Encoding.UTF8.GetBytes(text));
    }
    internal static void AtomicWrite(string path,byte[] data)=>AtomicFile.AtomicWrite(path,data);
    public LibraryList List(string? query = null, string? kind = null)
    {
        lock (Gate)
        {
            IEnumerable<LibraryItem> rows = Read().Items;
            if (!string.IsNullOrWhiteSpace(kind)) rows = rows.Where(x => x.Kind == kind);
            if (!string.IsNullOrWhiteSpace(query)) rows = rows.Where(x => (x.Title + "\n" + x.Body).Contains(query, StringComparison.OrdinalIgnoreCase));
            return new(rows.OrderBy(x => x.Platform).ThenBy(x => x.Title, StringComparer.CurrentCulture).ToList());
        }
    }
    public LocalDocumentView Get(string id)
    {
        lock (Gate)
        {
            var state = Read(); var item = state.Items.FirstOrDefault(x => x.Id == id) ?? throw new FileNotFoundException("本地资料不存在");
            return new(item, item.FileHash.Length > 0 ? FilePath(state, item.FileHash) : "", state.Files);
        }
    }
    public LibraryItem Save(string? id, string title, string body, string? platform = null)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Length > 255) throw new ArgumentException("标题不能为空且不能超过 255 字");
        if (Encoding.UTF8.GetByteCount(body) > 2 * 1024 * 1024) throw new ArgumentException("正文不能超过 2 MB");
        lock (Gate)
        {
            var state = Read(); var old = state.Items.FirstOrDefault(x => x.Id == id);
            if (old is not null && old.Kind != "document") throw new ArgumentException("请选择文档");
            if(old is not null&&old.Title==title.Trim()&&old.Body==body&&(platform is null||old.Platform==platform))return old;
            var f = old is not null && old.Mime.Length>0 && old.Mime!="text/markdown" ? state.Files.First(x=>x.Sha256==old.FileHash) : PutBytes(Encoding.UTF8.GetBytes(body), title + ".md", "text/markdown");
            UpsertFile(state, f);
            var item = new LibraryItem(old?.Id ?? Guid.NewGuid().ToString(), "document", title.Trim(), body, platform ?? old?.Platform ?? "common", f.Sha256, old?.SourceServer ?? "", old?.CloudId ?? "", old?.CloudRevision ?? 0, (old?.LocalRevision ?? 0) + 1, true, DateTimeOffset.UtcNow.ToString("O"),old?.OriginalName??f.Name,old?.Mime??f.Mime,old?.ConflictOf??"");
            state.Items.RemoveAll(x => x.Id == item.Id); state.Items.Add(item); Commit(state); return item;
        }
    }
    public LibraryItem AddLocalImage(string path, string? title = null, string? note = null)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("图片不存在");
        title = string.IsNullOrWhiteSpace(title) ? System.IO.Path.GetFileNameWithoutExtension(path) : title.Trim();
        note ??= "";
        if (title.Length > 255 || title.Length == 0 || note.Length > 4000) throw new ArgumentException("素材标题或备注不合规");
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        var mime = ext switch { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp", ".gif" => "image/gif", _ => throw new ArgumentException("只支持 PNG/JPEG/WebP/GIF") };
        if (new FileInfo(path).Length > 20L * 1024 * 1024) throw new ArgumentException("单张图片不能超过 20 MB");
        using(var codec=SkiaSharp.SKCodec.Create(path))
        {
            if(codec is null || codec.Info.Width<=0 || codec.Info.Height<=0 || (long)codec.Info.Width*codec.Info.Height>60_000_000)throw new ArgumentException("图片无效或超过 6000 万像素");
            mime=codec.EncodedFormat switch{SkiaSharp.SKEncodedImageFormat.Png=>"image/png",SkiaSharp.SKEncodedImageFormat.Jpeg=>"image/jpeg",SkiaSharp.SKEncodedImageFormat.Webp=>"image/webp",SkiaSharp.SKEncodedImageFormat.Gif=>"image/gif",_=>throw new ArgumentException("图片实际格式不受支持")};
        }
        lock (Gate)
        {
            var state = Read(); var f = PutFile(path, System.IO.Path.GetFileName(path), mime); UpsertFile(state, f);
            var item = new LibraryItem(Guid.NewGuid().ToString(), "asset", title, note, "common", f.Sha256, "", "", 0, 1, true, DateTimeOffset.UtcNow.ToString("O"), f.Name, mime);
            state.Items.Add(item); Commit(state); return item;
        }
    }
    public LibraryItem SaveAsset(string id, string title, string note)
    {
        if(string.IsNullOrWhiteSpace(title)||title.Length>255||note.Length>4000)throw new ArgumentException("素材标题或备注不合规");
        lock(Gate){var state=Read();var at=state.Items.FindIndex(x=>x.Id==id&&x.Kind=="asset");if(at<0)throw new FileNotFoundException("素材不存在");if(state.Items[at].Title==title.Trim()&&state.Items[at].Body==note)return state.Items[at];var item=state.Items[at] with{Title=title.Trim(),Body=note,LocalRevision=state.Items[at].LocalRevision+1,Dirty=true,UpdatedAt=DateTimeOffset.UtcNow.ToString("O")};state.Items[at]=item;Commit(state);return item;}
    }
    public LibraryItem AddAttachment(string path)
    {
        if(!File.Exists(path)||new FileInfo(path).Length>100L*1024*1024)throw new ArgumentException("请选择不超过 100 MB 的文档");
        var mime=System.IO.Path.GetExtension(path).ToLowerInvariant() switch {".pdf"=>"application/pdf",".docx"=>"application/vnd.openxmlformats-officedocument.wordprocessingml.document",".xlsx"=>"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",".pptx"=>"application/vnd.openxmlformats-officedocument.presentationml.presentation",_=>throw new ArgumentException("支持 PDF、DOCX、XLSX、PPTX")};
        lock(Gate){var state=Read();var f=PutFile(path,System.IO.Path.GetFileName(path),mime);UpsertFile(state,f);var item=new LibraryItem(Guid.NewGuid().ToString(),"document",System.IO.Path.GetFileNameWithoutExtension(path),"","common",f.Sha256,"","",0,1,true,DateTimeOffset.UtcNow.ToString("O"),f.Name,mime);state.Items.Add(item);Commit(state);return item;}
    }
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static string Extension(string name)
    {
        var ext = System.IO.Path.GetExtension(name).ToLowerInvariant();
        return Regex.IsMatch(ext, @"^\.[a-z0-9]{1,10}$") ? ext : ".bin";
    }
    private LibraryFile PutBytes(byte[] bytes, string name, string mime)
    {
        var hash = Hash(bytes); var rel = "files/" + hash + Extension(name); var path = Resolve(rel);
        if (!FileMatches(path,hash,bytes.LongLength)) AtomicWrite(path, bytes);
        return new(hash, rel, bytes.LongLength, mime, name);
    }
    public LibraryFile PutFile(string input, string name, string mime, string source = "", string remoteId = "", string? expectedHash = null, long? expectedSize = null)
    {
        using var data = File.OpenRead(input); var hash = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        if (expectedHash is not null && !string.Equals(hash, expectedHash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("文件校验失败：" + name);
        if (expectedSize is not null && data.Length != expectedSize) throw new InvalidDataException("文件大小不符：" + name);
        var rel = "files/" + hash + Extension(name); var path = Resolve(rel);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        if (!FileMatches(path,hash,data.Length))
        {
            var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { data.Position = 0; using (var dest = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write)) { data.CopyTo(dest); dest.Flush(true); } File.Move(tmp, path, true); }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
        return new(hash, rel, data.Length, mime, name, source, remoteId);
    }
    private static bool FileMatches(string path,string hash,long size)
    {
        if(!File.Exists(path)||new FileInfo(path).Length!=size)return false;using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream)).Equals(hash,StringComparison.OrdinalIgnoreCase);
    }
    public string Resolve(string relative)
    {
        var p = System.IO.Path.GetFullPath(System.IO.Path.Combine(_root, relative));
        if (!p.StartsWith(_root + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new InvalidDataException("非法本地资源路径");
        return p;
    }
    private string FilePath(State state, string hash) => Resolve(state.Files.FirstOrDefault(x => x.Sha256 == hash)?.Path ?? throw new FileNotFoundException("资料文件索引缺失"));
    private static void UpsertFile(State state, LibraryFile f) { if (!state.Files.Any(x => x.Sha256 == f.Sha256 && x.SourceServer == f.SourceServer && x.RemoteId == f.RemoteId)) state.Files.Add(f); }
    public string Export(string target)
    {
        target = System.IO.Path.GetFullPath(target); if (File.Exists(target)) throw new IOException("目标文件已存在，请选择新文件名");
        State s; lock (Gate) s = Read();
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create)) { var entry = zip.CreateEntry("library.json"); using (var w = new StreamWriter(entry.Open(), new UTF8Encoding(false))) w.Write(JsonSerializer.Serialize(s, Json)); foreach (var f in s.Files.DistinctBy(x => x.Path)) zip.CreateEntryFromFile(Resolve(f.Path), f.Path, CompressionLevel.Fastest); } File.Move(temp, target); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return target;
        }
    }
    public LibraryOperationResult Import(string archive)
    {
        using var zip = ZipFile.OpenRead(archive); if (zip.Entries.Count > 20001) throw new InvalidDataException("资料包文件过多");
        var entry = zip.GetEntry("library.json") ?? throw new InvalidDataException("资料包缺少清单"); if (entry.Length > 64L * 1024 * 1024) throw new InvalidDataException("清单过大");
        State imported;using(var metadata=new MemoryStream()){using(var stream=entry.Open())CopyLimited(stream,metadata,entry.Length);imported=JsonSerializer.Deserialize<State>(metadata.GetBuffer().AsSpan(0,(int)metadata.Length),Json)??throw new InvalidDataException("清单无效");}
        if (imported.Format != 1 || imported.Items is null || imported.Files is null) throw new InvalidDataException("资料包版本不支持");
        long total = 0; var valid = new List<LibraryFile>();
        foreach (var f in imported.Files.DistinctBy(x => x.Path))
        {
            if (!Regex.IsMatch(f.Path, @"^files/[a-f0-9]{64}\.[a-z0-9]{1,10}$") || !Regex.IsMatch(f.Sha256, "^[a-f0-9]{64}$")) throw new InvalidDataException("资料包路径非法");
            var e = zip.GetEntry(f.Path) ?? throw new InvalidDataException("资料包缺少文件");
            if (((e.ExternalAttributes >> 16) & 0xF000) == 0xA000 || e.Length != f.Size || e.Length < 0 || e.Length > 100L * 1024 * 1024) throw new InvalidDataException("资料包文件不合规");
            total = checked(total + e.Length); if (total > 10L * 1024 * 1024 * 1024) throw new InvalidDataException("资料包解压总量超限");
            var temp = Resolve("staging/" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(System.IO.Path.GetDirectoryName(temp)!);
            try { using (var source = e.Open()) using (var dest = File.Create(temp)) CopyLimited(source,dest,f.Size); var saved = PutFile(temp, f.Name, f.Mime, f.SourceServer, f.RemoteId, f.Sha256, f.Size); valid.Add(saved); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        lock (Gate)
        {
            var state = Read(); foreach (var f in valid) UpsertFile(state, f);
            if(imported.Items.Count>20000 || imported.Items.Select(x=>x.Id).Distinct().Count()!=imported.Items.Count)throw new InvalidDataException("资料记录过多或标识重复");
            var idMap=imported.Items.ToDictionary(x=>x.Id,x=>state.Items.Any(y=>y.Id==x.Id)?Guid.NewGuid().ToString():x.Id);
            foreach (var item in imported.Items)
            {
                if (!Guid.TryParse(item.Id,out _) || item.Kind is not ("document" or "asset") || string.IsNullOrWhiteSpace(item.Title) || item.Title.Length>255 || item.Body is null || Encoding.UTF8.GetByteCount(item.Body)>2*1024*1024 || !valid.Any(x => x.Sha256 == item.FileHash)) throw new InvalidDataException("资料记录不完整");
                var body=MarkdownReferences.Rewrite(item.Body,target=>{var parts=target.Split('#',2);return parts[0].StartsWith("library-doc:",StringComparison.Ordinal)&&idMap.TryGetValue(parts[0][12..],out var mapped)?"library-doc:"+mapped+(parts.Length>1?"#"+parts[1]:""):target;});
                var hash=item.FileHash;
                if(item.Kind=="document" && item.Mime is "" or "text/markdown") {var file=PutBytes(Encoding.UTF8.GetBytes(body),item.Title+".md","text/markdown");UpsertFile(state,file);hash=file.Sha256;}
                state.Items.Add(item with { Id = idMap[item.Id], Body=body, FileHash=hash, Dirty = true });
            }
            Commit(state); return new(true, "资料包已导入，可离线使用", imported.Items.Count(x => x.Kind == "document"), imported.Items.Count(x => x.Kind == "asset"));
        }
    }
    internal static void CopyLimited(Stream input,Stream output,long expected)
    {
        var buffer=new byte[65536];long copied=0;while(true){var read=input.Read(buffer,0,(int)Math.Min(buffer.Length,expected-copied+1));if(read==0)break;copied=checked(copied+read);if(copied>expected)throw new InvalidDataException("资料包实际解压大小超过清单");output.Write(buffer,0,read);}if(copied!=expected)throw new InvalidDataException("资料包文件不完整");
    }
}
