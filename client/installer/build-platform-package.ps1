# ============================================================================
#  新平台（appframework-platform）发布包构建/上传脚本
#
#  旧平台已停用；build-installer.ps1 / build-update-package.ps1 / publish-manifest.ps1
#  保持原样保留（仍可离线构建、查旧文档）。本脚本做三件事：
#    1) 调用旧构建脚本产出 Setup exe / Update zip（构建参数与旧脚本逐项一致）；
#    2) 按新平台 af-package/1 协议补清单，并走「上传票据 → 直传字节 → 登记发布包」；
#    3) -Kind media：跑 pack-media.ps1 出组件媒体分包并逐份「票据 → 直传 → 登记媒体」。
#
#  用法（在 client/installer 下执行）：
#    # 只构建（不联网）：产出 Output\{productKey}\Setup-*.exe 或 Update-*.zip + af-package.json
#    powershell -NoProfile -ExecutionPolicy Bypass -File .\build-platform-package.ps1 `
#        -Kind full -Branch torque
#
#    # 构建并上传到新平台（口令走环境变量，避免进命令行历史）
#    $env:AF_PLATFORM_PASSWORD = '***'
#    powershell -NoProfile -ExecutionPolicy Bypass -File .\build-platform-package.ps1 `
#        -Kind full -Branch torque -ServerUrl http://10.1.17.221:18888 `
#        -AppKey appframework-client -Username admin -Publish
#
#    # 复用已有构建产物，只补清单/上传（改过协议/渠道时不用重新 publish）
#    ... -Kind incremental -Branch torque -SkipBuild ...
#
#    # 带软件授权的独立产品线（productKey = {family}-lic）
#    powershell -NoProfile -ExecutionPolicy Bypass -File .\build-platform-package.ps1 `
#        -Kind full -Branch torque -LicenseGuard $true
#
#    # 驱动媒体直传：先跑 pack-media.ps1 出组件分包，再逐份 票据→直传→登记（一条命令）
#    powershell -NoProfile -ExecutionPolicy Bypass -File .\build-platform-package.ps1 `
#        -Kind media -ServerUrl http://10.1.17.221:18888 `
#        -AppKey appframework-client -Username admin
#    # 复用已有分包只补传 / 只传部分组件：-Kind media -SkipBuild -MediaComponents drv_c2a4,py
#    # 换驱动内容须换登记版本（同 mediaKey+version 只允许一份内容，否则 230），并登记后启用：
#    #   -Kind media -SkipBuild -MediaComponents drv_scanner -MediaVersion 5.1.0 -ActivateMedia
#
#  协议要点：
#    - 全量 exe：旁挂 af-package.json（不改 PE Comments——引导器仍按 AF-MANIFEST/1 自检，
#      改内嵌串会破坏安装器自身的构建清单校验）。登记时用 manifestSha256 指向旁挂清单。
#    - 增量 zip：在 zip 根注入 af-package.json（服务端优先识别它，老 manifest.json/build-info.json
#      保留不动；af-package.json 已在服务端摄取白名单里，不会被判成「清单外文件」）。
#    - runtimeIdentifier 必须显式（默认 win-x64）：增量包缺具体 RID 服务端直接拒绝；
#      全量包缺省会落成 any，而 any 是跨 RID 兜底，会把 Windows 安装包发给别的平台。
#    - 渠道键默认 = productKey，使文件名仍匹配默认模板
#      Setup-{channel}-{version}.exe / Update-{channel}-{version}.zip。
#    - 全量旁挂清单补写 mediaRequirements：steps 的 media/ 引用按组件聚合（与
#      pack-media.ps1 同源逻辑 scripts\steps-media-index.ps1），供平台完整包组合下载校验；
#      媒体本体不进 Setup，由 -Kind media 直传平台后按需组合。
# ============================================================================
#  注意：bool 参数（-LicenseGuard）用 -File 调用时无法从字符串绑定，
#  这里在本脚本内部以 $LicenseGuard 变量调用旧脚本，避免 PS 5.1 的 -File 限制。
[CmdletBinding()]
param(
    # full = Setup 安装包；incremental = 文件级增量 zip；media = 驱动媒体分包直传（不产包）。
    [ValidateSet('full', 'incremental', 'media')][string]$Kind = 'full',
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    # 安装器 family（编译期裁剪）：full / torque / hipot / servopress / resistance / motor，合法值取自
    # scripts\components.manifest.json 的 families（旧值 default 映射到 full）。
    [string]$Branch = 'full',
    # 四段产品版本（x.y.z.提交数）；缺省由 client/tools/resolve-gitversion.ps1 自动解析。
    [string]$Version,
    # 闪屏发布时间 yyyy-MM-dd；缺省取打包当天。
    [string]$BuildDate,
    # 软件授权：true = 独立产品 {family}-lic（独立安装目录/更新分支）；false = 发行默认。
    [bool]$LicenseGuard = $false,
    # 签发公钥文件（-LicenseGuard $true 时用；缺省按 server\keys\ → installer\ 自动找）。
    [string]$LicensePublicKeyFile = '',
    # 显式放行「带授权但无内置公钥」的包（清单 licenseKey=none），仅过渡联调用。
    [switch]$AllowKeylessLicense,
    # 全量包素材根；缺省用 build-installer.ps1 的默认（仓库根 other\驱动）。
    [string]$MediaRoot,
    # Kind=media：媒体分包目录（pack-media.ps1 产物）；缺省 Output\media-packages。
    [string]$MediaPackagesDir,
    # Kind=media：只处理这些组件（如 drv_c2a4,py）；缺省目录内全部 media-*.zip。
    [string[]]$MediaComponents,
    # Kind=media：显式登记版本（三段/四段，如 5.1.0）；缺省按清单 version（当前清单无 version → unspecified）。
    # 换同键媒体内容时必须换版本（服务端同 (mediaKey, version) 只允许一份内容），否则登记 230。
    [string]$MediaVersion,
    # Kind=media：登记后设为启用（同一 mediaKey 的其它版本自动停用；缺省沿用服务端规则：首登自动启用）。
    [switch]$ActivateMedia,
    [ValidateSet('Native', 'Inno')][string]$Engine = 'Native',
    # 复用已有构建产物：跳过 dotnet publish/编译（-Kind media 时跳过 pack-media.ps1），只补平台清单（和上传）。
    [switch]$SkipBuild,
    # 传给旧脚本：复用上次 publish/update-publish 目录（不重新 dotnet publish）。
    [switch]$SkipPublish,
    # ---- 新平台连接（不给 -ServerUrl 就只构建，不发任何网络请求）----
    # 服务端根地址（不含 /api）：例如 http://10.1.17.221:18888
    [string]$ServerUrl,
    # 应用键（版本模块是应用级资源，必须有应用上下文）；例如 appframework-client
    [string]$AppKey,
    # 管理员账号口令登录（-Token 已给时可省略）
    [string]$Username,
    [string]$Password,
    # 已绑定应用的访问令牌；提供则跳过登录/切换上下文
    [string]$Token,
    # 渠道键（发布线）；缺省 = productKey，保证与包文件名模板一致
    [string]$ChannelKey,
    # 目标运行时（六个白名单值之一）；本脚本发布产物固定 win-x64
    [ValidateSet('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-x64', 'osx-arm64')]
    [string]$Target = 'win-x64',
    # 登记后立即发布（草稿对客户端不可见）
    [switch]$Publish,
    # 版本说明；缺省自动拼 GitVersion/commit/构建时间
    [string]$Notes,
    [int]$TimeoutSeconds = 1800,
    # 增量包登记后等待摄取完成的最长秒数；0 = 不等待
    [int]$WaitSeconds = 180,
    # 自签证书/内网 https（仅本进程放行证书校验）
    [switch]$Insecure,
    # 演练模式：打印将要上传的文件与登记请求，不发送任何网络请求（仍会构建/补清单）
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

function Write-Step([string]$m) { Write-Host "==> $m" -ForegroundColor Cyan }
function Fail([string]$m) {
    Write-Host ''
    Write-Host "构建/上传失败：$m" -ForegroundColor Red
    exit 1
}

$InstallerDir = $PSScriptRoot
$OutputDir    = Join-Path $InstallerDir 'Output'
$ComponentsManifestPath = Join-Path $InstallerDir 'scripts\components.manifest.json'

if ($Branch -eq 'default') { $Branch = 'full' }
if (-not (Test-Path -LiteralPath $ComponentsManifestPath)) {
    Fail "未找到组件清单：$ComponentsManifestPath"
}
$componentsManifest = Get-Content -LiteralPath $ComponentsManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$familyIds = @($componentsManifest.families | ForEach-Object { $_.id })
if ($familyIds -notcontains $Branch) {
    Fail "未知的 -Branch '$Branch'；清单 families = $($familyIds -join ', ')"
}
$family = $componentsManifest.families | Where-Object { $_.id -eq $Branch } | Select-Object -First 1

# 产品身份（与旧脚本同口径）：带授权是独立产品，安装目录/版本线/产物目录全隔离。
$ProductKey = if ($LicenseGuard) { "$Branch-lic" } else { $Branch }
$ProductOutDir = Join-Path $OutputDir $ProductKey

if (-not $ChannelKey) { $ChannelKey = $ProductKey }
if ($ChannelKey -notmatch '^[a-z][a-z0-9-]{1,31}$') {
    Fail "渠道键不合法：$ChannelKey（规则 ^[a-z][a-z0-9-]{1,31}$）"
}
if ($Target -ne 'win-x64') {
    Write-Host "警告：旧构建脚本固定 dotnet publish -r win-x64；-Target=$Target 仅用于清单/登记声明，产物本身仍是 win-x64。" -ForegroundColor Yellow
}

Write-Host ''
Write-Host ("产品身份={0}（family={1}，授权={2}，渠道={3}，目标={4}）" -f `
    $ProductKey, $Branch, ($(if ($LicenseGuard) { '是' } else { '否' })), $ChannelKey, $Target) -ForegroundColor Green

# ============================================================================
#  1) 调用旧构建脚本（参数与旧平台脚本逐项一致；旧脚本行为不变）
# ============================================================================
if (-not $SkipBuild) {
    if ($Kind -eq 'media') {
        $packScript = Join-Path $InstallerDir 'pack-media.ps1'
        if (-not (Test-Path -LiteralPath $packScript)) { Fail "未找到打包脚本：$packScript" }
        $packArgs = @{}
        if ($MediaComponents) { $packArgs.Only = $MediaComponents }
        if ($MediaRoot) { $packArgs.MediaRoot = $MediaRoot }
        Write-Step '调用 pack-media.ps1（组件媒体分包，确定性 zip）'
        & $packScript @packArgs
    }
    elseif ($Kind -eq 'full') {
        $legacy = Join-Path $InstallerDir 'build-installer.ps1'
        if (-not (Test-Path -LiteralPath $legacy)) { Fail "未找到构建脚本：$legacy" }
        $buildArgs = @{
            Branch         = $Branch
            Configuration  = $Configuration
            Engine         = $Engine
            LicenseGuard   = $LicenseGuard
            SkipPublish    = $SkipPublish.IsPresent
            AllowKeylessLicense = $AllowKeylessLicense.IsPresent
        }
        if ($Version) { $buildArgs.Version = $Version }
        if ($BuildDate) { $buildArgs.BuildDate = $BuildDate }
        if ($MediaRoot) { $buildArgs.MediaRoot = $MediaRoot }
        if ($LicensePublicKeyFile) { $buildArgs.LicensePublicKeyFile = $LicensePublicKeyFile }
        if ($Notes) { $buildArgs.Description = $Notes }
        Write-Step "调用 build-installer.ps1（$Branch / 授权=$LicenseGuard）"
        & $legacy @buildArgs
    }
    else {
        $legacy = Join-Path $InstallerDir 'build-update-package.ps1'
        if (-not (Test-Path -LiteralPath $legacy)) { Fail "未找到构建脚本：$legacy" }
        $buildArgs = @{
            Branch         = $Branch
            Configuration  = $Configuration
            LicenseGuard   = $LicenseGuard
            SkipPublish    = $SkipPublish.IsPresent
            AllowKeylessLicense = $AllowKeylessLicense.IsPresent
        }
        if ($Version) { $buildArgs.Version = $Version }
        if ($BuildDate) { $buildArgs.BuildDate = $BuildDate }
        if ($LicensePublicKeyFile) { $buildArgs.LicensePublicKeyFile = $LicensePublicKeyFile }
        if ($Notes) { $buildArgs.Description = $Notes }
        Write-Step "调用 build-update-package.ps1（$Branch / 授权=$LicenseGuard）"
        & $legacy @buildArgs
    }
}
else {
    Write-Step '跳过构建（-SkipBuild）：复用 Output 下已有产物'
}

# ============================================================================
#  2) 生成 af-package/1 清单
# ============================================================================
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$fileSha256 = $null
$fileName = $null
$artifactPath = $null
$sidecarPath = $null
$platformVersion = $null
$platformGitVersion = $null
$platformGitCommit = $null
$platformBuildTime = $null

function New-AfpBase([string]$kindValue) {
    $o = [ordered]@{
        schema = 'af-package/1'
        kind   = $kindValue
    }
    if ($AppKey) { $o.appKey = $AppKey }
    return $o
}

function Write-Utf8NoBom([string]$path, [string]$text) {
    [IO.File]::WriteAllText($path, $text, [Text.UTF8Encoding]::new($false))
}

if ($Kind -eq 'media') {
    if (-not $MediaPackagesDir) { $MediaPackagesDir = Join-Path $OutputDir 'media-packages' }
    if (-not (Test-Path -LiteralPath $MediaPackagesDir)) {
        Fail "媒体分包目录不存在：$MediaPackagesDir（先跑 pack-media.ps1，或去掉 -SkipBuild 让本脚本自动打包）"
    }
    # -File 传参不按逗号拆分：统一再切一次（兼容 "a,b" 与 "a b" 两种写法）
    if ($MediaComponents) {
        $MediaComponents = @($MediaComponents | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    }
    $script:MediaZips = @(
        Get-ChildItem -LiteralPath $MediaPackagesDir -Filter 'media-*.zip' -File | ForEach-Object {
            $cid = $_.BaseName.Substring('media-'.Length)
            if (-not $cid) { return }
            if ($MediaComponents -and $MediaComponents -notcontains $cid) { return }
            [pscustomobject]@{ FullName = $_.FullName; Name = $_.Name; ComponentId = $cid }
        } | Sort-Object -Property ComponentId
    )
    if ($MediaComponents) {
        $have = @($script:MediaZips | ForEach-Object { $_.ComponentId })
        foreach ($want in $MediaComponents) {
            if ($have -notcontains $want) { Fail "未找到组件 '$want' 的分包（期望 $MediaPackagesDir\media-$want.zip；可先不带 -SkipBuild 重打包）" }
        }
    }
    if ($script:MediaZips.Count -eq 0) { Fail "媒体分包目录内没有可上传的 media-*.zip：$MediaPackagesDir" }
    Write-Step ("媒体分包就绪：{0} 份（{1}）" -f $script:MediaZips.Count, ($script:MediaZips.ComponentId -join ', '))
}
elseif ($Kind -eq 'full') {
    $manifestPath = Join-Path $ProductOutDir 'build-manifest.json'
    if (-not (Test-Path -LiteralPath $manifestPath)) {
        Fail "未找到构建清单：$manifestPath（先构建，或确认 -SkipBuild 前已产出）"
    }
    $bm = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $platformVersion = [string]$bm.version
    $platformGitVersion = [string]$bm.gitVersion
    $platformGitCommit = [string]$bm.gitCommit
    $platformBuildTime = [string]$bm.buildTime
    $fileName = [string]$bm.fileName
    if (-not $platformVersion) { Fail "构建清单缺少 version：$manifestPath" }
    if (-not $fileName) { Fail "构建清单缺少 fileName：$manifestPath" }

    $expectedName = "Setup-$ProductKey-$platformVersion.exe"
    if ($fileName -ne $expectedName) {
        Fail "清单 fileName（$fileName）与产品身份/版本推导值（$expectedName）不一致——清单可能被手动改过"
    }

    $artifactPath = Join-Path $ProductOutDir $fileName
    if (-not (Test-Path -LiteralPath $artifactPath)) { Fail "安装包文件不存在：$artifactPath" }
    $fileSha256 = (Get-FileHash -LiteralPath $artifactPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $manifestSha = ([string]$bm.sha256).ToLowerInvariant()
    if ($manifestSha -and $manifestSha -ne $fileSha256) {
        Fail "安装包 sha256 与 build-manifest 不一致（清单 $manifestSha / 实际 $fileSha256）——文件被替换或清单过期"
    }

    $afp = New-AfpBase 'full'
    $afp.channelKey = $ChannelKey
    $afp.version = $platformVersion
    $afp.runtimeIdentifier = $Target
    if ($platformBuildTime) { $afp.publishTime = $platformBuildTime }
    if ($platformGitVersion) { $afp.gitVersion = $platformGitVersion }
    if ($platformGitCommit) { $afp.gitCommit = $platformGitCommit }
    $afp.entryPoint = 'AppFramework.exe'
    $fullDescription = [string]$bm.description
    if (-not $fullDescription) { $fullDescription = $Notes }
    if ($fullDescription) { $afp.description = $fullDescription }
    $afp.modules = @($family.moduleIds | Where-Object { $_ })
    $afp.hardware = @($family.hardwareIds | Where-Object { $_ })

    # 驱动媒体依赖声明（af-package/1 可选字段）：steps 的 media/ 引用按组件聚合，与
    # pack-media.ps1 同源（steps-media-index.ps1）。paths 取组件在 media/ 下的一级目录
    # （去重保序，仅作展示与核对口径）；平台组合下载按 componentId 做覆盖校验。
    # 引导器向导对全部组件可选（family 只影响预勾选），故声明整份清单的媒体组件集。
    . (Join-Path $InstallerDir 'scripts\steps-media-index.ps1')
    $mediaIndex = Get-StepsMediaIndex -Manifest $componentsManifest
    $mediaReqs = New-Object System.Collections.Generic.List[object]
    foreach ($cid in $mediaIndex.MediaRefs.Keys) {
        $dirs = New-Object System.Collections.Generic.List[string]
        foreach ($rel in $mediaIndex.MediaRefs[$cid]) {
            $seg = 'media/' + (($rel.Substring('media/'.Length)) -split '/')[0]
            if ($dirs -notcontains $seg) { [void]$dirs.Add($seg) }
        }
        $mediaReqs.Add([ordered]@{ componentId = [string]$cid; paths = @($dirs) })
    }
    # PS5.1 注意：向 OrderedDictionary 属性赋 @($list)（含有序字典元素）会抛「提供程序与类型不匹配」，
    # 直接赋 List 实例即正常且 ConvertTo-Json 序列化为数组。
    if ($mediaReqs.Count -gt 0) { $afp.mediaRequirements = $mediaReqs }

    $sidecarPath = Join-Path $ProductOutDir 'af-package.json'
    Write-Utf8NoBom $sidecarPath (($afp | ConvertTo-Json -Depth 6))
    Write-Step "全量包旁挂清单：$sidecarPath（kind=full，version=$platformVersion）"
}
else {
    $updateManifestPath = Join-Path $ProductOutDir 'update-build-manifest.json'
    if (-not (Test-Path -LiteralPath $updateManifestPath)) {
        Fail "未找到增量包清单：$updateManifestPath（先构建，或确认 -SkipBuild 前已产出）"
    }
    $um = Get-Content -LiteralPath $updateManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $platformVersion = [string]$um.version
    if (-not $platformVersion) { $platformVersion = [string]$um.productVersion }
    $platformGitVersion = [string]$um.gitVersion
    $platformGitCommit = [string]$um.gitCommit
    $fileName = [string]$um.updateZip
    if (-not $platformVersion) { Fail "增量清单缺少 version：$updateManifestPath" }
    if (-not $fileName) { Fail "增量清单缺少 updateZip：$updateManifestPath" }

    $expectedName = "Update-$ProductKey-$platformVersion.zip"
    if ($fileName -ne $expectedName) {
        Fail "增量清单 updateZip（$fileName）与产品身份/版本推导值（$expectedName）不一致"
    }

    $artifactPath = Join-Path $ProductOutDir $fileName
    if (-not (Test-Path -LiteralPath $artifactPath)) { Fail "增量包文件不存在：$artifactPath" }

    # 旧清单（zip 内 manifest.json）是逐文件 sha256 的事实源；据此生成新平台 files[]，
    # 避免再遍历一遍压缩包内容导致两份清单口径漂移。
    # 先只读：算出目标 af-package.json 并与包内已有内容比对；一致就完全不改写 zip，
    # 重复执行 sha256 保持不变（否则已上传的包再登记会撞 219 哈希冲突）。
    Write-Step "读取 zip 内旧清单并生成 af-package/1 清单：$fileName"
    $existingJson = $null
    $zip = [IO.Compression.ZipFile]::OpenRead($artifactPath)
    try {
        $legacyManifestEntry = $zip.Entries |
            Where-Object { $_.FullName -ieq 'manifest.json' } | Select-Object -First 1
        if (-not $legacyManifestEntry) {
            Fail "增量 zip 内缺少 manifest.json（旧构建脚本未产出逐文件清单），无法生成 af-package.json"
        }
        $reader = New-Object IO.StreamReader($legacyManifestEntry.Open(), [Text.Encoding]::UTF8, $true)
        try { $legacyManifestJson = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $legacyManifest = $legacyManifestJson | ConvertFrom-Json
        $legacyEntries = @($legacyManifest.entries | Where-Object { $_ })
        if ($legacyEntries.Count -eq 0) { Fail "zip 内 manifest.json 的 entries 为空，拒绝生成空清单" }

        $files = New-Object System.Collections.Generic.List[object]
        $seen = New-Object System.Collections.Generic.HashSet[string]([StringComparer]::OrdinalIgnoreCase)
        foreach ($e in $legacyEntries) {
            $rel = ([string]$e.path) -replace '\\', '/'
            $rel = $rel -replace '^\./', ''
            if (-not $rel) { Fail 'zip 内 manifest.json 存在空路径条目' }
            if (-not $seen.Add($rel)) { Fail "zip 内 manifest.json 路径重复（大小写不敏感）：$rel" }
            $files.Add([ordered]@{
                path      = $rel
                sha256    = ([string]$e.sha256).ToLowerInvariant()
                sizeBytes = [int64]$e.size
            })
        }

        $sorted = @($files | Sort-Object -Property { $_.path })

        $afp = New-AfpBase 'incremental'
        $afp.channelKey = $ChannelKey
        $afp.version = $platformVersion
        $afp.runtimeIdentifier = $Target
        # publishTime 必须是构建期固定值，绝不能取当前时间：否则每次重跑都生成不同清单、
        # 改写 zip，导致 sha256 漂移。优先取包内 build-info.json 的打包时间。
        $buildInfoEntry = $zip.Entries |
            Where-Object { $_.FullName -ieq 'build-info.json' } | Select-Object -First 1
        $buildInfo = $null
        if ($buildInfoEntry) {
            $biReader = New-Object IO.StreamReader($buildInfoEntry.Open(), [Text.Encoding]::UTF8, $true)
            try { $buildInfo = $biReader.ReadToEnd() | ConvertFrom-Json } finally { $biReader.Dispose() }
            if ($buildInfo.publishTime) { $afp.publishTime = [string]$buildInfo.publishTime }
        }

        # 包内已有清单（上一轮注入的结果）一并读出参与比对；缺 build-info 时还可复用其时间。
        $existingEntry = $zip.Entries |
            Where-Object { $_.FullName -ieq 'af-package.json' } | Select-Object -First 1
        if ($existingEntry) {
            $er = New-Object IO.StreamReader($existingEntry.Open(), [Text.Encoding]::UTF8, $true)
            try { $existingJson = $er.ReadToEnd() } finally { $er.Dispose() }
        }

        if (-not $afp.publishTime -and $um.buildTime) { $afp.publishTime = [string]$um.buildTime }
        if (-not $afp.publishTime -and $existingJson) {
            $existingAfp = $existingJson | ConvertFrom-Json -ErrorAction SilentlyContinue
            if ($existingAfp.publishTime) { $afp.publishTime = [string]$existingAfp.publishTime }
        }
        if (-not $afp.publishTime) {
            $afp.publishTime = (Get-Item -LiteralPath $artifactPath).LastWriteTimeUtc.ToString('yyyy-MM-ddTHH:mm:ssZ')
        }

        if ($platformGitVersion) { $afp.gitVersion = $platformGitVersion }
        if ($platformGitCommit) { $afp.gitCommit = $platformGitCommit }
        $afp.entryPoint = 'AppFramework.exe'
        $updateDescription = [string]$buildInfo.description
        if (-not $updateDescription) { $updateDescription = [string]$um.description }
        if (-not $updateDescription) { $updateDescription = $Notes }
        if ($updateDescription) { $afp.description = $updateDescription }
        $afp.modules = @($family.moduleIds | Where-Object { $_ })
        $afp.hardware = @($family.hardwareIds | Where-Object { $_ })
        $afp.files = $sorted
        $afpJson = $afp | ConvertTo-Json -Depth 8
    }
    finally { $zip.Dispose() }

    if ($existingJson -eq $afpJson) {
        Write-Step 'zip 内 af-package.json 已是最新，未改写（zip 哈希保持不变）'
    }
    else {
        $zip = [IO.Compression.ZipFile]::Open($artifactPath, [IO.Compression.ZipArchiveMode]::Update)
        try {
            $existing = $zip.Entries |
                Where-Object { $_.FullName -ieq 'af-package.json' } | Select-Object -First 1
            if ($existing) { $existing.Delete() }
            $entry = $zip.CreateEntry('af-package.json', [IO.Compression.CompressionLevel]::Optimal)
            $stream = $entry.Open()
            try {
                $bytes = [Text.Encoding]::UTF8.GetBytes($afpJson)
                $stream.Write($bytes, 0, $bytes.Length)
            }
            finally { $stream.Dispose() }
        }
        finally { $zip.Dispose() }
    }

    # 注入后自检：清单文件数与路径必须在 zip 中真实存在（长度一致；哈希由服务端摄取时全量校验）。
    $verify = [IO.Compression.ZipFile]::OpenRead($artifactPath)
    try {
        $map = @{}
        foreach ($e in $verify.Entries) {
            $n = ($e.FullName -replace '\\', '/') -replace '^\./', ''
            if ($n -match '^app/') { $n = $n.Substring(4) }
            $map[$n.ToLowerInvariant()] = $e
        }
        foreach ($f in $sorted) {
            $key = ([string]$f.path).ToLowerInvariant()
            if (-not $map.ContainsKey($key)) { Fail "af-package.json 列出的文件不在 zip 中：$($f.path)" }
            if ([int64]$map[$key].Length -ne [int64]$f.sizeBytes) {
                Fail "zip 条目长度与清单不一致：$($f.path)（zip $($map[$key].Length) / 清单 $($f.sizeBytes)）"
            }
        }
        $afpEntry = $verify.Entries |
            Where-Object { $_.FullName -ieq 'af-package.json' } | Select-Object -First 1
        if (-not $afpEntry) { Fail '注入后 zip 内未找到 af-package.json' }
    }
    finally { $verify.Dispose() }

    $fileSha256 = (Get-FileHash -LiteralPath $artifactPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $sizeMb = [math]::Round((Get-Item -LiteralPath $artifactPath).Length / 1MB, 1)

    # 旧 update-build-manifest 记录的是注入前的 zip 哈希；注入后必须回写，否则下游核对必然不符。
    $um.updateSha256 = $fileSha256
    $um | Add-Member -NotePropertyName sizeMB -NotePropertyValue $sizeMb -Force
    $um | Add-Member -NotePropertyName platformManifest -NotePropertyValue 'af-package.json' -Force
    $um | Add-Member -NotePropertyName platformChannelKey -NotePropertyValue $ChannelKey -Force
    $um | Add-Member -NotePropertyName platformTarget -NotePropertyValue $Target -Force
    $um | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $updateManifestPath -Encoding UTF8

    Write-Step "增量包已注入 af-package.json（$($sorted.Count) 个文件，$sizeMb MB）"
}

if ($Kind -ne 'media') {
    if (-not $fileSha256) { $fileSha256 = (Get-FileHash -LiteralPath $artifactPath -Algorithm SHA256).Hash.ToLowerInvariant() }
    $fileSizeBytes = (Get-Item -LiteralPath $artifactPath).Length
    $format = [IO.Path]::GetExtension($fileName).TrimStart('.').ToLowerInvariant()

    Write-Host ''
    Write-Step "平台发布包：$artifactPath"
    Write-Host ("  kind={0} version={1} channel={2} target={3} format={4}" -f `
        $Kind, $platformVersion, $ChannelKey, $Target, $format)
    Write-Host ("  sha256={0}  size={1} 字节" -f $fileSha256, $fileSizeBytes) -ForegroundColor Yellow
}

