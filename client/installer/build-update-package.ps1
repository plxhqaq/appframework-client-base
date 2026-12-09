# ============================================================================
#  增量更新包构建脚本（需求 1/6/7）——与 build-installer.ps1 分离，不依赖 media 素材
#  用法：powershell -NoProfile -ExecutionPolicy Bypass -File build-update-package.ps1 `
#            [-Branch full|torque|hipot|servopress|resistance|motor] [-Configuration Release] [-Version X.Y.Z.N] [-BuildDate yyyy-MM-dd] [-SkipPublish]
#            [-LicenseGuard $false|$true] [-LicensePublicKeyFile <公钥文件>] [-AllowKeylessLicense]
#  流程：解析产品版本（GitVersion 四段）→ dotnet 自包含发布(win-x64，按 -Branch 物理裁剪，与全量脚本同参数保证文件集一致)
#        → 覆盖 appsettings 版本/发布时间 → 分支物理裁剪断言 → 并入更新器 → 生成全文件清单 manifest.json
#        → 生成 build-info.json（服务端自动识别用）→ 打包 Update-{productKey}-{version}.zip（app/ 前缀 + 两份 json 顶层）
#        → 写 update-build-manifest.json（updateZip/updateSha256/fileCount）。产物落 Output\{productKey}\（沿用分目录约定；
#          清单名必须与 build-installer.ps1 的 build-manifest.json 分开，否则同产品“先全量后增量”会互相覆盖）。
#  产品身份（方案 §15）：productKey = {family} 或 {family}-lic（与全量包必须同值，否则增量更新会跨产品混装）。
#  说明：增量包内含全量文件是为让服务端能按需单独提供任意文件（客户端只取差异），非让客户端下整包。
# ============================================================================
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [string]$Branch = 'full',
    [string]$Version,
    [string]$BuildDate,
    # 增量包说明（发布说明）；缺省按产品名/版本自动生成。写入包内清单，平台上传时直接读取。
    [string]$Description,
    [switch]$SkipPublish,
    # 软件授权（可选能力，方案 §15）：true = 带授权校验，产出**独立产品** {family}-lic（与全量包同值），
    #   false = 物理裁剪，产品身份 = {family}（发行默认，与历史产物一致）。
    # 两个包不同值时：整包安装的设备带授权、增量更新后又被拷回/删掉，现场表现为“授权时有时无”。
    [bool]$LicenseGuard = $false,
    # 签发公钥文件（方案 §11.3）：-LicenseGuard $true 时必填（与全量包同一把，否则增量更新后验签会失败）。
    [string]$LicensePublicKeyFile = "",
    # 显式放行「带授权但无内置公钥」的包（清单记 licenseKey=none），仅过渡/联调用。
    [switch]$AllowKeylessLicense
)

$ErrorActionPreference = 'Stop'

# MSBuild 布尔值必须小写传参（True/False 在部分任务里不接受）
$LicenseGuardArg = if ($LicenseGuard) { 'true' } else { 'false' }

function Write-Step([string]$m) { Write-Host "==> $m" -ForegroundColor Cyan }

$InstallerDir = $PSScriptRoot
$ClientDir    = Split-Path -Parent $InstallerDir
$Proj         = Join-Path $ClientDir 'AppFramework\AppFramework.csproj'
$PublishDir   = Join-Path $InstallerDir 'update-publish'
$OutputDir    = Join-Path $InstallerDir 'Output'
$ComponentsManifestPath = Join-Path $InstallerDir 'scripts\components.manifest.json'

