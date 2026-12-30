using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DxWorkbench.App.ViewModels;

/// <summary>表格里的一行：单元格文本按列顺序排好。</summary>
public sealed class TableRow
{
    public string[] Cells { get; init; } = Array.Empty<string>();
}

/// <summary>
/// 简单只读表格（兑换码表、闲鱼订单、半方数卡共用）。
/// 列宽固定，靠同样的宽度让表头和数据对齐。
/// </summary>
public partial class SimpleTable : ObservableObject
{
    public ObservableCollection<string> Headers { get; } = new();
    public ObservableCollection<TableRow> Rows { get; } = new();

    [ObservableProperty] private string _summary = "还没有数据";

    public bool HasRows => Rows.Count > 0;

    partial void OnSummaryChanged(string value) => OnPropertyChanged(nameof(HasRows));

    public void Fill(IEnumerable<string>? headers, IEnumerable<object?>? rows, string summary)
    {
        Headers.Clear();
        Rows.Clear();
        foreach (var h in headers ?? Enumerable.Empty<string>()) Headers.Add(h);
        foreach (var r in rows ?? Enumerable.Empty<object?>())
        {
            var cells = r switch
            {
                string[] arr => arr,
                IEnumerable<string> e => e.ToArray(),
                _ => new[] { r?.ToString() ?? "" },
            };
            Rows.Add(new TableRow { Cells = cells });
        }
        Summary = summary;
        OnPropertyChanged(nameof(HasRows));
    }

    public void Clear(string summary = "还没有数据") => Fill(null, null, summary);
}