if (-not $ServerUrl) {
    Write-Step '未提供 -ServerUrl：仅构建，不上传（补传可加 -SkipBuild -ServerUrl ...）'
    exit 0
}

# ============================================================================
#  3) 新平台上传：登录 → 应用上下文 → 票据直传 → 登记
# ============================================================================
$BaseUrl = $ServerUrl.TrimEnd('/')
# 允许误传带 /api 或 /api/v1 的地址：接口根路径由本脚本自己拼。
if ($BaseUrl -match '^(?<root>.+?)/api(?:/v1)?$') { $BaseUrl = $Matches.root }

if ($Insecure) {
    [Net.ServicePointManager]::ServerCertificateValidationCallback = { $true }
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
}

$registerBody = [ordered]@{
    sha256    = $fileSha256
    sizeBytes = [int64]$fileSizeBytes
    fileName  = $fileName
    kind      = $Kind
    target    = $Target
    format    = $format
    channelKey = $ChannelKey
    version   = $platformVersion
    publish   = $Publish.IsPresent
}
if ($Kind -eq 'full' -and $sidecarPath) {
    $registerBody.manifestSha256 = (Get-FileHash -LiteralPath $sidecarPath -Algorithm SHA256).Hash.ToLowerInvariant()
}
if ($Notes) { $registerBody.notes = $Notes }
# 未显式 -Notes 时不传 notes：由服务端从清单 description 读取，避免请求字段覆盖包内说明。

