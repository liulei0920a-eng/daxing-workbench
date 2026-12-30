using System.Text.Json;
using System.Text.Json.Nodes;

namespace DxCore.Market;

public sealed record RecordRequest(string Id,string Digest,string Operation,string? Input=null);
public sealed record FormRecord(DateTimeOffset Created,string Version,string Digest,string Input,string[] Lines);
public sealed record FormHistory(FormRecord[] Rows,int Format=1,FormRecord[]? Defaults=null);
internal sealed record BackupTool(Package Package,FormHistory? History);
internal sealed record LayoutSnapshot(string[] Cards,string[] Pins,string? DefaultOpen=null);
internal sealed record PluginSnapshot(BackupTool[] Personal,LayoutSnapshot? Layout,string[] Installed,int Format=1);
internal sealed record PluginRestorePreview(string Message,int PluginAdded,int PluginSkipped,int PluginConflicts,
    int RecordAdded,int RecordSkipped,int RecordConflicts);

internal sealed partial class MarketStore
{
    private string DataPath(string key)=>Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(_path)!)!,"plugin-data",Hash(key)+".json");
    private const int DataQuota=1024*1024;
    private static void ValidateHistory(FormHistory data)
    {
        if(data==null || data.Format!=1 || data.Rows is not {Length:<=200} || data.Defaults is {Length:>2} ||
            data.Rows.Concat(data.Defaults??[]).Any(r=>r==null ||
            r.Input is not {Length:>0 and <=32000} || r.Version is not {Length:>0 and <=17} || r.Digest is not {Length:64} ||
            r.Lines is not {Length:>0 and <=256} || r.Lines.Any(l=>l==null||l.Length>512)) ||
            JsonSerializer.SerializeToUtf8Bytes(data,Json).Length>DataQuota)
            throw new InvalidDataException("插件记录格式无效或超出 1 MB 配额");
        foreach(var row in data.Rows.Concat(data.Defaults??[]))
        {
            try
            {
                var inputs=JsonSerializer.Deserialize<Dictionary<string,string>>(row.Input,Package.Strict);
                if(inputs is not {Count:>0 and <=32} || inputs.Any(kv=>kv.Key.Length>31 || kv.Value is null || kv.Value.Length>4000))
                    throw new InvalidDataException("历史输入数据无效");
            }
            catch(JsonException) { throw new InvalidDataException("历史输入数据损坏，请检查该插件的记录文件"); }
        }
    }

    private FormHistory History(string key)
    {
        var file=new FileInfo(DataPath(key));
        if(!file.Exists)return new([]);
        if(file.Length>DataQuota || file.LinkTarget!=null) throw new InvalidDataException("插件记录文件无效");
        var result=JsonSerializer.Deserialize<FormHistory>(File.ReadAllBytes(file.FullName),Package.Strict)!;
        ValidateHistory(result);
        return result;
    }

    private Package RequireForm(string key,string digest)
    {
        AllowPersonal();
        var p = key.StartsWith(Local,StringComparison.Ordinal) ? PersonalPackage(key,digest) :
            _state.Installed.TryGetValue(key,out var item) && item.Enabled && item.Digest==digest && !Revoked(digest)
            ? _packages[digest] : throw new ArgumentException("插件未启用或版本已变化");
        if(p.Form==null) throw new ArgumentException("仅适用于表单插件");
        return p;
    }

    internal void CheckForm(string key,string digest,bool includeCost,bool addProduct=false)
    {
        lock (_gate)
        {
            var fields=RequireForm(key,digest).Form!.Fields;
            bool matches=includeCost
                ? fields.Any(f=>f.Key is "cost" or "shipping" or "packing" && f.Type is "money" or "number")
                : fields.Any(f=>f.Type=="text" && (f.Key=="product" || !addProduct && f.Key=="sku"));
            if(!matches)throw new ArgumentException("此表单未声明对应的商品或成本字段");
        }
    }

    internal FormHistory Records(RecordRequest request,Job job)
    {
        lock (_gate)
        {
            job.Check();
            var p=RequireForm(request.Id,request.Digest);
            var path=DataPath(request.Id);
            if(request.Operation=="clear")
            {
                File.Delete(path);
                return new([]);
            }
            var data=History(request.Id);
            if(request.Operation=="list")return data;
            if(request.Operation is not ("save" or "defaults") || request.Input==null) throw new ArgumentException("请选择记录操作");
            if(request.Operation=="save" && data.Rows.Length>=200)throw new ArgumentException("已达到 200 条，请导出后清空记录");
            var lines=p.Run(new(request.Id,request.Digest,request.Input),job).Lines;
            var row=new FormRecord(DateTimeOffset.UtcNow,p.Version,request.Digest,request.Input,lines);
            // Remember inputs only on explicit request. The previous digest can still use its own preset after rollback.
            var updated=request.Operation=="defaults"
                ? data with {Defaults=[row,..(data.Defaults??[]).Where(d=>d.Digest!=request.Digest).Take(1)]}
                : data with {Rows=[row,..data.Rows]};
            ValidateHistory(updated);
            job.Check();
            AtomicFile.AtomicWrite(path,JsonSerializer.SerializeToUtf8Bytes(updated,Json));
            return updated;
        }
    }

    private string LayoutPath=>Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(_path)!)!,"ui_tools.json");
    private LayoutSnapshot? ReadLayout()
    {
        var f=new FileInfo(LayoutPath);
        if(!f.Exists)return null;
        if(f.Length>262144 || f.LinkTarget!=null)throw new InvalidDataException("菜单布局文件无效");
        var layout=JsonSerializer.Deserialize<LayoutSnapshot>(File.ReadAllBytes(LayoutPath));
        if(layout is null || layout.Cards is null || layout.Pins is null)throw new InvalidDataException("菜单布局文件无效");
        return layout;
    }

    internal PluginSnapshot CapturePlugins(bool packages,bool layout,bool records)
    {
        lock(_gate)
        {
            AllowPersonal();
            // 记录依赖插件清单来校验表单字段，因此只选记录时也要把个人插件清单带进快照；
            // 恢复时由 packages 参数决定是否安装清单。
            var selected=(packages||records)?_personal.Where(x=>!Revoked(x.Value.Current.Digest()))
                .Select(x=>new BackupTool(x.Value.Current,records && x.Value.Current.Form!=null ? History(x.Key):null)).ToArray():[];
            return new(selected,layout?ReadLayout():null,layout?_state.Installed.Keys.ToArray():[]);
        }
    }

    private void ValidateSnapshot(PluginSnapshot snapshot,bool records)
    {
        AllowPersonal();
        if(snapshot.Format!=1 || snapshot.Personal is not {Length:<=200} || snapshot.Installed is not {Length:<=1000} ||
            snapshot.Layout is { } layout && (layout.Cards is null || layout.Pins is null) ||
            snapshot.Personal.Select(x=>x.Package.Id).Distinct().Count()!=snapshot.Personal.Length)
            throw new InvalidDataException("不支持的插件备份");
        foreach(var tool in snapshot.Personal)
        {
            tool.Package.Validate(true);
            if(records && tool.History!=null) ValidateHistory(tool.History);
        }
    }

    private sealed record PersonalWrite(string Key,Personal Item,byte[] Bytes);
    private sealed record DataWrite(string Path,byte[] Bytes);
    private sealed record RestorePlan(PluginRestorePreview Preview,List<PersonalWrite> PersonalWrites,
        List<DataWrite> DataWrites,byte[]? LayoutBytes);

    private static bool SameRecord(FormRecord a,FormRecord b)=>
        a.Created==b.Created && a.Version==b.Version && a.Digest==b.Digest &&
        a.Input==b.Input && a.Lines.SequenceEqual(b.Lines);

    private static int RecordCount(FormHistory history)=>history.Rows.Length+(history.Defaults?.Length??0);

    private RestorePlan BuildRestorePlan(PluginSnapshot snapshot,bool packages,bool layout,bool records)
    {
        ValidateSnapshot(snapshot,records);
        int pluginAdded=0,pluginSkipped=0,pluginConflicts=0,recordAdded=0,recordSkipped=0,recordConflicts=0;
        var personalWrites=new List<PersonalWrite>();
        var dataWrites=new List<DataWrite>();
        var plannedPersonal=new HashSet<string>(StringComparer.Ordinal);
        foreach(var tool in snapshot.Personal)
        {
            var digest=tool.Package.Digest();
            var key=Local+tool.Package.Id;
            var revoked=Revoked(digest);
            var exists=_personal.TryGetValue(key,out var installed);
            if(!packages || revoked)
            {
                pluginSkipped++;
                continue;
            }
            if(exists)
            {
                if(installed!.Current.Digest()==digest)pluginSkipped++;
                else pluginConflicts++;
                continue;
            }
            if(_personal.Count+personalWrites.Count>=200)
                throw new InvalidDataException("恢复后个人插件数量超过上限");
            var item=new Personal(tool.Package,false);
            personalWrites.Add(new(key,item,System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(item,Package.Strict)));
            plannedPersonal.Add(key);
            pluginAdded++;
        }

        if(records)
        {
            foreach(var tool in snapshot.Personal)
            {
                if(tool.History==null)continue;
                var total=RecordCount(tool.History);
                var key=Local+tool.Package.Id;
                var revoked=Revoked(tool.Package.Digest());
                var available=_personal.ContainsKey(key)||plannedPersonal.Contains(key);
                if(revoked || !available)
                {
                    recordSkipped+=total;
                    continue;
                }
                FormHistory? existing=null;
                var path=DataPath(key);
                if(File.Exists(path))
                {
                    try { existing=History(key); }
                    catch(Exception ex) when(ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
                    {
                        recordConflicts+=total;
                        continue;
                    }
                }
                if(existing==null)
                {
                    dataWrites.Add(new(path,JsonSerializer.SerializeToUtf8Bytes(tool.History,Json)));
                    recordAdded+=total;
                    continue;
                }

                var rows=existing.Rows.ToList();
                var defaults=(existing.Defaults??[]).ToList();
                var changed=false;
                foreach(var row in tool.History.Rows)
                {
                    if(rows.Any(old=>SameRecord(old,row))){recordSkipped++;continue;}
                    if(rows.Any(old=>old.Created==row.Created && old.Digest==row.Digest)){recordConflicts++;continue;}
                    if(rows.Count>=200){recordSkipped++;continue;}
                    rows.Add(row);recordAdded++;changed=true;
                }
                foreach(var preset in tool.History.Defaults??[])
                {
                    var same=defaults.FirstOrDefault(old=>old.Digest==preset.Digest);
                    if(same!=null)
                    {
                        if(SameRecord(same,preset))recordSkipped++;
                        else recordConflicts++;
                        continue;
                    }
                    if(defaults.Count>=2){recordSkipped++;continue;}
                    defaults.Add(preset);recordAdded++;changed=true;
                }
                if(changed)
                {
                    var merged=existing with {Rows=rows.ToArray(),Defaults=defaults.ToArray()};
                    ValidateHistory(merged);
                    dataWrites.Add(new(path,JsonSerializer.SerializeToUtf8Bytes(merged,Json)));
                }
            }
        }

        byte[]? layoutBytes=null;
        if(layout && snapshot.Layout is { } incoming)
        {
            var prior=ReadLayout();
            string[] Merge(string[] source,string[]? old)=>source.Where(k=>k!=null &&
                (Package.ValidId(k) || k.StartsWith(Local,StringComparison.Ordinal) && Package.ValidId(k[Local.Length..])))
                .Concat(old??[]).Distinct().Take(1500).ToArray();
            static string? ValidDefault(string? id)
            {
                var value=id?.Trim();
                return !string.IsNullOrEmpty(value) && (Package.ValidId(value) ||
                    value.StartsWith(Local,StringComparison.Ordinal) && Package.ValidId(value[Local.Length..])) ? value : null;
            }
            var defaultOpen=ValidDefault(incoming.DefaultOpen) ?? ValidDefault(prior?.DefaultOpen);
            var target=new LayoutSnapshot(Merge(incoming.Cards,prior?.Cards),Merge(incoming.Pins,prior?.Pins),defaultOpen);
            layoutBytes=JsonSerializer.SerializeToUtf8Bytes(target);
            if(File.Exists(LayoutPath) && File.ReadAllBytes(LayoutPath).AsSpan().SequenceEqual(layoutBytes))
                layoutBytes=null;
        }

        var preview=new PluginRestorePreview("",pluginAdded,pluginSkipped,pluginConflicts,
            recordAdded,recordSkipped,recordConflicts);
        var missing=layout?snapshot.Installed.Where(id=>!_state.Installed.ContainsKey(id)).ToArray():[];
        var message=$"将恢复 {pluginAdded} 个个人插件（默认停用），跳过 {pluginSkipped} 个，冲突 {pluginConflicts} 个；"+
            $"记录与预设新增 {recordAdded} 条，跳过 {recordSkipped} 条，冲突 {recordConflicts} 条。"+
            (records?" 已有插件和本机记录不会被覆盖，只补回缺失项，冲突项保留本机数据。":"")+
            (layout?$"合并菜单顺序。需从市场重新安装 {missing.Length} 个工具 {string.Join("、",missing.Take(6))}。":"");
        return new(preview with {Message=message},personalWrites,dataWrites,layoutBytes);
    }

    internal PluginRestorePreview PreviewPlugins(PluginSnapshot snapshot,bool packages,bool layout,bool records)
    {
        lock(_gate) return BuildRestorePlan(snapshot,packages,layout,records).Preview;
    }

    internal void RestorePlugins(PluginSnapshot snapshot,bool packages,bool layout,bool records,Job job)
    {
        lock(_gate)
        {
            var plan=BuildRestorePlan(snapshot,packages,layout,records);
            var originals=new Dictionary<string,byte[]?>(StringComparer.OrdinalIgnoreCase);
            foreach(var write in plan.DataWrites) originals[write.Path]=File.Exists(write.Path)?File.ReadAllBytes(write.Path):null;
            if(plan.LayoutBytes!=null) originals[LayoutPath]=File.Exists(LayoutPath)?File.ReadAllBytes(LayoutPath):null;
            var changedPersonal=new List<string>();
            try
            {
                foreach(var write in plan.DataWrites)
                {
                    job.Check();
                    AtomicFile.AtomicWrite(write.Path,write.Bytes);
                }
                if(plan.LayoutBytes!=null)
                {
                    job.Check();
                    AtomicFile.AtomicWrite(LayoutPath,plan.LayoutBytes);
                }
                foreach(var write in plan.PersonalWrites)
                {
                    job.Check();
                    AtomicFile.AtomicWrite(PersonalPath(write.Key),write.Bytes);
                    _personal[write.Key]=write.Item;
                    changedPersonal.Add(write.Key);
                }
            }
            catch
            {
                foreach(var key in changedPersonal)
                {
                    _personal.Remove(key);
                    try { File.Delete(PersonalPath(key)); } catch { /* 回滚时尽量清理新写入文件 */ }
                }
                foreach(var (path,bytes) in originals)
                {
                    try
                    {
                        if(bytes!=null)AtomicFile.AtomicWrite(path,bytes);
                        else if(File.Exists(path))File.Delete(path);
                    }
                    catch { /* 回滚继续恢复其它文件 */ }
                }
                throw;
            }
        }
    }
}
