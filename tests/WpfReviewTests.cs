using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.graph;
using Snet.Iot.Daq.viewModel;
using Snet.Model.data;
using System.Reflection;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>在独立 STA 线程上验证真实 WPF 行容器和命令，无需显示窗口或连接设备。</summary>
public sealed class WpfReviewTests
{
    /// <summary>右键命中内联文本时选择对应行，命中留白时取消选择，不能沿用之前的菜单目标。</summary>
    [Fact]
    public async Task RightClick_SelectsRowFromInlineAndClearsOnBackground()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var model = new SelectAddressModel();
                var grid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false };
                grid.Columns.Add(new DataGridTextColumn { Binding = new Binding(".") });
                grid.ItemsSource = new[] { "opc", "opc2" };
                grid.SelectedIndex = 0;
                // 隐藏的呈现源触发 Loaded，让 DataGrid 生成与实际窗口一致的行和单元格容器。
                using var host = new HwndSource(new HwndSourceParameters("WpfReview", 500, 200)
                {
                    WindowStyle = unchecked((int)0x80000000) // WS_POPUP，不设置 WS_VISIBLE。
                }) { RootVisual = grid };
                grid.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                grid.Measure(new Size(500, 200));
                grid.Arrange(new Rect(0, 0, 500, 200));
                grid.UpdateLayout();

                var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(1));
                var cell = Assert.IsType<TextBlock>(grid.Columns[0].GetCellContent(row));
                var inline = new Run("opc2");
                cell.Inlines.Add(inline);
                model.DataGrid_PreviewMouseRightButtonDown.Execute(RightClick(inline));
                Assert.Equal(1, grid.SelectedIndex);

                var blank = RightClick(grid);
                model.DataGrid_PreviewMouseRightButtonDown.Execute(blank);
                Assert.True(blank.Handled);
                Assert.Null(grid.SelectedItem);
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
    }

    /// <summary>模拟鼠标事件初始来源，保留命中文本而非其所属表格。</summary>
    private static MouseButtonEventArgs RightClick(DependencyObject source) =>
        new(Mouse.PrimaryDevice, 0, MouseButton.Right)
        {
            RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent,
            Source = source
        };

    /// <summary>项目树清空时，旧命令不会访问空选项或弹出测试对话框。</summary>
    [Fact]
    public async Task DeviceCommands_IgnoreMissingSelection()
    {
        Assert.Null(new SelectDeviceModel().GetValue());
        var details = new ProjectDetailsModel();
        await details.ReadAsync();
        await details.WriteAsync();
    }

    /// <summary>模拟首批错误回调抛异常，校验后续批次仍持续消费，且停止后能排空任务。</summary>
    [Fact]
    public async Task CollectionQueue_ContinuesAfterCallbackFailure()
    {
        await using var model = new ConsoleDeviceModel();
        var plugin = new PluginConfigModel();
        var graph = new CommunicationGraph("opc", plugin, new(), false);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var type = typeof(ConsoleDeviceModel);
        type.GetField("_graph", flags)!.SetValue(model, graph);
        type.GetProperty("DaqData", flags)!.SetValue(model, plugin);

        var count = 0;
        Func<PluginConfigModel, BaseModel, Task> callback = (_, _) =>
            ++count == 1 ? Task.FromException(new InvalidOperationException("fixture callback")) : Task.CompletedTask;
        type.GetField("ResultAsync", flags)!.SetValue(model, callback);

        var channel = Channel.CreateBounded<EventDataResult>(2);
        Assert.True(channel.Writer.TryWrite(new EventDataResult(false, "first", null)));
        Assert.True(channel.Writer.TryWrite(new EventDataResult(false, "second", null)));
        channel.Writer.Complete();
        var token = TestContext.Current.CancellationToken;
        var consume = type.GetMethod("DataSyncChannelDataEventAsync", flags)!;
        var task = Assert.IsAssignableFrom<Task>(consume.Invoke(model, [channel.Reader, token]));
        await task.WaitAsync(TimeSpan.FromSeconds(10), token);
        Assert.Equal(2, count);
    }
}
