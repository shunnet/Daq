using ScottPlot.Plottables;
using ScottPlot.WPF;
using Snet.Log;
using Snet.Utility;
using System.Text.Json.Serialization;

namespace Snet.Iot.Daq.chart
{
    /// <summary>
    /// 图表数据定义类，包含图表基础配置和线条模型基类。
    /// </summary>
    public class ChartData
    {
        /// <summary>
        /// 基础数据
        /// </summary>
        public class Basics
        {
            /// <summary>
            /// 唯一标识符
            /// </summary>
            public string SN { get; set; } = Guid.NewGuid().ToUpperNString();
            /// <summary>
            /// 图表控件，不能为空
            /// </summary>
            [JsonIgnore]
            public required WpfPlot ChartControl { get; set; }
            /// <summary>
            /// X轴标题
            /// </summary>
            public string? XTitle { get; set; }
            /// <summary>
            /// Y轴标题
            /// </summary>
            public string? YTitle { get; set; }
            /// <summary>
            /// X轴标题英语
            /// </summary>
            public string? XTitleEN { get; set; }
            /// <summary>
            /// Y轴标题英语
            /// </summary>
            public string? YTitleEN { get; set; }

            /// <summary>
            /// 隐藏grid线条
            /// </summary>
            public bool HideGrid { get; set; } = true;

            /// <summary>
            /// 线条标题在最右侧<br/>
            /// 线条过多时使用
            /// </summary>
            public bool LegendRight { get; set; }

            /// <summary>
            /// 移除所有线条右键菜单
            /// </summary>
            public bool LineRemove { get; set; }

            /// <summary>
            /// 移除所有线条数据的右键菜单
            /// </summary>
            public bool DataRemove { get; set; }

            /// <summary>
            /// 是否需要线条调整右键菜单
            /// </summary>
            public bool LineAdjust { get; set; }

            /// <summary>
            /// 刷新时间
            /// </summary>
            public int RefreshTime { get; set; } = 100;

            /// <summary>
            /// Y轴的十字准线数据
            /// </summary>
            public bool YCrosshairText { get; set; }

            /// <summary>
            /// X轴的十字准线数据
            /// </summary>
            public bool XCrosshairText { get; set; }
        }

        /// <summary>
        /// 模型基类
        /// </summary>
        public class ModelBase
        {
            /// <summary>
            /// 唯一标识符
            /// </summary>
            public string SN { get; set; } = Guid.NewGuid().ToUpperNString();
            /// <summary>
            /// 标题
            /// </summary>
            public string? Title { get; set; }

            /// <summary>
            /// 标题英语
            /// </summary>
            public string? TitleEN { get; set; }

            /// <summary>
            /// 线条颜色<br/>
            /// 16进制的颜色数据<br/>
            /// #00FFFF
            /// </summary>
            public string? Color { get; set; }

            /// <summary>
            /// 线条宽度
            /// </summary>
            public float Width { get; set; } = 1.5f;
        }
        /// <summary>
        /// 创建一个只有Y轴的实时数据展示
        /// </summary>
        public class DataLoggerModel : ModelBase
        {
            /// <summary>
            /// 最大值<br/>
            /// 超过则不做显示<br/>
            /// nan表示不限制
            /// </summary>
            public double MaxValue { get; set; } = double.NaN;

            /// <summary>
            /// 最小值<br/>
            /// 超过则不做显示<br/>
            /// nan表示不限制
            /// </summary>
            public double MinValue { get; set; } = double.NaN;
        }

        /// <summary>
        /// DataLogger数据源<br/>
        /// 对内的保护对象
        /// </summary>
        protected internal class DataLoggerSource
        {
            /// <summary>
            /// 控件
            /// </summary>
            public required WpfPlot plot { get; set; }

            /// <summary>
            /// 数据传入的模型
            /// </summary>
            public required DataLoggerModel model { get; set; }
            /// <summary>
            /// 数据记录器
            /// </summary>
            public required DataLogger logger { get; set; }

            /// <summary>
            /// 保留的最大数据点数<br/>
            /// 超出后丢弃最旧数据，防止图表数据无限增长导致内存持续上升
            /// </summary>
            private const int MaxDataCount = Core.monitoring.MonitorChart.Capacity;

            /// <summary>
            /// 数据（固定容量队列，只保留最近 MaxDataCount 个点）
            /// </summary>
            private readonly Queue<double> data = new(MaxDataCount);

            /// <summary>
            /// 自上次重建 DataLogger 以来新增的数据点数
            /// </summary>
            private int sinceRebuild;

            /// <summary>
            /// 更新数据
            /// </summary>
            /// <param name="v">值</param>
            public void Update(double v)
            {
                // 数据队列和 ScottPlot 对象由控件线程共同拥有，更新、清空和导出不能交错访问。
                if (!plot.Dispatcher.CheckAccess())
                {
                    plot.Dispatcher.Invoke(() => Update(v));
                    return;
                }
                bool hasMax = !double.IsNaN(model.MaxValue);
                bool hasMin = !double.IsNaN(model.MinValue);

                if ((hasMin && v < model.MinValue) || (hasMax && v > model.MaxValue))
                {
                    LogHelper.Verbose(message: $"{model.SN} {v} exceed limit value", foldername: "Chart\\Source");
                    return;
                }

                logger.Add(v);
                data.Enqueue(v);
                sinceRebuild++;

                if (data.Count > MaxDataCount)
                {
                    data.Dequeue();
                    // 定期重建 DataLogger，避免其内部数据集合无限增长（重建成本约 MaxDataCount 次 Add，低频触发）
                    if (sinceRebuild >= MaxDataCount)
                    {
                        sinceRebuild = 0;
                        RebuildLogger();
                    }
                }
            }

            /// <summary>
            /// 用保留的数据重建 DataLogger 内部数据
            /// </summary>
            private void RebuildLogger()
            {
                logger.Clear();
                foreach (double value in data)
                {
                    logger.Add(value);
                }
            }

            /// <summary>
            /// 在控件线程清空曲线及其数据队列；后台调用同步等待调度完成
            /// </summary>
            public void Clear()
            {
                if (!plot.Dispatcher.CheckAccess())
                {
                    plot.Dispatcher.Invoke(Clear);
                    return;
                }
                data.Clear();
                sinceRebuild = 0;
                logger.Data.Clear();
                logger.Clear();
            }

            /// <summary>
            /// 在控件线程读取 XY 轴独立数组快照；后台调用同步等待调度完成
            /// </summary>
            /// <returns>Y 值为当前保留的数据，X 值为对应的顺序索引；调用方可以独立修改数组。</returns>
            public (double[] Ys, double[] Xs) Get()
            {
                if (!plot.Dispatcher.CheckAccess())
                    return plot.Dispatcher.Invoke(Get);
                if (data.Count > 0)
                {
                    double[] ys = data.ToArray();
                    double[] xs = new double[ys.Length];
                    for (int i = 0; i < ys.Length; i++)
                        xs[i] = i;
                    return (ys, xs);
                }
                return ([], []);
            }


        }
    }
}