if ($DryRun -and $Kind -ne 'media') {
    Write-Host ''
    Write-Step '演练模式（-DryRun）：以下请求不会发送'
    Write-Host ("  服务端    : {0}" -f $BaseUrl)
    Write-Host ("  应用键    : {0}" -f $AppKey)
    Write-Host ("  文件      : {0}" -f $artifactPath)
    if ($sidecarPath) { Write-Host ("  旁挂清单  : {0}" -f $sidecarPath) }
    Write-Host ("  登记请求  : {0}" -f ($registerBody | ConvertTo-Json -Compress))
    exit 0
}

Add-Type -AssemblyName System.Net.Http

$script:AfpToken = $Token
$script:HttpClient = New-Object System.Net.Http.HttpClient
$script:HttpClient.Timeout = [TimeSpan]::FromSeconds($TimeoutSeconds)

function Invoke-AfpHttps {
    param(
        [Parameter(Mandatory)][ValidateSet('Get', 'Post', 'Put')][string]$Method,
        [Parameter(Mandatory)][string]$Url,
        $Body,
        [string]$FilePath
    )
    $request = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::$Method, $Url)
    try {
        if ($script:AfpToken) {
            $request.Headers.Authorization =
                New-Object System.Net.Http.Headers.AuthenticationHeaderValue('Bearer', $script:AfpToken)
        }
        if ($FilePath) {
            $fs = [IO.File]::OpenRead($FilePath)
            $content = New-Object System.Net.Http.StreamContent($fs)
            $content.Headers.ContentType =
                New-Object System.Net.Http.Headers.MediaTypeHeaderValue('application/octet-stream')
            $request.Content = $content
        }
        elseif ($null -ne $Body) {
            $json = if ($Body -is [string]) { $Body } else { $Body | ConvertTo-Json -Depth 8 -Compress }
            $request.Content = New-Object System.Net.Http.StringContent(
                $json, [Text.Encoding]::UTF8, 'application/json')
        }

        $response = $script:HttpClient.SendAsync($request).GetAwaiter().GetResult()
        try {
            $text = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        }
        finally { $response.Dispose() }

        $parsed = $null
        if ($text) { try { $parsed = $text | ConvertFrom-Json } catch { } }
        if (-not $response.IsSuccessStatusCode) {
            $detail = if ($parsed -and $parsed.message) { $parsed.message } else { $text }
            throw ("HTTP {0} {1}：{2}" -f [int]$response.StatusCode, $response.ReasonPhrase, $detail)
        }
        if ($parsed -and ($parsed.PSObject.Properties.Name -contains 'isSuccess') -and -not $parsed.isSuccess) {
            throw ("服务端拒绝（{0}）：{1}" -f $parsed.code, $parsed.message)
        }
        return $parsed
    }
    finally { $request.Dispose() }
}

