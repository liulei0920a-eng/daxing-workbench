using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DxCore.Ai;

/// <summary>模板里的一个输入框。required 变量没值（也没有默认值）时Run 会在起任务前报错。</summary>
public sealed record PromptVariable(string Name, string Label, string Default, bool Required)
{
    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["label"] = Label,
        ["default"] = Default,
        ["required"] = Required,
    };

    public static PromptVariable FromJson(JsonObject o)
    {
        var name = PromptTemplate.Text(o["name"]).Trim();
        if (name.Length == 0) throw new ArgumentException("模板变量缺少 name");
        return new PromptVariable(
            name,
            PromptTemplate.Text(o["label"]),
            PromptTemplate.Text(o["default"]),
            o["required"] is JsonValue rv && rv.TryGetValue<bool>(out var req) && req);
    }
}

/// <summary>
/// 一个提示词模板 = 一个 JSON 文件。字段与文件名同名，手工编辑即可新增 AI 小工具，无需改代码。
/// kind 取 chat / image / video / audio；model 为空时回落配置里的同类型模型。
/// </summary>
public sealed record PromptTemplate(
    string Id,
    string Name,
    string Description,
    string Kind,
    string Model,
    double? Temperature,
    string System,
    string Prompt,
    IReadOnlyList<PromptVariable> Variables,
    string Output)
{
    private static readonly Regex Placeholder =
        new(@"\{\{\s*([A-Za-z0-9_\-]+)\s*\}\}", RegexOptions.Compiled);

    /// <summary>列表页只要这几个字段，避免把大段提示词塞进每次刷新。</summary>
    public JsonObject ToSummary() => new()
    {
        ["id"] = Id,
        ["name"] = Name,
        ["description"] = Description,
        ["kind"] = Kind,
        ["model"] = Model,
        ["variables"] = VariablesJson(),
    };

    public JsonObject ToJson() => new()
    {
        ["id"] = Id,
        ["name"] = Name,
        ["description"] = Description,
        ["kind"] = Kind,
        ["model"] = Model,
        ["temperature"] = Temperature,
        ["system"] = System,
        ["prompt"] = Prompt,
        ["variables"] = VariablesJson(),
        ["output"] = Output,
    };

    public string ToJsonText() => ToJson().ToJsonString(Protocol.Indented);

    private JsonArray VariablesJson()
    {
        var arr = new JsonArray();
        foreach (var v in Variables) arr.Add(v.ToJson());
        return arr;
    }

    public static PromptTemplate FromJson(JsonObject o)
    {
        var id = Text(o["id"]).Trim();
        var name = Text(o["name"]).Trim();
        var prompt = Text(o["prompt"]);
        if (id.Length == 0) throw new ArgumentException("模板缺少 id");
        if (name.Length == 0) throw new ArgumentException("模板缺少 name");
        if (prompt.Length == 0) throw new ArgumentException($"模板「{name}」缺少 prompt");

        var kind = Text(o["kind"]).Trim().ToLowerInvariant();
        if (kind.Length == 0) kind = "chat";
        if (kind is not ("chat" or "image" or "video" or "audio"))
            throw new ArgumentException($"模板「{name}」的 kind 不支持：{kind}（可选 chat/image/video/audio）");

        double? temp = null;
        if (o["temperature"] is JsonValue tv)
        {
            if (tv.TryGetValue<double>(out var td)) temp = td;
            else if (tv.TryGetValue<int>(out var ti)) temp = ti;
        }

        var vars = new List<PromptVariable>();
        if (o["variables"] is JsonArray arr)
        {
            foreach (var node in arr)
                if (node is JsonObject vo) vars.Add(PromptVariable.FromJson(vo));
        }

        return new PromptTemplate(
            id, name, Text(o["description"]), kind, Text(o["model"]).Trim(), temp,
            Text(o["system"]), prompt, vars, Text(o["output"]).Trim());
    }

    /// <summary>只校验，不渲染。ai.prompt.run 用它把「缺变量」挡在起任务之前。</summary>
    public void Check(Dictionary<string, string> variables) => Resolve(variables);

    /// <summary>把 {{变量}} 换掉；必填变量缺失会抛带变量名的清晰错误。</summary>
    public string Render(Dictionary<string, string> variables) => Expand(Prompt, Resolve(variables));

    /// <summary>model / system 也允许写 {{变量}}，与 prompt 共用同一套替换。</summary>
    public static string Expand(string text, IReadOnlyDictionary<string, string> vars)
        => Placeholder.Replace(text ?? "", m =>
            vars.TryGetValue(m.Groups[1].Value, out var value) ? value : m.Value);

    /// <summary>变量表：显式传值优先，否则用模板里的 default；未知变量原样透传。</summary>
    public Dictionary<string, string> Resolve(Dictionary<string, string> variables)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in Variables)
        {
            var has = variables.TryGetValue(v.Name, out var given) && !string.IsNullOrEmpty(given);
            var value = has ? given! : v.Default;
            if (v.Required && string.IsNullOrWhiteSpace(value))
                throw new ArgumentException($"模板「{Name}」缺少必填变量：{v.Label}（{v.Name}）");
            result[v.Name] = value ?? "";
        }
        if (variables is not null)
            foreach (var kv in variables)
                if (!result.ContainsKey(kv.Key)) result[kv.Key] = kv.Value ?? "";
        return result;
    }

    internal static string Text(JsonNode? n)
        => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
}

