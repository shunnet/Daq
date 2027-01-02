# 采集转发性能回归

在专用 Windows 测试机上使用 .NET 11 SDK 和 PowerShell 7.2+。从仓库根目录执行。常规 `dotnet test` 只在两端各跑 1 台、2 点、2 目标的功能样本，不写性能结果。

## 运行与对照

```powershell
$run = './tests/performance/Run.ps1'
# 同一个测试驱动和同一台机器。分别在基线和待测源码上执行，使用不同的新目录。
& $run -Devices 20 -PointsPerDevice 1000 -Seconds 60 -OutputDirectory ./tests/bin/base
& $run -Devices 20 -PointsPerDevice 1000 -Seconds 60 -OutputDirectory ./tests/bin/current -BaselineDirectory ./tests/bin/base

# 两端分别测试 20、100、500 台设备，单目标和双目标，按固定完整轮次结束。
& $run -Devices 20,100,500 -PointsPerDevice 1000 -Targets 1,2 -Batches 20
# 百万点
& $run -Devices 500 -PointsPerDevice 2000 -Targets 1,2 -Batches 5
# 按需选定一个时长，以下每个组合各跑 8、24 或 72 小时。另计启动、预热和故障恢复。
foreach ($hours in 8,24,72) {
    & $run -Hosts Web -Devices 100 -PointsPerDevice 1000 -Targets 2 -Seconds ($hours * 3600)
}
```

默认组合为 Web 和 Wpf，各 20 台 × 100 点 × 1、2 个目标，正常阶段 10 轮。`-Seconds` 非零时优先按时长，始终完成最后一轮。`-SlowMs` 默认 50。脚本先编译 Release，已手动编译同版本时可用 `-NoBuild`。每个组合独占一个测试进程，依次执行。总点数上限 100 万。脚本预留 2 GiB 并按每点 8 KiB 加每目标 2 KiB 检查空闲物理内存，运行中检查最近一次 GC 的高负载阈值。这是保护性估算，实际所需内存受宿主和插件影响。

## 测量边界

- 使用 `FakeDaq` 生成整型采样，通过实际 `DqaHandler` 订阅、Web `DeviceRuntime` 或 WPF `ConsoleDeviceModel` 消费、正式序列化与 `MqHandler` 转发。每设备每目标使用独立内存 IMq 代理，不接入现场设备、Broker 或 UI 渲染。
- 每轮每台设备发一批，收到所有目标回执并核对宿主成功数、末次状态和主题后才开始下一轮。包括模拟读值和测试代理的耗时及分配。单轮回执等待设 2 分钟取消期限。适合比较完整批次处理能力，不能推算持续超载下的排队上限。
- 预热一轮后测正常转发。再分别执行慢速、故障、恢复和改主题各一轮。每台设备的第一目标在慢速阶段延迟首条，在故障阶段拒收整批，其他目标继续成功。改主题后校验原驱动仍只订阅一次。结束时等待各宿主和插件释放。

## 结果

默认保存在 `tests/bin/performance/<时间>/`。同名 JSON 记录组合配置，JSONL 记录各阶段，正常阶段约每 30 秒在完整轮次边界追加一行。记录实际时长、点数、成功和失败消息数、整轮 P50/P95/P99 与最大耗时、进程分配、各代自然 GC 次数、暂停、CPU、托管内存和工作集。无强制 GC。中断后可检查已写入的窗口，完整组合才写入 `summary.csv`。

汇总以正常阶段的总点数除以总秒数，分配按每点计算，`WorstWindowP95Ms` 取各窗口 P95 的最大值，`ReconfigureMs` 包括改主题及其后首批完成。对照时匹配参数组合、运行时、处理器数量和 GC 模式。吞吐变化率为正表示更快，分配变化率为负表示每点更省。机器负载和电源策略需保持一致。可在获得稳定基线后额外指定 `-MaxRegressionPercent 10`，任一组合吞吐下降或分配增加超过示例阈值 10% 时，脚本在输出结果后报错退出。
