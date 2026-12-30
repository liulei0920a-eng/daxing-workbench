using System.Text.RegularExpressions;

namespace DxCore.Library;

/// <summary>Transform active Markdown link destinations, preserving code examples verbatim.</summary>
internal static class MarkdownReferences
{
    public static string Rewrite(string markdown, Func<string,string> replace)
    {
        var fenced = false; char marker = '\0'; var length = 0;
        return Regex.Replace(markdown, @"[^\n]*(?:\n|$)", line =>
        {
            var fence = Regex.Match(line.Value, @"^\s{0,3}(`{3,}|~{3,})");
            if (fence.Success)
            {
                var value=fence.Groups[1].Value;
                if(!fenced){fenced=true;marker=value[0];length=value.Length;}
                else if(value[0]==marker && value.Length>=length)fenced=false;
                return line.Value;
            }
            if(fenced || line.Value.StartsWith("    ",StringComparison.Ordinal) || line.Value.StartsWith('\t'))return line.Value;
            // Split inline code from prose. Only the prose branches contain active links.
            return Regex.Replace(line.Value, @"(`+)[\s\S]*?\1|!?\[[^\]\n]*\]\(([^\s)\n]+)(?:\s+[^)\n]*)?\)", m =>
            {
                if(!m.Groups[2].Success)return m.Value;
                var target=m.Groups[2];var at=target.Index-m.Index;
                return m.Value[..at]+replace(target.Value)+m.Value[(at+target.Length)..];
            });
        });
    }
    public static IReadOnlyList<string> Targets(string body)
    {
        var values=new List<string>();Rewrite(body,target=>{values.Add(target);return target;});return values;
    }
}
