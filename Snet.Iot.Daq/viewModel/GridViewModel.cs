using CommunityToolkit.Mvvm.Input;
using Snet.Iot.Daq.Core.mvvm;
using Snet.Iot.Daq.handler;
using Snet.Iot.Daq.tray;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Snet.Iot.Daq.viewModel
{
    /// <summary>统一列表的右键选中和菜单显示规则，避免菜单作用于上一次选中的记录。</summary>
    public abstract class GridViewModel : BindNotify
    {
        /// <summary>菜单打开时再次确认选中项，兼容键盘调用菜单。</summary>
        public IAsyncRelayCommand DataGrid_ContextMenuOpening { get; } = new AsyncRelayCommand<ContextMenuEventArgs>(OnContextMenuOpeningAsync);

        /// <summary>打开菜单前切换至鼠标命中的行，点击空白时清空选择。</summary>
        public IAsyncRelayCommand DataGrid_PreviewMouseRightButtonDown { get; } = new AsyncRelayCommand<MouseButtonEventArgs>(OnPreviewMouseRightButtonDownAsync);

        /// <summary>子元素也可发起菜单事件，沿原始来源定位所属表格。</summary>
        private static Task OnContextMenuOpeningAsync(ContextMenuEventArgs? e)
        {
            if (e?.OriginalSource is DependencyObject source &&
                ContextMenuHandler.FindAncestor<DataGrid>(source) is { SelectedItem: null })
                e.Handled = true;

            return Task.CompletedTask;
        }

        /// <summary>行内容可能是文本、图标等子元素，不能假定路由事件的来源就是表格。</summary>
        private static Task OnPreviewMouseRightButtonDownAsync(MouseButtonEventArgs? e)
        {
            if (e?.OriginalSource is not DependencyObject source)
                return Task.CompletedTask;

            if (ContextMenuHandler.FindAncestor<DataGridRow>(source) is { } row &&
                ItemsControl.ItemsControlFromItemContainer(row) is DataGrid grid)
            {
                grid.SelectedItem = row.Item;
                if (MenuFocus.CanRestore(row)) row.Focus();
            }
            else if (ContextMenuHandler.FindAncestor<DataGrid>(source) is { } owner)
            {
                owner.UnselectAll();
                e.Handled = true;
            }
            return Task.CompletedTask;
        }
    }
}
