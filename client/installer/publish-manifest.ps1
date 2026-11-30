# ============================================================================
#  发布安装包到服务端（需求3 / C4，与 build-installer.ps1 同源同链）
#
#  目的：把 build-installer.ps1 产出的安装包与其清单（Output\{branch}\build-manifest.json）
#        一起上传到服务端管理端，杜绝「版本号 / 分支 / 包哈希」三处人工抄写出错。
#
#  事实源（全部来自同一份 build-manifest.json，不手工输入）：
#    - version / productVersion  → 四段产品版本（GitVersion 生成）
#    - branch                    → 安装器 family（full/torque/hipot/servopress/resistance/motor）
#    - fileName / sha256         → 安装包物理文件与内容哈希
#    - gitVersion / gitCommit    → 追溯用（写进发布说明尾部）
#
#  分支自动创建（配合 C2）：分支不存在时，从 scripts\components.manifest.json 的
#  同名 family 取 moduleIds/hardwareIds 一并上报，服务端据集合自动建分支。
#  full family 显式上报空集合（[]）表示「全功能」，与服务端「空集合 = full」一致。
#
#  X-Content-Sha256：上传时随请求发送清单里的 sha256（服务端当前未消费，仅留痕；
#  下载端点会回传该头供客户端校验，语义同源）。
#
#  用法：
#    powershell -NoProfile -ExecutionPolicy Bypass -File publish-manifest.ps1 `
#        -ServerUrl http://10.0.0.5:5000 -Username admin -Password *** [-WhatIf]
#    # 密码也可用环境变量 AF_PUBLISH_PASSWORD（避免进命令行历史）
#    # 已有令牌时用 -Token 直接跳过登录
#    # 产物按分支分目录存放：只存一个分支目录时默认清单自动命中；
#    # 多个分支共存时必须用 -Branch torque（或 -ManifestPath）明确指定要发布哪个包。
#
#  -WhatIf：只打印将要上传的分支/版本/文件/哈希，不发任何网络请求。
# ============================================================================
#  注意（踩过的坑）：这里刻意**不用** [CmdletBinding(SupportsShouldProcess)] + 内置 $WhatIfPreference。
#  那会把 -WhatIf 偏好传染给脚本内的所有支持 ShouldProcess 的 cmdlet（Get-Item/Get-FileHash 等），
#  它们变成空操作返回 $null，于是 (Get-Item $exe).Length / (Get-FileHash).Hash 直接在 $null 上取成员而报错。
#  发布脚本只需要「不发请求」这一件事，用显式 [switch]$WhatIf 控制即足够。
[CmdletBinding()]
param(
    # 服务端根地址（不含 /api）。
    [string]$ServerUrl = 'http://localhost:5000',
    # 构建清单；缺省 = 本脚本同级 Output\{branch}\build-manifest.json（各分支独立目录）。
    [string]$ManifestPath,
    # 指定安装器 family（full/torque/hipot/servopress/resistance/motor）以定位默认清单；只存一个分支目录时可省略。
    [string]$Branch,
    # 管理员账号（AdminManage 策略）。-Token 已给时可省略。
    [string]$Username,
    # 管理员密码；缺省读环境变量 AF_PUBLISH_PASSWORD（建议方式，避免进命令行历史）。
    [string]$Password,
    # 已获取的 JWT；提供则跳过登录。
    [string]$Token,
    # 发布说明；缺省自动拼「GitVersion/GitCommit/构建时间」，便于服务端追溯。
    [string]$ReleaseNotes,
    # 覆盖上报的启用集合（JSON 数组或逗号分隔）；缺省从 components.manifest.json 的 family 取。
    [string]$EnabledModuleIds,
    [string]$EnabledHardwareIds,
    # 跳过本地文件哈希与清单比对（仅当确认清单与文件同源时使用；默认严格比对）。
    [switch]$SkipHashCheck,
    # 上传超时（秒）；安装包体积大 + 内网慢链路时调大。
    [int]$TimeoutSeconds = 1800,
    # httptest 自签证书/内网 https 时跳过证书校验（仅发布脚本，勿在其它场景使用）。
    [switch]$Insecure,
    # 演练模式：只打印将要上传的分支/版本/文件/哈希，不发任何网络请求。
    [switch]$WhatIf
)

