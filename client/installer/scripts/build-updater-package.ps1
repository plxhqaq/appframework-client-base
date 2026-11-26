# ============================================================================
#  更新器分发包打包脚本（方案 B：zip 分发，思路对齐增量包 build-update-package.ps1）
#  用法：powershell -NoProfile -ExecutionPolicy Bypass -File build-updater-package.ps1 `
#            [-OutputDir <目录>] [-Configuration Release] [-GitCommit <短哈希>] `
#            [-UpdaterVersion X.Y.Z.N] [-UpdaterBase 1.0.0]
#  职责：调用 build-updater.ps1 产出发布树，枚举其中“全部文件”（不仅 exe，避免漏 DLL/符号），
#        连同 af-package.json / updater-info.json 打成 AppFramework.Updater-<version>.zip 输出到安装器 Output 目录。
#  版本口径：更新器版本由 build-updater.ps1 按 git 路径解析并写入 -VersionOutFile；
#        本脚本把它写进 af-package.json 与 updater-info.json，服务端解析清单取版本（PE 解析仅兜底）。
#  zip 布局：发布树文件置于包根（当前为 exe+pdb）+ 顶层 af-package.json（kind=updater，
#        显式 runtimeIdentifier=win-x64）+ updater-info.json（兼容旧平台/旧工具）。
# ============================================================================
[CmdletBinding()]
param(
    # zip 输出目录，默认 client/installer/Output。
    [string]$OutputDir,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [string]$GitCommit,
    [string]$UpdaterVersion,
    [string]$UpdaterBase = '1.0.0'
)

$ErrorActionPreference = 'Stop'

function Write-Step([string]$m) { Write-Host "==> $m" -ForegroundColor Cyan }

$ScriptsDir   = $PSScriptRoot
$InstallerDir = Split-Path -Parent $ScriptsDir          # client/installer/
if (-not $OutputDir) { $OutputDir = Join-Path $InstallerDir 'Output' }

$BuildUpdater = Join-Path $ScriptsDir 'build-updater.ps1'
if (-not (Test-Path $BuildUpdater)) { throw "未找到 build-updater.ps1：$BuildUpdater" }

# 受控发布目录：build-updater 把整棵发布树写到 $publishDir，本脚本枚举其全部文件打包。
$stage      = Join-Path $env:TEMP ("af-updater-pkg-" + [guid]::NewGuid().ToString('N'))
$publishDir = Join-Path $stage 'publish'
$outDir     = Join-Path $stage 'bin'
$verFile    = Join-Path $stage 'updater.version'
New-Item -ItemType Directory -Path $stage -Force | Out-Null

