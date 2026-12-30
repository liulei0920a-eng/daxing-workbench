using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Market;

internal sealed record Installed(string Digest, bool Enabled, string? Previous = null);
internal sealed record State(Dictionary<string,Installed> Installed, Envelope? Catalog = null,
    Dictionary<string,Envelope>? History = null, bool Migration = false, bool DefaultsReset = false);

internal sealed partial class MarketStore
{
    private static readonly Lazy<MarketStore> Instance = new(()=>new(Store.AppDir(), ReadKey()));
    internal static MarketStore Current => Instance.Value;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // 官方早期自带的四个 API 1 小工具及社区同名的两个标题检查小工具已下架；旧安装记录与缓存目录中即使仍带有这些 ID，也不再展示或启用。
    private static readonly HashSet<string> RetiredBuiltins = new(StringComparer.Ordinal)
    {
        "daxing.image-inspector", "daxing.quote", "daxing.title-check", "daxing.word-count",
        "duolexing.short-title", "duolexing.social-title", "daxing.checkin"
    };
    private readonly object _gate = new();
    private string _path;
    internal void Relocate(string root) { lock (_gate) _path=Path.Combine(root,"extensions",Path.GetFileName(_path)); }
    private string NextStatePath=>Path.ChangeExtension(_path,"v2.json");
    private readonly string _key;
    private readonly Dictionary<string,Package> _builtins = new();
    private Dictionary<string,Package> _packages = new();
    private State _state = new(new());
    private Feed? _feed;
    private Dictionary<string,string?> _origins=new();
    private string _message = "";
    private bool _broken;
    private readonly bool _safe = Environment.GetEnvironmentVariable("DXB_SAFE_MODE")=="1";
    private static string ReadKey()
    {
        using var stream = typeof(MarketStore).Assembly.GetManifestResourceStream("market.trust");
        return stream == null ? "" : new StreamReader(stream).ReadToEnd();
    }