/// <summary>
/// 提示词模板仓库。优先级：代码内置示例 &lt; 程序目录 prompts/ &lt; 数据目录 &lt;AppDir&gt;/prompts/。
/// 用户目录不存在时自动建，并在首次使用时落盘内置示例，用户直接改文件即可覆盖或新增模板。
/// </summary>
public sealed class PromptTemplateStore
{
    private readonly string _userDir;
    private readonly string _builtinDir;
    private readonly object _gate = new();
    private Dictionary<string, PromptTemplate> _items = new(StringComparer.OrdinalIgnoreCase);

    public PromptTemplateStore(string appDir)
    {
        _userDir = Path.Combine(appDir, "prompts");
        _builtinDir = Path.Combine(AppContext.BaseDirectory, "prompts");
        Reload();
    }

    public string UserDir => _userDir;

    public IReadOnlyList<PromptTemplate> List()
    {
        lock (_gate) return _items.Values
            .OrderBy(t => t.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public JsonObject ListJson()
    {
        var arr = new JsonArray();
        foreach (var t in List()) arr.Add(t.ToSummary());
        return new JsonObject { ["templates"] = arr, ["total"] = arr.Count, ["dir"] = _userDir };
    }

    public PromptTemplate? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_gate) return _items.TryGetValue(id.Trim(), out var t) ? t : null;
    }

    public JsonObject GetJson(string id)
    {
        var tpl = Get(id) ?? throw new FileNotFoundException($"找不到模板：{id}");
        return tpl.ToJson();
    }

    /// <summary>按 id 渲染模板，缺必填变量时抛带变量名的错误。</summary>
    public string Render(string id, Dictionary<string, string> variables)
        => (Get(id) ?? throw new FileNotFoundException($"找不到模板：{id}")).Render(variables);

    /// <summary>写到用户目录后重新加载；同 id 覆盖内置模板。</summary>
    public JsonObject SaveJson(JsonObject raw)
    {
        var tpl = PromptTemplate.FromJson(raw);
        try
        {
            Directory.CreateDirectory(_userDir);
            var file = Path.Combine(_userDir, SafeFileName(tpl.Id) + ".json");
            File.WriteAllText(file, tpl.ToJsonText(), new UTF8Encoding(false));
        }
        catch (Exception e)
        {
            throw new IOException($"保存模板失败：{e.Message}", e);
        }
        Reload();
        return GetJson(tpl.Id);
    }

