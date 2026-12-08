using Snet.Iot.Daq.Core.@interface;

namespace Snet.Iot.Daq.Core.data;

/// <summary>已打开的设备详情页，标题直接绑定项目节点，设备配置更新时与左侧树同步。</summary>
public sealed class ProjectDetailsTabControlModel(IProjectTreeViewModel project, object content)
{
    /// <summary>此页展示的项目设备；节点名称和插件信息由配置同步流程更新。</summary>
    public IProjectTreeViewModel Project { get; } = project;

    /// <summary>设备详情视图。</summary>
    public object Content { get; } = content;
}
