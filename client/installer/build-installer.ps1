# ============================================================================
#  ST-16 安装程序构建脚本
#  用法：powershell -NoProfile -ExecutionPolicy Bypass -File build-installer.ps1 `
#            [-MediaRoot <other/驱动 绝对路径>] [-Configuration Release] [-SkipPublish] [-Branch full|torque|hipot|servopress|resistance|motor] [-Version X.Y.Z.N] [-BuildDate yyyy-MM-dd]
#            [-LicenseGuard $false|$true] [-LicensePublicKeyFile <公钥文件>] [-AllowKeylessLicense]
#  流程：解析产品版本（GitVersion 四段，可 -Version 覆盖）→ dotnet 自包含发布(win-x64，按 -Branch 物理裁剪) → 裁剪断言 →
#        发布产物 appsettings.json 版本/发布时间覆盖（UpdateTime 缺省取打包当天，可 -BuildDate 覆盖）→ 校验 gmm_helper.py 单源 →
#        准备品牌化资源(可选) → 按 -Engine 编译（默认 Native 自研 WPF 引导器；Inno=归档回退，调 ISCC 编译 legacy\AppFramework.iss）
#        → 产 Output\{productKey}\Setup-{productKey}-{version}.exe + 打印 sha256（各产品独立目录，互不覆盖）。
#  产品身份（方案 §15）：productKey = {family}（不带授权，发行默认）或 {family}-lic（-LicenseGuard $true）。
#        两者是**独立软件**：安装目录/配置目录/ARP 条目/更新分支/互斥量全隔离，可并存、互不覆盖、各自升级。
#  版本：需求3 / C4 起由 GitVersion 全自动推导为四段 major.minor.patch.提交数（见仓库根 GitVersion.yml）；
#        源码 appsettings.json 保持 1.0.0 开发占位，只覆盖发布目录内的副本。
#  依赖：.NET 10 SDK + dotnet 本地工具（`dotnet tool restore` 装 gitversion.tool）；默认主线 Native 仅需引导器工程（bootstrapper/）；
#        仅当 -Engine Inno 回退时另需 Inno Setup 6（含 ISCC.exe，且 Languages\ChineseSimplified.isl 已安装）。
# ============================================================================
[CmdletBinding()]
param(
    [string]$MediaRoot,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [switch]$SkipPublish,
    # 产品版本（四段 x.y.z.提交数）。缺省由 client/tools/resolve-gitversion.ps1 按 git 历史自动解析；
    # 显式传入用于离线机/回滚/同一流水线内多 family 复用同一版本（保证三包版本严格一致）。
    [string]$Version,
    # 闪屏"发布时间"（AppInfo.UpdateTime，yyyy-MM-dd）。缺省取打包当天，使闪屏版本与发布时间随同一次打包一致更新；
    # 显式传入用于热修重打包时保留原发布日期。
    [string]$BuildDate,
    # 安装包说明（发布说明）；缺省按产品名/版本自动生成。写入内嵌清单与 build-manifest.json，
    # 新平台上传时直接读取，不再要求上传人手工填写。
    [string]$Description,
    # 安装器 family（=软件分支，与 scripts/components.manifest.json 的 families 对齐）：
    #   full=全功能；torque=扭力+虚位；hipot=耐压；servopress=伺服压机（仅 Modbus-RTU 串口 PLC）；resistance=电容电阻（Keyence MC + TH2518A-30）；motor=电机综合测试（Modbus-TCP）。旧值 default 兼容映射到 full。
    # 实际合法值在下面按清单动态校验（清单增加新 family 时无需改脚本）。
    [string]$Branch = 'full',
    # 安装引擎：Native=自研 WPF 引导器（默认主线，R4 已决策）；Inno=归档回退方案（-Engine Inno 仍可用，脚本移入 legacy/）
    [ValidateSet('Inno', 'Native')][string]$Engine = 'Native',
    # 软件授权（可选能力，方案 §15）：true = 带授权校验，产出**独立产品** {family}-lic
    #   （独立安装目录/配置目录/ARP 键/更新分支，与不带授权版可并存、互不覆盖）；
    #   false = 物理裁剪（不编译 Services\Licensing 与 View\Licensing，并写 license-guard.disabled 标记），
    #   产品身份 = {family}，与历史产物同名同路径（发行默认）。
    # 用法：默认不带授权；要出授权版必须显式 -LicenseGuard $true（并要求可用的签发公钥）。
    [bool]$LicenseGuard = $false,
    # 签发公钥文件（方案 §11.3）：-LicenseGuard $true 时必填（缺省按序找 server/keys/license-public-key.txt
    #   → client/installer/license-public-key.txt）；找不到即打包失败，避免发出永远 Unmanaged 的授权包。
    [string]$LicensePublicKeyFile = "",
    # 显式放行「带授权但无内置公钥」的包（清单记 licenseKey=none，客户端永远 Unmanaged），仅过渡/联调用。
    [switch]$AllowKeylessLicense
)

$ErrorActionPreference = 'Stop'

# MSBuild 布尔值必须小写传参（True/False 在部分任务里不接受）
$LicenseGuardArg = if ($LicenseGuard) { 'true' } else { 'false' }

# —— 路径解析 ——
$InstallerDir = $PSScriptRoot
$ClientDir    = Split-Path -Parent $InstallerDir                 # client/
$Proj         = Join-Path $ClientDir 'AppFramework\AppFramework.csproj'
$PublishDir   = Join-Path $InstallerDir 'publish'
$IssPath      = Join-Path $InstallerDir 'legacy\AppFramework.iss'   # 归档回退脚本（主线为 Native；G2-11/R4）
$OutputDir    = Join-Path $InstallerDir 'Output'
$AssetsDir    = Join-Path $InstallerDir 'assets'
# 自研引导器工程（Native 引擎）
$BootDir      = Join-Path $InstallerDir 'bootstrapper'
$BootProj     = Join-Path $BootDir 'AppFramework.Installer.csproj'
# 组件/步骤/检测清单（分支裁剪的事实源；裁剪后内嵌进引导器 + 写 Output 旁车）
$ComponentsManifestPath = Join-Path $InstallerDir 'scripts\components.manifest.json'

function Write-Step([string]$m) { Write-Host "==> $m" -ForegroundColor Cyan }

