# ============================================================================
# Ant Design 主题对比度审计（AppFramework）
# 用法：powershell -ExecutionPolicy Bypass -File tools/ThemeContrastAudit.ps1
# 解析 AppFramework.Resources/Themes/Basic/Colors 下 24 个 Colors*.xaml 的落盘色值，
# 按计划 D1 阈值表输出对比度报告；存在失败项时以非零码退出。
# 阈值：正文/次要 vs 容器 >= 4.5；三级 >= 3.0；OnPrimary vs Primary >= 4.5；
#       边框 vs 容器 >= 1.5；状态文字 vs 状态 tint 底 >= 4.5
# ============================================================================
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$colorsDir = Join-Path $root 'AppFramework.Resources\Themes\Basic\Colors'

function Lum([string]$hex) {
    $h = $hex.TrimStart('#')
    $rgb = @([Convert]::ToInt32($h.Substring(0, 2), 16), [Convert]::ToInt32($h.Substring(2, 2), 16), [Convert]::ToInt32($h.Substring(4, 2), 16))
    $weights = @(0.2126, 0.7152, 0.0722)
    $sum = 0.0
    for ($i = 0; $i -lt 3; $i++) {
        $c = $rgb[$i] / 255.0
        if ($c -le 0.03928) { $c = $c / 12.92 } else { $c = [Math]::Pow(($c + 0.055) / 1.055, 2.4) }
        $sum += $weights[$i] * $c
    }
    return $sum
}
function Contrast([string]$c1, [string]$c2) {
    $l1 = Lum $c1; $l2 = Lum $c2
    if ($l1 -lt $l2) { $t = $l1; $l1 = $l2; $l2 = $t }
    return ($l1 + 0.05) / ($l2 + 0.05)
}
function ReadPalette([string]$path) {
    $map = @{}
    Get-Content $path -Encoding UTF8 | ForEach-Object {
        if ($_ -match '<Color x:Key="(\w+)">#([0-9A-Fa-f]{6})</Color>') {
            $map[$Matches[1]] = '#' + $Matches[2]
        }
    }
    return $map
}

$checks = @(
    @{ Name = '正文/容器'; A = 'PrimaryTextColor'; B = 'RegionColor'; Min = 4.5 },
    @{ Name = '次要/容器'; A = 'SecondaryTextColor'; B = 'RegionColor'; Min = 4.5 },
    @{ Name = '三级/容器'; A = 'ThirdlyTextColor'; B = 'RegionColor'; Min = 3.0 },
    @{ Name = 'OnPrimary'; A = 'OnPrimaryTextColor'; B = 'PrimaryColor'; Min = 4.5 },
    @{ Name = '边框/容器'; A = 'BorderColor'; B = 'RegionColor'; Min = 1.5 },
    @{ Name = 'Success/底'; A = 'DarkSuccessColor'; B = 'SuccessBgColor'; Min = 4.5 },
    @{ Name = 'Warning/底'; A = 'DarkWarningColor'; B = 'WarningBgColor'; Min = 4.5 },
    @{ Name = 'Danger/底'; A = 'DarkDangerColor'; B = 'ErrorBgColor'; Min = 4.5 },
    @{ Name = 'Info/底'; A = 'DarkInfoColor'; B = 'InfoBgColor'; Min = 4.5 }
)

$fail = 0
$results = @()
Get-ChildItem (Join-Path $colorsDir 'Colors*.xaml') | Sort-Object Name | ForEach-Object {
    $p = ReadPalette $_.FullName
    $row = [ordered]@{ Theme = ($_.BaseName -replace '^Colors', '') }
    foreach ($c in $checks) {
        $v = Contrast $p[$c.A] $p[$c.B]
        $ok = $v -ge $c.Min
        if (-not $ok) { $fail++ }
        $row[$c.Name] = ('{0:N2}{1}' -f $v, $(if ($ok) { '' } else { ' FAIL' }))
    }
    $results += [pscustomobject]$row
}
$results | Format-Table -AutoSize
if ($fail -gt 0) { Write-Host "对比度审计失败项：$fail（阈值未达标，见上方 FAIL 标记）"; exit 1 }
Write-Host '对比度审计通过：24 套主题全部达标'
