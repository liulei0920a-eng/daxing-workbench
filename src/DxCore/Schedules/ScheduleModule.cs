using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Modules;

namespace DxCore.Schedules;

/// <summary>
/// schedule.* —— 定时任务管理：列表、查询、可用插件接口、增删改、立即执行。
/// 同时把 IScheduleCapability 暴露给声明了 automation 权限的原生插件。
/// </summary>
public sealed class ScheduleModule : IDxModule, IScheduleCapability
{
    private readonly ScheduleEngine _engine;

    public ScheduleModule() : this(new ScheduleEngine(new ScheduledTaskStore(
        Path.Combine(Store.AppDir(), "schedules.json"))))
    {
    }

    internal ScheduleModule(ScheduleEngine engine)
    {
        _engine = engine;
    }

    public string Name => "schedule";

    public void Register(IRpcMap map)
    {
        map.Handle<ScheduleListRequest, ScheduleListResult>("schedule.list",
            r => _engine.List(r.IncludeDisabled ?? true));
        map.Handle<ScheduleGetRequest, ScheduleTaskDto>("schedule.get",
            r => _engine.Get(r.Id ?? "") ?? throw RpcException.NotFound("定时任务"));
        map.Handle<EmptyRequest, ScheduleMethodListResult>("schedule.methods",
            _ =>
            {
                var methods = _engine.Methods();
                return new ScheduleMethodListResult(methods, methods.Count);
            });
        map.Handle<ScheduleCreateRequest, ScheduleTaskDto>("schedule.create",
            r => _engine.Create(r));
        map.Handle<ScheduleUpdateRequest, ScheduleTaskDto>("schedule.update",
            r => _engine.Update(r));
        map.Handle<ScheduleDeleteRequest, ScheduleDeleteResult>("schedule.delete",
            r => _engine.Delete(r.Id ?? ""));
        map.Handle<ScheduleRunRequest, ScheduleTaskDto>("schedule.run",
            r => _engine.Run(r.Id ?? ""));
    }

    public void Start() => _engine.Start();

    public void Shutdown() => _engine.Stop();

    public IReadOnlyList<ScheduleTaskDto> List(bool includeDisabled = true) => _engine.List(includeDisabled).Tasks;

    public ScheduleTaskDto? Get(string id) => _engine.Get(id);

    public IReadOnlyList<ScheduleMethodDto> Methods() => _engine.Methods();

    public ScheduleTaskDto Create(ScheduleCreateRequest request) => _engine.Create(request);

    public ScheduleTaskDto Update(ScheduleUpdateRequest request) => _engine.Update(request);

    public ScheduleDeleteResult Delete(string id) => _engine.Delete(id);

    public ScheduleTaskDto Run(string id) => _engine.Run(id);
}
