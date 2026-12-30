using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace DxWorkbench.App.Controls;
/// <summary>Offline native Markdown subset. No WebView, scripts, CDN or arbitrary file URLs.</summary>
public sealed class LocalMarkdownView : UserControl
{
    public static readonly StyledProperty<string> MarkdownProperty = AvaloniaProperty.Register<LocalMarkdownView,string>(nameof(Markdown), "");
    public static readonly StyledProperty<IReadOnlyDictionary<string,string>> FilesProperty = AvaloniaProperty.Register<LocalMarkdownView,IReadOnlyDictionary<string,string>>(nameof(Files), new Dictionary<string,string>());
    public string Markdown { get=>GetValue(MarkdownProperty);set=>SetValue(MarkdownProperty,value); }
    public IReadOnlyDictionary<string,string> Files { get=>GetValue(FilesProperty);set=>SetValue(FilesProperty,value); }
    public event Action<string>? DocumentLink;
    private readonly List<Bitmap> _images = new();
    static LocalMarkdownView()
    {
        MarkdownProperty.Changed.AddClassHandler<LocalMarkdownView>((v,_)=>v.Render());
        FilesProperty.Changed.AddClassHandler<LocalMarkdownView>((v,_)=>v.Render());
    }
    public LocalMarkdownView(){DetachedFromVisualTree+=(_,_)=>ClearImages();}
    private void ClearImages(){foreach(var image in _images)image.Dispose();_images.Clear();}
    private void Render()
    {
        ClearImages();var panel=new StackPanel{Spacing=10,Margin=new Thickness(18)};var fence=false;var code=new List<string>();
        foreach(var line in (Markdown??"").Replace("\r\n","\n").Split('\n'))
        {
            var t=line.Trim();if(t.StartsWith("```",StringComparison.Ordinal)){if(fence){panel.Children.Add(new Border{Padding=new Thickness(12),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(8),Child=new SelectableTextBlock{Text=string.Join('\n',code),FontFamily=new FontFamily("monospace"),TextWrapping=TextWrapping.Wrap,FontSize=12}});code.Clear();}fence=!fence;continue;}
            if(fence){code.Add(line);continue;}
            if(t.Length==0)continue;
            var img=Regex.Match(t,@"^!\[([^\]]*)\]\(([^)]+)\)$");
            if(img.Success){AddImage(panel,img.Groups[1].Value,img.Groups[2].Value);continue;}
            var heading=Regex.Match(t,@"^(#{1,6})\s+(.+)$");
            if(heading.Success){panel.Children.Add(new TextBlock{Text=heading.Groups[2].Value,FontSize=Math.Max(15,27-heading.Groups[1].Length*2),FontWeight=FontWeight.Bold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)});continue;}
            if(Regex.IsMatch(t,@"^\|?[\s|:\-]+\|[\s|:\-]*$"))continue;
            var text=t.StartsWith('|')?string.Join("    │    ",t.Trim('|').Split('|').Select(x=>x.Trim())):Regex.Replace(t,@"^[-*+]\s+","• ");
            var links=Regex.Matches(text,@"(!?)\[([^\]]+)\]\(([^)]+)\)");
            if(links.Count==0){panel.Children.Add(new SelectableTextBlock{Text=Regex.Replace(text,@"\*\*(.*?)\*\*","$1"),TextWrapping=TextWrapping.Wrap,FontSize=13.5});continue;}
            var row=new WrapPanel{Orientation=Avalonia.Layout.Orientation.Horizontal};var pos=0;
            foreach(Match link in links)
            {
                if(link.Index>pos)row.Children.Add(new TextBlock{Text=text[pos..link.Index],TextWrapping=TextWrapping.Wrap,VerticalAlignment=Avalonia.Layout.VerticalAlignment.Center});
                if(link.Groups[1].Value=="!")AddImage(panel,link.Groups[2].Value,link.Groups[3].Value);
                else{var target=link.Groups[3].Value;var button=new Button{Content=link.Groups[2].Value,Padding=new Thickness(4,2)};button.Click+=(_,_)=>Open(target);row.Children.Add(button);}
                pos=link.Index+link.Length;
            }
            if(pos<text.Length)row.Children.Add(new TextBlock{Text=text[pos..],TextWrapping=TextWrapping.Wrap});panel.Children.Add(row);
        }
        if(fence&&code.Count>0)panel.Children.Add(new SelectableTextBlock{Text=string.Join('\n',code),TextWrapping=TextWrapping.Wrap});
        Content=panel;
    }
    private void AddImage(StackPanel panel,string alt,string target)
    {
        if(target.StartsWith("library-file:",StringComparison.Ordinal)&&Files.TryGetValue(target[13..],out var file)&&File.Exists(file))
        {
            try{using var stream=File.OpenRead(file);var bitmap=Bitmap.DecodeToWidth(stream,900);_images.Add(bitmap);panel.Children.Add(new Image{Source=bitmap,Stretch=Stretch.Uniform,MaxHeight=900,HorizontalAlignment=Avalonia.Layout.HorizontalAlignment.Left});return;}catch{ }
        }
        panel.Children.Add(new TextBlock{Text="[图片尚未本地化] "+alt,TextWrapping=TextWrapping.Wrap});
    }
    private void Open(string target)
    {
        if(target.StartsWith("library-doc:",StringComparison.Ordinal)){DocumentLink?.Invoke(target[12..]);return;}
        if(target.StartsWith("library-file:",StringComparison.Ordinal)&&Files.TryGetValue(target[13..],out var file)&&File.Exists(file)){Process.Start(new ProcessStartInfo(file){UseShellExecute=true});return;}
        if(Uri.TryCreate(target,UriKind.Absolute,out var uri)&&uri.Scheme is "https" or "http"){Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true});return;}
        // Relative links are resolved only against the document list by the owning page.
        DocumentLink?.Invoke(target);
    }
}
