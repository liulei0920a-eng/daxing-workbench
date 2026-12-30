using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DxCore.Market;

public sealed record FormField(string Key,string Label,string Type,string Value="",string[]? Choices=null,
    bool? Required=null,FormColumn[]? Columns=null);
public sealed record FormColumn(string Key,string Label,string Type,string Value="",string[]? Choices=null,bool? Required=null);
public sealed record FormStep(string Key,string Op,string? Left=null,string? Right=null,string Label="",string Unit="",
    string? When=null,string? Template=null,string? Table=null,string? ShowWhen=null);
public sealed record FormTable(string Key,string Label,Dictionary<string,string> Values);

// Acyclic, bounded operations over user-supplied values. No code, expressions, paths or RPC dispatch.
public sealed record FormSpec(FormField[] Fields,FormStep[] Steps,FormTable[]? Tables=null)
{
    private static readonly CultureInfo Invariant=CultureInfo.InvariantCulture;
    private static readonly Regex KeyPattern=new(@"\A[a-z][a-z0-9_]{0,30}\z",RegexOptions.CultureInvariant);
    private static readonly Regex NumberPattern=new(@"\A-?[0-9]+(\.[0-9]{1,8})?\z",RegexOptions.CultureInvariant);
    private static readonly Regex PlaceholderPattern=new(@"\{([a-z][a-z0-9_]{0,30})\}",RegexOptions.CultureInvariant);
    private static readonly Regex TemplatePattern=new(@"\A(?:[^{}]|\{[a-z][a-z0-9_]{0,30}\})*\z",RegexOptions.CultureInvariant);
    internal const int MaxRows=100;
    internal const int MaxRowsText=4000;
    internal const int MaxResultLine=500;

    private static bool Numeric(string? token,out decimal value)
    {
        value=0;
        return token is not null && token.Length<=28 && NumberPattern.IsMatch(token) &&
            decimal.TryParse(token,NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,Invariant,out value);
    }

