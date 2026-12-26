using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Snet.Iot.Daq.handler
{
    /// <summary>定位右键实际命中的控件，供表格和项目树共用。</summary>
    internal static class ContextMenuHandler
    {
        /// <summary>
        /// 从事件原始来源向上查找最近的指定控件，包括来源本身。
        /// 文本中的 Run 等内容元素不属于可视树，须沿内容宿主回到可视树。
        /// </summary>
        /// <typeparam name="T">所需容器类型。</typeparam>
        /// <param name="source">命中的元素，脱离控件树时可能为空。</param>
        /// <returns>最近的匹配控件，找不到时返回空。</returns>
        internal static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
        {
            while (source is not null)
            {
                if (source is T match)
                    return match;

                source = source switch
                {
                    Visual or Visual3D => VisualTreeHelper.GetParent(source),
                    ContentElement content => ContentOperations.GetParent(content) ?? LogicalTreeHelper.GetParent(content),
                    _ => LogicalTreeHelper.GetParent(source)
                };
            }
            return null;
        }
    }
}