# 自研 WPF 引导器构建（Native 引擎）：
#   1) MiniEcatLib.dll 拷入发布根（随应用载荷内嵌→装到 {app} 根）
#   2) 把 publish 目录压成 bootstrapper\payload\app.zip（顶层 app/ 前缀，作托管嵌入资源）
#   3) 单文件自包含发布引导器（全新机直接双击；内嵌载荷使在线更新只需下这一个 exe）
#   4) 产 Output\{branch}\Setup-{branch}-{version}.exe；离线 media/ 目录各分支共用（供全新机装驱动/Python/WPS）
function Invoke-NativeBuild {
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem

    # 1) 私有 dll 进发布根（等价 .iss [Files] MiniEcatLib.dll → {app}）
    $privDll = Join-Path $MediaRoot 'C2A4采集卡\MiniEcatLib.dll'
    if (Test-Path $privDll) {
        Copy-Item $privDll (Join-Path $PublishDir 'MiniEcatLib.dll') -Force
        Write-Step 'MiniEcatLib.dll 已并入发布根（随载荷内嵌）'
    } else {
        throw "未找到 MiniEcatLib.dll：$privDll（D8：缺此依赖必须失败，不得产出坏包）"
    }

    # 2) 压应用载荷 app.zip（顶层 app/ 前缀）
    #    PythonScripts 在载荷内直接落成 app/Data/PythonScripts：安装后脚本在 {app}\Data\PythonScripts，
    #    程序根不再保留 PythonScripts（与客户端 AppPathPlaceholder.DefaultPythonScriptsDirectory 一致）。
    # 2a) 先构建更新器并入发布目录（{app}\Updater\AppFramework.Updater.exe，需求9）：
    #     随全量包安装后本机即具备增量能力；由本体在更新器空闲时替换它（更新器不覆盖自身）。
    #     更新器使用独立版本线（脚本内按 git 路径自动计算），不随本体 -Version 牵动。
    $BuildUpdater = Join-Path $InstallerDir 'scripts\build-updater.ps1'
    if (-not (Test-Path $BuildUpdater)) { throw "未找到更新器构建脚本：$BuildUpdater" }
    $updaterStageDir = Join-Path $PublishDir 'Updater'
    & powershell -NoProfile -ExecutionPolicy Bypass -File $BuildUpdater `
        -OutputDir $updaterStageDir -Configuration $Configuration -GitCommit $GitCommit
    if ($LASTEXITCODE -ne 0) { throw "更新器构建失败（exit=$LASTEXITCODE）：$BuildUpdater" }
    if (-not (Test-Path (Join-Path $updaterStageDir 'AppFramework.Updater.exe'))) { throw "更新器未并入发布目录：$updaterStageDir" }
    Write-Step '更新器已并入发布目录（随载荷内嵌 → 装到 {app}\Updater\）'

    $payloadDir = Join-Path $BootDir 'payload'
    if (-not (Test-Path $payloadDir)) { New-Item -ItemType Directory -Path $payloadDir | Out-Null }
    $zipPath = Join-Path $payloadDir 'app.zip'
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    $stage = Join-Path $env:TEMP ("af-payload-" + [guid]::NewGuid().ToString('N'))
    $stageApp = Join-Path $stage 'app'
    New-Item -ItemType Directory -Path $stageApp -Force | Out-Null
    Copy-Item (Join-Path $PublishDir '*') $stageApp -Recurse -Force
    $stagePy = Join-Path $stageApp 'PythonScripts'
    if (Test-Path $stagePy) {
        $stageData = Join-Path $stageApp 'Data'
        if (-not (Test-Path $stageData)) { New-Item -ItemType Directory -Path $stageData -Force | Out-Null }
        Move-Item $stagePy (Join-Path $stageData 'PythonScripts')
    }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
    Remove-Item $stage -Recurse -Force
    $zipMb = [math]::Round((Get-Item $zipPath).Length / 1MB, 1)
    $publishMb = [math]::Round(((Get-ChildItem $PublishDir -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), 1)
    Write-Step "应用载荷已压缩：payload\app.zip（$zipMb MB，发布产物 $publishMb MB）"

    # 2b) 分支清单裁剪：非 full 只保留本 family（向导不显示其它分支，避免装错），
    #     裁剪结果既内嵌进引导器（-p:InstallerManifestPath）又作为 Output 旁车（现场可覆盖调参）。
    #     裁剪逻辑独立成 scripts\trim-manifest.ps1（可单测、可手工复现）。
    $outManifest = Join-Path $BranchOutDir 'components.manifest.json'
    $trimScript  = Join-Path $InstallerDir 'scripts\trim-manifest.ps1'
    & powershell -NoProfile -ExecutionPolicy Bypass -File $trimScript `
        -ManifestPath $ComponentsManifestPath -Branch $Branch -OutputPath $outManifest
    if ($LASTEXITCODE -ne 0) { throw "分支清单裁剪失败（exit=$LASTEXITCODE）：$trimScript -Branch $Branch" }
    $familyCount = @((Get-Content $outManifest -Raw -Encoding UTF8 | ConvertFrom-Json).families).Count
    Write-Step "分支清单：$outManifest（families = $familyCount 项）"

    # 3) 单文件自包含发布引导器（InstallerVersion 注入版本；内嵌清单 = 本 family 裁剪版）
    #    EnableCompressionInSingleFile：自包含 WPF 运行时约 159MB，压缩后 ~68MB（仅安装时解压一次），
    #    否则 Setup.exe ≈ 引导器运行时 + 应用载荷 zip（二者未压缩叠加，体积接近发布产物本身）。
    $bootOut = Join-Path $BootDir 'bin\publish'
    if (Test-Path $bootOut) { Remove-Item $bootOut -Recurse -Force }
    Write-Step 'dotnet publish 引导器（self-contained win-x64, PublishSingleFile, 压缩单文件）'
    & dotnet publish $BootProj -c $Configuration -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:InstallerVersion=$Version -p:ProductVersion=$Version -p:GitCommit=$GitCommit `
        -p:BuildManifestDoc="$EmbeddedManifestMsBuild" `
        -p:InstallerManifestPath=$outManifest -o $bootOut
    if ($LASTEXITCODE -ne 0) { throw "引导器发布失败（exit=$LASTEXITCODE）" }

    # 载荷已内嵌，清理临时 app.zip 避免污染仓库
    Remove-Item $zipPath -Force -ErrorAction SilentlyContinue

    # 4) 产物命名（与 Inno 同规则，使下游 sha256/上传链一致）
    $bootExe = Join-Path $bootOut 'AppFramework-Setup.exe'
    if (-not (Test-Path $bootExe)) { throw "未找到引导器产物：$bootExe" }
    $target = Join-Path $BranchOutDir "Setup-$ProductKey-$Version.exe"
    Copy-Item $bootExe $target -Force

    # 4a) 内嵌清单断言：Comments 必须与本次构建参数完全一致（服务端自动识别上传依赖）。
    #     Comments 由 MSBuild $(Description) → AssemblyDescription → apphost VERSIONINFO 复制而来；
    #     缺失/截断/仍为旧值即失败，避免产出无法自动识别的包。
    $embedded = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($target).Comments
    if ($embedded -ne $EmbeddedManifest) {
        throw "安装包内嵌构建清单校验失败：`n期望：$EmbeddedManifest`n实际：$embedded`n（检查引导器 csproj 的 BuildManifestDoc→Description 映射与单文件 VERSIONINFO 透传）"
    }
    Write-Step "产物：$target（内嵌构建清单已校验）"

    # 5) 组装离线分发目录：media/（驱动/Python/WPS）+ 脚本 + 清单 sidecar
    #    media 与安装器分支无关（驱动/运行时/办公软件），放 Output\media 各分支共用，
    #    避免同一份 700+ MB 素材在每个分支目录里重复一份。
    $outMedia = Join-Path $OutputDir 'media'
    if (Test-Path $outMedia) { Remove-Item $outMedia -Recurse -Force }
    Copy-Item $MediaRoot $outMedia -Recurse -Force
    $scriptsDst = Join-Path $outMedia 'scripts'
    if (-not (Test-Path $scriptsDst)) { New-Item -ItemType Directory -Path $scriptsDst -Force | Out-Null }
    Copy-Item (Join-Path $InstallerDir 'scripts\install_python_packages.ps1') $scriptsDst -Force
    Write-Step "离线介质已组装：Output\media（各分支共用；全新机装驱动/Python/WPS 用，在线更新仅需单 exe）"
}