# —— 1) 产品版本（复用全量脚本同源解析）——
$ResolveVersionScript = Join-Path $ClientDir 'tools\resolve-gitversion.ps1'
if (-not (Test-Path $ResolveVersionScript)) { throw "未找到版本解析脚本：$ResolveVersionScript" }
$versionInfoPath = Join-Path $env:TEMP ('af-version-' + [guid]::NewGuid().ToString('N') + '.json')
$resolveArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $ResolveVersionScript, '-OutputJson', $versionInfoPath)
if ($Version) { $resolveArgs += @('-Version', $Version) }
& powershell @resolveArgs
if ($LASTEXITCODE -ne 0) { throw "产品版本解析失败（exit=$LASTEXITCODE）" }
if (-not (Test-Path $versionInfoPath)) { throw '版本解析未产出 JSON（禁止产出无版本坏包）' }
$versionInfo = Get-Content $versionInfoPath -Raw -Encoding UTF8 | ConvertFrom-Json
Remove-Item $versionInfoPath -Force -ErrorAction SilentlyContinue
$Version    = [string]$versionInfo.productVersion
$GitVersion = [string]$versionInfo.gitVersion
$GitCommit  = [string]$versionInfo.gitCommit
if (-not $Version) { throw '产品版本为空' }
if (-not $GitCommit) { $GitCommit = 'unknown' }
if (-not $BuildDate) { $BuildDate = Get-Date -Format 'yyyy-MM-dd' }

# —— 1a) 分支校验 + 取族信息（与全量脚本一致）——
if ($Branch -eq 'default') { $Branch = 'full' }
if (-not (Test-Path $ComponentsManifestPath)) { throw "未找到组件清单：$ComponentsManifestPath" }
$componentsManifest = Get-Content $ComponentsManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$familyIds = @($componentsManifest.families | ForEach-Object { $_.id })
if ($familyIds -notcontains $Branch) { throw "未知的 -Branch '$Branch'；清单 families = $($familyIds -join ', ')" }
$family = $componentsManifest.families | Where-Object { $_.id -eq $Branch } | Select-Object -First 1

# —— 1b) 产品身份键（方案 §15）：带授权 = 独立产品 {family}-lic（独立目录/ARP/更新分支）——
$ProductKey = if ($LicenseGuard) { "$Branch-lic" } else { $Branch }
$BranchOutDir = Join-Path $OutputDir $ProductKey
if (-not $Description) { $Description = "$($family.productName) $Version 增量包（$ProductKey）" }
$Description = (($Description -replace '[\r\n]+', ' ').Trim())
if ($Description.Length -gt 4000) { $Description = $Description.Substring(0, 4000) }
Write-Host ''
Write-Host "产品身份=$ProductKey（family=$Branch，授权=$(if ($LicenseGuard) { '是' } else { '否' })）" -ForegroundColor Green

# —— 1c) 签发公钥（方案 §11.3）：必须与全量包同一把 ——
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
                '带授权增量包必须提供签发公钥（且与全量包同一把）。'
                '  获取方式：① 服务器 sudo ./deploy.sh --info 的【软件授权】小节；② server/deploy/gen-license-key.ps1。'
                '  确认要产出无公钥的包请显式加 -AllowKeylessLicense（客户端永远 Unmanaged）。'
            ) -join [Environment]::NewLine)
        }
        Write-Host '警告：-AllowKeylessLicense —— 无内置公钥，客户端将永远按 Unmanaged 处理（清单 licenseKey=none）。' -ForegroundColor Red
    } else {
        $LicensePublicKeyText = (Get-Content -LiteralPath $keyPath -Raw -Encoding UTF8)
        if ([string]::IsNullOrWhiteSpace($LicensePublicKeyText)) { throw "签发公钥文件为空：$keyPath" }
        # 与全量脚本同口径：多行/分号 → 逗号、剪掉首尾空白与逗号后取 SHA256，使清单指纹与服务端 --info 直接可比。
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
Write-Step "版本=$Version 分支=$Branch 配置=$Configuration"

# —— 2) 自包含发布（与全量脚本 §2 同参数，保证文件集一致）——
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
    if (-not (Test-Path $PublishDir)) { throw "SkipPublish 但发布目录不存在：$PublishDir" }
}

# —— 2a) 软件授权裁剪断言（与全量包同口径；标记文件由 csproj 在 publish 目录写/删）——
$guardStamp = Join-Path $PublishDir 'license-guard.disabled'
if ($LicenseGuard) {
    if (Test-Path $guardStamp) {
        throw "授权裁剪断言失败：LicenseGuard=true 但发布目录残留 $guardStamp（检查 csproj 的 RemoveLicenseGuardStampOnPublish）"
    }
} else {
    if (-not (Test-Path $guardStamp)) {
        throw "授权裁剪断言失败：LicenseGuard=false 但发布目录缺少 $guardStamp（-p:LicenseGuard 未传到 AppFramework.csproj）"
    }
}
Write-Step "软件授权裁剪断言通过：LicenseGuard=$LicenseGuard"

