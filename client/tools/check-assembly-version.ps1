# ============================================================================
#  产物程序集版本断言（执行计划任务 H9 / §5.7-3，第四轮采纳）
#
#  目的：防止「appsettings 里的产品版本」与「构建产物 DLL 的 Win32 版本信息」
#        漂移。D9 已在 Directory.Build.props 用 -p:ProductVersion 注入
#        Version/AssemblyVersion/FileVersion/InformationalVersion；本脚本在 CI
#        构建后核验注入确实生效——产物 FileVersion 与 InformationalVersion 的
#        语义版本部分必须等于产品版本号。
#
#  比对口径：
#    - 产品版本：发布链要求四段纯数字 major.minor.build.revision（需求3 / C4 的 GitVersion 口径），
#      防止 prerelease 文本（如 1.0.0-rc.1）混进 FileVersion；仅开发占位（appsettings 里的
#      1.0.0）在未传 -Strict / -ProductVersion 时宽容跳过此项。
#    - FileVersion：Win32 固定四段 x.y.z.w；产品版本按段补零到四段再比。
#    - InformationalVersion：MSBuild 里等于 $(ProductVersion)+$(GitCommit)，比对 '+' 前
#      的语义版本部分是否与产品版本字符串完全相等（防注入丢失/漂移）。
#
#  用法：
#    powershell -File check-assembly-version.ps1                    # 读 appsettings 作产品版本，找不到 Release 产物即跳过
#    powershell -File check-assembly-version.ps1 -ProductVersion 1.2.3
#    powershell -File check-assembly-version.ps1 -Strict            # 无产物也判失败（真机发布链用）
# ============================================================================
[CmdletBinding()]
param(
    [string]$ProductVersion,
    [string]$DllPath,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [switch]$Strict
)

$ErrorActionPreference = 'Stop'

$ProductVersionProvided = -not [string]::IsNullOrWhiteSpace($ProductVersion)

$ToolsDir  = $PSScriptRoot
$ClientDir = Split-Path -Parent $ToolsDir

# —— 1) 解析产品版本（优先级：参数 > appsettings.json）——
if (-not $ProductVersion) {
    $AppSettings = Join-Path $ClientDir 'AppFramework\appsettings.json'
    if (-not (Test-Path $AppSettings)) { throw "未找到 appsettings.json：$AppSettings" }
    $ProductVersion = (Get-Content $AppSettings -Raw -Encoding UTF8 | ConvertFrom-Json).AppInfo.Version
}
if (-not $ProductVersion) { throw '产品版本（ProductVersion / appsettings AppInfo.Version）为空' }

# —— 1b) 四段纯数字校验（需求3 / C4）：发布链必须四段，防 prerelease 文本进 FileVersion ——
#  仅当显式传入 -ProductVersion 或 -Strict 时强制：源码 appsettings 保留 1.0.0 开发占位。
function Format-FourPart([string]$v) {
    $parts = @($v.Trim().Split('.'))
    while ($parts.Count -lt 4) { $parts += '0' }
    if ($parts.Count -gt 4) { $parts = $parts[0..3] }
    return ($parts -join '.')
}

if ($ProductVersionProvided -or $Strict) {
    $segments = @(([string]$ProductVersion).Trim().Split('.'))
    if ($segments.Count -ne 4) {
        throw ("产品版本必须为四段 major.minor.build.revision（当前：{0}）——由 resolve-gitversion.ps1 解析 GitVersion 得到，勿手工截断" -f $ProductVersion)
    }
    foreach ($seg in $segments) {
        if ($seg -notmatch '^\d+$') {
            throw ("产品版本各段必须为非负整数（当前：{0}）——拒绝 prerelease/分支名等非数值文本" -f $ProductVersion)
        }
    }
}

# —— 2) 定位构建产物 DLL ——
if (-not $DllPath) {
    $pattern = Join-Path $ClientDir ("AppFramework\bin\{0}\**\AppFramework.dll" -f $Configuration)
    $found = @(Get-Item $pattern -ErrorAction SilentlyContinue | Sort-Object LastWriteTimeDescending)
    if ($found.Count -eq 0) {
        if ($Strict) { throw "未找到 $Configuration 产物 AppFramework.dll（$pattern）" }
        Write-Host "未找到 $Configuration 产物 AppFramework.dll，跳过版本断言（$pattern）" -ForegroundColor Yellow
        exit 0
    }
    $DllPath = $found[0].FullName
}
if (-not (Test-Path $DllPath)) { throw "指定的产物不存在：$DllPath" }

# —— 3) 读取 Win32 版本信息并比对 ——
$vi = (Get-Item $DllPath).VersionInfo
$fvRaw = [string]$vi.FileVersion
$ivRaw = [string]$vi.ProductVersion

$fvNorm = Format-FourPart $fvRaw
$pvNorm = Format-FourPart ([string]$ProductVersion)
$ivSemVer = ($ivRaw -split '\+')[0].Trim()

Write-Host ("产物       : {0}" -f $DllPath)
Write-Host ("产品版本   : {0}" -f $ProductVersion)
Write-Host ("FileVersion: {0}（归一 {1}）" -f $fvRaw, $fvNorm)
Write-Host ("InformVer  : {0}（语义版本 {1}）" -f $ivRaw, $ivSemVer)

$fail = @()
if ($fvNorm -ne $pvNorm) { $fail += ("FileVersion {0} != 产品版本 {1}" -f $fvNorm, $pvNorm) }
if ($ivSemVer -ne ([string]$ProductVersion).Trim()) { $fail += ("InformationalVersion 语义版本 '{0}' != 产品版本 '{1}'" -f $ivSemVer, ([string]$ProductVersion).Trim()) }

if ($fail.Count -gt 0) {
    Write-Host ''
    Write-Host '版本断言失败：' -ForegroundColor Red
    $fail | ForEach-Object { Write-Host ("  - {0}" -f $_) -ForegroundColor Red }
    Write-Host '排查：构建是否传入 -p:ProductVersion=$Version（D9 / Directory.Build.props）；appsettings.json AppInfo.Version 是否与预期一致。' -ForegroundColor Yellow
    exit 1
}

Write-Host ''
Write-Host '版本断言通过：产物 FileVersion / InformationalVersion 与产品版本一致。' -ForegroundColor Green
