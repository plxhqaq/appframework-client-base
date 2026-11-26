# ============================================================================
#  安装器构建素材自助获取脚本（执行计划任务 H8 / §5.6-3）
#
#  目的：让新机器能按 media-manifest.json 自助准备 other/驱动 素材根，而不是
#        「某台机器上有就行」。素材本体（约 717 MB）不入 git，放内部制品库/文件服务器。
#
#  取数来源（优先级）：
#    1) -RepoBase 参数 或 环境变量 APPFRAMEWORK_MEDIA_REPO 指向的内部制品库根：
#       按清单每条 artifactPath 拼 URL 下载（内网镜像，本仓不硬编码地址）。
#    2) 未配置制品库时：清单里带 source.uri 的公开上游（python.org / PyPI / 官网）直取；
#       厂商随附（vendor 类，如 MiniEcatLib.dll / 驱动套件 / WPS / IDMVS）无公开 URL，
#       打印人工获取指引后以非零退出——这些必须由负责人放入制品库。
#
#  无论来源，下载后一律按 sha256 校验；不符即删半成品并 throw（绝不产出坏素材）。
#  已存在且 sha 匹配的文件跳过（幂等，可反复运行补齐缺项）。
#
#  用法：
#    powershell -File fetch-media.ps1 -MediaRoot <绝对路径> -RepoBase https://art.internal/af-installer
#    $env:APPFRAMEWORK_MEDIA_REPO='https://art.internal/af-installer'; powershell -File fetch-media.ps1
# ============================================================================
[CmdletBinding()]
param(
    # 素材根默认 other/驱动（相对本脚本 ../../other/驱动）
    [string]$MediaRoot,
    # 内部制品库根；缺省读环境变量 APPFRAMEWORK_MEDIA_REPO
    [string]$RepoBase,
    # 强制重下（默认跳过已存在且哈希匹配者）
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$InstallerDir = $PSScriptRoot
if (-not $MediaRoot) {
    $MediaRoot = [IO.Path]::GetFullPath((Join-Path $InstallerDir '..\..\other\驱动'))
}
if (-not $RepoBase) { $RepoBase = $env:APPFRAMEWORK_MEDIA_REPO }

$ManifestPath = Join-Path $InstallerDir 'media-manifest.json'
if (-not (Test-Path $ManifestPath)) { throw "未找到素材清单：$ManifestPath" }
$manifest = Get-Content $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json

Write-Host ("素材根={0}" -f $MediaRoot) -ForegroundColor Cyan
if ($RepoBase) { Write-Host ("制品库根={0}" -f $RepoBase) -ForegroundColor Cyan }
else { Write-Host '制品库根未配置（-RepoBase / APPFRAMEWORK_MEDIA_REPO）：仅尝试公开上游，厂商件将给出人工指引。' -ForegroundColor Yellow }

if (-not (Test-Path -LiteralPath $MediaRoot)) {
    New-Item -ItemType Directory -Path $MediaRoot -Force | Out-Null
}

function Get-FileSha([string]$p) { (Get-FileHash $p -Algorithm SHA256).Hash.ToLowerInvariant() }

$downloaded = 0; $skipped = 0; $manual = @()
foreach ($entry in $manifest.files) {
    $rel = $entry.path -replace '/', [IO.Path]::DirectorySeparatorChar
    $fp  = Join-Path $MediaRoot $rel
    $expected = $entry.sha256.ToLowerInvariant()

    if (-not $Force -and (Test-Path $fp) -and (Get-FileSha $fp) -eq $expected) {
        $skipped++; continue
    }

    # 组装候选 URL：制品库优先，其次公开上游
    $urls = @()
    if ($RepoBase) {
        $ap = $entry.artifactPath -replace ' ', '%20'
        $urls += ($RepoBase.TrimEnd('/') + '/' + $ap)
    }
    if ($entry.source -and $entry.source.uri -and $entry.source.uri -match '^https?://') {
        $urls += $entry.source.uri
    }

    $got = $false
    foreach ($u in $urls) {
        Write-Host ("  下载 {0}  <- {1}" -f $entry.path, $u) -ForegroundColor DarkGray
        try {
            $dir = Split-Path $fp -Parent
            if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
            Invoke-WebRequest -Uri $u -OutFile $fp -UseBasicParsing
            if ((Get-FileSha $fp) -eq $expected) { $downloaded++; $got = $true; break }
            Remove-Item $fp -Force -ErrorAction SilentlyContinue
            Write-Host ("    sha256 不符，已删除：{0}（源内容可能与清单不一致或制品未同步）" -f $entry.path) -ForegroundColor Red
        } catch {
            Write-Host ("    下载失败：{0}" -f $_.Exception.Message) -ForegroundColor DarkYellow
        }
    }

    if (-not $got) {
        $hint = if ($entry.source -and $entry.source.hint) { $entry.source.hint } else { '' }
        $manual += ("    - {0}  【{1}】{2}" -f $entry.path, $entry.source.kind, $hint)
    }
}

Write-Host ''
Write-Host ("完成：新下载 {0}，已存在跳过 {1}，需人工获取 {2}。" -f $downloaded, $skipped, $manual.Count) -ForegroundColor Cyan
if ($manual.Count -gt 0) {
    Write-Host '以下素材未能自动获取（多为厂商随附件，须由负责人放入制品库或手工放置到素材根对应路径）：' -ForegroundColor Yellow
    $manual | ForEach-Object { Write-Host $_ }
    Write-Host ''
    Write-Host '提示：配好 -RepoBase / APPFRAMEWORK_MEDIA_REPO 后重跑本脚本即可自动拉取；或手工放置后跑 build-installer.ps1（其校验步骤会确认 sha256）。' -ForegroundColor DarkGray
    exit 1
}
Write-Host '素材齐备且哈希全部匹配，可执行 build-installer.ps1。' -ForegroundColor Green