    private static bool ValidText(string? value,int max) => !string.IsNullOrWhiteSpace(value) &&
        value.Length<=max && !value.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==UnicodeCategory.Format);

    private static bool ValidDate(string? value) => value is {Length:10} &&
        DateOnly.TryParseExact(value,"yyyy-MM-dd",Invariant,DateTimeStyles.None,out _);

    private static List<string> SplitLine(string line,char delimiter)
    {
        var cells=new List<string>();
        var current=new StringBuilder();
        var quoted=false;
        for(var i=0;i<line.Length;i++)
        {
            var c=line[i];
            if(quoted)
            {
                if(c=='"')
                {
                    if(i+1<line.Length && line[i+1]=='"'){current.Append('"');i++;}
                    else quoted=false;
                }
                else current.Append(c);
            }
            else if(c=='"' && current.Length==0) quoted=true;
            else if(c==delimiter){cells.Add(current.ToString().Trim());current.Clear();}
            else current.Append(c);
        }
        if(quoted) throw new ArgumentException("明细行引号未闭合");
        cells.Add(current.ToString().Trim());
        return cells;
    }

    private static List<string[]> ParseRows(string text,FormColumn[] columns)
    {
        var rows=new List<string[]>();
        foreach(var raw in text.Replace("\r\n","\n").Replace('\r','\n').Split('\n'))
        {
            if(string.IsNullOrWhiteSpace(raw)) continue;
            if(raw.Length>500) throw new ArgumentException($"明细行第 {rows.Count+1} 行超过 500 字符");
            var delimiter=raw.Contains('\t') && !raw.Contains(',') ? '\t' : ',';
            string[] cells;
            try { cells=SplitLine(raw,delimiter).ToArray(); }
            catch(ArgumentException e){throw new ArgumentException($"明细行第 {rows.Count+1} 行：{e.Message}");}
            if(cells.Length!=columns.Length)
                throw new ArgumentException($"明细行第 {rows.Count+1} 行需要 {columns.Length} 列，实际 {cells.Length} 列");
            for(var i=0;i<cells.Length;i++)
            {
                if(cells[i].Length>120 || cells[i].Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==UnicodeCategory.Format))
                    throw new ArgumentException($"明细行第 {rows.Count+1} 行第 {i+1} 列超过 120 字符或含控制字符");
                if(columns[i].Type!="text" && string.IsNullOrEmpty(cells[i]) && columns[i].Required!=false)
                    throw new ArgumentException($"明细行第 {rows.Count+1} 行第 {i+1} 列 {columns[i].Label} 不能为空");
            }
            rows.Add(cells);
            if(rows.Count>MaxRows) throw new ArgumentException($"明细行最多 {MaxRows} 行");
        }
        return rows;
    }

    private static string FormatNumber(decimal value)
    {
        var rounded=Math.Round(value,2,MidpointRounding.AwayFromZero);
        if(rounded==0) rounded=0;
        return rounded.ToString("0.00",Invariant);
    }

    private static string Clip(string line)=>line.Length<=MaxResultLine?line:line[..(MaxResultLine-1)]+"…";

    internal void Validate(int api)
    {
        if(api is not (2 or 3)) throw new ArgumentException("表单仅支持 API 2 或 API 3");
        var modern=api==3;
        if(Fields is not {Length:>0} || Fields.Length>(modern?32:24))
            throw new ArgumentException(modern?"form.fields 需要 1–32 个字段":"form.fields 需要 1–24 个字段");
        if(Steps is not {Length:>0} || Steps.Length>(modern?96:64))
            throw new ArgumentException(modern?"form.steps 需要 1–96 个步骤":"form.steps 需要 1–64 个步骤");
        if(!modern && Tables is not null) throw new ArgumentException("只有 API 3 可以包含 tables");
        if(Tables is {Length:>8}) throw new ArgumentException("form.tables 最多 8 张表");
        var keys=new HashSet<string>(StringComparer.Ordinal);
        var numbers=new HashSet<string>(StringComparer.Ordinal);
        var texts=new HashSet<string>(StringComparer.Ordinal);
        var dates=new HashSet<string>(StringComparer.Ordinal);
        var tables=new Dictionary<string,FormTable>(StringComparer.Ordinal);
        var numericTables=new HashSet<string>(StringComparer.Ordinal);
        void Add(string? key,string kind)
        {
            if(key is null || !KeyPattern.IsMatch(key))
                throw new ArgumentException($"{kind} key 必须符合 [a-z][a-z0-9_]{{0,30}}");
            if(!keys.Add(key)) throw new ArgumentException($"{kind} key 重复：{key}");
        }
        if(Tables is not null)
        {
            foreach(var table in Tables)
            {
                if(table==null) throw new ArgumentException("form.tables 不能包含 null");
                Add(table.Key,"查表");
                if(!ValidText(table.Label,32))
                    throw new ArgumentException($"查表 {table.Key} 的 label 需要 1–32 个字符，且不能全是空白或包含控制/格式字符");
                if(table.Values is not {Count:>=1 and <=50})
                    throw new ArgumentException($"查表 {table.Label} 需要 1–50 组键值");
                foreach(var (k,v) in table.Values)
                {
                    if(!ValidText(k,64)) throw new ArgumentException($"查表 {table.Label} 的键需要 1–64 个字符且不能含控制/格式字符");
                    if(v is null || v.Length>120 || v.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==UnicodeCategory.Format))
                        throw new ArgumentException($"查表 {table.Label} 的值最多 120 字符且不能含控制/格式字符");
                }
                if(table.Values.Values.All(v=>Numeric(v,out _))) numericTables.Add(table.Key);
                tables[table.Key]=table;
            }
        }
        void ReadDefault(FormColumn field,bool optional)
        {
            var raw=field.Value??"";
            if(field.Type=="text")
            {
                if(optional && raw.Length==0) return;
                if(!ValidText(raw,120))
                    throw new ArgumentException($"{field.Label} 默认值不能为空、不能全是空白或包含控制/格式字符，最多 120 字符");
                return;
            }
            if(field.Type=="select")
            {
                if(field.Choices is not {Length:>=2 and <=16} || field.Choices.Any(x=>!ValidText(x,32)) ||
                    field.Choices.Distinct(StringComparer.Ordinal).Count()!=field.Choices.Length)
                    throw new ArgumentException($"下拉字段 {field.Label} 的 choices 需要 2–16 个互不相同的非空选项，每项最多 32 字符");
                if(optional && raw.Length==0) return;
                if(!field.Choices.Contains(raw))
                    throw new ArgumentException($"字段 {field.Label} 的默认值必须属于 choices");
                return;
            }
            if(field.Type=="date")
            {
                if(optional && raw.Length==0) return;
                if(!ValidDate(raw)) throw new ArgumentException($"日期字段 {field.Label} 需要 yyyy-MM-dd 格式");
                return;
            }
            if(optional && raw.Length==0) return;
            if(!Numeric(raw,out var number))
                throw new ArgumentException($"{field.Label} 需要十进制数字：最长 28 字符、最多 8 位小数，不能带空格、正号或科学计数法");
            if(field.Type=="percent" && (number<0 || number>100))
                throw new ArgumentException($"{field.Label} 应在 0–100 之间（5 表示 5%）");
        }
        var rowsSeen=false;
        foreach(var f in Fields)
        {
            if(f==null) throw new ArgumentException("form.fields 不能包含 null");
            Add(f.Key,"字段");
            if(!ValidText(f.Label,32))
                throw new ArgumentException($"字段 {f.Key} 的 label 需要 1–32 个字符，且不能全是空白或包含控制/格式字符");
            if(!modern && f.Required is not null) throw new ArgumentException("API 2 字段不支持 required；升级到 API 3 后可用可选字段");
            if(!modern && f.Columns is not null) throw new ArgumentException("只有 API 3 支持批量多行字段");
            if(f.Type=="rows")
            {
                if(!modern) throw new ArgumentException("只有 API 3 支持 rows 批量多行字段");
                if(rowsSeen) throw new ArgumentException("每个表单最多一个 rows 字段");
                rowsSeen=true;
                if(f.Choices is not null) throw new ArgumentException($"多行字段 {f.Label} 不能设置 choices");
                if(f.Value is null || f.Value.Length>MaxRowsText ||
                    f.Value.Any(c=>c!='\n'&&c!='\r'&&c!='\t'&&(char.IsControl(c)||char.GetUnicodeCategory(c)==UnicodeCategory.Format)))
                    throw new ArgumentException($"多行字段 {f.Label} 的默认内容最多 {MaxRowsText} 字符，且不能含非法控制字符");
                if(f.Columns is not {Length:>=1 and <=12})
                    throw new ArgumentException($"多行字段 {f.Label} 需要 1–12 个列定义");
                foreach(var column in f.Columns)
                {
                    if(column==null) throw new ArgumentException($"多行字段 {f.Label} 的列不能为 null");
                    Add(column.Key,"列");
                    if(!ValidText(column.Label,32))
                        throw new ArgumentException($"列 {column.Key} 的 label 需要 1–32 个字符");
                    if(column.Type is not ("text" or "number" or "money" or "percent" or "select" or "date"))
                        throw new ArgumentException($"列 {column.Label} 的 type 只能是 text、number、money、percent、select 或 date");
                    ReadDefault(column,column.Required==false);
                    if(column.Type=="text") texts.Add(column.Key);
                    else if(column.Type=="date") dates.Add(column.Key);
                    else if(column.Type=="select"){texts.Add(column.Key);numbers.Add(column.Key);}
                    else numbers.Add(column.Key);
                }
                var sample=ParseRows(f.Value,f.Columns);
                if(f.Required!=false && sample.Count==0)
                    throw new ArgumentException($"必填多行字段 {f.Label} 至少需要一行默认内容，或在 API 3 中设置 required=false");
                continue;
            }
            if(f.Columns is not null) throw new ArgumentException($"字段 {f.Label} 只有 rows 可以设置 columns");
            if(!modern && f.Type is not ("text" or "number" or "money" or "percent" or "select"))
                throw new ArgumentException($"字段 {f.Key} 的 type 只能是 text、number、money、percent 或 select");
            if(f.Type is not ("text" or "number" or "money" or "percent" or "select" or "date"))
                throw new ArgumentException($"字段 {f.Key} 的 type 只能是 text、number、money、percent、select 或 date");
            if(f.Type=="select")
            {
                if(f.Choices is not {Length:>=2 and <=16} || f.Choices.Any(x=>!ValidText(x,32)) ||
                    f.Choices.Distinct(StringComparer.Ordinal).Count()!=f.Choices.Length)
                    throw new ArgumentException($"下拉字段 {f.Label} 的 choices 需要 2–16 个互不相同的非空选项，每项最多 32 字符");
            }
            else if(f.Choices is not null)
                throw new ArgumentException($"字段 {f.Label} 只有 select 可以设置 choices");
            var optional=f.Required==false;
            if(f.Value is null) throw new ArgumentException($"字段 {f.Label} 缺少默认值");
            ReadDefault(new FormColumn(f.Key,f.Label,f.Type,f.Value,f.Choices,null),optional);
            if(f.Type=="text") texts.Add(f.Key);
            else if(f.Type=="date") dates.Add(f.Key);
            else if(f.Type=="select"){texts.Add(f.Key);numbers.Add(f.Key);}
            else numbers.Add(f.Key);
        }
        bool KnownNumber(string? token)=>token is not null && (numbers.Contains(token)||Numeric(token,out _));
        bool KnownText(string? token)=>token is not null && (texts.Contains(token)||dates.Contains(token)||numbers.Contains(token));
        bool KnownDate(string? token)=>token is not null && dates.Contains(token);
        foreach(var s in Steps)
        {
            if(s==null) throw new ArgumentException("form.steps 不能包含 null");
            Add(s.Key,"步骤");
            if(!modern && (s.Template is not null || s.Table is not null || s.ShowWhen is not null))
                throw new ArgumentException("API 2 步骤不支持 template、table 或 showWhen；升级到 API 3 后可用");
            var allowed=modern
                ? s.Op is ("add" or "sub" or "mul" or "div" or "min" or "max" or "lt" or "eq" or "ne" or "gt" or "gte" or "lte" or "if" or "text" or "dateadd" or "datediff" or "lookup")
                : s.Op is ("add" or "sub" or "mul" or "div" or "min" or "max" or "lt" or "eq" or "if");
            if(!allowed)
                throw new ArgumentException(modern
                    ? $"步骤 {s.Key} 的 op 不支持，只能是 add、sub、mul、div、min、max、lt、eq、ne、gt、gte、lte、if、text、dateadd、datediff 或 lookup"
                    : $"步骤 {s.Key} 的 op 不支持，只能是 add、sub、mul、div、min、max、lt、eq 或 if");
            if(s.Label is null || s.Label.Length>0 && !ValidText(s.Label,32))
                throw new ArgumentException($"步骤 {s.Key} 的 label 最多 32 字符，且不能全是空白或包含控制/格式字符");
            if(s.Unit is null || s.Unit.Length>0 && !ValidText(s.Unit,10))
                throw new ArgumentException($"步骤 {s.Key} 的 unit 最多 10 字符，且不能全是空白或包含控制/格式字符");
            if(s.ShowWhen is not null && !KnownNumber(s.ShowWhen))
                throw new ArgumentException($"步骤 {s.Key} 的 showWhen 只能引用前面已定义的数值字段、数值步骤或十进制常量");
            if(s.Op=="text")
            {
                if(!modern) throw new ArgumentException($"步骤 {s.Key} 的 op 不支持");
                if(s.Left is not null || s.Right is not null || s.When is not null || s.Table is not null)
                    throw new ArgumentException($"步骤 {s.Key} 的 text 只能填写 template 与可选 showWhen");
                if(s.Template is null || !TemplatePattern.IsMatch(s.Template) || !ValidText(s.Template,240))
                    throw new ArgumentException($"步骤 {s.Key} 的 template 需要 1–240 个字符，占位符格式为 {{key}} 且花括号必须配对");
                foreach(Match m in PlaceholderPattern.Matches(s.Template))
                    if(!KnownText(m.Groups[1].Value))
                        throw new ArgumentException($"步骤 {s.Key} 的 template 占位符 {{{m.Groups[1].Value}}} 只能引用前面已定义的字段或步骤");
                texts.Add(s.Key);
                continue;
            }
            if(s.Template is not null) throw new ArgumentException($"步骤 {s.Key} 只有 text 可以填写 template");
            if(s.Op=="dateadd")
            {
                if(!modern) throw new ArgumentException($"步骤 {s.Key} 的 op 不支持");
                if(!KnownDate(s.Left)) throw new ArgumentException($"步骤 {s.Key} 的 dateadd 需要引用前置日期字段或日期步骤作为 left");
                if(!KnownNumber(s.Right)) throw new ArgumentException($"步骤 {s.Key} 的 dateadd 需要整数天数作为 right（前置数值或常量）");
                if(s.When is not null || s.Table is not null) throw new ArgumentException($"步骤 {s.Key} 的 dateadd 不能填写 when 或 table");
                dates.Add(s.Key);
                continue;
            }
            if(s.Op=="datediff")
            {
                if(!modern) throw new ArgumentException($"步骤 {s.Key} 的 op 不支持");
                if(!KnownDate(s.Left) || !KnownDate(s.Right))
                    throw new ArgumentException($"步骤 {s.Key} 的 datediff 需要 left/right 都引用前置日期字段或日期步骤");
                if(s.When is not null || s.Table is not null) throw new ArgumentException($"步骤 {s.Key} 的 datediff 不能填写 when 或 table");
                numbers.Add(s.Key);
                continue;
            }
            if(s.Op=="lookup")
            {
                if(!modern) throw new ArgumentException($"步骤 {s.Key} 的 op 不支持");
                if(s.Table is null || !tables.TryGetValue(s.Table,out var table))
                    throw new ArgumentException($"步骤 {s.Key} 的 lookup 需要引用 tables 中已定义的 table");
                if(!KnownText(s.Left))
                    throw new ArgumentException($"步骤 {s.Key} 的 lookup 的 left 只能引用前面已定义的字段或步骤");
                if(s.When is not null) throw new ArgumentException($"步骤 {s.Key} 的 lookup 不能填写 when");
                if(numericTables.Contains(s.Table))
                {
                    if(s.Right is not null && s.Right.Length>0 && !Numeric(s.Right,out _))
                        throw new ArgumentException($"步骤 {s.Key} 的 lookup 数值表 fallback 必须是十进制常量，或省略");
                    numbers.Add(s.Key);
                }
                else
                {
                    if(s.Right is not null && s.Right.Length>0 && !ValidText(s.Right,120))
                        throw new ArgumentException($"步骤 {s.Key} 的 lookup fallback 最多 120 字符且不能含控制/格式字符");
                    texts.Add(s.Key);
                }
                continue;
            }
            if(s.Table is not null) throw new ArgumentException($"步骤 {s.Key} 只有 lookup 可以填写 table");
            if(!KnownNumber(s.Left) || !KnownNumber(s.Right))
                throw new ArgumentException(modern
                    ? $"步骤 {s.Key} 的 left/right 只能引用前面已定义的数值字段、数值步骤或十进制常量"
                    : $"步骤 {s.Key} 的 left/right 只能引用前面已定义的数值字段、数值步骤或十进制常量；text 字段不能参与计算");
            if(s.Op=="if")
            {
                if(!KnownNumber(s.When)) throw new ArgumentException($"步骤 {s.Key} 使用 if 时必须填写有效 when（前置数值键或十进制常量）");
            }
            else if(s.When is not null) throw new ArgumentException($"步骤 {s.Key} 只有 if 可以填写 when");
            numbers.Add(s.Key);
        }
        if (!Steps.Any(x=>x.Label.Length>0)) throw new ArgumentException("至少为一个结果步骤填写 label");
    }

    private decimal GetNumber(string token,Dictionary<string,decimal> values)
        => values.TryGetValue(token,out var n)?n:Numeric(token,out var v)?v:throw new ArgumentException("未知数值");

    private string Substitute(string template,Dictionary<string,decimal> numbers,Dictionary<string,string> texts,
        Dictionary<string,DateOnly?> dates)
        => PlaceholderPattern.Replace(template,m=>
        {
            var key=m.Groups[1].Value;
            if(texts.TryGetValue(key,out var text)) return text;
            if(dates.TryGetValue(key,out var date))
                return date?.ToString("yyyy-MM-dd",Invariant) ?? throw new ArgumentException($"可选日期 {key} 未填写，无法用于 text");
            if(numbers.TryGetValue(key,out var number)) return number.ToString(Invariant);
            throw new ArgumentException($"未知引用：{key}");
        });

    private List<string> EvaluateRow(Job job,Dictionary<string,decimal> numbers,Dictionary<string,string> texts,
        Dictionary<string,DateOnly?> dates,FormTable[] tables,HashSet<string> numericTables)
    {
        var byKey=tables.ToDictionary(t=>t.Key,StringComparer.Ordinal);
        var result=new List<string>();
        foreach(var step in Steps)
        {
            job.Check();
            try
            {
                var show=step.ShowWhen is null || GetNumber(step.ShowWhen,numbers)!=0;
                if(step.Op=="text")
                {
                    var text=Substitute(step.Template!,numbers,texts,dates);
                    texts[step.Key]=text;
                    if(step.Label.Length!=0 && show) result.Add($"{step.Label}  {text}{step.Unit}");
                }
                else if(step.Op=="dateadd")
                {
                    if(!dates.TryGetValue(step.Left!,out var date) || date is not { } start)
                        throw new ArgumentException($"日期 {step.Left} 未填写，无法执行 dateadd");
                    var days=GetNumber(step.Right!,numbers);
                    if(days!=decimal.Truncate(days) || days<-36500 || days>36500)
                        throw new ArgumentException("dateadd 的天数必须是 -36500 至 36500 的整数");
                    var value=start.AddDays((int)days);
                    dates[step.Key]=value;
                    if(step.Label.Length!=0 && show)
                        result.Add($"{step.Label}  {value.ToString("yyyy-MM-dd",Invariant)}{step.Unit}");
                }
                else if(step.Op=="datediff")
                {
                    if(!dates.TryGetValue(step.Left!,out var leftDate) || leftDate is not { } leftStart)
                        throw new ArgumentException($"日期 {step.Left} 未填写，无法执行 datediff");
                    if(!dates.TryGetValue(step.Right!,out var rightDate) || rightDate is not { } rightStart)
                        throw new ArgumentException($"日期 {step.Right} 未填写，无法执行 datediff");
                    var days=leftStart.DayNumber-rightStart.DayNumber;
                    numbers[step.Key]=days;
                    if(step.Label.Length!=0 && show) result.Add($"{step.Label}  {FormatNumber(days)}{step.Unit}");
                }
                else if(step.Op=="lookup")
                {
                    var table=byKey[step.Table!];
                    var key=texts.TryGetValue(step.Left!,out var raw) ? raw
                        : dates.TryGetValue(step.Left!,out var d) ? (d?.ToString("yyyy-MM-dd",Invariant) ?? "")
                        : numbers.TryGetValue(step.Left!,out var n) ? n.ToString(Invariant)
                        : throw new ArgumentException($"未知查表键：{step.Left}");
                    var numeric=numericTables.Contains(step.Table!);
                    string? hit=table.Values.TryGetValue(key,out var found)?found:
                        string.IsNullOrEmpty(step.Right)?null:step.Right;
                    if(hit is null) throw new ArgumentException($"查表 {table.Label} 不包含键：{key}");
                    if(numeric)
                    {
                        if(!Numeric(hit,out var value)) throw new ArgumentException($"查表 {table.Label} 的 fallback 不是数值");
                        numbers[step.Key]=value;
                        if(step.Label.Length!=0 && show) result.Add($"{step.Label}  {FormatNumber(value)}{step.Unit}");
                    }
                    else
                    {
                        texts[step.Key]=hit;
                        if(step.Label.Length!=0 && show) result.Add($"{step.Label}  {hit}{step.Unit}");
                    }
                }
                else
                {
                    var a=GetNumber(step.Left!,numbers);
                    var b=GetNumber(step.Right!,numbers);
                    var value=step.Op switch
                    {
                        "add"=>a+b, "sub"=>a-b, "mul"=>a*b, "div"=>a/b, "min"=>Math.Min(a,b), "max"=>Math.Max(a,b),
                        "lt"=>a<b?1m:0m, "eq"=>a==b?1m:0m, "ne"=>a!=b?1m:0m, "gt"=>a>b?1m:0m, "gte"=>a>=b?1m:0m,
                        "lte"=>a<=b?1m:0m, "if"=>GetNumber(step.When!,numbers)!=0?a:b,
                        _=>throw new ArgumentException("未知运算符")
                    };
                    numbers[step.Key]=value;
                    if(step.Label.Length!=0 && show)
                        result.Add($"{step.Label}  {FormatNumber(value)}{step.Unit}");
                }
            }
            catch(DivideByZeroException){throw new ArgumentException($"步骤 {step.Key} 的除数不能为零");}
            catch(OverflowException){throw new ArgumentException($"步骤 {step.Key} 超出数值范围");}
            catch(ArgumentOutOfRangeException){throw new ArgumentException($"步骤 {step.Key} 的日期超出范围");}
        }
        return result;
    }

    internal MarketResult Evaluate(string text, Job job, int api = 2)
    {
        Dictionary<string,string>? input;
        try { input=JsonSerializer.Deserialize<Dictionary<string,string>>(text,Package.Strict); }
        catch (JsonException) { throw new ArgumentException("表单输入应为字段名和字符串值组成的 JSON 对象"); }
        if(input==null) throw new ArgumentException("表单输入字段数量不匹配");
        var modern=api==3;
        var fields=Fields;
        if(modern)
        {
            var known=fields.Select(f=>f.Key).ToHashSet(StringComparer.Ordinal);
            var extra=input.Keys.Where(k=>!known.Contains(k)).ToArray();
            if(extra.Length>0) throw new ArgumentException("存在额外输入字段："+string.Join("、",extra));
        }
        else if(input.Count!=fields.Length) throw new ArgumentException("表单输入字段数量不匹配");
        var baseNumbers=new Dictionary<string,decimal>(StringComparer.Ordinal);
        var baseTexts=new Dictionary<string,string>(StringComparer.Ordinal);
        var baseDates=new Dictionary<string,DateOnly?>(StringComparer.Ordinal);
        FormField? rowsField=null;
        foreach(var f in fields)
        {
            if(!input.TryGetValue(f.Key,out var raw))
            {
                if(modern && f.Required==false) raw="";
                else throw new ArgumentException($"缺少 {f.Label}");
            }
            if(raw is null)
                throw new ArgumentException(f.Type=="rows"
                    ?$"{f.Label} 最多 {MaxRowsText} 字符"
                    :$"{f.Label} 的值必须是非空字符串，最多 120 字符且不能含控制/格式字符");
            if(f.Type=="rows")
            {
                rowsField=f;
                if(raw.Length>MaxRowsText) throw new ArgumentException($"{f.Label} 最多 {MaxRowsText} 字符");
                continue;
            }
            var optional=modern && f.Required==false;
            if(raw.Length==0)
            {
                if(!optional) throw new ArgumentException($"{f.Label} 不能为空、不能全是空白或包含控制/格式字符，最多 120 字符");
                if(f.Type=="text"||f.Type=="select") baseTexts[f.Key]="";
                else if(f.Type=="date") baseDates[f.Key]=null;
                else baseNumbers[f.Key]=0;
                if(f.Type=="select") baseNumbers[f.Key]=0;
                continue;
            }
            if(raw.Length>120 || !ValidText(raw,120))
                throw new ArgumentException($"{f.Label} 不能为空、不能全是空白或包含控制/格式字符，最多 120 字符");
            switch(f.Type)
            {
                case "text": baseTexts[f.Key]=raw; break;
                case "select":
                    int index=f.Choices is null?-1:Array.IndexOf(f.Choices,raw);
                    if(index<0) throw new ArgumentException($"{f.Label} 必须从 choices 中选择一个有效选项");
                    baseTexts[f.Key]=raw;
                    baseNumbers[f.Key]=index+1;
                    break;
                case "date":
                    if(!ValidDate(raw)) throw new ArgumentException($"{f.Label} 需要 yyyy-MM-dd 格式");
                    baseDates[f.Key]=DateOnly.ParseExact(raw,"yyyy-MM-dd",Invariant);
                    break;
                default:
                    if(!Numeric(raw,out var number))
                        throw new ArgumentException($"{f.Label} 需要十进制数字：最长 28 字符、最多 8 位小数，不能带空格、正号或科学计数法");
                    if(f.Type=="percent" && (number<0 || number>100))
                        throw new ArgumentException($"{f.Label} 应在 0–100 之间（5 表示 5%）");
                    baseNumbers[f.Key]=f.Type=="percent"?number/100:number;
                    break;
            }
        }
        var tables=(Tables??[]).Select(t=>new FormTable(t.Key,t.Label,new Dictionary<string,string>(t.Values,StringComparer.Ordinal))).ToArray();
        var numericTables=tables.Where(t=>t.Values.Values.All(v=>Numeric(v,out _))).Select(t=>t.Key).ToHashSet(StringComparer.Ordinal);
        if(rowsField is null)
            return new(EvaluateRow(job,baseNumbers,baseTexts,baseDates,tables,numericTables).Select(Clip).ToArray());
        var rawRows=input.TryGetValue(rowsField.Key,out var rowText)?rowText:"";
        var rows=ParseRows(rawRows,rowsField.Columns!);
        if(rows.Count==0)
        {
            if(rowsField.Required!=false) throw new ArgumentException($"必填多行字段 {rowsField.Label} 至少需要一行明细");
            return new(["没有可计算的明细行"]);
        }
        var output=new List<string>();
        for(var rowIndex=0;rowIndex<rows.Count;rowIndex++)
        {
            var numbers=new Dictionary<string,decimal>(baseNumbers,StringComparer.Ordinal);
            var texts=new Dictionary<string,string>(baseTexts,StringComparer.Ordinal);
            var dates=new Dictionary<string,DateOnly?>(baseDates,StringComparer.Ordinal);
            for(var c=0;c<rowsField.Columns!.Length;c++)
            {
                var column=rowsField.Columns[c];
                var raw=rows[rowIndex][c];
                if(raw.Length==0)
                {
                    if(column.Type=="text"||column.Type=="select"){texts[column.Key]="";if(column.Type=="select")numbers[column.Key]=0;}
                    else if(column.Type=="date") dates[column.Key]=null;
                    else numbers[column.Key]=0;
                    continue;
                }
                if(column.Type=="text") texts[column.Key]=raw;
                else if(column.Type=="date")
                {
                    if(!ValidDate(raw)) throw new ArgumentException($"明细行第 {rowIndex+1} 行：{column.Label} 需要 yyyy-MM-dd 格式");
                    dates[column.Key]=DateOnly.ParseExact(raw,"yyyy-MM-dd",Invariant);
                }
                else if(column.Type=="select")
                {
                    int index=column.Choices is null?-1:Array.IndexOf(column.Choices,raw);
                    if(index<0) throw new ArgumentException($"明细行第 {rowIndex+1} 行：{column.Label} 必须从 choices 中选择一个有效选项");
                    texts[column.Key]=raw;
                    numbers[column.Key]=index+1;
                }
                else
                {
                    if(!Numeric(raw,out var number))
                        throw new ArgumentException($"明细行第 {rowIndex+1} 行：{column.Label} 需要十进制数字");
                    if(column.Type=="percent" && (number<0 || number>100))
                        throw new ArgumentException($"明细行第 {rowIndex+1} 行：{column.Label} 应在 0–100 之间（5 表示 5%）");
                    numbers[column.Key]=column.Type=="percent"?number/100:number;
                }
            }
            var lines=EvaluateRow(job,numbers,texts,dates,tables,numericTables);
            output.Add(Clip($"第 {rowIndex+1} 行："+(lines.Count==0?"无显示结果":string.Join(" · ",lines))));
        }
        return new(output.ToArray());
    }
}