    /// <summary>重新扫三个来源。单个坏文件只记日志跳过，不影响其他模板。</summary>
    public void Reload()
    {
        lock (_gate)
        {
            var merged = new Dictionary<string, PromptTemplate>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in Builtins) merged[t.Id] = t;
            LoadDir(_builtinDir, merged);
            try { Directory.CreateDirectory(_userDir); }
            catch (Exception e) { Store.Log($"[AI] 模板目录不可用：{_userDir}（{e.Message}）"); }
            LoadDir(_userDir, merged);
            Seed();
            _items = merged;
        }
    }

    private static void LoadDir(string dir, Dictionary<string, PromptTemplate> merged)
    {
        if (!Directory.Exists(dir)) return;
        string[] files;
        try { files = Directory.GetFiles(dir, "*.json"); }
        catch (Exception e) { Store.Log($"[AI] 读模板目录失败：{dir}（{e.Message}）"); return; }

        foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(file));
                if (node is JsonObject o)
                {
                    var t = PromptTemplate.FromJson(o);
                    merged[t.Id] = t;
                }
                else if (node is JsonArray arr)
                    foreach (var n in arr)
                        if (n is JsonObject item)
                        {
                            var t = PromptTemplate.FromJson(item);
                            merged[t.Id] = t;
                        }
            }
            catch (Exception e)
            {
                Store.Log($"[AI] 跳过模板 {Path.GetFileName(file)}：{e.Message}");
            }
        }
    }

    /// <summary>首次使用把内置示例写到用户目录，之后用户删改都以用户目录为准。</summary>
    private void Seed()
    {
        var marker = Path.Combine(_userDir, ".initialized");
        try
        {
            if (File.Exists(marker)) return;
            foreach (var t in Builtins)
            {
                var file = Path.Combine(_userDir, SafeFileName(t.Id) + ".json");
                if (!File.Exists(file)) File.WriteAllText(file, t.ToJsonText(), new UTF8Encoding(false));
            }
            File.WriteAllText(marker, "1");
        }
        catch (Exception e) { Store.Log($"[AI] 内置模板落盘跳过：{e.Message}"); }
    }

    private static string SafeFileName(string id)
    {
        var name = new string(id.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_').ToArray());
        return name.Length == 0 ? "template" : name;
    }

    /// <summary>
    /// 代码内置示例。构建脚本如果把 src/DxCore/Ai/prompts/ 拷到程序目录 prompts/，
    /// 那边的同名文件会先覆盖这里；两边内容目前保持一致。
    /// </summary>
    private static IReadOnlyList<PromptTemplate> Builtins
    {
        get
        {
            var list = new List<PromptTemplate>();
            foreach (var raw in new[] { TranslateSample, PosterSample })
            {
                try
                {
                    if (JsonNode.Parse(raw) is JsonObject o) list.Add(PromptTemplate.FromJson(o));
                }
                catch (Exception e) { Store.Log($"[AI] 内置模板解析失败：{e.Message}"); }
            }
            return list;
        }
    }

    private const string TranslateSample = """
        {
          "id": "translate",
          "name": "文本翻译",
          "description": "把一段文字翻译成指定语言，结果直接显示在任务里。",
          "kind": "chat",
          "model": "",
          "temperature": 0.3,
          "system": "你是严谨的翻译助手，只输出译文，不要解释。",
          "prompt": "把下面的文字翻译成{{target}}：\n\n{{text}}",
          "variables": [
            { "name": "text", "label": "待翻译文字", "default": "", "required": true },
            { "name": "target", "label": "目标语言", "default": "英文", "required": false }
          ],
          "output": ""
        }
        """;

    private const string PosterSample = """
        {
          "id": "poster",
          "name": "主题海报",
          "description": "按主题和风格生成一张海报图片，保存到 AI 输出目录。",
          "kind": "image",
          "model": "",
          "prompt": "设计一张主题为「{{topic}}」的海报，{{style}}风格，构图精致，高清。",
          "variables": [
            { "name": "topic", "label": "海报主题", "default": "", "required": true },
            { "name": "style", "label": "视觉风格", "default": "简约现代", "required": false },
            { "name": "size", "label": "尺寸（如 1024x1024）", "default": "", "required": false }
          ],
          "output": "海报"
        }
        """;
}
