using System.Reflection;

namespace DxCore.Modules;

/// <summary>
/// 极简服务容器：单例 + 构造函数注入，零第三方依赖。
///
/// 为什么不用 Microsoft.Extensions.DependencyInjection：
/// 内核是自包含的单文件发布，多引一个包就多一份要跟环境包对齐的依赖；
/// 这里需要的只有「注册实例 / 注册工厂 / 按构造函数注入」三件事，80 行够了。
///
/// 约定：
///   * 一个服务类型只保留一份实例（工厂只执行一次），进程内共享；
///   * 构造函数注入选「参数最多且全部可解析」的那个，解析不了再看有默认值的参数；
///   * 没有注册的类型不会被反射偷偷 new —— 报错比默默造一个空对象好查。
/// </summary>
public sealed class DxServices
{
    private readonly Dictionary<Type, object> _instances = new();
    private readonly Dictionary<Type, Func<DxServices, object>> _factories = new();
    private readonly object _gate = new();

    /// <summary>注册一个现成实例。</summary>
    public DxServices Add<T>(T instance) where T : class
        => Add(typeof(T), instance);

    public DxServices Add(Type type, object instance)
    {
        lock (_gate)
        {
            _instances[type] = instance;
            _factories.Remove(type);
        }
        return this;
    }

    /// <summary>注册一个工厂；首次解析时执行，之后复用同一个实例。</summary>
    public DxServices Add<T>(Func<DxServices, T> factory) where T : class
    {
        lock (_gate)
        {
            _factories[typeof(T)] = s => factory(s);
            _instances.Remove(typeof(T));
        }
        return this;
    }

    public bool Has<T>() where T : class
    {
        lock (_gate) return _instances.ContainsKey(typeof(T)) || _factories.ContainsKey(typeof(T));
    }

    public T Get<T>() where T : class
        => TryGet<T>(out var value)
            ? value
            : throw new InvalidOperationException(
                $"没有注册服务 {typeof(T).Name}；请在 Capabilities.Register 里补上。");

    public bool TryGet<T>(out T value) where T : class
    {
        var ok = TryResolve(typeof(T), out var raw);
        value = ok ? (T)raw : null!;
        return ok;
    }

    /// <summary>按构造函数注入创建一个对象（模块、能力实现都用它）。</summary>
    public object Create(Type type)
    {
        var ctors = type.GetConstructors()
            .OrderByDescending(c => c.GetParameters().Length);

        foreach (var ctor in ctors)
        {
            var ps = ctor.GetParameters();
            var args = new object?[ps.Length];
            var ok = true;
            for (var i = 0; i < ps.Length; i++)
            {
                if (TryResolve(ps[i].ParameterType, out var arg)) { args[i] = arg; continue; }
                if (ps[i].HasDefaultValue) { args[i] = ps[i].DefaultValue; continue; }
                ok = false;
                break;
            }
            if (ok) return ctor.Invoke(args);
        }

        var wanted = type.GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Select(p => p.ParameterType.Name)
            .Distinct();
        throw new InvalidOperationException(
            $"无法构造 {type.Name}：构造函数依赖的服务没有注册（{string.Join(", ", wanted)}）");
    }

    public void Clear()
    {
        lock (_gate)
        {
            _instances.Clear();
            _factories.Clear();
        }
    }

    private bool TryResolve(Type type, out object value)
    {
        lock (_gate)
        {
            if (_instances.TryGetValue(type, out var hit))
            {
                value = hit;
                return true;
            }
            if (_factories.TryGetValue(type, out var factory))
            {
                var made = factory(this);
                _instances[type] = made;      // 单例：工厂只跑一次
                _factories.Remove(type);
                value = made;
                return true;
            }
        }
        value = null!;
        return false;
    }
}