    internal MarketStore(string root, string key)
    {
        _key = key;
        _path = Path.Combine(root,"extensions",NativeTools.Bundled?"state.json":"minimal.json");
        if(File.Exists(NextStatePath) || File.Exists(NextStatePath+".bak")) _path=NextStatePath;
        var assembly = typeof(MarketStore).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n=>n.StartsWith("market.daxing.")))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            var p = JsonSerializer.Deserialize<Package>(stream,Package.Strict)!;
            p.Validate(false);
            _builtins.Add(p.Id,p);
        }
        if (NativeTools.Bundled) foreach (var p in NativeTools.Packages) _builtins.Add(p.Id,p);
        try
        {
            if (!File.Exists(_path) && File.Exists(_path+".bak"))throw new InvalidDataException("主记录丢失");
            if (!File.Exists(_path))
            {
                var isFullTest=root==Environment.GetEnvironmentVariable("DXB_DATA_DIR") &&
                    Environment.GetEnvironmentVariable("DXB_TEST_FULL")=="1" &&
                    Environment.GetEnvironmentVariable("DXB_SCHEDULER_TEST")=="1";
                bool legacy = NativeTools.Bundled && (File.Exists(Path.Combine(root,"config.json")) ||
                    File.Exists(Path.Combine(root,"ui_menu.json")) || isFullTest);
                var state = new State(new(),Migration:legacy&&!isFullTest,DefaultsReset:true);
                // 仅自动化测试进程（DXB_TEST_FULL）模拟完整工作区；真实用户与新环境默认全部未安装。
                if (isFullTest)
                    foreach (var p in _builtins.Values.Where(p=>p.Native()))
                        state.Installed.Add(p.Id,new(p.Digest(),true));
                Commit(state);
            }
            else
            {
                var current=File.ReadAllBytes(_path);
                Load(JsonSerializer.Deserialize<State>(current,Json)!);
                if(!_state.DefaultsReset)
                {
                    // 一次性把旧安装记录里的官方原生模块全部重置为未安装；个人/社区插件和业务数据保持不变。
                    var nativeIds=NativeTools.All.Select(e=>"daxing."+e.Key).ToHashSet(StringComparer.Ordinal);
                    var kept=_state.Installed.Where(pair=>!nativeIds.Contains(pair.Key))
                        .ToDictionary(pair=>pair.Key,pair=>pair.Value);
                    Commit(_state with { Installed=kept, Migration=true, DefaultsReset=true });
                    current=File.ReadAllBytes(_path);
                }
                try
                {
                    var latest=_path+".bak";
                    var valid=false;
                    if(File.Exists(latest))
                    {
                        try { Inspect(JsonSerializer.Deserialize<State>(File.ReadAllBytes(latest),Json) ?? throw new InvalidDataException()); valid=true; }
                        catch { /* 旧备份无效，下面用当前已校验记录重建 */ }
                    }
                    if(!valid)
                    {
                        AtomicFile.AtomicWrite(latest,current);
                        Inspect(JsonSerializer.Deserialize<State>(File.ReadAllBytes(latest),Json) ?? throw new InvalidDataException());
                    }
                }
                catch(Exception backupError) when(backupError is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    _warnings.Add("无法备份安装记录，暂时只能依赖当前文件。");
                }
            }
            try { LoadPersonal(); }
            catch (Exception ex) when(ex is IOException or UnauthorizedAccessException) { _warnings.Add("无法读取个人插件目录。"); }
        }
        catch (Exception ex)
        {
            _broken=true;
            _state=new(new());
            _packages=_builtins.Values.ToDictionary(p=>p.Digest());
            _feed=null;
            var backups=FindBackups();
            _message=backups.Count==0
                ? "安装记录异常，已安全启动。未找到可恢复的备份。"+ex.Message
                : $"安装记录异常，已安全启动。可恢复版本：{string.Join("、",backups.Select(b=>$"{b.Modified.ToLocalTime():MM-dd HH:mm}（已装 {b.Installed} 个{(b.Revision>0?$" · 目录 #{b.Revision}":"")}）"))}。";
        }
    }

    private (State State, Feed? Feed, Dictionary<string,string?> Origins, Dictionary<string,Package> Packages) Inspect(State state)
    {
        if(state.Installed==null)throw new InvalidDataException("插件清单为空");
        var packages = _builtins.Values.ToDictionary(p=>p.Digest());
        var feed = state.Catalog==null ? null : Feed.Verify(state.Catalog,_key);
        var origins=new Dictionary<string,string?>();
        void Add(Feed source)
        {
            foreach (var p in source.Packages)
            {
                var digest=p.Digest();
                packages[digest]=p;
                origins[digest]=source.Origin;
            }
        }
        foreach (var env in state.History?.Values ?? Enumerable.Empty<Envelope>()) Add(Feed.Verify(env,_key));
        if (feed!=null) Add(feed);
        foreach (var (id,entry) in state.Installed.ToArray())
        {
            // Bundled tools follow host upgrades. Community packages must remain
            // traceable to their exact signed edition, including the rollback copy.
            if (_builtins.TryGetValue(id,out var local))
                state.Installed[id]=new(local.Digest(),entry.Enabled);
            else if (RetiredBuiltins.Contains(id))
                state.Installed.Remove(id);
            else if (!packages.TryGetValue(entry.Digest,out var current) || current.Id!=id ||
                entry.Previous!=null && (!packages.TryGetValue(entry.Previous,out var previous) || previous.Id!=id))
                throw new InvalidDataException("插件来源不匹配");
        }
        return (state,feed,origins,packages);
    }

    private void Load(State state)
    {
        var inspected=Inspect(state);
        _state=inspected.State;
        _feed=inspected.Feed;
        _origins=inspected.Origins;
        _packages=inspected.Packages;
    }

    private List<(string Path, DateTime Modified, int Installed, long Revision)> FindBackups()
    {
        var found=new List<(string,DateTime,int,long)>();
        foreach (var suffix in new[]{".bak",".bak.1"})
        {
            var path=_path+suffix;
            if(!File.Exists(path))continue;
            try
            {
                var bytes=File.ReadAllBytes(path);
                if(bytes.Length>4*1024*1024)continue;
                var state=JsonSerializer.Deserialize<State>(bytes,Json) ?? throw new InvalidDataException();
                var verified=Inspect(state);
                found.Add((path,File.GetLastWriteTimeUtc(path),verified.State.Installed.Count,verified.Feed?.Revision??0));
            }
            catch { /* 损坏的旧备份跳过，不阻止恢复其它版本 */ }
        }
        return found.OrderByDescending(x=>x.Item2).ToList();
    }

    private void Commit(State next)
    {
        var old=_state;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp=_path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            Load(next);
            using (var file = new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                JsonSerializer.Serialize(file,next,Json);
                file.Flush(true);
            }
            // 校验写到临时文件的内容，再原子替换主记录。
            var written=File.ReadAllBytes(tmp);
            var writtenState=JsonSerializer.Deserialize<State>(written,Json) ?? throw new InvalidDataException("安装记录序列化失败");
            Load(writtenState);
            File.Move(tmp,_path,true);

            var persisted=File.ReadAllBytes(_path);
            var persistedState=JsonSerializer.Deserialize<State>(persisted,Json) ?? throw new InvalidDataException("安装记录写入校验失败");
            Load(persistedState);

            // .bak 始终是最近一次成功写入的最新状态；旧的 .bak 轮换为 .bak.1。
            // 首次写入也会落一份校验过的备份，损坏主记录后可以立即恢复最新安装状态。
            var latest=_path+".bak";
            if(File.Exists(latest))
            {
                try
                {
                    var oldBackup=File.ReadAllBytes(latest);
                    Inspect(JsonSerializer.Deserialize<State>(oldBackup,Json) ?? throw new InvalidDataException());
                    AtomicFile.AtomicWrite(latest+".1",oldBackup);
                }
                catch { /* 无效旧备份不参与轮换 */ }
            }
            AtomicFile.AtomicWrite(latest,persisted);
            var backup=File.ReadAllBytes(latest);
            Inspect(JsonSerializer.Deserialize<State>(backup,Json) ?? throw new InvalidDataException("安装记录备份校验失败"));
        }
        catch { Load(old); throw; }
        finally { File.Delete(tmp); }
    }

    private bool Revoked(string digest) => _feed?.Revoked.Contains(digest)==true;
    internal bool Enabled(string key)
    {
        lock (_gate) return !_safe && !_broken && _state.Installed.TryGetValue("daxing."+key,out var e)
            && e.Enabled && !Revoked(e.Digest);
    }

    private IEnumerable<Package> Available() => _builtins.Values.Concat(_feed?.Packages ?? []).Where(p => !RetiredBuiltins.Contains(p.Id));
    internal MarketView List()
    {
        lock (_gate)
        {
            var available=Available().ToDictionary(p=>p.Id);
            var items = new List<MarketItem>();
            foreach (var id in available.Keys.Union(_state.Installed.Keys))
            {
                var offered=available.GetValueOrDefault(id);
                var record=_state.Installed.GetValueOrDefault(id);
                var p=record==null ? offered! : _packages[record.Digest];
                if (p.Native()) p=p with { Version=NativePackage.Running(id[7..]) };
                var update=record!=null && offered!=null && !Revoked(offered.Digest()) &&
                    Version.Parse(offered.Version)>Version.Parse(p.Version) ? offered.Version : null;
                var previous=record?.Previous is { } prev && !Revoked(prev) ? _packages[prev].Version : null;
                var revoked=Revoked(p.Digest());
                if (p.Native() && NativePackage.CanReset(id[7..])) previous="上次可用版";
                items.Add(new(p,p.Digest(),record!=null,record?.Enabled==true && !_safe && !revoked,update,previous,revoked,_origins.GetValueOrDefault(p.Digest())));
            }
            items.AddRange(PersonalItems());
            var msg=_message+NativePackage.Message + string.Join(" ",_warnings.Take(3));
            if (_safe) msg="已跳过所有插件，退出安全模式后重启即可恢复。";
            else if (!_broken && _feed?.Expires<=DateTimeOffset.UtcNow) msg="缓存目录已过期，请先刷新。已安装工具仍可用。";
            return new(items.OrderBy(x=>x.Package.Native()).ThenBy(x=>x.Package.Name).ToArray(),
                msg,_state.Migration,_safe||_broken,_feed?.Revision??0,_feed?.Expires.ToString("u"));
        }
    }

    private static string PermissionText(Package target) => target.Permission switch
        {
            "images.metadata.selected"=>"只读所选图片的文件名和尺寸",
            "text.input"=>"仅处理输入文本",
            "form.input"=>"只处理手工输入或你主动选取的表单数据，不执行脚本。",
            "numbers.input"=>"仅处理输入数字",
            "host.full"=>"官方原生功能，权限与工作台相同",
            _=>throw new InvalidOperationException()
        };

    private (MarketPlan Plan,Package Target) Prepare(string id,string op)
    {
        if (_broken || _safe) throw new InvalidOperationException("安全模式下不可变更插件");
        var installed=_state.Installed.GetValueOrDefault(id);
        var current=installed==null ? null : _packages[installed.Digest];
        var offered=Available().FirstOrDefault(p=>p.Id==id);
        var target=op switch
        {
            "install" when installed==null => offered,
            "update" when current!=null && offered!=null && Version.Parse(offered.Version)>Version.Parse(current.Version) => offered,
            "rollback" when current?.Native()==true && NativePackage.CanReset(id[7..]) => current,
            "rollback" when installed?.Previous!=null => _packages[installed.Previous],
            "disable" when installed?.Enabled==true => current,
            "enable" when installed?.Enabled==false => current,
            "remove" => current,
            _ => null
        } ?? throw new ArgumentException("操作不适用于当前版本，请刷新");
        if (op is not ("disable" or "remove") && Revoked(target.Digest()))
            throw new InvalidOperationException("此版本已被撤回");
        if (op is "install" or "update" && !_builtins.ContainsKey(id) && _feed?.Expires<=DateTimeOffset.UtcNow)
            throw new InvalidOperationException("目录已过期，请刷新");
        var permission = PermissionText(target);
        var note=op switch
        {
            "rollback" when target.Native()=>"回退至上次可用版本或内置版本，重启工作台后生效。",
            "remove"=>"移除入口与授权，保留全部业务数据和设置。",
            "disable"=>"暂停使用，保留数据和设置。",
            _=>permission+(current!=null && current.Permission!=target.Permission ? "\n本次权限有变化，确认后才会生效。":"")
        };
        var ticket=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{op,installed,digest=target.Digest()})));
        if(target.Native())target=target with {Version=NativePackage.Running(id[7..])};
        return (new(ticket,$"{target.Name} v{target.Version} · {target.Author}\n{target.Description}\n{note}"),target);
    }

    internal MarketPlan Plan(MarketRequest req)
    {
        lock (_gate) return req.Id.StartsWith(Local,StringComparison.Ordinal) ? PersonalPlan(req.Id,req.Operation).Plan : Prepare(req.Id,req.Operation).Plan;
    }

    internal MarketView Apply(MarketRequest req,Job job)
    {
        lock (_gate)
        {
            job.Check();
            if (_safe) throw new InvalidOperationException("请退出安全模式");
            if (req.Operation=="recover" && _broken)
            {
                var backups=FindBackups();
                if(backups.Count==0)throw new InvalidOperationException("未找到可恢复的备份");
                var chosen=backups[0];
                var backup=JsonSerializer.Deserialize<State>(File.ReadAllBytes(chosen.Path),Json) ?? throw new InvalidDataException("备份记录为空");
                Inspect(backup);
                if(File.Exists(_path))
                {
                    var damaged=_path+".damaged-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
                    File.Move(_path,damaged,true);
                }
                Commit(backup);
                _broken=false;
                _message=$"已从 {chosen.Modified.ToLocalTime():MM-dd HH:mm} 的备份恢复安装记录，请重启工作台。";
                return List();
            }
            if (_broken) throw new InvalidOperationException(_message);
            if (req.Operation=="acceptMigration" && _state.Migration)
            {
                Commit(_state with { Migration=false });
                return List();
            }
            if (req.Id.StartsWith(Local,StringComparison.Ordinal)) return ApplyPersonal(req);
            var (plan,p)=Prepare(req.Id,req.Operation);
            if (req.Digest!=plan.Digest) throw new ArgumentException("版本或授权发生变化，请重新确认");
            var entries=new Dictionary<string,Installed>(_state.Installed);
            var old=entries.GetValueOrDefault(req.Id);
            if (req.Operation=="remove") entries.Remove(req.Id);
            else entries[req.Id]=req.Operation switch
            {
                "disable" => old! with {Enabled=false},
                "enable" => old! with {Enabled=true},
                "update" => new(p.Digest(),old!.Enabled,old.Digest),
                "rollback" => new(p.Digest(),old!.Enabled),
                _ => new(p.Digest(),true)
            };
            job.Progress("install",1,2,"正在核验并切换版本");
            job.Check();
            var previous=_state;
            Commit(_state with { Installed=entries });
            try
            {
                if (p.Native())
                {
                    var entry=NativeTools.All.Single(e=>"daxing."+e.Key==p.Id);
                    if(req.Operation=="rollback")
                    {
                        NativePackage.Reset(entry.Key,false);
                        _message="已安排回退，请重启工作台。";
                    }
                    else if (Enabled(entry.Key))
                    {
                        NativeTools.Activate(entry);
                        if (entry.Key == "ai") NativeTools.ActivateCheckin();
                    }
                    else if (entry.Key == "ai")
                    {
                        if (!Checkin.Scheduler.DeleteTask())
                            throw new InvalidOperationException("未能移除计划任务，已保留 AI 应用");
                        ModuleHost.All.FirstOrDefault(m => m.Name == "checkin")?.Shutdown();
                    }
                    else if (entry.Key is "toolbox" or "xiumi") ModuleHost.All.FirstOrDefault(m=>m.Name==entry.Key)?.Shutdown();
                    if(req.Operation=="remove" && NativePackage.CanReset(entry.Key))NativePackage.Reset(entry.Key,true);
                }
            }
            catch {Commit(previous);throw;}
            return List();
        }
    }

    internal MarketResult Invoke(InvokeRequest req,Job job)
    {
        Package p;
        lock (_gate)
        {
            if (req.Id.StartsWith(Local,StringComparison.Ordinal)) p=PersonalPackage(req.Id,req.Digest);
            else if (_broken || _safe || !_state.Installed.TryGetValue(req.Id,out var entry) || !entry.Enabled ||
                entry.Digest!=req.Digest || Revoked(entry.Digest))
                throw new InvalidOperationException("插件未启用或版本已变更");
            else p=_packages[entry.Digest];
        }
        job.Check();
        return p.Run(req,job);
    }

    internal MarketView Refresh(string location,Job job)
    {
        if (string.IsNullOrWhiteSpace(_key)) throw new ArgumentException("此构建未配置市场公钥");
        const int max=1024*1024;
        using var http=new HttpClient(new HttpClientHandler {AllowAutoRedirect=false}) {Timeout=TimeSpan.FromSeconds(25)};
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        Stream OpenCatalog(Uri uri)
        {
            try { return http.GetStreamAsync(uri,cts.Token).GetAwaiter().GetResult(); }
            catch(HttpRequestException ex) when(ex.StatusCode==System.Net.HttpStatusCode.NotFound &&
                uri.AbsoluteUri=="https://raw.githubusercontent.com/liulei0920a-eng/workbench-market/gh-pages/catalog-v2.json")
            {
                return http.GetStreamAsync(new Uri(uri,"catalog.json"),cts.Token).GetAwaiter().GetResult();
            }
        }
        using var stream=Path.IsPathFullyQualified(location) && File.Exists(location)
            ? (Stream)File.OpenRead(location)
            : Uri.TryCreate(location,UriKind.Absolute,out var uri) && uri.Scheme=="https" && uri.UserInfo==""
                ? OpenCatalog(uri)
                : throw new ArgumentException("请选择签名目录文件或输入 HTTPS 地址");
        using var bytes=new MemoryStream();
        var buf=new byte[16384];
        int n;
        while ((n=stream.ReadAsync(buf.AsMemory(),cts.Token).AsTask().GetAwaiter().GetResult())>0)
        {
            job.Check();
            if (bytes.Length+n>max) throw new ArgumentException("市场目录超过 1 MB");
            bytes.Write(buf,0,n);
        }
        Envelope env;
        try { env=JsonSerializer.Deserialize<Envelope>(bytes.ToArray(),Package.Strict) ?? throw new JsonException(); }
        catch(JsonException){throw new ArgumentException("请选择签名目录 catalog.json 或 catalog-v2.json。个人插件请点击上方「导入插件」。");}
        var feed=Feed.Verify(env,_key);
        if (feed.Expires<=DateTimeOffset.UtcNow) throw new ArgumentException("此目录已过期");
        lock (_gate)
        {
            // Refresh only replaces immutable catalog snapshots under the market lock.
            // Unrelated running tasks need not block it. A queued invocation rechecks its digest.
            if(_feed?.Protocol>feed.Protocol)throw new InvalidOperationException("请使用新版 catalog-v2.json，不能降级市场协议");
            if (_broken || _safe || feed.Revision<(_feed?.Revision??0) ||
                feed.Revision==_feed?.Revision && feed.Protocol==_feed.Protocol && env!=_state.Catalog ||
                (_feed?.Revoked??[]).Except(feed.Revoked).Any())
                throw new InvalidOperationException("目录版本倒退、签名内容冲突或撤回记录丢失");
            if(env==_state.Catalog)return List();
            var history=new Dictionary<string,Envelope>();
            var needed=_state.Installed.Values.SelectMany(x=>new[]{x.Digest,x.Previous}).OfType<string>().ToHashSet();
            foreach (var old in (_state.History?.Values??Enumerable.Empty<Envelope>()).Append(_state.Catalog).OfType<Envelope>())
            {
                var prior=Feed.Verify(old,_key);
                if (prior.Packages.Any(p=>needed.Contains(p.Digest()) && !feed.Packages.Any(next=>next.Digest()==p.Digest())))
                {
                    history[$"{prior.Protocol}-{prior.Revision}"]=old;
                    foreach(var p in prior.Packages) needed.Remove(p.Digest());
                }
            }
            foreach (var p in feed.Packages)
                if (_packages.Values.Any(old=>old.Id==p.Id && old.Version==p.Version && old.Digest()!=p.Digest()))
                    throw new ArgumentException("不能覆盖已发布的同名版本");
            job.Check();
            var priorPath=_path;
            // Preserve the v1 file for older hosts. Do not pass it the extended feed.
            if(feed.Protocol==2 && !_path.EndsWith(".v2.json",StringComparison.Ordinal)) _path=NextStatePath;
            try { Commit(_state with {Catalog=env,History=history}); }
            catch { _path=priorPath;throw; }
            return List();
        }
    }
}