function Connect-AfPAdmin {
    if ($script:AfpToken) {
        Write-Step '使用 -Token（跳过登录）'
    }
    else {
        if (-not $Username) { Fail '上传需要 -Username（或直接给已绑定应用的 -Token）' }
        $effectivePassword = $Password
        if (-not $effectivePassword) { $effectivePassword = [string]$env:AF_PLATFORM_PASSWORD }
        if (-not $effectivePassword) { Fail '缺少管理员口令：用 -Password 或环境变量 AF_PLATFORM_PASSWORD' }

        Write-Step "登录 $Username → $BaseUrl/api/v1/admin/auth/login"
        $login = Invoke-AfpHttps -Method Post -Url "$BaseUrl/api/v1/admin/auth/login" `
            -Body ([ordered]@{ userName = $Username; password = $effectivePassword })
        $script:AfpToken = [string]$login.data.accessToken
        if (-not $script:AfpToken) { Fail '登录响应缺少 data.accessToken' }
        if ($login.data.user -and $login.data.user.mustChangePassword) {
            Write-Host '警告：该账号仍处于「首次登录强制改密」状态，管理端部分动作可能被限制。' -ForegroundColor Yellow
        }
    }

    if ($AppKey) {
        Write-Step "切换应用上下文 → $AppKey"
        $ctx = Invoke-AfpHttps -Method Post -Url "$BaseUrl/api/v1/admin/auth/context" `
            -Body ([ordered]@{ appKey = $AppKey })
        $script:AfpToken = [string]$ctx.data.accessToken
        if (-not $script:AfpToken) { Fail '应用上下文响应缺少 data.accessToken' }
    }
    elseif (-not $Token) {
        Fail '没有应用上下文：请给 -AppKey（脚本自动调 /auth/context），或给已绑定应用的 -Token'
    }
}

