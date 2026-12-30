using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DxWorkbench.App.ViewModels;

/// <summary>一笔标记。点坐标是相对图片的 0~1 比例，跟界面缩放无关。</summary>
public sealed class MarkShape
{
    public string Kind { get; init; } = "rect";
    public Color Color { get; init; } = Color.Parse("#FF2D55");
    public List<Point> Points { get; } = new();

    public string ColorHex => $"#{Color.R:X2}{Color.G:X2}{Color.B:X2}";

    public List<double[]> ToPayload()
        => Points.Select(p => new[] { p.X, p.Y }).ToList();
}

public partial class GalleryItem : ObservableObject
{
    [ObservableProperty] private Bitmap? _thumb;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private string _note = "";

    public required string Path { get; init; }
    public required string Name { get; init; }
    public long Size { get; init; }
    public double Mtime { get; init; }

    public string Caption => Note.Length > 0 ? Note : System.IO.Path.GetFileNameWithoutExtension(Name);
    public string SizeText => Size >= 1048576 ? $"{Size / 1048576.0:F1} MB" : $"{Size / 1024.0:F0} KB";
    public bool HasNote => Note.Length > 0;
    public bool HasThumb => Thumb is not null;

    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";

    partial void OnNoteChanged(string value)
    {
        OnPropertyChanged(nameof(Caption));
        OnPropertyChanged(nameof(HasNote));
    }

    partial void OnThumbChanged(Bitmap? value) => OnPropertyChanged(nameof(HasThumb));
}

public sealed class GalleryFolderNode
{
    public required string Path { get; init; }
    public required string Name { get; init; }
    public int Count { get; init; }
    public bool IsRoot { get; init; }
    public int Depth { get; init; }
    public bool Exists { get; init; } = true;
    public string RootPath { get; init; } = "";

    public string Display => !Exists ? $"{Name}（不可用）" : Count > 0 ? $"{Name}（{Count}）" : Name;
    public Thickness Indent => new(Depth * 14, 0, 0, 0);
    public FontWeight Weight => IsRoot ? FontWeight.SemiBold : FontWeight.Normal;
}
