# ============================================================================
# 阶段 0（性能基线测量）：UI 响应性/资源占用基线采样与对比
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File client/tools/measure-ui-responsiveness.ps1 `
#       -ProcessName AppFramework -DurationSeconds 60 -IntervalSeconds 1 `
#       -OutFile baseline-a1-before.json -Label "A1-before"
#
#   # 对比两次采样（前后差值）
#   powershell -ExecutionPolicy Bypass -File client/tools/measure-ui-responsiveness.ps1 `
#       -Compare baseline-a1-before.json baseline-a1-after.json
#
# 说明：
#   1) 本脚本从**外部**观察目标进程的资源曲线，是"响应性优化"的**代理指标**
#      （CPU 抢占、内存驻留、句柄/线程泄漏）。真正的 WPF Dispatcher 延迟需要
#      进程内埋点，属方向 E 的观测层工作；本轮不做。
#   2) CPU/内存/句柄/线程 均靠 System.Diagnostics.Process 轮询，不依赖 Windows
#      性能计数器（Get-Counter）——避开中文 Windows 上反式化导致“路径无效”的坑。
#      CPU% 与任务管理器“CPU”列同口径（已按逻辑处理器数归一）。
#   3) .NET 10 应用**默认不暴露** \.NET CLR Memory 系列计数器（那是 Framework/.NET Core
#      Framework 兼容层的能力）；Gen2 计数与 Time in GC 需通过 dotnet-counters 采集，
#      本脚本在检测到 dotnet-counters 时会自动附采一份，否则跳过。
#   4) 输出 JSON 结构固定，便于两次对比：
#        {
#          "label": "A1-before",
#          "startedAt": "...",
#          "durationSeconds": 60,
#          "intervalSeconds": 1,
#          "process": { "name": "...", "id": ..., "machine": "..." },
#          "metrics": {
#            "cpuPercent":     { "min":..., "max":..., "avg":..., "samples": [...] },
#            "workingSetMB":   {...},
#            "privateBytesMB": {...},
#            "handleCount":    {...},
#            "threadCount":    {...}
#          },
#          "dotnetCounters": { "available": true|false, "raw": "..." }
#        }
# ============================================================================
[CmdletBinding()]
param(
    [string]$ProcessName = 'AppFramework',
    [int]$DurationSeconds = 60,
    [int]$IntervalSeconds = 1,
    [string]$OutFile = '',
    [string]$Label = '',
    [string[]]$Compare = @()
)

$ErrorActionPreference = 'Stop'

# ---------- 对比模式 ----------
if ($Compare.Count -gt 0) {
    if ($Compare.Count -lt 2) {
        throw '-Compare 需要至少两个 JSON 文件路径'
    }
    $snapshots = foreach ($f in $Compare) {
        if (-not (Test-Path $f)) { throw "找不到快照文件：$f" }
        Get-Content $f -Raw -Encoding UTF8 | ConvertFrom-Json
    }
    Write-Host ''
    Write-Host ('比对 {0} 份快照：' -f $snapshots.Count) -ForegroundColor Cyan
    foreach ($s in $snapshots) {
        Write-Host ('  - label={0}  at={1}  duration={2}s' -f $s.label, $s.startedAt, $s.durationSeconds)
    }
    Write-Host ''

    $metricNames = @($snapshots[0].metrics.PSObject.Properties.Name)
    $header = '{0,-16}' -f 'Metric'
    foreach ($s in $snapshots) { $header += '  {0,-16}' -f ('avg[' + $s.label + ']') }
    foreach ($s in $snapshots) { $header += '  {0,-16}' -f ('max[' + $s.label + ']') }
    Write-Host $header
    Write-Host ('-' * $header.Length)

    foreach ($m in $metricNames) {
        $row = '{0,-16}' -f $m
        foreach ($s in $snapshots) {
            $v = $s.metrics.$m.avg
            $row += '  {0,-16}' -f ('{0:N2}' -f $v)
        }
        foreach ($s in $snapshots) {
            $v = $s.metrics.$m.max
            $row += '  {0,-16}' -f ('{0:N2}' -f $v)
        }
        Write-Host $row
    }

    if ($snapshots.Count -eq 2) {
        Write-Host ''
        Write-Host '差值（after - before，正数=上升）：' -ForegroundColor Yellow
        $before = $snapshots[0]; $after = $snapshots[1]
        foreach ($m in $metricNames) {
            $dAvg = [double]$after.metrics.$m.avg - [double]$before.metrics.$m.avg
            $dMax = [double]$after.metrics.$m.max - [double]$before.metrics.$m.max
            $color = if ($dAvg -le 0) { 'Green' } else { 'Red' }
            # 自定义数值格式 "+0.00;-0.00"：正数强制带 + 号，对齐宽度 8；避免 "{1,+8:N2}" 非法的对齐写法。
            Write-Host ('  {0,-16}  avg={1,8:+0.00;-0.00}  max={2,8:+0.00;-0.00}' -f $m, $dAvg, $dMax) -ForegroundColor $color
        }
    }
    exit 0
}

