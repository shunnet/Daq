#Requires -Version 7.2
[CmdletBinding()]
param(
    [ValidateSet('Web','Wpf')] [string[]] $Hosts = @('Web','Wpf'),
    [ValidateRange(1,5000)] [int[]] $Devices = @(20),
    [ValidateRange(1,1000000)] [int] $PointsPerDevice = 100,
    [ValidateRange(1,4)] [int[]] $Targets = @(1,2),
    [ValidateRange(1,1000000)] [int] $Batches = 10,
    [ValidateRange(0,259200)] [int] $Seconds = 0,
    [ValidateRange(1,10000)] [int] $SlowMs = 50,
    [string] $OutputDirectory = (Join-Path $PSScriptRoot "../bin/performance/$(Get-Date -Format yyyyMMdd-HHmmss-fff)"),
    [string] $BaselineDirectory,
    [ValidateRange(0,100)] [double] $MaxRegressionPercent,
    [switch] $NoBuild
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$gate = $PSBoundParameters.ContainsKey('MaxRegressionPercent')
if (!$Hosts.Count -or !$Devices.Count -or !$Targets.Count) { throw '宿主、设备数和目标数均不能为空。' }
if ($gate -and !$BaselineDirectory) { throw '指定回归阈值时必须提供基线目录。' }
if (Test-Path -LiteralPath $OutputDirectory) { throw "为保留原始结果，请选用新目录 $OutputDirectory" }
$baseline = if ($BaselineDirectory) { Import-Csv -LiteralPath (Join-Path $BaselineDirectory 'summary.csv') }
$project = Join-Path $PSScriptRoot '../Snet.Iot.Daq.Tests.csproj'
if (!$NoBuild) {
    dotnet build $project -c Release --nologo -v:q
    if ($LASTEXITCODE) { throw 'Release 编译失败。' }
}
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$regressions = @()
Write-Host "性能数据目录 $folder"

# 同一时刻只运行一个组合。每次新建测试进程，避免上组的堆大小与静态缓存影响下一组。
foreach ($kind in $Hosts) {
    $platform = if ($kind -eq 'Web') { 'Web' } else { 'Wpf' }
    foreach ($count in $Devices) {
        foreach ($targetCount in $Targets) {
            $points = [long]$count * $PointsPerDevice
            if ($points -gt 1000000) { throw '每组最多 100 万点。' }
            $required = 2GB + $points * (8KB + $targetCount * 2KB)
            if ((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory * 1KB -lt $required) {
                throw "空闲物理内存不足，按配置估算应至少有 $([math]::Ceiling($required / 1MB)) MiB。"
            }
            $id = "$platform-$count-$PointsPerDevice-$targetCount-$Batches-$Seconds-$SlowMs"
            $old = @($baseline | Where-Object Case -EQ $id)
            if (Test-Path -LiteralPath (Join-Path $folder "$id.json")) { throw "矩阵组合重复 $id" }
            if ($BaselineDirectory -and $old.Count -ne 1) { throw "找不到唯一的同条件基线 $id" }
            $prefix = Join-Path $folder $id
            [ordered]@{
                Host = $platform; Devices = $count; PointsPerDevice = $PointsPerDevice; Targets = $targetCount
                Batches = $Batches; Seconds = $Seconds; SlowMs = $SlowMs
            } | ConvertTo-Json | Set-Content -LiteralPath "$prefix.json" -Encoding utf8
            Write-Host "正在运行 $id"
            dotnet test $project -c Release --no-build --nologo --filter 'FullyQualifiedName~HostPerformanceTests.ForwardingMatrix' `
                --environment "SNET_DAQ_PERF_CASE=$prefix.json"
            if ($LASTEXITCODE) { throw "性能测试失败 $id" }

            # 每行包含一个完整窗口，按实际完成点数加权；慢速等阶段单独保留在原始数据中。
            $rows = @(Get-Content -LiteralPath "$prefix.jsonl" | ConvertFrom-Json)
            $normal = @($rows | Where-Object Phase -EQ normal)
            if (!$normal.Count -or $rows[-1].Phase -ne 'reconfigure') { throw "结果不完整 $id" }
            $total = ($normal | Measure-Object Points -Sum).Sum
            $speed = $total / ($normal | Measure-Object Seconds -Sum).Sum
            $bytes = ($normal | Measure-Object AllocatedBytes -Sum).Sum / $total
            $row = [ordered]@{
                Case = $id; Runtime = $normal[0].Runtime; Processors = $normal[0].ProcessorCount; ServerGC = $normal[0].IsServerGC
                PointsPerSecond = $speed; BytesPerPoint = $bytes
                WorstWindowP95Ms = ($normal | Measure-Object P95Ms -Maximum).Maximum
                PeakWorkingSetMiB = ($rows | Measure-Object PeakWorkingSet64 -Maximum).Maximum / 1MB
                PauseMs = ($normal | Measure-Object PauseMs -Sum).Sum
                Gen2 = ($normal | Measure-Object Gen2 -Sum).Sum
                ReconfigureMs = $rows[-1].MaxMs; SpeedChangePct = $null; AllocationChangePct = $null
            }
            if ($BaselineDirectory) {
                $prior = $old[0]
                if ($row.Runtime -ne $prior.Runtime -or $row.Processors -ne $prior.Processors -or
                    [string]$row.ServerGC -ne $prior.ServerGC) { throw "运行环境与基线不同 $id" }
                $row.SpeedChangePct = 100 * ($speed / [double]$prior.PointsPerSecond - 1)
                $row.AllocationChangePct = 100 * ($bytes / [double]$prior.BytesPerPoint - 1)
                if ($gate -and ($row.SpeedChangePct -lt -$MaxRegressionPercent -or
                    $row.AllocationChangePct -gt $MaxRegressionPercent)) { $regressions += $id }
            }
            [pscustomobject]$row | Export-Csv -LiteralPath (Join-Path $folder 'summary.csv') -Append
            [pscustomobject]$row | Format-List
        }
    }
}
if ($regressions.Count) { throw "以下组合超出允许回归幅度 $MaxRegressionPercent% $regressions" }