try {
    $updaterArgs = @{
        OutputDir      = $outDir
        PublishDir     = $publishDir
        Configuration  = $Configuration
        VersionOutFile = $verFile
        UpdaterBase    = $UpdaterBase
    }
    if ($GitCommit)      { $updaterArgs.GitCommit      = $GitCommit }
    if ($UpdaterVersion) { $updaterArgs.UpdaterVersion = $UpdaterVersion }

    Write-Step '构建更新器到受控发布目录（枚举完整发布产物，不仅 exe）'
    & $BuildUpdater @updaterArgs

    if (-not (Test-Path $verFile)) { throw "build-updater 未输出版本文件：$verFile" }
    $resolvedVersion = (Get-Content $verFile -Raw).Trim()
    if ($resolvedVersion -notmatch '^\d+(\.\d+){3}$') { throw "解析到的更新器版本非法：$resolvedVersion" }

    # git 提交短哈希：未显式传入时从仓库读取（仅作 json 溯源信息，非版本来源）。
    $commit = $GitCommit
    if (-not $commit) {
        $repoRoot = $null
        try { $repoRoot = (& git rev-parse --show-toplevel) 2>$null } catch { $repoRoot = $null }
        if ($repoRoot) {
            $shaFull = (& git -C ($repoRoot.Trim()) rev-parse HEAD) 2>$null
            if ($shaFull) { $commit = ("$shaFull").Trim() }
        }
    }
    if (-not $commit) { $commit = 'unknown' }

    # 枚举发布树全部文件（写 json 之前），生成文件清单：rel posix 路径 + sha256 + size。
    if (-not (Test-Path $publishDir)) { throw "发布目录不存在：$publishDir" }
    $publishFull = (Resolve-Path $publishDir).Path
    $entries = New-Object System.Collections.Generic.List[object]
    # 进入发布目录后再枚举：使子项 FullName 前缀与 (Get-Location).Path 同源同形，
    # 规避 $env:TEMP 的 8.3 短名与长名混用导致 Substring 前缀长度算错（$publishFull 可能为短名）。
    Push-Location -LiteralPath $publishFull
    try {
        $rootPath = (Get-Location).Path
        foreach ($f in (Get-ChildItem -Recurse -File)) {
            $rel = $f.FullName.Substring($rootPath.Length + 1) -replace '\\', '/'
            if ($rel -ieq 'updater-info.json' -or $rel -ieq 'af-package.json') { continue }
            $sha = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            $entries.Add([ordered]@{ path = $rel; sha256 = $sha; size = [int64]$f.Length })
        }
    }
    finally {
        Pop-Location
    }
    if ($entries.Count -eq 0) { throw '发布目录为空：未产出任何更新器文件（禁止产出坏包）' }

    $generatedAtUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')

    # af-package.json：平台优先识别的清单。runtimeIdentifier 必须显式声明：缺省时服务端登记会
    # 落成 any，而 any 是跨 RID 兜底，会把含 WPF 的 Windows 更新器下发给非 Windows 客户端。
    $packageEntries = New-Object System.Collections.Generic.List[object]
    foreach ($e in $entries) {
        $packageEntries.Add([ordered]@{
            path      = $e['path']
            sha256    = $e['sha256']
            sizeBytes = [int64]$e['size']
        })
    }
    $package = [ordered]@{
        schema            = 'af-package/1'
        kind              = 'updater'
        version           = $resolvedVersion
        runtimeIdentifier = 'win-x64'
        publishTime       = $generatedAtUtc
        gitCommit         = $commit
        entryPoint        = 'AppFramework.Updater.exe'
        files             = $packageEntries
    }
    $packageJsonPath = Join-Path $publishFull 'af-package.json'
    $package | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $packageJsonPath -Encoding UTF8

    # updater-info.json：老格式兼容（平台优先读 af-package.json）；files 供客户端逐文件校验。
    $info = [ordered]@{
        kind           = 'AF-UPDATER/1'
        version        = $resolvedVersion
        entry          = 'AppFramework.Updater.exe'
        gitCommit      = $commit
        generatedAtUtc = $generatedAtUtc
        files          = $entries
    }
    $infoJsonPath = Join-Path $publishFull 'updater-info.json'
    $info | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $infoJsonPath -Encoding UTF8
    Write-Step "更新器文件清单：$($entries.Count) 个文件 → af-package.json + updater-info.json"

    if (-not (Test-Path $OutputDir)) { New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null }
    Remove-Item (Join-Path $OutputDir 'AppFramework.Updater-*.zip') -Force -ErrorAction SilentlyContinue
    $zipPath = Join-Path $OutputDir "AppFramework.Updater-$resolvedVersion.zip"
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }

    # 整棵发布树（含刚写入的 af-package.json / updater-info.json）打包到包根，不保留基目录名。
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($publishFull, $zipPath, ([System.IO.Compression.CompressionLevel]::Optimal), $false)
    if (-not (Test-Path $zipPath)) { throw "打包失败，未产出：$zipPath" }

    $sizeMb = [math]::Round((Get-Item $zipPath).Length / 1MB, 1)
    $sha = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Step "更新器分发包：$zipPath（$sizeMb MB）"
    Write-Host "version：$resolvedVersion" -ForegroundColor Yellow
    Write-Host "sha256：$sha" -ForegroundColor Yellow
}
finally {
    Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
}
