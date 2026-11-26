# ============================================================================
#  冗余 ProjectReference 分析器（执行计划任务 H1 / §5.1-3）
#
#  目的：把「依赖图反映真实意图」这件事变成可复现的静态检查，而不是靠人肉扫 csproj。
#  判定口径（编译安全、行为中性）：
#    A 直接引用 B「冗余」 ⟺ B 能经 A 的【另一条】直接引用 C 传递可达（A→C→…→B）。
#    SDK 工程 ProjectReference 默认传递（本仓未设 PrivateAssets/DisableTransitiveProjectReferences），
#    故删掉这条直边后 A 仍能经 C 看到 B 的类型 → 编译不破。这正是「只保留直接表达了
#    依赖意图的那条边」的形式化：留下最短路径上必要的边，删掉被传递蕴含的重复边。
#
#  用法：
#    powershell -File check-project-references.ps1            # 只报告（默认）
#    powershell -File check-project-references.ps1 -Detailed  # 附传递路径
#  报告为退出码 0 的清单；不自动改 csproj（删除动作由人工/上层按逐工程核验后执行并 build 复验）。
# ============================================================================
[CmdletBinding()]
param(
    [switch]$Detailed,
    # -Apply：按本报告从各 csproj 删除冗余 ProjectReference 行（默认关，仅报告）。
    # 删除是行为中性的（经传递仍编译），但应用后必须 dotnet build 全量复验。
    [switch]$Apply
)

$ErrorActionPreference = 'Stop'

# —— 定位 client 根 ——
$ToolsDir  = $PSScriptRoot
$ClientDir = Split-Path -Parent $ToolsDir

# —— 收集所有 csproj：项目名 → (目录, 直接引用名集合) ——
$projects = @{}
Get-ChildItem -Recurse -LiteralPath $ClientDir -Filter *.csproj | ForEach-Object {
    $name = $_.BaseName
    $dir  = $_.DirectoryName
    [xml]$x = Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8
    $refs = New-Object 'System.Collections.Generic.HashSet[string]'
    foreach ($ig in $x.Project.ItemGroup) {
        foreach ($pr in @($ig.ProjectReference)) {
            if ($pr -and $pr.Include) {
                $leaf = (Split-Path $pr.Include -Leaf)
                $rn = $leaf -replace '\.csproj$', ''
                [void]$refs.Add($rn)
            }
        }
    }
    # 有 PrivateAssets/不传递 标记的直边不参与「传递可达」推导（保守：视为叶子）
    $nonTransitive = New-Object 'System.Collections.Generic.HashSet[string]'
    foreach ($ig in $x.Project.ItemGroup) {
        foreach ($pr in @($ig.ProjectReference)) {
            if ($pr -and $pr.PrivateAssets -and "$($pr.PrivateAssets)" -ne '') {
                [void]$nonTransitive.Add(((Split-Path $pr.Include -Leaf) -replace '\.csproj$',''))
            }
        }
    }
    $projects[$name] = [pscustomobject]@{
        Dir           = $dir
        Csproj        = $_.FullName
        Refs          = $refs
        NonTransitive = $nonTransitive
    }
}

function Get-Closure([string]$root) {
    # 从 root 出发、经传递可达的所有项目（不含自身）。NonTransitive 边不入队。
    $seen  = New-Object 'System.Collections.Generic.HashSet[string]'
    $stack = New-Object 'System.Collections.Generic.Stack[string]'
    if ($projects.ContainsKey($root)) {
        foreach ($r in $projects[$root].Refs) {
            if (-not $projects[$root].NonTransitive.Contains($r)) { $stack.Push($r) }
        }
    }
    while ($stack.Count -gt 0) {
        $cur = $stack.Pop()
        if ($seen.Contains($cur)) { continue }
        [void]$seen.Add($cur)
        if ($projects.ContainsKey($cur)) {
            foreach ($r in $projects[$cur].Refs) {
                if (-not $projects[$cur].NonTransitive.Contains($r) -and -not $seen.Contains($r)) { $stack.Push($r) }
            }
        }
    }
    # 前置逗号阻止 PowerShell 把 HashSet 展开成元素管道（空集合否则退化为 $null，
    # 使调用方 .Contains 报「对 Null 值表达式调用方法」）
    return ,$seen
}