function Send-AfPFile([string]$path) {
    $sha = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    $size = (Get-Item -LiteralPath $path).Length
    $ticket = Invoke-AfpHttps -Method Post -Url "$BaseUrl/api/v1/admin/versions/uploads" `
        -Body ([ordered]@{ sha256 = $sha; sizeBytes = [int64]$size })
    $uploadUrl = [string]$ticket.data.uploadUrl
    if (-not $uploadUrl) { Fail '上传票据响应缺少 data.uploadUrl' }
    if ($uploadUrl -notmatch '^[a-zA-Z][a-zA-Z0-9+.-]*://') {
        $uploadUrl = $BaseUrl + '/' + $uploadUrl.TrimStart('/')
    }

    Write-Step ("上传 {0}（{1} MB）" -f [IO.Path]::GetFileName($path), [math]::Round($size / 1MB, 1))
    $result = Invoke-AfpHttps -Method Put -Url $uploadUrl -FilePath $path
    $reused = $result -and $result.data -and $result.data.reused
    Write-Step ("上传完成：{0}{1}" -f $sha, $(if ($reused) { '（内容已存在，复用）' } else { '' }))
    return @{ sha256 = $sha; sizeBytes = [int64]$size }
}

# —— Kind=media：逐份分包 票据 → 直传 → 登记（mediaKey 传文件名组件号，服务端与 af-media.json 对账）——
if ($Kind -eq 'media') {
    if ($DryRun) {
        Write-Host ''
        Write-Step '演练模式（-DryRun）：以下请求不会发送'
        Write-Host ("  服务端    : {0}" -f $BaseUrl)
        Write-Host ("  应用键    : {0}" -f $AppKey)
        foreach ($m in $script:MediaZips) {
            Write-Host ("  登记媒体  : {0}（mediaKey={1}{2}）→ POST {3}/api/v1/admin/versions/media" -f `
                $m.Name, $m.ComponentId, $(if ($MediaVersion) { "，version=$MediaVersion" } else { '' }), $BaseUrl)
            if ($ActivateMedia) { Write-Host '  登记后启用: 是（同键其它版本自动停用）' }
        }
        exit 0
    }
    try {
        Connect-AfPAdmin
        $rows = @()
        foreach ($m in $script:MediaZips) {
            $up = Send-AfPFile $m.FullName
            $body = [ordered]@{ mediaKey = $m.ComponentId; sha256 = $up.sha256; sizeBytes = $up.sizeBytes; fileName = $m.Name }
            if ($MediaVersion) { $body.version = $MediaVersion }
            $registered = Invoke-AfpHttps -Method Post -Url "$BaseUrl/api/v1/admin/versions/media" -Body $body
            $d = $registered.data
            if (-not $d -or -not $d.id) { Fail "媒体登记响应缺少 data.id：$($m.Name)" }
            $active = $d.isActive
            if ($ActivateMedia -and -not $active) {
                $activated = Invoke-AfpHttps -Method Post -Url "$BaseUrl/api/v1/admin/versions/media/$($d.id)/activate"
                if (-not $activated.data) { Fail "媒体启用响应缺少 data：$($m.Name)" }
                $active = $activated.data.isActive
            }
            $rows += [pscustomobject]@{
                Component = $m.ComponentId
                Id        = $d.id
                Version   = [string]$d.version
                Active    = $active
                Reused    = $d.reused
                Files     = $d.fileCount
            }
        }
        Write-Host ''
        Write-Step '驱动媒体登记完成'
        $rows | Format-Table Component, Version, Active, Reused, Files, Id -AutoSize
        Write-Host '客户端在线更新不消费媒体；完整包下载在管理台按包声明组合（bundle-ticket）。' -ForegroundColor Cyan
    }
    finally {
        if ($script:HttpClient) { $script:HttpClient.Dispose() }
    }
    exit 0
}