$ErrorActionPreference = 'Stop'

function Write-Step([string]$m) { Write-Host "==> $m" -ForegroundColor Cyan }
function Fail([string]$m) {
    Write-Host ''
    Write-Host "发布失败：$m" -ForegroundColor Red
    exit 1
}

$InstallerDir = $PSScriptRoot
$BaseUrl = $ServerUrl.TrimEnd('/')

if ($Insecure) {
    # PS 5.1 没有 -SkipCertificateCheck；用回调放行（仅本进程）。
    [Net.ServicePointManager]::ServerCertificateValidationCallback = { $true }
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
}

# —— 1) 读取并校验构建清单（版本/分支/文件/哈希四项同源）——
#   产物按分支分目录存放（Output\{branch}\），因此默认清单需按分支定位：
#   给 -Branch 直接取该目录；未给则扫 Output\*\，只命中一个分支时自动取，多命中要求显式指定（防错传）。
if (-not $ManifestPath) {
    if ($Branch) {
        $ManifestPath = Join-Path $InstallerDir "Output\$Branch\build-manifest.json"
    } else {
        $found = @((Get-ChildItem (Join-Path $InstallerDir 'Output') -Directory -ErrorAction SilentlyContinue |
            ForEach-Object { Join-Path $_.FullName 'build-manifest.json' } | Where-Object { Test-Path $_ }))
        if ($found.Count -eq 1) {
            $ManifestPath = $found[0]
        } elseif ($found.Count -gt 1) {
            Fail ("Output 下存在多个分支清单，请用 -Branch 或 -ManifestPath 指定要发布的包：`n" + ($found -join "`n"))
        } else {
            $ManifestPath = Join-Path $InstallerDir 'Output\build-manifest.json'   # 兜底旧布局路径，找不到时由下一步给出明确提示
        }
    }
}
if (-not (Test-Path $ManifestPath)) {
    Fail "未找到构建清单：$ManifestPath（先执行 build-installer.ps1，或用 -ManifestPath 指定）"
}
$manifest = Get-Content $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json

$branch         = [string]$manifest.branch
$productVersion = [string]$manifest.productVersion
if (-not $productVersion) { $productVersion = [string]$manifest.version }   # 兼容旧清单
$fileName       = [string]$manifest.fileName
$sha256Manifest = ([string]$manifest.sha256).ToLowerInvariant()

if (-not $branch)         { Fail "构建清单缺少 branch：$ManifestPath" }
if (-not $productVersion) { Fail "构建清单缺少 productVersion/version：$ManifestPath" }
if (-not $fileName)       { Fail "构建清单缺少 fileName：$ManifestPath" }
if (-not $sha256Manifest) { Fail "构建清单缺少 sha256：$ManifestPath" }

# 四段版本校验：与服务端 UploadVersionAsync 口径一致（拒绝三段/prerelease）。
$segments = @($productVersion.Split('.'))
if ($segments.Count -ne 4 -or @($segments | Where-Object { $_ -notmatch '^\d+$' }).Count -gt 0) {
    Fail "产品版本必须为四段纯数字 major.minor.build.revision（当前：$productVersion）——检查 build-manifest 是否由 GitVersion 链产出"
}

# 文件名与分支/版本严格一致：防止把 A 包按 B 版本上传（错配的典型来源）。
$expectedName = "Setup-$branch-$productVersion.exe"
if ($fileName -ne $expectedName) {
    Fail "清单 fileName（$fileName）与 branch/version 推导值（$expectedName）不一致——清单可能被手工改过，拒绝上传"
}

$installerPath = Join-Path (Split-Path -Parent $ManifestPath) $fileName
if (-not (Test-Path $installerPath)) {
    Fail "安装包文件不存在：$installerPath"
}