# —— 2a1) 产品身份注入断言（与全量包同口径）——
#  增量包与全量包必须同 productKey；身份是编译期注入的，两者不一致时现场表现为
#  「更新后授权消失 / 反而要求授权」。只读文件字节，不加载程序集。
$appDll = Join-Path $PublishDir 'AppFramework.dll'
if (-not (Test-Path -LiteralPath $appDll)) { throw "产品身份断言失败：发布目录缺少 AppFramework.dll（$PublishDir）" }
$appDllLatin1 = [System.Text.Encoding]::GetEncoding(28591).GetString([System.IO.File]::ReadAllBytes($appDll))
#  自定义特性 blob 里 key/value 都是 SerString（1-2 字节压缩长度 + UTF-8），故按「键 + 短前缀 + 值」匹配
$identityPattern = [regex]::Escape('ProductIdentity') + '[\x00-\xFF]{1,3}' + [regex]::Escape($ProductKey)
if (-not [regex]::IsMatch($appDllLatin1, $identityPattern)) {
    throw "产品身份断言失败：AppFramework.dll 未含 ProductIdentity=$ProductKey 元数据（检查 -p:ProductIdentity 与 csproj 的 AssemblyMetadata）"
}
Write-Step "产品身份断言通过：AppFramework.dll 的 ProductIdentity=$ProductKey"

# —— 2a2) 公钥落地断言（方案 §11.3）：产物 dll 必须含公钥片段（UTF-16 字节搜索，不加载程序集）——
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
        Write-Host "警告：未在 $compatDll 中搜到公钥片段；确认不是 -SkipPublish 复用了旧产物。" -ForegroundColor Yellow
    }
}

# —— 2b) appsettings 版本/发布时间覆盖（复用全量脚本 §2b 正则断言）——
$pubSettings = Join-Path $PublishDir 'appsettings.json'
if (-not (Test-Path $pubSettings)) { throw "发布目录缺少 appsettings.json：$pubSettings" }
$settingsText = Get-Content $pubSettings -Raw -Encoding UTF8
$versionPattern = '("Version"\s*:\s*")[^"]*(")'
if ([regex]::Matches($settingsText, $versionPattern).Count -ne 1) { throw "appsettings AppInfo.Version 匹配数不为 1：$pubSettings" }
$settingsText = [regex]::Replace($settingsText, $versionPattern, ('${1}' + $Version + '${2}'))
$updateTimePattern = '("UpdateTime"\s*:\s*")[^"]*(")'
if ([regex]::Matches($settingsText, $updateTimePattern).Count -ne 1) { throw "appsettings AppInfo.UpdateTime 匹配数不为 1：$pubSettings" }
$settingsText = [regex]::Replace($settingsText, $updateTimePattern, ('${1}' + $BuildDate + '${2}'))
[IO.File]::WriteAllText($pubSettings, $settingsText, [Text.UTF8Encoding]::new($false))
Write-Step "appsettings 版本覆盖：$Version（发布时间：$BuildDate）"

# —— 3) 分支物理裁剪断言（复用全量脚本 §3b，禁止串件包）——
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
    if (-not (Test-Path (Join-Path $PublishDir $f))) { throw "分支裁剪断言失败：$Branch 包缺少 $f" }
}
foreach ($f in $mustNotExist) {
    if (Test-Path (Join-Path $PublishDir $f)) { throw "分支裁剪断言失败：$Branch 含其它分支文件 $f" }
}
Write-Step "分支裁剪断言通过：$Branch"

