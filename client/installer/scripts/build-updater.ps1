# ============================================================================
#  更新器（AppFramework.Updater）构建脚本（需求 9）
#  用法：powershell -NoProfile -ExecutionPolicy Bypass -File build-updater.ps1 `
#            -OutputDir <目录> [-Configuration Release] [-GitCommit <短哈希>] `
#            [-UpdaterVersion X.Y.Z.N] [-UpdaterBase 1.0.0] `
#            [-IncludeSymbols] [-VersionOutFile <文件>]
#  职责：把 client/AppFramework.Updater 独立发布为单文件自包含 exe，输出 AppFramework.Updater.exe 到 -OutputDir。
#        被 build-installer.ps1（随全量包安装）与 build-update-package.ps1（增量包携带最新更新器）共同调用。
#  隔离：更新器零 ProjectReference 到应用/服务端工程，独立发布不影响本体构建图。
#  版本：更新器用独立版本线，与本体每次构建自增的 GitVersion 解耦——第四段取“历史上改动过
#        更新器目录的提交数”，仅当更新器代码变更时才递增；本体频繁发版不会牵动更新器版本。
# ============================================================================
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$OutputDir,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [string]$GitCommit,
    # 显式覆盖更新器四段版本（离线/无 git/需强制指定时使用）；提供后不再走 git 路径计算。
    [string]$UpdaterVersion,
    # git 路径计算时的版本基座（前三段），默认 1.0.0；仅第四段随更新器提交数变化。
    [string]$UpdaterBase = '1.0.0',
    # 除 exe 外一并拷贝 AppFramework.Updater.pdb 到 -OutputDir（供打包 zip 携带符号；内嵌发布不需要）。
    [switch]$IncludeSymbols,
    # 把解析出的四段版本写入该文件（供 build-updater-package.ps1 等调用方读取，避免重复计算）。
    [string]$VersionOutFile,
    # 覆盖 dotnet publish 输出目录（默认 client/installer/updater-publish）；
    # 打包脚本将其指向受控目录后枚举“完整发布产物”（不仅 exe）以保证不漏文件。
    [string]$PublishDir
)

$ErrorActionPreference = 'Stop'

function Write-Step([string]$m) { Write-Host "==> $m" -ForegroundColor Cyan }

$ScriptsDir  = $PSScriptRoot
$InstallerDir = Split-Path -Parent $ScriptsDir          # client/installer/
$ClientDir    = Split-Path -Parent $InstallerDir         # client/
$UpdaterProj  = Join-Path $ClientDir 'AppFramework.Updater\AppFramework.Updater.csproj'
if (-not (Test-Path $UpdaterProj)) { throw "未找到更新器工程：$UpdaterProj" }

$PublishOut = if ($PublishDir) { $PublishDir } else { Join-Path $InstallerDir 'updater-publish' }
if (Test-Path $PublishOut) { Remove-Item $PublishOut -Recurse -Force }

# —— 更新器独立版本：显式覆盖优先；否则用“改动过更新器目录的提交数”作第四段 ——
function Resolve-UpdaterVersion {
    if ($UpdaterVersion) {
        $v = $UpdaterVersion.Trim()
        if ($v -notmatch '^\d+(\.\d+){3}$') { throw "-UpdaterVersion 必须为四段纯数字（当前：$v）" }
        Write-Step "更新器版本=$v（显式覆盖）"
        return $v
    }

    $repoRoot = $null
    try { $repoRoot = (& git -C $ClientDir rev-parse --show-toplevel) 2>$null } catch { $repoRoot = $null }
    if (-not $repoRoot) {
        Write-Step "更新器版本=$UpdaterBase.0（无 git 仓库，回退基座；如需精确请传 -UpdaterVersion）"
        return "$UpdaterBase.0"
    }
    $repoRoot = $repoRoot.Trim()

    # 更新器目录相对仓库根的路径（正斜杠，git pathspec 友好）
    $updaterDir = Split-Path -Parent $UpdaterProj
    $repoRootFs = (Resolve-Path -LiteralPath $repoRoot).Path.TrimEnd('\', '/')
    $rel = $updaterDir.Substring($repoRootFs.Length).TrimStart('\', '/') -replace '\\', '/'
    $countRaw = (& git -C $repoRootFs rev-list --count HEAD -- $rel) 2>$null
    $count = 0
    if (-not [int]::TryParse(("$countRaw").Trim(), [ref] $count)) {
        Write-Step "更新器版本=$UpdaterBase.0（git rev-list 失败，回退基座；请传 -UpdaterVersion 显式指定）"
        return "$UpdaterBase.0"
    }
    if ($count -gt 65535) { throw "更新器版本第四段 $count 超过 Windows 文件版本上限 65535——请推高 -UpdaterBase 前三段" }

    $v = "$UpdaterBase.$count"
    Write-Step "更新器版本=$v（基座 $UpdaterBase + 更新器目录历史提交数 $count）"
    return $v
}

$resolvedUpdaterVersion = Resolve-UpdaterVersion

$versionProps = @("-p:ProductVersion=$resolvedUpdaterVersion")
if ($GitCommit) { $versionProps += "-p:GitCommit=$GitCommit" }

Write-Step 'dotnet publish 更新器（self-contained win-x64, PublishSingleFile, 压缩单文件）'
& dotnet publish $UpdaterProj -c $Configuration -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    @versionProps -o $PublishOut
if ($LASTEXITCODE -ne 0) { throw "更新器发布失败（exit=$LASTEXITCODE）" }

$UpdaterExe = Join-Path $PublishOut 'AppFramework.Updater.exe'
if (-not (Test-Path $UpdaterExe)) { throw "未找到更新器产物：$UpdaterExe" }

if (-not (Test-Path $OutputDir)) { New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null }
$target = Join-Path $OutputDir 'AppFramework.Updater.exe'
Copy-Item $UpdaterExe $target -Force

# 可选：携带 pdb（从发布目录取，运行时非必需，仅用于异常堆栈行号）。
if ($IncludeSymbols) {
    $pdb = Join-Path $PublishOut 'AppFramework.Updater.pdb'
    if (Test-Path $pdb) { Copy-Item $pdb (Join-Path $OutputDir 'AppFramework.Updater.pdb') -Force }
    else { Write-Step '警告：发布目录未找到 pdb，跳过了符号拷贝' }
}

# 可选：把解析出的版本写到文件，供上层打包脚本读取。
if ($VersionOutFile) {
    $dir = Split-Path -Parent $VersionOutFile
    if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    Set-Content -Path $VersionOutFile -Value $resolvedUpdaterVersion -Encoding UTF8 -NoNewline
}

$sizeMb = [math]::Round((Get-Item $target).Length / 1MB, 1)
$sha = (Get-FileHash $target -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Step "更新器产物：$target（$sizeMb MB）"
Write-Host "sha256：$sha" -ForegroundColor Yellow