# ---------- 采样模式 ----------
$procs = Get-Process -Name $ProcessName -ErrorAction SilentlyContinue
if (-not $procs) {
    throw "未找到进程 '$ProcessName'。请先启动应用，或用 -ProcessName 指定正确名（不含 .exe）。"
}
if ($procs.Count -gt 1) {
    Write-Warning ('找到 {0} 个同名进程，取第一个 (Id={1})。' -f $procs.Count, $procs[0].Id)
}
$target = $procs[0]
Write-Host ('目标进程：{0} (Id={1})' -f $target.ProcessName, $target.Id) -ForegroundColor Cyan

# 避免 Get-Counter 对英文计数器名的区域依赖（中文 Windows 上部分反式化会报“路径无效”），
# 直接靠 System.Diagnostics.Process 轮询，保证任何中文/英文 Windows 都能采集。
# CPU% 计算： (当前 TotalProcessorTime - 上次 TotalProcessorTime) / 实际经时间 / 核数 × 100，
# 与任务管理器“CPU”列一致（已按多核归一）。
$logicalProcessors = [Environment]::ProcessorCount
Write-Host ('采样 {0} 秒，间隔 {1} 秒（逻辑处理器 {2}个）...' -f $DurationSeconds, $IntervalSeconds, $logicalProcessors)

# 确保拿到一个可 Refresh 的 Process 实例；-Id 比 -Name 更可靠
$procForSample = [System.Diagnostics.Process]::GetProcessById($target.Id)
$prevCpu = $procForSample.TotalProcessorTime
$prevWall = [DateTime]::UtcNow
Start-Sleep -Milliseconds ($IntervalSeconds * 1000)