# —— 1) 产品版本（需求3 / C4）：GitVersion 全自动四段；-Version 可显式覆盖 ——
#  版本 = major.minor.patch.提交数：前三段由正式 tag `vX.Y.Z` 控制，第四段随提交递增（确定性）。
#  因此 5 个 family（full/torque/hipot/servopress/resistance）各授权变体天然共享同一版本；
#  流水线也可先解析一次再以 -Version 传给全部构建（整矩阵 20 包同版本）。
#  源码 appsettings.json 不参与版本解析（保持 1.0.0 开发占位），仅发布目录副本被覆盖（见 2b）。
$ResolveVersionScript = Join-Path $ClientDir 'tools\resolve-gitversion.ps1'
if (-not (Test-Path $ResolveVersionScript)) { throw "未找到版本解析脚本：$ResolveVersionScript" }
$versionInfoPath = Join-Path $env:TEMP ("af-version-" + [guid]::NewGuid().ToString('N') + '.json')
$resolveArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $ResolveVersionScript, '-OutputJson', $versionInfoPath)
if ($Version) { $resolveArgs += @('-Version', $Version) }
& powershell @resolveArgs
if ($LASTEXITCODE -ne 0) { throw "产品版本解析失败（exit=$LASTEXITCODE）：$ResolveVersionScript" }
if (-not (Test-Path $versionInfoPath)) { throw "版本解析未产出 JSON：$versionInfoPath（禁止产出无版本坏包）" }
$versionInfo    = Get-Content $versionInfoPath -Raw -Encoding UTF8 | ConvertFrom-Json
Remove-Item $versionInfoPath -Force -ErrorAction SilentlyContinue
$Version       = [string]$versionInfo.productVersion
$GitVersion    = [string]$versionInfo.gitVersion
$GitBranchName = [string]$versionInfo.gitBranch
$GitCommit     = [string]$versionInfo.gitCommit
if (-not $Version) { throw '产品版本为空（resolve-gitversion.ps1 未返回 ProductVersion）' }
if (-not $GitCommit) { $GitCommit = 'unknown' }

# —— 1a) 分支（安装器 family）校验：按清单 families 动态校验，避免写死三值 ——
#      -Branch 同时决定：应用编译期引用集（-p:BranchFamily）、安装器内嵌清单裁剪、产物文件名。
#      旧值 default 兼容映射到 full（历史流水线/手工命令不变）。
if ($Branch -eq 'default') { $Branch = 'full' }
if (-not (Test-Path $ComponentsManifestPath)) { throw "未找到组件清单：$ComponentsManifestPath" }
$componentsManifest = Get-Content $ComponentsManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$familyIds = @($componentsManifest.families | ForEach-Object { $_.id })
if ($familyIds -notcontains $Branch) {
    throw "未知的 -Branch '$Branch'；清单 families = $($familyIds -join ', ')（full=全功能，其它为专用裁剪包）"
}
# 本分支族：moduleIds/hardwareIds 要注入内嵌构建清单（服务端自动识别上传时据此建分支，需求5）
$family = $componentsManifest.families | Where-Object { $_.id -eq $Branch } | Select-Object -First 1
Write-Step "版本=$Version 分支=$Branch 配置=$Configuration"

# —— 1b) 产品身份键（方案 §15）+ 产物目录 Output\{productKey}\
#      带授权 = 独立产品 {family}-lic：安装目录/配置目录/ARP 键/更新分支/互斥量都以 productKey 为准；
#      family 仍只用于编译期裁剪、清单 families、离线 media。产物目录按 productKey 分开，
#      构建前的旧包清理只作用于本产品目录；否则（历史上平铺 Output\ + 清 Setup-*.exe）打 torque
#      会把已生成的 hipot/full 包一并删掉。
$ProductKey = if ($LicenseGuard) { "$Branch-lic" } else { $Branch }
$BranchOutDir = Join-Path $OutputDir $ProductKey
Write-Host ''
Write-Host "产品身份=$ProductKey（family=$Branch，授权=$(if ($LicenseGuard) { '是' } else { '否' })）" -ForegroundColor Green
if (-not $Description) { $Description = "$($family.productName) $Version 安装包（$ProductKey）" }
# 内嵌清单是竖线分隔的管道串：说明里的竖线/换行会破坏字段边界，统一压平。
$Description = (($Description -replace '[\r\n|]+', ' ').Trim())
if ($Description.Length -gt 4000) { $Description = $Description.Substring(0, 4000) }
if ($LicenseGuard) {
    Write-Host '授权版与不带授权版是两种独立软件（独立安装目录/配置目录/更新分支），必须成对发版、不可互相替代。' -ForegroundColor Yellow
}

