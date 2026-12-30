using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DxWorkbench.App.Services;
using static DxWorkbench.App.Services.RpcGenerated;

namespace DxWorkbench.App.ViewModels;

public partial class ShopPageViewModel : PageViewModel
{
    [ObservableProperty] private string _username = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private bool _passwordSet;
    [ObservableProperty] private string _keywordsText = "";
    [ObservableProperty] private string _outputDir = "";
    [ObservableProperty] private string _batchSizeText = "3";
    [ObservableProperty] private string _batchGapText = "3";
    [ObservableProperty] private bool _clickImage = true;
    [ObservableProperty] private bool _headless = true;
    [ObservableProperty] private string _debugDir = "";
    [ObservableProperty] private string _runStatus = "还没有开始";
    [ObservableProperty] private string _jobId = "";

    public string PasswordHint => PasswordSet
        ? "已保存密码（留空表示不修改）"
        : "还没保存密码：也可以点「手动登录一次」扫码";

    public ShopPageViewModel(Rpc rpc) : base(rpc)
    {
        Title = "商品图下载";
        Subtitle = "按关键词批量抓取 SKU 主图与商品详情页，独立于每日打卡";
    }

    protected override async Task LoadCoreAsync()
    {
        var res = await Rpc.ShopGetAsync();
        Username = res.Username;
        Password = "";
        PasswordSet = res.PasswordSet;
        OnPropertyChanged(nameof(PasswordHint));
        KeywordsText = string.Join("\n", res.Keywords);
        OutputDir = res.OutputDir;
        BatchSizeText = res.BatchSize.ToString();
        BatchGapText = res.BatchGap.ToString();
        ClickImage = res.ClickImage;
        Headless = res.Headless;
        DebugDir = res.DebugDir;
    }

    private object BuildPayload() => new
    {
        username = Username.Trim(),
        password = Password,
        keywords = KeywordsText.Split('\n')
            .Select(x => x.Trim()).Where(x => x.Length > 0).ToArray(),
        output_dir = OutputDir.Trim(),
        batch_size = ParseClamped(BatchSizeText, 1, 20, 3),
        batch_gap = ParseClamped(BatchGapText, 0, 120, 3),
        click_image = ClickImage,
        headless = Headless,
    };

    private static int ParseClamped(string text, int lo, int hi, int fallback)
        => int.TryParse((text ?? "").Trim(), out var v) ? Math.Clamp(v, lo, hi) : fallback;

    [RelayCommand]
    private Task SaveAsync() => GuardAsync(async () =>
    {
        var res = Parse<ShopGetResponse>(await Rpc.CallAsync("shop.save", BuildPayload(), 120000))
            ?? throw new InvalidDataException("商品设置响应为空");
        PasswordSet = res.PasswordSet;
        Password = "";
        OnPropertyChanged(nameof(PasswordHint));
        Status = "商品下载设置已保存";
        await Ui.InfoAsync("已保存", "商品下载设置已保存（不影响每日打卡定时任务）。");
    }, "正在保存…");

    /// <summary>把来源文件夹的文件按原结构剪切进当前输出文件夹，用于换电脑后的数据转移。</summary>
    [RelayCommand]
    private Task MigrateAsync() => GuardAsync(async () =>
    {
        var result = await FileMigrateUi.RunAsync(Rpc, OutputDir, "商品图下载");
        if (result.Length > 0) Status = result;
    }, "正在迁移文件…");

    [RelayCommand]
    private Task BrowseAsync() => GuardAsync(async () =>
    {
        var dir = await Ui.PickFolderAsync("选择商品图片输出文件夹", OutputDir);
        if (dir is not null) OutputDir = dir;
    });

    [RelayCommand]
    private async Task OpenOutputAsync()
    {
        try
        {
            await Rpc.CallAsync("shop.save", new { output_dir = OutputDir.Trim() }, 60000);
            await Rpc.CallAsync("shop.openOutput", null, 10000);
        }
        catch (Exception e) { await Ui.InfoAsync("打开失败", e.Message); }
    }

    [RelayCommand]
    private async Task OpenDebugAsync()
    {
        try { await Rpc.CallAsync("shop.openDebug", null, 10000); }
        catch (Exception e) { await Ui.InfoAsync("打开失败", e.Message); }
    }

    [RelayCommand]
    private Task RunAsync() => GuardAsync(async () =>
    {
        if (KeywordsText.Trim().Length == 0)
        {
            await Ui.InfoAsync("提示", "请先填写至少一个产品关键词（每行一个）");
            return;
        }
        if (OutputDir.Trim().Length == 0)
        {
            await Ui.InfoAsync("提示", "请先选择输出文件夹");
            return;
        }
        await Rpc.CallAsync("shop.save", BuildPayload(), 120000);
        RunStatus = "正在下载…（浏览器会自动打开，登录态已保存）";
        var res = await Rpc.RunJobAsync("shop.run", null,
            p => Ui.OnUi(() => RunStatus = string.IsNullOrEmpty(p.Text) ? "正在下载…" : p.Text),
            null, 4 * 3600 * 1000);

        var kw = Int(res, "keywords");
        var products = Int(res, "products");
        var images = Int(res, "images");
        var errors = new List<string>();
        if (res.TryGetProperty("errors", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var e in arr.EnumerateArray()) errors.Add(e.GetString() ?? "");

        RunStatus = $"完成：{kw} 个关键词 / {products} 个商品 / {images} 张图片";
        var msg = $"{RunStatus}\n\n输出目录：{OutputDir}";
        if (errors.Count > 0) msg += "\n\n问题（前 8 条）：\n" + string.Join("\n", errors.Take(8));
        await Ui.InfoAsync("下载完成", msg);
    }, "正在下载…");

    [RelayCommand]
    private async Task StopAsync()
    {
        try
        {
            await Rpc.CallAsync("shop.stop", null, 10000);
            RunStatus = "已请求停止，当前批次结束后退出";
        }
        catch (Exception e) { await Ui.InfoAsync("停止失败", e.Message); }
    }

    [RelayCommand]
    private Task ProbeAsync() => GuardAsync(async () =>
    {
        await Rpc.CallAsync("shop.save", BuildPayload(), 120000);
        RunStatus = "正在诊断登录与搜索链路…";
        var res = await Rpc.RunJobAsync("shop.probe", null,
            p => Ui.OnUi(() => { if (!string.IsNullOrEmpty(p.Text)) RunStatus = p.Text; }),
            null, 600000);
        var ok = Bool(res, "login");
        RunStatus = ok ? "诊断完成：已登录" : "诊断完成：未登录";
        await Ui.InfoAsync("登录 / 链路诊断",
            $"登录状态：{(ok ? "已登录" : "未登录")}\n" +
            $"测试关键词：{Str(res, "keyword")}\n" +
            $"命中商品：{Int(res, "products")} 个\n\n" +
            $"{Str(res, "message")}\n\n详细页面结构已写入诊断文件目录。");
    }, "正在诊断…");

    [RelayCommand]
    private Task ManualLoginAsync() => GuardAsync(async () =>
    {
        RunStatus = "浏览器已打开，请在窗口里登录（最多等 5 分钟）…";
        var res = await Rpc.RunJobAsync("shop.manualLogin", null,
            p => Ui.OnUi(() => { if (!string.IsNullOrEmpty(p.Text)) RunStatus = p.Text; }),
            null, 600000);
        RunStatus = Str(res, "message");
        await Ui.InfoAsync("手动登录", Str(res, "message"));
    }, "正在等待登录…");

}