$package = $null
try {
    Connect-AfPAdmin

    if ($Kind -eq 'full') {
        # 旁挂清单必须先落盘（登记时服务端按 manifestSha256 读取）。
        $null = Send-AfPFile $sidecarPath
    }
    $null = Send-AfPFile $artifactPath

    Write-Step '登记发布包'
    $registered = Invoke-AfpHttps -Method Post -Url "$BaseUrl/api/v1/admin/versions/packages" -Body $registerBody
    $package = $registered.data
    if (-not $package -or -not $package.id) { Fail '登记响应缺少 data.id' }
    Write-Step ("已登记：id={0} status={1}（{2}/{3}/{4}）" -f `
        $package.id, $package.status, $package.kind, $package.target, $package.format)

    # 增量包登记后是 pending，由 Worker 摄取；等它落成 ready/failed，脚本直接给出结论。
    if ($Kind -eq 'incremental' -and $WaitSeconds -gt 0) {
        $deadline = (Get-Date).AddSeconds($WaitSeconds)
        $status = [string]$package.status
        while ($status -in @('pending', 'processing') -and (Get-Date) -lt $deadline) {
            Start-Sleep -Seconds 3
            $current = Invoke-AfpHttps -Method Get -Url ("$BaseUrl/api/v1/admin/versions/packages/{0}" -f $package.id)
            $package = $current.data
            $status = [string]$package.status
            Write-Host ("    摄取状态：{0}" -f $status) -ForegroundColor DarkGray
        }

        if ($status -eq 'failed') {
            Fail ("增量包摄取失败（{0}）：{1}" -f $package.errorCode, $package.errorMessage)
        }
        if ($status -in @('pending', 'processing')) {
            Write-Host ("警告：{0} 秒内未完成摄取（当前 {1}）；可稍后在管理台查看或点「重试摄取」。" -f `
                $WaitSeconds, $status) -ForegroundColor Yellow
        }
        elseif ($status -eq 'ready') {
            Write-Step ("摄取完成：{0} 个文件" -f $package.fileCount)
        }
    }

    Write-Host ''
    Write-Step '完成'
    Write-Host ("  发布包    : {0}" -f $package.id)
    Write-Host ("  版本      : {0} / 渠道 {1} / {2} / {3}" -f `
        $package.version, $package.channelKey, $package.kind, $package.target)
    Write-Host ("  状态      : {0}{1}" -f $package.status, $(if ($Publish) { '（publish=true）' } else { '（草稿，publish=false）' }))
    if ($Publish -and $package.status -eq 'ready') {
        Write-Host '  客户端 check 已可下发该版本。' -ForegroundColor Green
    }
    elseif (-not $Publish) {
        Write-Host '  需要客户端可见时，在管理台发布该版本，或重跑时加 -Publish。' -ForegroundColor Yellow
    }
}
finally {
    if ($script:HttpClient) { $script:HttpClient.Dispose() }
}