# —— 逐边判定冗余 ——
$report = @()
foreach ($a in ($projects.Keys | Sort-Object)) {
    $refs = @($projects[$a].Refs)
    foreach ($b in $refs) {
        # 是否存在「另一条」直边 C，使 B 经 C 传递可达
        $via = $null
        foreach ($c in $refs) {
            if ($c -eq $b) { continue }
            if ($projects[$a].NonTransitive.Contains($c)) { continue }
            if ((Get-Closure $c).Contains($b)) { $via = $c; break }
        }
        if ($via) {
            $report += [pscustomobject]@{ Project = $a; Redundant = $b; AlsoVia = $via }
        }
    }
}

# —— 输出 ——
if ($report.Count -eq 0) {
    Write-Host '未发现冗余 ProjectReference（所有直边均不被其他直边传递蕴含）。' -ForegroundColor Green
    exit 0
}

Write-Host ('发现 {0} 条冗余 ProjectReference（可删，删后经传递仍编译）：' -f $report.Count) -ForegroundColor Yellow
$report | Group-Object Project | ForEach-Object {
    $list = ($_.Group | ForEach-Object { if ($Detailed) { "$($_.Redundant) (经 $($_.AlsoVia))" } else { $_.Redundant } }) -join ', '
    Write-Host ("  {0}`n      冗余: {1}" -f $_.Name, $list)
}
Write-Host ''
Write-Host '注：删除前请逐工程核对确无 <UseWPF>/内容/打包等非编译依赖，删后 dotnet build 全量复验。' -ForegroundColor DarkGray

# —— -Apply：按报告逐 csproj 删除冗余 ProjectReference 行 ——
if (-not $Apply) { exit 0 }

Write-Host ''
Write-Host '-Apply 已指定：开始按报告删除冗余 ProjectReference 行……' -ForegroundColor Cyan
$utf8NoBom = New-Object System.Text.UTF8Encoding($false, $true)
$utf8Bom   = New-Object System.Text.UTF8Encoding($true,  $true)
$removedTotal = 0
foreach ($grp in ($report | Group-Object Project)) {
    $proj = $projects[$grp.Name]
    if (-not $proj) { Write-Host "跳过（未定位 csproj）: $($grp.Name)" -ForegroundColor DarkYellow; continue }
    $drop = New-Object 'System.Collections.Generic.HashSet[string]'
    foreach ($it in $grp.Group) { [void]$drop.Add($it.Redundant) }

    $bytes = [IO.File]::ReadAllBytes($proj.Csproj)
    $hasBom = ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)
    $text = $utf8NoBom.GetString($bytes)
    if ($hasBom) { $text = $text.Substring(1) }  # 去掉解码出的 BOM 字符

    # 保留原行尾风格：按 \r\n 或 \n 拆分后原样重组
    $nl = if ($text -match "`r`n") { "`r`n" } else { "`n" }
    $lines = $text -split "`r`n|`n"
    $kept = New-Object 'System.Collections.Generic.List[string]'
    $removedHere = 0
    foreach ($ln in $lines) {
        if ($ln -match '<ProjectReference' -and $ln -match 'Include="([^"]+)"') {
            $leaf = (Split-Path ($matches[1]) -Leaf) -replace '\.csproj$',''
            if ($drop.Contains($leaf)) { $removedHere++; continue }
        }
        [void]$kept.Add($ln)
    }
    if ($removedHere -eq 0) { continue }
    $newText = [string]::Join($nl, $kept)
    $enc = if ($hasBom) { $utf8Bom } else { $utf8NoBom }
    [IO.File]::WriteAllText($proj.Csproj, $newText, $enc)
    $removedTotal += $removedHere
    Write-Host ("  {0}: 删除 {1} 条" -f $grp.Name, $removedHere)
}
Write-Host ''
Write-Host ("共删除 {0} 条冗余 ProjectReference。请立即跑： dotnet build client/AppFramework.sln -c Release 复验。" -f $removedTotal) -ForegroundColor Green