# —— 1c) 签发公钥（方案 §11.3）：带授权却没有内置公钥 = 发了个永远 Unmanaged 的授权模块，默认直接失败 ——
$LicensePublicKeyArg = ''
$LicensePublicKeySha256 = ''
$LicenseKeyState = 'none'
$LicensePublicKeyText = ''
if ($LicenseGuard) {
    $keyCandidates = if ($LicensePublicKeyFile) {
        @($LicensePublicKeyFile)
    } else {
        @(
            (Join-Path (Split-Path -Parent $ClientDir) 'server\keys\license-public-key.txt'),
            (Join-Path $InstallerDir 'license-public-key.txt')
        )
    }
    $keyPath = $null
    foreach ($candidate in $keyCandidates) {
        if ($candidate -and (Test-Path -LiteralPath $candidate)) { $keyPath = (Resolve-Path -LiteralPath $candidate).Path; break }
    }
    if (-not $keyPath) {
        if (-not $AllowKeylessLicense) {
            throw (@(
                '带授权打包必须提供签发公钥（未找到 server\keys\license-public-key.txt 或 client\installer\license-public-key.txt）。'
                '  获取方式：① 服务器执行 sudo ./deploy.sh --info，取【软件授权】小节的公钥；② 运行 server/deploy/gen-license-key.ps1。'
                '  确认要产出「带授权代码但不内置公钥」（客户端永远 Unmanaged）的包，请显式加 -AllowKeylessLicense。'
            ) -join [Environment]::NewLine)
        }
        Write-Host '警告：-AllowKeylessLicense —— 本包带授权代码但未内置公钥，客户端将永远按 Unmanaged 处理（清单 licenseKey=none）。' -ForegroundColor Red
    } else {
        $LicensePublicKeyText = Get-Content -LiteralPath $keyPath -Raw -Encoding UTF8
        if ([string]::IsNullOrWhiteSpace($LicensePublicKeyText)) { throw "签发公钥文件为空：$keyPath" }
        # 归一化口径与 AppFramework.Communication.Server.csproj 的 WriteLicensePublicKeySource 一致（多行/分号 → 逗号，再剪掉首尾空白与逗号），
        # 使 licensePublicKeySha256 就是“真正注入 dll 的那串常量”的指纹，可与部署侧 --info 直接对照。
        $LicensePublicKeyText = ($LicensePublicKeyText -replace '[\r\n;]+', ',') -replace '^[\s,]+|[\s,]+$', ''
        $sha = [System.Security.Cryptography.SHA256]::Create()
        try {
            $LicensePublicKeySha256 = ([System.BitConverter]::ToString(
                $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($LicensePublicKeyText)))).Replace('-', '').ToLowerInvariant()
        }
        finally { $sha.Dispose() }
        $LicenseKeyState = 'configured'
        $LicensePublicKeyArg = "-p:LicensePublicKeyFile=$keyPath"
        Write-Step "签发公钥=$keyPath（sha256=$LicensePublicKeySha256）"
    }
}

# D9: Git 短哈希与分支名已由 resolve-gitversion.ps1 带回（无 git 环境回退 unknown / 空）
Write-Step "GitVersion=$GitVersion GitBranch=$GitBranchName GitCommit=$GitCommit"

# —— 素材根：默认回退约定外部路径，缺失即报错（避免产空包）——
if (-not $MediaRoot) {
    $MediaRoot = [IO.Path]::GetFullPath((Join-Path $InstallerDir '..\..\other\驱动'))
}
if (-not (Test-Path $MediaRoot)) {
    throw "素材根不存在：$MediaRoot（用 -MediaRoot 指定 other/驱动 绝对路径）"
}
Write-Step "素材根=$MediaRoot"

