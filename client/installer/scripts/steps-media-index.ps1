# ============================================================================
#  steps → 媒体引用聚合（共享逻辑，被 pack-media.ps1 与 build-platform-package.ps1 点源）
#
#  口径（与《平台驱动媒体外置管理_执行计划》§3.3/§5.1 同源）：
#    - 扫 components.manifest.json 的 steps，对每个 step 检查 exe/script/packagesDir/source
#      四个键里以 media/ 开头的引用（反斜杠归一为 '/'，大小写不敏感前缀）；
#    - MediaRefs：componentId -> 去重保序的 media/ 相对路径数组（数组序 = steps 序）；
#    - InstallOrder：componentId -> 该组件引用媒体的 step id 序列（安装顺序事实源）。
#  媒体分包（af-media/1）与全量包 mediaRequirements 声明都从这里出，避免两份口径漂移。
# ============================================================================
[CmdletBinding()]
param()

function Get-StepsMediaIndex {
    param([Parameter(Mandatory = $true)][object]$Manifest)

    $mediaRefs    = [ordered]@{}   # componentId -> List<string>（media/xx，'/' 分隔，去重保序）
    $installOrder = [ordered]@{}   # componentId -> List<string>（step id 序）
    foreach ($step in $Manifest.steps) {
        $cid = [string]$step.component
        if (-not $cid) { continue }
        $found = @()
        foreach ($key in 'exe', 'script', 'packagesDir', 'source') {
            $v = $step.$key
            if (-not $v) { continue }
            $rel = $v -replace '\\', '/'
            if ($rel.StartsWith('media/', [StringComparison]::OrdinalIgnoreCase)) { $found += $rel }
        }
        if ($found.Count -eq 0) { continue }
        if (-not $mediaRefs.Contains($cid)) {
            $mediaRefs[$cid]    = New-Object 'System.Collections.Generic.List[string]'
            $installOrder[$cid] = New-Object 'System.Collections.Generic.List[string]'
        }
        foreach ($rel in $found) {
            if ($mediaRefs[$cid] -notcontains $rel) { [void]$mediaRefs[$cid].Add($rel) }
        }
        $sid = [string]$step.id
        if ($sid -and $installOrder[$cid] -notcontains $sid) { [void]$installOrder[$cid].Add($sid) }
    }
    return [pscustomobject]@{ MediaRefs = $mediaRefs; InstallOrder = $installOrder }
}