# —— 4) 并入更新器（增量包携带更新器；更新器用独立版本线，版本未变且构建可复现时 exe 字节一致 → 不产生差异下载）——
$BuildUpdater = Join-Path $InstallerDir 'scripts\build-updater.ps1'
if (-not (Test-Path $BuildUpdater)) { throw "未找到更新器构建脚本：$BuildUpdater" }
$updaterStageDir = Join-Path $PublishDir 'Updater'
& powershell -NoProfile -ExecutionPolicy Bypass -File $BuildUpdater `
    -OutputDir $updaterStageDir -Configuration $Configuration -GitCommit $GitCommit
if ($LASTEXITCODE -ne 0) { throw "更新器构建失败（exit=$LASTEXITCODE）" }
Write-Step '更新器已并入发布目录'

# —— 5) 生成全文件清单 manifest.json（枚举发布目录所有文件：rel posix 路径 + sha256 + size）——
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$publishFull = (Resolve-Path $PublishDir).Path
$entries = New-Object System.Collections.Generic.List[object]
foreach ($f in (Get-ChildItem -Recurse -File -LiteralPath $publishFull)) {
    $rel = $f.FullName.Substring($publishFull.Length + 1) -replace '\\', '/'
    if ($rel -ieq 'manifest.json' -or $rel -ieq 'build-info.json') { continue }
    $sha = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $entries.Add([ordered]@{ path = $rel; sha256 = $sha; size = [int64]$f.Length })
}
if ($entries.Count -eq 0) { throw '清单为空：发布目录无任何文件（禁止产出坏包）' }
$generatedAt = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
$manifestObj = [ordered]@{
    schemaVersion = 1
    # branch = 产品身份键（不带授权 = family，带授权 = {family}-lic），与全量包内嵌清单同源
    branch        = $ProductKey
    family        = $Branch
    licenseGuard  = $LicenseGuardArg
    licenseKey    = $LicenseKeyState
    version       = $Version
    runtimeIdentifier = 'win-x64'
    description   = $Description
    gitCommit     = $GitCommit
    generatedAt   = $generatedAt
    entries       = $entries
}
$manifestJsonPath = Join-Path $publishFull 'manifest.json'
$manifestObj | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifestJsonPath -Encoding UTF8
Write-Step "全文件清单：$($entries.Count) 个文件 → manifest.json"

# —— 6) 生成 build-info.json（服务端自动识别用；kind 对齐 UpdatePackageManifest）——
$buildInfo = [ordered]@{
    kind        = 'AF-UPDATE-PACKAGE/1'
    version     = $Version
    branch      = $ProductKey
    productKey  = $ProductKey
    family      = $Branch
    licenseGuard = $LicenseGuardArg
    licenseKey  = $LicenseKeyState
    publishTime = $BuildDate
    runtimeIdentifier = 'win-x64'
    description = $Description
    gitVersion  = $GitVersion
    gitCommit   = $GitCommit
    modules     = @($family.moduleIds)
    hardware    = @($family.hardwareIds)
}
$buildInfoJsonPath = Join-Path $publishFull 'build-info.json'
$buildInfo | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $buildInfoJsonPath -Encoding UTF8
Write-Step 'build-info.json 已生成'

# —— 7) 打包 Update-{branch}-{version}.zip：应用文件顶层前缀 app/（与服务端解压/客户端下载口径一致），
#        manifest.json 与 build-info.json 置于 zip 顶层（服务端直接读取）。——
if (-not (Test-Path $BranchOutDir)) { New-Item -ItemType Directory -Path $BranchOutDir -Force | Out-Null }
Remove-Item (Join-Path $BranchOutDir "Update-$ProductKey-*.zip") -Force -ErrorAction SilentlyContinue
$zipPath = Join-Path $BranchOutDir "Update-$ProductKey-$Version.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
$stage = Join-Path $env:TEMP ('af-updatepkg-' + [guid]::NewGuid().ToString('N'))
$stageApp = Join-Path $stage 'app'
New-Item -ItemType Directory -Path $stageApp -Force | Out-Null
# 复制除两份 json 外的全部发布文件到 app/ 前缀下
foreach ($f in (Get-ChildItem -Recurse -File -LiteralPath $publishFull)) {
    $rel = $f.FullName.Substring($publishFull.Length + 1)
    if ($rel -ieq 'manifest.json' -or $rel -ieq 'build-info.json') { continue }
    $dest = Join-Path $stageApp $rel
    $destDir = Split-Path -Parent $dest
    if (-not (Test-Path $destDir)) { New-Item -ItemType Directory -Path $destDir -Force | Out-Null }
    Copy-Item -LiteralPath $f.FullName -Destination $dest -Force
}
Copy-Item -LiteralPath $manifestJsonPath -Destination (Join-Path $stage 'manifest.json') -Force
Copy-Item -LiteralPath $buildInfoJsonPath -Destination (Join-Path $stage 'build-info.json') -Force
[System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Remove-Item $stage -Recurse -Force
if (-not (Test-Path $zipPath)) { throw "打包失败，未产出：$zipPath" }

# —— 8) 打印 + 写 update-build-manifest.json ——
# 清单名必须与 build-installer.ps1 写的 build-manifest.json 不同：两者同写同一个文件名时，
# 同分支「先全量再增量」会让增量清单覆盖掉记录 Setup exe 的那份（fileName/installerSha256 丢失），
# 下游 publish-manifest.ps1 随即因清单 fileName 缺失/不匹配而拒绝发布安装包。
$zipSha = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$zipMb = [math]::Round((Get-Item $zipPath).Length / 1MB, 1)
Write-Host ''
Write-Step "增量包产物：$zipPath（$zipMb MB，$($entries.Count) 个文件）"
Write-Host "sha256：$zipSha" -ForegroundColor Yellow

$sdkVersion = (& dotnet --version) 2>$null
$buildManifest = [ordered]@{
    product        = 'AppFramework'
    kind           = 'AF-UPDATE-PACKAGE/1'
    version        = $Version
    productVersion = $Version
    gitVersion     = $GitVersion
    branch         = $ProductKey
    family         = $Branch
    productKey     = $ProductKey
    configuration  = $Configuration
    runtimeIdentifier = 'win-x64'
    description    = $Description
    gitCommit      = $GitCommit
    buildTime      = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    sdkVersion     = $sdkVersion
    updateZip      = (Split-Path -Leaf $zipPath)
    updateSha256   = $zipSha
    sizeMB         = $zipMb
    fileCount      = $entries.Count
    modules        = @($family.moduleIds)
    hardware       = @($family.hardwareIds)
    installerSubDir = "Output\$ProductKey"
    # licenseGuard = 本包是否带软件授权校验（false = 物理裁剪）；必须与同版本全量包一致
    licenseGuard   = $LicenseGuard
    # licenseKey / licensePublicKeySha256 = 内置签发公钥状态与指纹（必须与同版本全量包同一把）
    licenseKey     = $LicenseKeyState
    licensePublicKeySha256 = $LicensePublicKeySha256
}
$buildManifestPath = Join-Path $BranchOutDir 'update-build-manifest.json'
$buildManifest | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $buildManifestPath -Encoding UTF8
Write-Step "增量包清单已写入：$buildManifestPath"

# 自愈：旧版本脚本把增量清单写成 build-manifest.json（即全量清单的位置）并覆盖了它。
# 仅当同名文件确实是一份增量清单（kind 对得上）时才清掉，全量清单（kind 不同）绝不碰。
$legacyManifestPath = Join-Path $BranchOutDir 'build-manifest.json'
if (Test-Path -LiteralPath $legacyManifestPath) {
    try {
        # 显式 -Encoding UTF8：PS 5.1 默认按 ANSI 读，清单里的中文（如 _comment）会乱码到破坏 JSON 结构。
        $legacyKind = (Get-Content -LiteralPath $legacyManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json).kind
        if ($legacyKind -eq 'AF-UPDATE-PACKAGE/1') {
            Remove-Item -LiteralPath $legacyManifestPath -Force
            Write-Step "已清理旧命名遗留的增量清单：$legacyManifestPath（全量清单请重跑 build-installer.ps1 生成）"
        }
    }
    catch { Write-Step "旧清单 $legacyManifestPath 无法解析，保留不动（请人工确认归属）" }
}
