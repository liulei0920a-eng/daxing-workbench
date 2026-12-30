using System.Globalization;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

public partial class ToolPageViewModel
{
    public bool InstalledForm => UsesForm && DraftJson==null;
    public bool CanLookup => CanLookupProduct || CanLookupCost;
    public bool CanLookupProduct => InstalledForm && Fields.Any(f=>f.ProductField);
    public bool CanLookupCost => InstalledForm && Fields.Any(f=>f.CostField);
    public bool CanSaveProduct => InstalledForm && Fields.Any(f=>f.ProductField && f.Key=="product");
    public sealed record Entry(DateTimeOffset Created,string Version,string Digest,string Input,string[] Lines)
    {
        public string Time => Created.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        public string Results=>string.Join(" · ",Lines);
        public string Values=>string.Join(" · ",JsonSerializer.Deserialize<Dictionary<string,string>>(Input)!.Values);
    }

    [ObservableProperty] private Entry[] _entries=[];
    [ObservableProperty] private string _query="";
    public Entry[] Filtered => Entries.Where(x=>(x.Values+" "+x.Results).Contains(Query,StringComparison.OrdinalIgnoreCase)).ToArray();
    partial void OnEntriesChanged(Entry[] value)=>OnPropertyChanged(nameof(Filtered));
    partial void OnQueryChanged(string value)=>OnPropertyChanged(nameof(Filtered));

    [RelayCommand] private Task RecordsAsync(string operation)=>GuardAsync(async ()=>{
        if(!InstalledForm)return;
        if(operation=="clear")
        {
            var current=await Rpc.RunJobAsync("plugin.records",new{id=Card.Id,digest=Card.Digest,operation="list",input=(string?)null});
            var rowCount=current.TryGetProperty("rows",out var rows)?rows.GetArrayLength():0;
            var presetCount=current.TryGetProperty("defaults",out var presets)&&presets.ValueKind==JsonValueKind.Array?presets.GetArrayLength():0;
            if(!await Ui.ConfirmAsync("清空历史",
                $"将永久删除该插件的 {rowCount} 条计算记录、{presetCount} 条输入预设（可能包含成本与商品信息）。\n任务历史只保留状态与摘要，不含原始输入。\n删除后无法恢复，确定清空吗？","清空")) return;
        }
        if(operation=="defaults" && !await Ui.ConfirmAsync("保存输入预设","将当前输入（可能包含成本）保存在本机，仅供此插件版本使用。导出插件清单不会包含预设。"))return;
        string? input=operation is "save" or "defaults"?JsonSerializer.Serialize(Fields.ToDictionary(x=>x.Key,x=>x.Value??"")):null;
        var data=await Rpc.RunJobAsync("plugin.records",new{id=Card.Id,digest=Card.Digest,operation=operation=="loadDefaults"?"list":operation,input});
        Entries=data.GetProperty("rows").Deserialize<Entry[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))??[];
        if(operation=="defaults") {Status="已保存此版本的输入预设";return;}
        if(operation=="loadDefaults")
        {
            var presets=data.TryGetProperty("defaults",out var d) && d.ValueKind==JsonValueKind.Array ?
                d.Deserialize<Entry[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web)) : null;
            var preset=presets?.FirstOrDefault(x=>x.Digest==Card.Digest);
            if(preset==null){Status="此版本尚无输入预设";return;}
            var values=JsonSerializer.Deserialize<Dictionary<string,string>>(preset.Input)!;
            if(Fields.Any(f=>!values.ContainsKey(f.Key)))throw new InvalidDataException("预设中的字段与当前表单不符");
            foreach(var f in Fields)f.Value=values[f.Key];
            Report="";
            Status="已载入预设";
            return;
        }
        if(operation=="save") { Report=string.Join("\n",Entries[0].Lines); Query=""; }
        Status=$"已保存 {Entries.Length} 条记录";
    });

    [RelayCommand] private Task ExportRecordsAsync()=>GuardAsync(async ()=>{
        var rows=Filtered;
        if(rows.Length==0)throw new ArgumentException("请先读取记录，或调整搜索条件。");
        var path=await Ui.PickFileAsync("导出当前筛选记录",true,"计算记录.csv",("CSV",["*.csv"]));
        if(path==null)return;
        static string Cell(string s)
        {
            if (s.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@') s="'"+s;
            return "\""+s.Replace("\"","\"\"")+"\"";
        }
        await File.WriteAllLinesAsync(path,new[]{"时间,版本,输入,结果"}.Concat(rows.Select(r=>
            string.Join(",",new[]{r.Time,r.Version,r.Input,r.Results}.Select(Cell)))),new UTF8Encoding(true));
        Status="已导出 "+rows.Length+" 条记录";
    });

    [RelayCommand] private Task LookupAsync(string mode)=>GuardAsync(async ()=>{
        if (mode=="cost" ? !CanLookupCost : !CanLookupProduct)return;
        var code=await Ui.PromptAsync("从本机业务数据填入","输入 SKU 编码（需要启用业务数据）");
        if(string.IsNullOrWhiteSpace(code))return;
        var includeCost=mode=="cost";
        if(!await Ui.ConfirmAsync("仅本次使用",Card.Name+" 将读取此 SKU 的商品名称和规格"+
            (includeCost?"，以及最新生效的进货、包装和运费。":"。")+"不会授予持续读取权限。"))return;
        var result=await Rpc.CallAsync("business.lookupForTool",new{id=Card.Id,digest=Card.Digest,code,includeCost});
        var values=new Dictionary<string,string>{{"product",Str(result,"product")},{"sku",Str(result,"sku")}};
        if(includeCost)
        {
            foreach(var key in new[]{"cost","packing","shipping"})values[key]=result.GetProperty(key).GetDecimal().ToString(CultureInfo.InvariantCulture);
            if(!await Ui.ConfirmAsync("确认填入成本",$"{values["product"]} · {values["sku"]} · {Str(result,"currency")}\n进货 {values["cost"]} · 包装 {values["packing"]} · 运费 {values["shipping"]}\n不做汇率换算，请确认币种一致。"))return;
        }
        foreach(var field in Fields)
            if((field.ProductField || field.CostField) && values.TryGetValue(field.Key,out var value))field.Value=value;
        Report="";
        Status="已填入所选 SKU";
    });

    [RelayCommand] private Task SaveProductAsync()=>GuardAsync(async ()=>{
        if(!CanSaveProduct)return;
        var name=Fields.Single(f=>f.Key=="product").Value.Trim();
        if(name=="")throw new ArgumentException("请输入商品名称");
        var code=(await Ui.PromptAsync("新增商品","只写入商品编码和名称，已有编码不会覆盖。请输入商品编码。"))?.Trim();
        if(string.IsNullOrEmpty(code) || !await Ui.ConfirmAsync("确认新增商品",$"编码 {code}\n名称 {name}\n保存到本地业务库，下次同步时可能上传。","新增"))return;
        await Rpc.CallAsync("business.addForTool",new{id=Card.Id,digest=Card.Digest,code,name});
        Status="已新增商品 "+code;
    });
}
