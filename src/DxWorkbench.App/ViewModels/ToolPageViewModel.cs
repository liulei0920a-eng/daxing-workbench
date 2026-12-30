using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;

namespace DxWorkbench.App.ViewModels;

// Non-catalog tools share the same navigation shell as native pages.
public partial class ToolPageViewModel : PageViewModel
{
    public string? DraftJson { get; init; }
    public ToolCard Card { get; }
    public bool IsHelp => Card.NativeKey == "toolbox";
    public bool IsCommunity => Card.Action != "native";
    public bool UsesForm => Card.Action=="form.calculate";
    public InputField[] Fields {get;}=[];
    public bool UsesText => !UsesForm && Card.Action != "images.inspect";
    public string RunText => UsesForm ? "计算" : UsesText ? "运行" : "选择图片并检查";
    public string Hint => Card.Action switch
    {
        "price.quote" => "输入进价和毛利率，例如 60 40",
        "text.check" => "每行输入一个标题，最多 500 行",
        _ => "输入要处理的文字"
    };

    [ObservableProperty] private string _input = "";
    [ObservableProperty] private string _report = "";

    public ToolPageViewModel(Rpc rpc, ToolCard card) : base(rpc)
    {
        Card = card;
        Title = card.Name;
        Subtitle = card.Source + " · v" + card.Version;
        if (UsesForm) Fields=card.Manifest.GetProperty("form").GetProperty("fields").EnumerateArray()
            .Select(f=>new InputField(f)).ToArray();
    }

    protected override Task LoadCoreAsync() => Task.CompletedTask;

    [RelayCommand]
    private Task InvokeAsync() => GuardAsync(async () =>
    {
        if (!IsCommunity) return;
        List<string>? files = null;
        if (UsesForm) Input=JsonSerializer.Serialize(Fields.ToDictionary(x=>x.Key,x=>x.Value??""));
        else if (!UsesText)
        {
            files = await Ui.PickFilesAsync("选择要检查的图片", ("图片", ["*.jpg", "*.jpeg", "*.webp", "*.png"]));
            if (files is not { Count: > 0 }) return;
        }
        else if (string.IsNullOrWhiteSpace(Input)) { Status = Hint; return; }
        Report = "";
        Status = "处理中…";
        object request = DraftJson==null ? new {id=Card.Id,digest=Card.Digest,text=UsesText || UsesForm ? Input : null,files}
            : new {json=DraftJson,digest=Card.Digest,text=UsesText || UsesForm ? Input : null,files};
        var result = await Rpc.RunJobAsync(DraftJson==null?"plugin.invoke":"plugin.previewLocal",request, progress => Ui.OnUi(() => Status = progress.Text));
        Report = string.Join("\n", result.GetProperty("lines").EnumerateArray().Select(x => x.GetString()));
        Status = "已完成";
    });

    [RelayCommand]
    private void Clear()
    {
        Input = Report = Status = "";
        foreach(var field in Fields)field.Value=field.Initial;
    }
}

public partial class InputField : ObservableObject
{
    public string Key {get;}
    public string Label {get;}
    public string Type {get;}
    public bool ProductField => Type=="text" && Key is "product" or "sku";
    public bool CostField => Type is "money" or "number" && Key is "cost" or "packing" or "shipping";
    public string Initial {get;}
    public string[] Choices {get;}
    public bool Required {get;}
    public bool IsSelect=>Choices.Length!=0;
    public bool IsRows=>Type=="rows";
    public bool IsDate=>Type=="date";
    public string DisplayLabel=>Required?Label:Label+"（可选）";
    public string Hint=>IsDate?"yyyy-MM-dd":IsRows?"每行一条明细，列用逗号或 Tab 分隔":"";
    public int MaxLength=>IsRows?4000:120;
    [ObservableProperty] private string _value;
    public InputField(JsonElement field)
    {
        Key=field.GetProperty("key").GetString()!;
        Type=field.GetProperty("type").GetString()!;
        Label=field.GetProperty("label").GetString()!;
        _value=Initial=field.TryGetProperty("value",out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
        Required=!field.TryGetProperty("required",out var r)||r.ValueKind!=JsonValueKind.False;
        Choices=field.TryGetProperty("choices",out var c) && c.ValueKind==JsonValueKind.Array ? c.Deserialize<string[]>()! : [];
    }
}