if (-not $SkipHashCheck) {
    $sha256Local = (Get-FileHash $installerPath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($sha256Local -ne $sha256Manifest) {
        Fail "安装包 sha256 与清单不一致（清单 $sha256Manifest / 实际 $sha256Local）——文件被替换或清单过期，拒绝上传"
    }
    Write-Step "哈希校验通过：$sha256Local"
} else {
    $sha256Local = $sha256Manifest
    Write-Step "跳过哈希校验（-SkipHashCheck）：沿用清单 sha256=$sha256Manifest"
}
$sizeMb = [math]::Round((Get-Item $installerPath).Length / 1MB, 1)

# —— 2) 收集上报集合（分支不存在时服务端据此自动建分支，C2）——
#   family 的 moduleIds/hardwareIds 来自 components.manifest.json（与构建裁剪同源）；
#   full 为空数组 → 显式上报 "[]"（服务端语义：空集合 = 全功能）。
$moduleIdsJson   = $null
$hardwareIdsJson = $null
function ConvertTo-IdJson([string]$raw) {
    if ([string]::IsNullOrWhiteSpace($raw)) { return $null }
    $text = $raw.Trim()
    if ($text.StartsWith('[')) { return $text }
    $ids = @($text.Split([char[]]@(',', ';', '，'), [StringSplitOptions]::RemoveEmptyEntries) |
        ForEach-Object { $_.Trim() } | Where-Object { $_ })
    return (ConvertTo-Json -InputObject $ids -Compress)
}

if ($EnabledModuleIds -or $EnabledHardwareIds) {
    $moduleIdsJson   = ConvertTo-IdJson $EnabledModuleIds
    $hardwareIdsJson = ConvertTo-IdJson $EnabledHardwareIds
    Write-Step "上报集合（命令行覆盖）：modules=$moduleIdsJson hardware=$hardwareIdsJson"
} else {
    $componentsPath = Join-Path $InstallerDir 'scripts\components.manifest.json'
    if (Test-Path $componentsPath) {
        $components = Get-Content $componentsPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $family = @($components.families | Where-Object { $_.id -eq $branch }) | Select-Object -First 1
        if ($family) {
            $moduleIdsJson   = ConvertTo-Json -InputObject @($family.moduleIds) -Compress
            $hardwareIdsJson = ConvertTo-Json -InputObject @($family.hardwareIds) -Compress
            Write-Step "上报集合（family=$branch）：modules=$moduleIdsJson hardware=$hardwareIdsJson"
        } else {
            Write-Host "警告：components.manifest.json 中无 family '$branch'，将不携带集合上报（服务端要求该分支已存在）" -ForegroundColor Yellow
        }
    } else {
        Write-Host "警告：未找到 $componentsPath，将不携带集合上报（服务端要求该分支已存在）" -ForegroundColor Yellow
    }
}

function Trim-ReleaseNotes([string]$text) {
    if ($text.Length -le 4000) { return $text }
    return $text.Substring(0, 4000)
}

# 发布说明：缺省自动拼装追溯信息（版本/提交/构建时间），不覆盖人工说明。
if (-not $ReleaseNotes) {
    $gitVersion = [string]$manifest.gitVersion
    $gitCommit  = [string]$manifest.gitCommit
    $buildTime  = [string]$manifest.buildTime
    $ReleaseNotes = Trim-ReleaseNotes "GitVersion=$gitVersion; commit=$gitCommit; build=$buildTime"
}

# —— 3) -WhatIf：只打印，不发送任何网络请求 ——
$uploadUri = "$BaseUrl/api/admin/versions/upload"
if ($WhatIf) {
    Write-Host ''
    Write-Step '将要上传（-WhatIf，未发送）：'
    Write-Host ("  服务端    : {0}" -f $uploadUri)
    Write-Host ("  分支      : {0}" -f $branch)
    Write-Host ("  版本      : {0}" -f $productVersion)
    Write-Host ("  文件      : {0}（{1} MB）" -f $installerPath, $sizeMb)
    Write-Host ("  sha256    : {0}" -f $sha256Local)
    Write-Host ("  GitVersion: {0}（commit {1}）" -f $manifest.gitVersion, $manifest.gitCommit)
    Write-Host ("  集合上报  : modules={0} hardware={1}" -f $moduleIdsJson, $hardwareIdsJson)
    Write-Host ("  发布说明  : {0}" -f $ReleaseNotes)
    exit 0
}

# —— 4) 登录取令牌（-Token 可直接跳过）——
if (-not $Token) {
    if (-not $Username) { Fail '缺少管理员账号：用 -Username/-Password，或直接给 -Token' }
    if (-not $Password) { $Password = [string]$env:AF_PUBLISH_PASSWORD }
    if (-not $Password) { Fail '缺少管理员密码：用 -Password 或环境变量 AF_PUBLISH_PASSWORD' }

    Write-Step "登录 $Username → $BaseUrl/api/auth/login"
    $loginBody = ConvertTo-Json -Compress -InputObject @{ userName = $Username; password = $Password }
    try {
        $loginResp = Invoke-RestMethod -Method Post -Uri "$BaseUrl/api/auth/login" `
            -ContentType 'application/json; charset=utf-8' `
            -Body ([Text.Encoding]::UTF8.GetBytes($loginBody)) -TimeoutSec 60
    } catch {
        Fail "登录请求失败：$($_.Exception.Message)"
    }
    if (-not $loginResp.isSuccess) { Fail "登录被拒绝：$($loginResp.message)" }
    $Token = [string]$loginResp.data.accessToken
    if (-not $Token) { Fail '登录响应缺少 accessToken' }
    Write-Step '登录成功'
} else {
    Write-Step '使用 -Token（跳过登录）'
}

# —— 5) multipart 上传（HttpClient 流式发送，避免大包整读进内存）——
#  PS 5.1 的 Invoke-RestMethod 不支持 -Form，故直接用 System.Net.Http。
Add-Type -AssemblyName System.Net.Http

$client = New-Object System.Net.Http.HttpClient
$client.Timeout = [TimeSpan]::FromSeconds($TimeoutSeconds)
$client.DefaultRequestHeaders.Authorization =
    New-Object System.Net.Http.Headers.AuthenticationHeaderValue('Bearer', $Token)
# 与下载侧校验同源：把清单 sha256 一并上报留痕（服务端当前未强制消费）。
$client.DefaultRequestHeaders.Add('X-Content-Sha256', $sha256Local)

$form = New-Object System.Net.Http.MultipartFormDataContent
$fileStream = $null
try {
    function Add-FormText($formData, [string]$name, [string]$value) {
        if ([string]::IsNullOrEmpty($value)) { return }
        $content = New-Object System.Net.Http.StringContent($value, [Text.Encoding]::UTF8)
        $formData.Add($content, $name)
    }

    Add-FormText $form 'branch' $branch
    Add-FormText $form 'version' $productVersion
    Add-FormText $form 'releaseNotes' $ReleaseNotes
    Add-FormText $form 'enabledModuleIds' $moduleIdsJson
    Add-FormText $form 'enabledHardwareIds' $hardwareIdsJson

    $fileStream = [IO.File]::OpenRead($installerPath)
    $fileContent = New-Object System.Net.Http.StreamContent($fileStream)
    $fileContent.Headers.ContentType = New-Object System.Net.Http.Headers.MediaTypeHeaderValue('application/octet-stream')
    $form.Add($fileContent, 'file', $fileName)

    Write-Step "上传 $fileName（$sizeMb MB）→ $uploadUri"
    $response = $client.PostAsync($uploadUri, $form).GetAwaiter().GetResult()
    $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()

    $result = $null
    try { $result = $body | ConvertFrom-Json } catch { }
    if (-not $response.IsSuccessStatusCode) {
        $detail = if ($result -and $result.message) { $result.message } else { $body }
        Fail "上传失败（HTTP $([int]$response.StatusCode)）：$detail"
    }
    if (-not $result) { Fail "上传响应不是合法 JSON：$body" }
    if (-not $result.isSuccess) { Fail "上传被拒绝（$($result.code)）：$($result.message)" }

    Write-Host ''
    Write-Step '上传成功：'
    Write-Host ("  分支    : {0}" -f $result.data.branch)
    Write-Host ("  版本    : {0}" -f $result.data.version)
    Write-Host ("  大小    : {0} 字节" -f $result.data.sizeBytes)
    Write-Host ("  哈希    : {0}" -f $result.data.sha256)
    Write-Host ("  发布时间: {0}" -f $result.data.releasedAt)
    Write-Host ('  提示    : 服务端已登记 (branch, version)；重复上传同版本会返回 409（防错配重发）。')
}
finally {
    if ($fileStream) { $fileStream.Dispose() }
    $form.Dispose()
    $client.Dispose()
}