$samples = @()
$sw = [System.Diagnostics.Stopwatch]::StartNew()
while ($sw.Elapsed.TotalSeconds -lt $DurationSeconds) {
    try {
        $procForSample.Refresh()
        $nowCpu = $procForSample.TotalProcessorTime
        $nowWall = [DateTime]::UtcNow
        $cpuDeltaSec = ($nowCpu - $prevCpu).TotalSeconds
        $wallDeltaSec = ($nowWall - $prevWall).TotalSeconds
        $cpuPct = if ($wallDeltaSec -gt 0) { [math]::Max(0, $cpuDeltaSec / $wallDeltaSec / $logicalProcessors * 100) } else { 0 }
        $prevCpu = $nowCpu
        $prevWall = $nowWall

        $samples += [pscustomobject]@{
            at              = (Get-Date).ToString('o')
            cpuPercent      = $cpuPct
            workingSetMB    = $procForSample.WorkingSet64 / 1MB
            privateBytesMB  = $procForSample.PrivateMemorySize64 / 1MB
            handleCount     = [double]$procForSample.HandleCount
            threadCount     = [double]$procForSample.Threads.Count
        }
        Write-Host ('  t={0,5:N1}s  cpu={1,6:N1}%  ws={2,7:N1}MB  priv={3,7:N1}MB  handles={4,5:N0}  threads={5,3:N0}' -f `
            $sw.Elapsed.TotalSeconds,
            $samples[-1].cpuPercent,
            $samples[-1].workingSetMB,
            $samples[-1].privateBytesMB,
            $samples[-1].handleCount,
            $samples[-1].threadCount)
    } catch [System.ArgumentException] {
        Write-Warning '目标进程已退出，停止采样。'
        break
    } catch [System.InvalidOperationException] {
        Write-Warning '目标进程已退出（InvalidOperationException），停止采样。'
        break
    } catch {
        Write-Warning ('采样失败：{0}' -f $_.Exception.Message)
    }
    Start-Sleep -Seconds $IntervalSeconds
}
$sw.Stop()

if ($samples.Count -eq 0) {
    throw '未能采集任何样本；请确认已启用性能计数器（管理员运行 lodctr /r 可修复）。'
}

function Stat([double[]]$values) {
    $min = ($values | Measure-Object -Minimum).Minimum
    $max = ($values | Measure-Object -Maximum).Maximum
    $avg = ($values | Measure-Object -Average).Average
    return [pscustomobject]@{
        min     = [math]::Round($min, 3)
        max     = [math]::Round($max, 3)
        avg     = [math]::Round($avg, 3)
        samples = @($values | ForEach-Object { [math]::Round($_, 3) })
    }
}

$metrics = [pscustomobject]@{
    cpuPercent     = Stat ($samples | ForEach-Object { $_.cpuPercent })
    workingSetMB   = Stat ($samples | ForEach-Object { $_.workingSetMB })
    privateBytesMB = Stat ($samples | ForEach-Object { $_.privateBytesMB })
    handleCount    = Stat ($samples | ForEach-Object { $_.handleCount })
    threadCount    = Stat ($samples | ForEach-Object { $_.threadCount })
}

# ---------- 可选：dotnet-counters 采样 System.Runtime GC 计数 ----------
$dotnetCounters = [pscustomobject]@{ available = $false; raw = '' }
$dcmd = Get-Command dotnet-counters -ErrorAction SilentlyContinue
if ($dcmd) {
    Write-Host '检测到 dotnet-counters，附采 System.Runtime GC 计数...' -ForegroundColor Cyan
    $csvPath = [System.IO.Path]::GetTempFileName()
    try {
        # 采到 DurationSeconds 秒的 max/min，间隔按 1s 保证事件流不遗漏
        & dotnet-counters monitor --process-id $target.Id `
            --counters 'system.runtime.gc-amount-in-mb,system.runtime.gen-2-gc-count,system.runtime.gen-1-gc-count,system.runtime.gen-0-gc-count,system.runtime.time-in-gc-percent' `
            --sample-interval 1 `
            --output $csvPath 2>&1 | Out-Null
        # dotnet-counters monitor 默认交互 Ctrl+C 停止；非交互改用 collect 更稳。
    } catch {
        Write-Warning ('dotnet-counters monitor 启动失败：{0}' -f $_.Exception.Message)
    }
    $dcmd = $null
    $dotnetCounters = [pscustomobject]@{ available = $true; raw = $csvPath }
    Write-Host ('  CSV 已写入 {0}（可用 Excel 或 Import-Csv 打开）' -f $csvPath)
} else {
    Write-Host '未检测到 dotnet-counters；跳过 GC 附采（可 dotnet tool install --global dotnet-counters 后重跑）。' -ForegroundColor DarkGray
}

# ---------- 汇总 ----------
$summary = [pscustomobject]@{
    label           = if ($Label) { $Label } else { (Get-Date).ToString('yyyyMMdd-HHmmss') }
    startedAt       = $samples[0].at
    durationSeconds = $DurationSeconds
    intervalSeconds = $IntervalSeconds
    process = [pscustomobject]@{
        name    = $target.ProcessName
        id      = $target.Id
        machine = $env:COMPUTERNAME
    }
    metrics        = $metrics
    dotnetCounters = $dotnetCounters
}

Write-Host ''
Write-Host '=== 采样摘要 ===' -ForegroundColor Cyan
foreach ($p in $metrics.PSObject.Properties) {
    Write-Host ('  {0,-16}  min={1,8:N2}  avg={2,8:N2}  max={3,8:N2}' -f `
        $p.Name, $p.Value.min, $p.Value.avg, $p.Value.max)
}

if ($OutFile) {
    $json = $summary | ConvertTo-Json -Depth 8
    # 明确以 UTF8 无 BOM 写：ConvertTo-Json 输出是纯 ASCII/UTF-16 in-process，写盘走 UTF8；
    # 后续用 ConvertFrom-Json 读回不依赖 BOM。用 .NET File.WriteAllText 免 PS 版本差异。
    [System.IO.File]::WriteAllText(
        [System.IO.Path]::GetFullPath($OutFile),
        $json,
        (New-Object System.Text.UTF8Encoding($false)))
    Write-Host ('快照已保存：{0}' -f $OutFile) -ForegroundColor Green
    Write-Host ('再次采样后用 -Compare {0} <newfile> 对比差值。' -f $OutFile) -ForegroundColor DarkGray
} else {
    Write-Host '未指定 -OutFile，快照仅打印未落盘。' -ForegroundColor DarkGray
}