public sealed class MarketModule(ITaskRunner tasks, IConfigStore config) : IDxModule
{
    public string Name=>"market";
    public void Register(IRpcMap map)
    {
        var market=MarketStore.Current;
        map.HandleJob<RecordRequest>("plugin.records",r=>tasks.Start("market-records",j=>JsonSerializer.SerializeToNode(market.Records(r,j),RpcMap.Out)));
        map.HandleJob<AiSetupModelsRequest>("plugin.aiModels",r=>tasks.Start("plugin-ai-models",j=>AiSetupCatalog.Run(r,j,config)));
        map.Handle<DraftRequest,DraftPlan>("plugin.inspectLocal",market.Inspect);
        map.Handle<ToolRef,PluginDocument>("plugin.exportLocal",market.Export);
        map.HandleJob<DraftRequest>("plugin.previewLocal",r=>tasks.Start("market-preview",j=>JsonSerializer.SerializeToNode(market.Preview(r,j),RpcMap.Out)));
        map.HandleJob<DraftRequest>("plugin.importLocal",r=>tasks.Start("market-import",j=>JsonSerializer.SerializeToNode(market.Import(r,j),RpcMap.Out)));
        map.Handle<NativeRequest,MarketPlan>("plugin.inspectNative",NativePackage.Inspect);
        map.HandleJob<NativeRequest>("plugin.stageNative",r=>tasks.Start("market-native",j=>JsonSerializer.SerializeToNode(NativePackage.Stage(r,j),RpcMap.Out)));
        map.Handle<EmptyRequest,MarketView>("market.list",_=>market.List());
        map.Handle<MarketRequest,MarketPlan>("plugin.plan",market.Plan);
        map.HandleJob<MarketRequest>("plugin.apply",r=>tasks.Start("market-apply",j=>JsonSerializer.SerializeToNode(market.Apply(r,j),RpcMap.Out)));
        map.HandleJob<MarketSource>("market.refresh",r=>tasks.Start("market-refresh",j=>JsonSerializer.SerializeToNode(market.Refresh(r.Location,j),RpcMap.Out)));
        map.HandleJob<InvokeRequest>("plugin.invoke",r=>tasks.Start("market-invoke",j=>JsonSerializer.SerializeToNode(market.Invoke(r,j),RpcMap.Out)));
    }
}
