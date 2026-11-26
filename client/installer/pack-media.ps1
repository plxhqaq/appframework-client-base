# ============================================================================
#  驱动媒体分包脚本（执行计划《平台驱动媒体外置管理》M3）
#
#  目的：把外置媒体目录（默认 Output\media，回退素材根 other\驱动）按组件拆成
#        「一个组件一份 zip」：media-{componentId}.zip，供平台"驱动媒体"统一
#        上传/下载/组合，不同全量包不再重复上传相同驱动。
#
#  zip 结构（与引导器外置 media/ 目录约定一致，解压到 Setup exe 同级即用）：
#    af-media.json          af-media/1 清单（组件、文件 path/sha256/sizeBytes、installOrder）
#    media/<组件相对路径>…   该组件 steps 引用的全部媒体文件（保留 media/ 前缀原层次）
#
#  顺序口径：安装顺序进清单 installOrder（取自 components.manifest.json steps 数组序）；
#            py 类组件的 wheel 序进清单 packageOrder（打包时从 包安装顺序.txt 固化，txt 降级为人读备注）。
#            文件名里的 1_/2_ 前缀保留仅作人读，不再有任何代码依赖它排序。
#  确定性：条目按路径排序、固定时间戳、Store 不压缩（媒体本身已压缩）——
#          同输入重复打包字节一致，sha256 可直接对账与做平台缓存键。
#
#  用法：
#    powershell -File pack-media.ps1                        # 全组件
#    powershell -File pack-media.ps1 -Only drv_c2a4,py      # 只重打部分组件
#    powershell -File pack-media.ps1 -MediaRoot <目录> -OutDir <目录>
#  产物缺文件先跑 fetch-media.ps1 补素材；打包完成后末尾黄色打印每份 zip 的 sha256（上传登记用）。
# ============================================================================
[CmdletBinding()]
param(
    # 媒体根：默认优先 Output\media（含 scripts/，build-installer 组装产物），不存在则回退 other\驱动
    [string]$MediaRoot,
    # 安装步骤事实源（组件/steps 的唯一出处）
    [string]$ComponentsManifest,
    # 输出目录：默认 Output\media-packages
    [string]$OutDir,
    # 只打这些组件（逗号分隔，如 drv_c2a4,py）；缺省打全部被 steps 引用的媒体组件
    [string[]]$Only
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem | Out-Null

$InstallerDir = $PSScriptRoot
$OutputDir    = Join-Path $InstallerDir 'Output'

if (-not $MediaRoot) {
    $outMedia = Join-Path $OutputDir 'media'
    if (Test-Path -LiteralPath $outMedia) { $MediaRoot = $outMedia }
    else { $MediaRoot = [IO.Path]::GetFullPath((Join-Path $InstallerDir '..\..\other\驱动')) }
}
if (-not (Test-Path -LiteralPath $MediaRoot)) {
    throw "媒体根不存在：$MediaRoot（先跑 build-installer.ps1 组装 Output\media，或跑 fetch-media.ps1 补素材根）"
}
$MediaRootFull = (Resolve-Path -LiteralPath $MediaRoot).Path

if (-not $ComponentsManifest) { $ComponentsManifest = Join-Path $InstallerDir 'scripts\components.manifest.json' }
if (-not (Test-Path -LiteralPath $ComponentsManifest)) { throw "未找到组件清单：$ComponentsManifest" }
if (-not $OutDir) { $OutDir = Join-Path $OutputDir 'media-packages' }
if (-not (Test-Path -LiteralPath $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }
$OutDirFull = (Resolve-Path -LiteralPath $OutDir).Path

$manifest = Get-Content -LiteralPath $ComponentsManifest -Raw -Encoding UTF8 | ConvertFrom-Json

$compLabels = @{}
foreach ($c in $manifest.components) { $compLabels[[string]$c.id] = [string]$c.label }

# —— 1) 扫 steps：组件 → 引用的 media/ 路径（保持数组序=安装序）与 installOrder ——
#     聚合逻辑与全量包 mediaRequirements 同源（scripts\steps-media-index.ps1），避免口径漂移。
. (Join-Path $InstallerDir 'scripts\steps-media-index.ps1')
$stepsIndex   = Get-StepsMediaIndex -Manifest $manifest
$mediaRefs    = $stepsIndex.MediaRefs     # componentId -> List<string>（media/xx，去重保序）
$installOrder = $stepsIndex.InstallOrder  # componentId -> List<string>（step id 序）

if ($Only) {
    # -File 传参不按逗号拆分：兼容 "a,b" 与 "a b" 两种写法
    $onlySet = @($Only | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    foreach ($o in $onlySet) {
        if (-not $mediaRefs.Contains($o)) { throw "-Only 指定的组件 '$o' 在 steps 中没有媒体引用（可用：$($mediaRefs.Keys -join ', ')）" }
    }
    $targets = @($mediaRefs.Keys | Where-Object { $onlySet -contains $_ })
} else {
    $targets = @($mediaRefs.Keys)
}
if ($targets.Count -eq 0) { throw 'steps 中没有任何 media/ 引用，无媒体可打包。' }

# —— 2) 路径冲突检测：同一路径归两个组件会导致平台组合期二义 ——
$owner = @{}
foreach ($cid in $targets) {
    foreach ($rel in $mediaRefs[$cid]) {
        $norm = $rel.ToLowerInvariant()
        if ($owner.ContainsKey($norm) -and $owner[$norm] -ne $cid) {
            throw "媒体路径 '$rel' 同时被组件 '$($owner[$norm])' 与 '$cid' 引用，无法分包（请修正 components.manifest.json）"
        }
        $owner[$norm] = $cid
    }
}

function Get-FileShaLower([string]$p) { (Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash.ToLowerInvariant() }

$fixedTs = New-Object DateTimeOffset(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$summary = @()
$packErrors = @()

foreach ($cid in $targets) {
    # 引用展开成文件清单（目录引用递归展开）；缺 scripts/ 内脚本时从 installer\scripts 现取（素材根不必含脚本）
    $files = New-Object 'System.Collections.Generic.List[object]'
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($rel in $mediaRefs[$cid]) {
        $withoutPrefix = $rel.Substring('media/'.Length)
        $diskRel = $withoutPrefix.Replace('/', [IO.Path]::DirectorySeparatorChar)
        $abs = Join-Path $MediaRootFull $diskRel
        if (Test-Path -LiteralPath $abs -PathType Container) {
            foreach ($f in (Get-ChildItem -LiteralPath $abs -Recurse -File)) {
                $zipRel = 'media/' + ($f.FullName.Substring($MediaRootFull.Length + 1) -replace '\\', '/')
                if ($seen.Add($zipRel)) { $files.Add([pscustomobject]@{ ZipRel = $zipRel; Full = $f.FullName }) }
            }
            continue
        }
        if (Test-Path -LiteralPath $abs -PathType Leaf) {
            if ($seen.Add($rel)) { $files.Add([pscustomobject]@{ ZipRel = $rel; Full = $abs }) }
            continue
        }
        # 素材根可以不含 scripts/（它们由 build-installer 从 installer\scripts 拷入 Output\media），缺项时回退源目录
        if ($withoutPrefix -replace '/', '\' -like 'scripts\*') {
            $stageFallback = Join-Path $InstallerDir ('scripts' + [IO.Path]::DirectorySeparatorChar + [IO.Path]::GetFileName($diskRel))
            if (Test-Path -LiteralPath $stageFallback -PathType Leaf) {
                if ($seen.Add($rel)) { $files.Add([pscustomobject]@{ ZipRel = $rel; Full = $stageFallback }) }
                continue
            }
        }
        $packErrors += "[$cid] 引用缺失：$rel（媒体根 $MediaRootFull 内不存在；跑 fetch-media.ps1 或先 build-installer 组装 Output\media）"
    }
    if ($packErrors.Count -gt 0) { continue }

    $entries = @($files | ForEach-Object {
        [pscustomobject]@{
            ZipRel    = $_.ZipRel
            Full      = $_.Full
            Sha256    = (Get-FileShaLower $_.Full)
            SizeBytes = (Get-Item -LiteralPath $_.Full).Length
        }
    } | Sort-Object -Property ZipRel)

    # wheel 序元数据化：包内若带 包安装顺序.txt（人类备注，逐行是 `pip install <名>.whl …` 命令），
    # 抽取每行 whl 文件名去扩展成 packageOrder；平台组合时随 media-order.json 下发，
    # install_python_packages.ps1 只认清单（安装器按前缀 "$pkg*.whl" 匹配文件）。
    $packageOrder = $null
    $orderFileEntry = $entries | Where-Object { $_.ZipRel -like '*包安装顺序.txt' } | Select-Object -First 1
    if ($orderFileEntry) {
        $stems = New-Object 'System.Collections.Generic.List[string]'
        foreach ($line in (Get-Content -LiteralPath $orderFileEntry.Full -Encoding UTF8)) {
            foreach ($m in [regex]::Matches($line, '[A-Za-z0-9_.+\-]+\.whl')) {
                $stem = [IO.Path]::GetFileNameWithoutExtension($m.Value)
                if (-not $stems.Contains($stem)) { $stems.Add($stem) }
            }
        }
        if ($stems.Count -gt 0) { $packageOrder = $stems }
    }

    $mediaManifest = [ordered]@{
        schema       = 'af-media/1'
        componentId  = $cid
        label        = $compLabels[$cid]
        rootPrefix   = 'media/'
        files        = @($entries | ForEach-Object { [ordered]@{ path = $_.ZipRel; sha256 = $_.Sha256; sizeBytes = $_.SizeBytes } })
        installOrder = @($installOrder[$cid])
    }
    if ($packageOrder) { $mediaManifest['packageOrder'] = $packageOrder }
    $json = ConvertTo-Json -InputObject $mediaManifest -Depth 6

    $zipPath = Join-Path $OutDirFull "media-$cid.zip"
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
    $archive = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $entry = $archive.CreateEntry('af-media.json', [System.IO.Compression.CompressionLevel]::NoCompression)
        $entry.LastWriteTime = $fixedTs
        $es = $entry.Open()
        try { $bytes = $utf8NoBom.GetBytes($json); $es.Write($bytes, 0, $bytes.Length) } finally { $es.Dispose() }
        foreach ($e in $entries) {
            $fe = $archive.CreateEntry($e.ZipRel, [System.IO.Compression.CompressionLevel]::NoCompression)
            $fe.LastWriteTime = $fixedTs
            $src = [IO.File]::OpenRead($e.Full)
            $dst = $fe.Open()
            try { $src.CopyTo($dst) } finally { $dst.Dispose(); $src.Dispose() }
        }
    } finally { $archive.Dispose() }

    $summary += [pscustomobject]@{
        Component  = $cid
        Label      = $compLabels[$cid]
        Zip        = $zipPath
        FileCount  = $entries.Count
        SizeMB     = [Math]::Round((Get-Item -LiteralPath $zipPath).Length / 1MB, 1)
        Sha256     = (Get-FileShaLower $zipPath)
    }
}

if ($packErrors.Count -gt 0) {
    foreach ($e in $packErrors) { Write-Host $e -ForegroundColor Red }
    throw "媒体引用存在缺失（$($packErrors.Count) 项），未产出对应分包；先补齐素材再重跑。"
}

# —— 3) 未引用文件提示（如 Python运行环境/3_程序：单源比对件，不参与打包）——
#     仅全量打包时执行：-Only 部分组件时其余媒体本就不在本次产物里，提示会误导。
if (-not $Only) {
$referenced = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
foreach ($s in $summary) {
    $archive = [System.IO.Compression.ZipFile]::OpenRead($s.Zip)
    try { foreach ($e in $archive.Entries) { [void]$referenced.Add($e.FullName.ToLowerInvariant()) } }
    finally { $archive.Dispose() }
}
foreach ($f in (Get-ChildItem -LiteralPath $MediaRootFull -Recurse -File)) {
    $zipRel = ('media/' + ($f.FullName.Substring($MediaRootFull.Length + 1) -replace '\\', '/')).ToLowerInvariant()
    if (-not $referenced.Contains($zipRel)) {
        Write-Host ("未在任何 steps 中引用，未打包：{0}" -f $f.FullName.Substring($MediaRootFull.Length + 1)) -ForegroundColor DarkGray
    }
}
}

Write-Host ''
Write-Host "驱动媒体分包完成（$($summary.Count) 份，输出 $OutDirFull）：" -ForegroundColor Cyan
$summary | Format-Table Component, Label, FileCount, SizeMB, Zip -AutoSize
foreach ($s in $summary) {
    Write-Host ("media-{0}.zip sha256={1}" -f $s.Component, $s.Sha256) -ForegroundColor Yellow
}
Write-Host '上传登记：平台"驱动媒体"按 appKey + sha256 + size 申请票据后 PUT zip 原文件，再登记（详见 docs/平台驱动媒体外置管理_执行计划.md）。' -ForegroundColor Cyan
