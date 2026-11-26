# ============================================================================
#  分支清单裁剪（需求3，构建期；被 build-installer.ps1 调用，也可手工复现）
#  作用：把 components.manifest.json 的 families 裁剪为只含目标安装器 family，
#        非 full 时其它 family 整项移除——向导不显示别的分支，避免现场装错；
#        full 保持原样（全功能包）。
#  用法：powershell -NoProfile -ExecutionPolicy Bypass -File trim-manifest.ps1 `
#            -ManifestPath ..\scripts\components.manifest.json `
#            -Branch torque `
#            -OutputPath ..\Output\torque\components.manifest.json
#  退出码：0=成功；1=失败（清单缺失/未知 branch/裁剪结果不唯一）。
#  说明：裁剪只动 families，components/steps/uninstall 原样保留；输出目录不存在会自动创建。
# ============================================================================
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$ManifestPath,
    [Parameter(Mandatory = $true)][string]$Branch,
    [Parameter(Mandatory = $true)][string]$OutputPath
)

$ErrorActionPreference = 'Stop'

try {
    if (-not (Test-Path $ManifestPath)) { throw "未找到组件清单：$ManifestPath" }

    # 旧流水线用 default 表示全功能，兼容映射为 full
    if ($Branch -eq 'default') { $Branch = 'full' }

    $json = Get-Content $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $allIds = @($json.families | ForEach-Object { $_.id })
    if ($allIds -notcontains $Branch) {
        throw "未知的 -Branch '$Branch'；清单 families = $($allIds -join ', ')"
    }

    if ($Branch -ne 'full') {
        $json.families = @($json.families | Where-Object { $_.id -eq $Branch })
        if (@($json.families).Count -ne 1) {
            throw "清单裁剪失败：裁剪后 families 应为 1 项（branch=$Branch，实际 $(@($json.families).Count) 项）"
        }
    }

    $outDir = Split-Path -Parent $OutputPath
    if ($outDir -and -not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }
    $json | ConvertTo-Json -Depth 20 | Set-Content -Path $OutputPath -Encoding UTF8

    Write-Host "分支清单已生成：$OutputPath（branch=$Branch, families=$(@($json.families).Count)）"
    exit 0
}
catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