# —— 素材清单校验（H8 / §5.6-3）：逐文件按 media-manifest.json 核对 sha256/大小，缺失或不符即 throw；
#     素材根内出现清单外文件亦 throw，确保「构建输入完全受清单约束」，杜绝「某台机器上有就行」。
#     约定：校验只比对本地素材根，不联网；内网下载由 fetch-media.ps1 负责（与本步解耦）。
$ManifestPath = Join-Path $InstallerDir 'media-manifest.json'
if (-not (Test-Path $ManifestPath)) { throw "未找到素材清单：$ManifestPath（H8 要求构建输入有清单可校验）" }
$manifestObj = Get-Content $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$MediaRootFull = (Resolve-Path $MediaRoot).Path
$checked = 0
foreach ($entry in $manifestObj.files) {
    $rel = $entry.path -replace '/', [IO.Path]::DirectorySeparatorChar
    $fp  = Join-Path $MediaRootFull $rel
    if (-not (Test-Path $fp)) { throw "素材缺失：$($entry.path)（清单要求但素材根内不存在；用 -MediaRoot 指向正确素材根或跑 fetch-media.ps1）" }
    $len = (Get-Item $fp).Length
    if ($entry.size -and $len -ne [int64]$entry.size) { throw ("素材大小不符：{0}（清单 {1} 实际 {2}）" -f $entry.path, $entry.size, $len) }
    $h = (Get-FileHash $fp -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($h -ne $entry.sha256.ToLowerInvariant()) { throw ("素材 sha256 不符：{0}（清单 {1} 实际 {2}）——可能被替换/损坏；核对来源后更新清单或重取素材" -f $entry.path, $entry.sha256, $h) }
    $checked++
}
$manifestSet = @{}
foreach ($entry in $manifestObj.files) { $manifestSet[(($entry.path -replace '\\','/').ToLowerInvariant())] = $true }
foreach ($f in (Get-ChildItem -Recurse -File -LiteralPath $MediaRootFull)) {
    $rel = $f.FullName.Substring($MediaRootFull.Length + 1) -replace '\\','/'
    if (-not $manifestSet.ContainsKey($rel.ToLowerInvariant())) { throw ("素材根存在清单外文件：$rel ——先加入 media-manifest.json（附来源与 sha256）或删除，保证构建输入完全受清单约束") }
}
Write-Step "素材清单校验通过：$checked 个文件 sha256/大小全部匹配，无清单外文件"

# —— 2) 自包含发布（含 .NET 运行时；关单文件以保证 PythonScripts/dll 平铺）——
#  -Branch 传给应用工程做编译期物理裁剪（条件 ProjectReference + BRANCH_* 符号）。
#  注：BaseOutputPath/BaseIntermediateOutputPath 是全局属性，会作用于整个引用图（所有工程共享同一
#  obj → NuGet assets 冲突），故不按分支重定向；改用「每次 publish 前清空 PublishDir」+ 下面的产物
#  断言保证不同 family 顺序构建不互相污染（MSBuild 会因 DefineConstants/引用集变化重新编译）。
if (-not $SkipPublish) {
    Write-Step "dotnet publish（self-contained win-x64，BranchFamily=$Branch）"
    if (Test-Path $PublishDir) { Remove-Item $PublishDir -Recurse -Force }
    & dotnet publish $Proj -c $Configuration -r win-x64 --self-contained true `
        -p:PublishSingleFile=false -p:DebugType=none -p:ProductVersion=$Version -p:GitCommit=$GitCommit `
        -p:BranchFamily=$Branch -p:LicenseGuard=$LicenseGuardArg `
        -p:ProductIdentity=$ProductKey -p:RequireProductIdentity=true $LicensePublicKeyArg -o $PublishDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败（exit=$LASTEXITCODE）" }
} else {
    Write-Step '跳过 publish（-SkipPublish）'
    if (-not (Test-Path $PublishDir)) { throw "SkipPublish 但 publish 目录不存在：$PublishDir" }
}

# —— 2a) 软件授权裁剪断言（与 -Branch 的分支裁剪断言同口径）——
#  AppFramework.csproj 在 publish 目录写/删 license-guard.disabled 标记；这里只看标记文件，
#  防止「命令行传了 -LicenseGuard $false 但实际没生效」「-SkipPublish 复用了带授权的旧产物」两种静默错包。
$guardStamp = Join-Path $PublishDir 'license-guard.disabled'
if ($LicenseGuard) {
    if (Test-Path $guardStamp) {
        throw "授权裁剪断言失败：LicenseGuard=true 但发布目录残留 $guardStamp（检查 csproj 的 RemoveLicenseGuardStamp 与 PublishDir 残留）"
    }
} else {
    if (-not (Test-Path $guardStamp)) {
        throw "授权裁剪断言失败：LicenseGuard=false 但发布目录缺少 $guardStamp（-p:LicenseGuard 未传到 AppFramework.csproj）"
    }
}
Write-Step "软件授权裁剪断言通过：LicenseGuard=$LicenseGuard"

# —— 2a1) 产品身份注入断言（身份编译期化的护栏）——
#  AppBranchIdentity 以程序集元数据 ProductIdentity 为第一顺位身份来源；漏注会静默退回
#  可被 {app}\VersionBranch.json 改写的运行期身份（删侧载即换配置目录与授权证据位置）。
#  只读文件字节，不加载程序集（Assembly.LoadFile 会锁住输出目录、影响后续构建）。
$appDll = Join-Path $PublishDir 'AppFramework.dll'
if (-not (Test-Path -LiteralPath $appDll)) { throw "产品身份断言失败：发布目录缺少 AppFramework.dll（$PublishDir）" }
$appDllLatin1 = [System.Text.Encoding]::GetEncoding(28591).GetString([System.IO.File]::ReadAllBytes($appDll))
#  自定义特性 blob 里 key/value 都是 SerString（1-2 字节压缩长度 + UTF-8），故按「键 + 短前缀 + 值」匹配
$identityPattern = [regex]::Escape('ProductIdentity') + '[\x00-\xFF]{1,3}' + [regex]::Escape($ProductKey)
if (-not [regex]::IsMatch($appDllLatin1, $identityPattern)) {
    throw "产品身份断言失败：AppFramework.dll 未含 ProductIdentity=$ProductKey 元数据（检查 -p:ProductIdentity 与 csproj 的 AssemblyMetadata）"
}
Write-Step "产品身份断言通过：AppFramework.dll 的 ProductIdentity=$ProductKey"

# —— 2a2) 公钥落地断言（方案 §11.3）：产物 dll 必须含公钥片段（按 UTF-16 字节搜索，只读文件、不加载程序集）——
#  目的：拦住「打包命令传了公钥但实际没进 dll」（典型：-SkipPublish 复用了另一把公钥的旧产物）。
#  搜索不到时只告警：不同运行时/优化下字符串落盘方式可能不直白，权威兜底是服务端启动对账（§11.4）。
$compatDll = Join-Path $PublishDir 'AppFramework.Communication.Server.dll'
if ($LicenseGuard -and $LicenseKeyState -eq 'configured') {
    if (-not (Test-Path -LiteralPath $compatDll)) { throw "未找到 $compatDll，无法校验签发公钥是否已注入" }
    $firstKey = ($LicensePublicKeyText -split '[\r\n,;]+' | Where-Object { $_ } | Select-Object -First 1)
    $needle = $firstKey.Substring(0, [Math]::Min(24, $firstKey.Length))
    $needleBytes = [System.Text.Encoding]::Unicode.GetBytes($needle)
    $dllBytes = [System.IO.File]::ReadAllBytes($compatDll)
    $found = $false
    for ($i = 0; $i -le ($dllBytes.Length - $needleBytes.Length); $i++) {
        if ($dllBytes[$i] -ne $needleBytes[0]) { continue }
        $match = $true
        for ($j = 1; $j -lt $needleBytes.Length; $j++) {
            if ($dllBytes[$i + $j] -ne $needleBytes[$j]) { $match = $false; break }
        }
        if ($match) { $found = $true; break }
    }
    if ($found) {
        Write-Step '签发公钥落地断言通过：AppFramework.Communication.Server.dll 含公钥片段（前 24 字符）'
    } else {
        Write-Host "警告：未在 $compatDll 中搜到公钥片段；请确认不是 -SkipPublish 复用了旧产物，并用部署侧 --info 的公钥指纹核对。" -ForegroundColor Yellow
    }
}

# —— 2b) 发布产物 appsettings.json 版本覆盖（需求3 / C4）——
#  源码 appsettings.json 保持开发占位（1.0.0），不写回仓库（构建不产生脏工作区）；
#  只把发布目录内的副本改成四段产品版本，使包内 AppInfo.Version / 程序集版本 / 安装包文件名三者同源。
#  UpdateTime（闪屏"发布时间"）同理覆盖为打包日期（源码保持开发占位不写回）。
if (-not $BuildDate) { $BuildDate = Get-Date -Format 'yyyy-MM-dd' }
$pubSettings = Join-Path $PublishDir 'appsettings.json'
if (-not (Test-Path $pubSettings)) { throw "发布目录缺少 appsettings.json：$pubSettings（版本覆盖失败，禁止产出坏包）" }
$settingsText = Get-Content $pubSettings -Raw -Encoding UTF8
$versionPattern = '("Version"\s*:\s*")[^"]*(")'
if ([regex]::Matches($settingsText, $versionPattern).Count -ne 1) {
    throw "发布目录 appsettings.json 中 AppInfo.Version 匹配数不为 1（实际 $([regex]::Matches($settingsText, $versionPattern).Count)）：$pubSettings"
}
$settingsText = [regex]::Replace($settingsText, $versionPattern, ('${1}' + $Version + '${2}'))
$updateTimePattern = '("UpdateTime"\s*:\s*")[^"]*(")'
if ([regex]::Matches($settingsText, $updateTimePattern).Count -ne 1) {
    throw "发布目录 appsettings.json 中 AppInfo.UpdateTime 匹配数不为 1（实际 $([regex]::Matches($settingsText, $updateTimePattern).Count)）：$pubSettings"
}
$settingsText = [regex]::Replace($settingsText, $updateTimePattern, ('${1}' + $BuildDate + '${2}'))
[IO.File]::WriteAllText($pubSettings, $settingsText, [Text.UTF8Encoding]::new($false))
Write-Step "发布产物 appsettings.json 版本已覆盖：$Version（发布时间：$BuildDate）"

# —— 2c) 内嵌构建清单（服务端自动识别上传的事实源）——
# 写入引导器程序集 Description → 单文件产物 VERSIONINFO Comments；服务端上传安装包时
# 读取该字段自动登记分支/版本，杜绝人工手填与包内容不一致。
# 格式须与服务端 InstallerBuildManifest.Parse 保持同步（AF-MANIFEST/1，竖线分隔，key=value）；
# 字段值不含竖线/换行（版本/分支/时间戳/哈希均满足）。
# modules/hardware（需求5）：本分支族实际携带的模块/硬件 Id，值内用逗号（族分隔符仍是竖线，不破坏既有解析）；
# full 族两值为空串 ⇒ 段形如 'modules='，服务端据此建「空集合 = 全加载」分支。
$familyModuleIds = @($family.moduleIds) -join ','
$familyHardwareIds = @($family.hardwareIds) -join ','
$EmbeddedManifest = "AF-MANIFEST/1|version=$Version|branch=$ProductKey|publishTime=$BuildDate|gitVersion=$GitVersion|gitCommit=$GitCommit|modules=$familyModuleIds|hardware=$familyHardwareIds|family=$Branch|licenseGuard=$LicenseGuardArg|productKey=$ProductKey|licenseKey=$LicenseKeyState|runtimeIdentifier=win-x64|description=$Description"
# MSBuild 命令行属性值里的逗号是保留分隔符（直接传会 MSB1006「属性无效」），只在传参时转义成 %2C；
# MSBuild 解析时会把 %2C 解回逗号，所以写进 AssemblyDescription / VERSIONINFO Comments 的仍是原串，
# 下面第 4a 步的逐字符断言依旧拿未转义的 $EmbeddedManifest 作基准。
$EmbeddedManifestMsBuild = $EmbeddedManifest -replace ',', '%2C'
Write-Step "内嵌构建清单：$EmbeddedManifest"

# —— 3) gmm_helper.py 单源校验（应用发布产物为唯一部署源，素材仅比对）——
$appGmm = Join-Path $PublishDir 'PythonScripts\gmm_helper.py'
$mediaGmm = Join-Path $MediaRoot 'Python运行环境\3_程序\gmm_helper.py'
if ((Test-Path $appGmm) -and (Test-Path $mediaGmm)) {
    $h1 = (Get-FileHash $appGmm -Algorithm SHA256).Hash
    $h2 = (Get-FileHash $mediaGmm -Algorithm SHA256).Hash
    if ($h1 -ne $h2) {
        throw "gmm_helper.py 与素材不一致（应用=$h1 素材=$h2）：D8 要求哈希不符即失败，请核对是否需同步。"
    } else {
        Write-Step 'gmm_helper.py 校验一致'
    }
} else {
    throw "gmm_helper.py 校验跳过失败：应用或素材脚本缺失（D8 要求不得跳过）"
}

# —— 3b) 分支物理裁剪断言（压缩前）：缺件/串件即 throw，禁止产出坏包 ——
#   与 csproj 的 BranchFamily 条件引用、HardwarePlugins/DeviceFunctionWindows 的 #if 三处同步；
#   任何一处漏改都会在这里被拦住（而不是到现场才发现装了错分支）。
$moduleTorque = @('AppFramework.Module.TorqueTest.UI.dll', 'AppFramework.Module.VirtualPosition.UI.dll')
$moduleHipot  = @('AppFramework.Module.HipotTest.UI.dll')
$moduleServoPress = @('AppFramework.Module.ServoPress.UI.dll')
$moduleResistance = @('AppFramework.Module.Capacitance.dll', 'AppFramework.Module.Capacitance.UI.dll', 'AppFramework.Module.InsulationResistance.dll', 'AppFramework.Module.InsulationResistance.UI.dll', 'AppFramework.Module.EcgResistance.dll', 'AppFramework.Module.EcgResistance.UI.dll', 'AppFramework.Module.InternalResistance.UI.dll')
$moduleMotor = @('AppFramework.Module.RightWiperMotor.dll', 'AppFramework.Module.RightWiperMotor.UI.dll')
$hwTorque     = @('AppFramework.Hardware.DataAcquisition.C2A4.dll', 'AppFramework.Hardware.DataAcquisition.FY072.dll', 'AppFramework.Hardware.PLC.Modbus.dll')
$hwHipot      = @('AppFramework.Hardware.Instrument.TH9110.dll')
# servopress 的 RTU 与 TCP 同属一个 DLL，故断言只认 AppFramework.Hardware.PLC.Modbus.dll
$hwServoPress = @('AppFramework.Hardware.PLC.Modbus.dll')
$hwMotor = @('AppFramework.Hardware.PLC.Modbus.dll', 'AppFramework.Hardware.PLC.UI.dll')
# Android 硬件插件仅在 full/motor 编译（见 AppFramework.csproj 的 BranchFamily 条件引用）；其余家族必须缺席
$hwAndroid = @('AppFramework.Hardware.Android.dll')
$hwResistance = @('AppFramework.Hardware.PLC.Keyence.dll', 'AppFramework.Hardware.PLC.Modbus.dll', 'AppFramework.Hardware.Instrument.TH2518A30.dll', 'AppFramework.Hardware.PLC.UI.dll', 'AppFramework.Hardware.Instrument.TH2518A30.UI.dll', 'AppFramework.Hardware.Instrument.Keithley2602.dll', 'AppFramework.Hardware.Instrument.Keithley2602.UI.dll', 'AppFramework.Hardware.Instrument.TH2690.dll', 'AppFramework.Hardware.Instrument.TH2690.UI.dll', 'AppFramework.Hardware.Instrument.LcrSerial.dll', 'AppFramework.Hardware.Instrument.LcrSerial.UI.dll')
$hwResistanceExclusive = @('AppFramework.Hardware.PLC.Keyence.dll', 'AppFramework.Hardware.Instrument.TH2518A30.dll', 'AppFramework.Hardware.Instrument.TH2518A30.UI.dll', 'AppFramework.Hardware.Instrument.Keithley2602.dll', 'AppFramework.Hardware.Instrument.Keithley2602.UI.dll', 'AppFramework.Hardware.Instrument.TH2690.dll', 'AppFramework.Hardware.Instrument.TH2690.UI.dll', 'AppFramework.Hardware.Instrument.LcrSerial.dll', 'AppFramework.Hardware.Instrument.LcrSerial.UI.dll')
switch ($Branch) {
    'torque'     { $mustExist = $moduleTorque + $hwTorque; $mustNotExist = $moduleHipot + $hwHipot + $moduleServoPress + $moduleResistance + $moduleMotor + $hwResistanceExclusive + $hwAndroid }
    'hipot'      { $mustExist = $moduleHipot + $hwHipot;  $mustNotExist = $moduleTorque + $hwTorque + $moduleServoPress + $moduleResistance + $moduleMotor + $hwResistanceExclusive + $hwAndroid }
    'servopress' { $mustExist = $moduleServoPress + $hwServoPress; $mustNotExist = $moduleTorque + $moduleHipot + $moduleResistance + $moduleMotor + $hwResistanceExclusive + @('AppFramework.Hardware.DataAcquisition.C2A4.dll', 'AppFramework.Hardware.DataAcquisition.FY072.dll', 'AppFramework.Hardware.Instrument.TH9110.dll') + $hwAndroid }
    'resistance' { $mustExist = $moduleResistance + $hwResistance; $mustNotExist = $moduleTorque + $moduleHipot + $moduleServoPress + $moduleMotor + @('AppFramework.Hardware.DataAcquisition.C2A4.dll', 'AppFramework.Hardware.DataAcquisition.FY072.dll', 'AppFramework.Hardware.Instrument.TH9110.dll') + $hwAndroid }
    'motor'      { $mustExist = $moduleMotor + $hwMotor + $hwAndroid; $mustNotExist = $moduleTorque + $moduleHipot + $moduleServoPress + $moduleResistance + $hwResistanceExclusive + @('AppFramework.Hardware.DataAcquisition.C2A4.dll', 'AppFramework.Hardware.DataAcquisition.FY072.dll', 'AppFramework.Hardware.Instrument.TH9110.dll') }
    # full（全功能/综合测试平台）含全部家族模块：工位设置的测试类型下拉需能选到全部测试类型。
    # 伺服压机所需 Modbus（RTU）已含在 $hwTorque 的 AppFramework.Hardware.PLC.Modbus.dll 中。
    default      { $mustExist = $moduleTorque + $moduleHipot + $moduleServoPress + $moduleResistance + $moduleMotor + $hwTorque + $hwHipot + $hwMotor + $hwResistance + $hwAndroid; $mustNotExist = @() }
}
foreach ($f in $mustExist) {
    if (-not (Test-Path (Join-Path $PublishDir $f))) { throw "分支裁剪断言失败：$Branch 包缺少 $f（本分支专属；检查 csproj 条件引用与 -p:BranchFamily=$Branch）" }
}
foreach ($f in $mustNotExist) {
    if (Test-Path (Join-Path $PublishDir $f)) { throw "分支裁剪断言失败：$Branch 包含其它分支文件 $f（物理裁剪失效：检查 PublishDir 残留与 csproj 条件）" }
}
Write-Step "分支裁剪断言通过：$Branch（必存 $($mustExist.Count) 项，禁存 $($mustNotExist.Count) 项）"

# —— 4) 品牌化资源：复制应用图标；如提供生成脚本则产出向导位图（缺失回退 Inno 默认）——
$AppIco = Join-Path $ClientDir 'AppFramework\256x256.ico'
if ((Test-Path $AppIco) -and -not (Test-Path (Join-Path $AssetsDir 'Setup.ico'))) {
    if (-not (Test-Path $AssetsDir)) { New-Item -ItemType Directory -Path $AssetsDir | Out-Null }
    Copy-Item $AppIco (Join-Path $AssetsDir 'Setup.ico')
    Write-Step '已复制 Setup.ico → assets/'
}
$MakeBmp = Join-Path $AssetsDir 'make-wizard-bitmaps.ps1'
if (Test-Path $MakeBmp) {
    Write-Step '生成向导位图（主蓝品牌）'
    & powershell -NoProfile -ExecutionPolicy Bypass -File $MakeBmp
}

# —— 5) 编译（按引擎分轨）——
# D8-③: 构建前只清空本分支目录内的旧包（其它分支的包必须保留，见 1b 注释）
if (-not (Test-Path $BranchOutDir)) { New-Item -ItemType Directory -Path $BranchOutDir | Out-Null }
if (-not (Test-Path $OutputDir)) { New-Item -ItemType Directory -Path $OutputDir | Out-Null }
Remove-Item (Join-Path $BranchOutDir "Setup-$ProductKey-*.exe") -Force -ErrorAction SilentlyContinue

if ($Engine -eq 'Inno') {
# —— 5) 定位 ISCC ——
$Iscc = $null
$cmd = Get-Command iscc.exe -ErrorAction SilentlyContinue
if ($cmd) { $Iscc = $cmd.Source }
if (-not $Iscc) {
    $regPaths = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup_is64_is1',
                'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup_is1'
    foreach ($rp in $regPaths) {
        if (Test-Path $rp) {
            $loc = (Get-ItemProperty $rp -ErrorAction SilentlyContinue).InstallLocation
            if ($loc) {
                $cand = Join-Path $loc 'ISCC.exe'
                if (Test-Path $cand) { $Iscc = $cand; break }
            }
        }
    }
}
if (-not $Iscc) {
    foreach ($p in "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") {
        if (Test-Path $p) { $Iscc = $p; break }
    }
}
if (-not $Iscc) { throw '未找到 ISCC.exe，请安装 Inno Setup 6 或将其加入 PATH。' }
Write-Step "ISCC=$Iscc"

# —— 5b) 语言文件：优先 Inno 目录内中文包，其次仓库 installer\Languages 副本，皆无则回退英文 ——
$IsccDir = Split-Path -Parent $Iscc
$LangZh  = $null
foreach ($lp in (Join-Path $IsccDir 'Languages\ChineseSimplified.isl'),
                (Join-Path $InstallerDir 'Languages\ChineseSimplified.isl')) {
    if (Test-Path $lp) { $LangZh = (Resolve-Path $lp).Path; break }
}
$langDef = @()
if ($LangZh) {
    Write-Step "语言文件=中文：$LangZh"
    $langDef = "/DLangZhFile=$LangZh"
} else {
    throw '未找到 ChineseSimplified.isl，D8 要求缺语言文件即失败（可将从 Inno Translations 下载的中文包放到 installer\Languages\ 后重建）'
}

# —— 6) 编译 ——
if (-not (Test-Path $BranchOutDir)) { New-Item -ItemType Directory -Path $BranchOutDir | Out-Null }
& $Iscc "/DMyAppVersion=$Version" "/DMyAppBranch=$ProductKey" `
    "/DPublishDir=$PublishDir" "/DMediaRoot=$MediaRoot" "/DOutDir=$BranchOutDir" @($langDef) $IssPath
if ($LASTEXITCODE -ne 0) { throw "ISCC 编译失败（exit=$LASTEXITCODE）" }
}
else {
    Invoke-NativeBuild
}

# —— 7) 产物 + sha256 ——
$SetupExe = Join-Path $BranchOutDir "Setup-$ProductKey-$Version.exe"
if (-not (Test-Path $SetupExe)) { throw "编译完成但未找到指定产物：$SetupExe（D8 禁止回退到旧包）" }
$sha = (Get-FileHash $SetupExe -Algorithm SHA256).Hash.ToLowerInvariant()
$sizeMb = [math]::Round((Get-Item $SetupExe).Length / 1MB, 1)
Write-Host ''
Write-Step "产物：$SetupExe（$sizeMb MB）"
Write-Host "sha256：$sha" -ForegroundColor Yellow
Write-Host '上传服务端时以该 sha256 作为 X-Content-Sha256 头（对接 ST-12 校验）。'

# —— 8) D9-①: build-manifest.json ——
$sdkVersion = (& dotnet --version) 2>$null
$manifest = [ordered]@{
    product         = 'AppFramework'
    # version / productVersion 均为四段产品版本（需求3 / C4：GitVersion 自动生成）
    version         = $Version
    productVersion  = $Version
    gitVersion      = $GitVersion
    # gitBranch = git 分支名（GitVersion 记录，仅追溯用，不参与裁剪）
    gitBranch       = $GitBranchName
    # branch = 产品身份键 productKey（不带授权 = family，带授权 = {family}-lic）；服务端按 (branch, version) 唯一区分；
    # 变体是独立产品（§15），因此同一个 family 会在服务端形成两条互不影响的版本线。
    branch          = $ProductKey
    # family = 安装器裁剪家族（full/torque/hipot/servopress），与 git 分支无关
    family          = $Branch
    # productKey = 安装目录名 / ARP 键后缀 / 更新分支名（= branch，显式列出供人工核对）
    productKey      = $ProductKey
    engine          = $Engine
    configuration   = $Configuration
    gitCommit       = $GitCommit
    buildTime       = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    sdkVersion      = $sdkVersion
    fileName        = (Split-Path -Leaf $SetupExe)
    sha256          = $sha
    sizeMB          = $sizeMb
    # embeddedManifest = 内嵌到安装包 VERSIONINFO Comments 的构建清单（服务端自动识别上传的事实源）
    embeddedManifest = $EmbeddedManifest
    # runtimeIdentifier / description = 新平台登记直接读取的运行时与发布说明（不再由上传人手工填写）
    runtimeIdentifier = 'win-x64'
    description     = $Description
    # modules / hardware = 本分支族携带的测试模块与硬件 Id（与内嵌清单同源，供人工核对；空数组 = 全加载）
    modules         = @($family.moduleIds)
    hardware        = @($family.hardwareIds)
    mediaRoot       = $MediaRoot
    # installerDir = 产物所在目录（相对 installer/），发布脚本与现场核对均以此定位包
    installerSubDir = "Output\$ProductKey"
    # licenseGuard = 本包是否带软件授权校验（false = 物理裁剪）；增量包必须与之同值
    licenseGuard    = $LicenseGuard
    # licenseKey / licensePublicKeySha256 = 内置签发公钥的状态与指纹（none = 本包无公钥，客户端永远 Unmanaged）
    licenseKey      = $LicenseKeyState
    licensePublicKeySha256 = $LicensePublicKeySha256
}
$manifestPath = Join-Path $BranchOutDir 'build-manifest.json'
$manifest | ConvertTo-Json -Depth 3 | Set-Content -Path $manifestPath -Encoding UTF8
Write-Step "build-manifest 已写入：$manifestPath"
