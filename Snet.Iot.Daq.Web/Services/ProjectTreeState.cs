using System.Runtime.CompilerServices;

namespace Snet.Iot.Daq.Web.Services;

/// <summary>
/// 每个 Blazor 电路分别维护项目树、详情树的选中与展开状态。业务节点跨电路共享，不写入界面操作，
/// 防止另一窗口重绘后选中行与详情错位。弱引用让已删除节点及其所属树可及时回收。
/// </summary>
/// <typeparam name="T">项目树或详情树节点，两类树分别解析独立的作用域实例。</typeparam>
public sealed class ProjectTreeState<T> where T : class, ITreeViewModel<T>
{
    /// <summary>仅存储与导入时展开状态不同的节点。所有访问由同一电路的渲染上下文串行执行。</summary>
    private readonly ConditionalWeakTable<T, object> _toggled = new();
    private static readonly object Marker = new();
    private WeakReference<T>? _selected;

    /// <summary>当前电路内唯一选中的节点。节点被删除或已经回收时无选中项。</summary>
    public T? Selected
    {
        get => _selected is not null && _selected.TryGetTarget(out var node) ? node : null;
        set => _selected = value is null ? null : new WeakReference<T>(value);
    }

    /// <summary>未曾操作的节点沿用导入配置的初始展开状态。</summary>
    public bool IsExpanded(T node) => node.IsExpanded != _toggled.TryGetValue(node, out _);

    /// <summary>切换单个父节点，仅影响当前浏览器电路。</summary>
    public void Toggle(T node) => SetExpanded(node, !IsExpanded(node));

    /// <summary>批量操作和父链展开共用同一状态入口，不递归扫描其他设备的点位。</summary>
    public void SetExpanded(T node, bool expanded)
    {
        if (node.IsExpanded == expanded) _toggled.Remove(node);
        else _toggled.AddOrUpdate(node, Marker);
    }
}
