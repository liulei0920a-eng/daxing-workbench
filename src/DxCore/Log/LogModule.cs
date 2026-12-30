using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Log;

/// <summary>log.tail：lines 为 null 时按 200 行。</summary>
public sealed record LogTailRequest(int? Lines);

/// <summary>
/// log.* —— 应用日志的查看与清空（两端都注册）。
///
/// 只读最后 N 行：日志可能几十 MB，整份读进内存会让界面卡一下。
/// </summary>
public sealed class LogModule : IDxModule
{
    public string Name => "log";

    public void Register(IRpcMap map)
    {
        map.Handle<LogTailRequest, JsonObject>("log.tail", r => Tail(r.Lines ?? 200));
        map.Handle<EmptyRequest, JsonObject>("log.clear", _ => Clear());
    }

    private static JsonObject Tail(int limit)
    {
        try
        {
            var arr = new JsonArray();
            foreach (var line in Store.TailLog(limit)) arr.Add(line);
            return new JsonObject { ["lines"] = arr };
        }
        catch (Exception e)
        {
            throw new InvalidOperationException($"读取日志失败：{e.Message}");
        }
    }

    private static JsonObject Clear()
    {
        var res = Store.ClearLog();
        if (res["ok"]?.GetValue<bool>() == true) Store.Log("日志已清空（来自 Avalonia 界面）");
        return res;
    }
}
