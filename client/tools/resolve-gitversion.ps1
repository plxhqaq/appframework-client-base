# ============================================================================
#  产品版本解析（需求3 / C4）：GitVersion → 四段产品版本 major.minor.patch.提交数
#
#  口径：
#   - 前三段：最近一个正式 tag `vX.Y.Z`（无 tag 时用 GitVersion.yml 的 next-version 基线）；
#   - 第四段：CommitsSinceVersionSource（自上个 tag 起的提交数），随提交自动递增；
#   - 同一提交重复解析结果相同（确定性），三个 family 因此共享同一产品版本。
#
#  用法：
#    powershell -File resolve-gitversion.ps1                       # 按 git 历史解析
#    powershell -File resolve-gitversion.ps1 -Version 1.2.3.4      # 显式覆盖（离线/回滚/流水线复用）
#    powershell -File resolve-gitversion.ps1 -OutputJson out.json  # 额外写 JSON（供构建脚本读取）
#
#  输出（stdout，每行 Key=Value，可按行写进 $GITHUB_ENV / $env:GITEA_ENV）：
#    ProductVersion=1.0.0.211
#    GitVersion=1.0.0-211
#    GitBranch=master
#    GitCommit=998f5c1
#    VersionSource=gitversion|manual
#
#  退出码：0 成功；非 0 失败（浅克隆、无 .git、GitVersion 解析失败、段位超限等）。
# ============================================================================
[CmdletBinding()]
param(
    # 显式覆盖版本（必须四段纯数字）。用于离线机/回滚/同一流水线内多 family 复用一次解析结果。
    [string]$Version,
    # 可选：把解析结果另存为 JSON（构建脚本用，避免解析 stdout 文本）。
    [string]$OutputJson
)

$ErrorActionPreference = 'Stop'

$script:MaxSegment = 65535   # Windows 文件版本（VS_FIXEDFILEINFO）每段上限

function Fail([string]$message) {
    [Console]::Error.WriteLine("版本解析失败：$message")
    exit 1
}

# —— 1) 覆盖模式：只校验格式，不依赖 git ——
function Assert-FourSegment([string]$value) {
    $parts = @($value.Trim().Split('.'))
    if ($parts.Count -ne 4) { Fail "版本号必须为四段 major.minor.build.revision（当前：$value）" }
    foreach ($p in $parts) {
        if ($p -notmatch '^\d+$') { Fail "版本号各段必须为非负整数（当前：$value）" }
        if ([int64]$p -gt $script:MaxSegment) {
            Fail "版本段 $p 超过 Windows 文件版本上限 $($script:MaxSegment)（$value）——请推高前三段（打 tag）而不是继续累加第四段"
        }
    }
}

function Write-Result([string]$productVersion, [string]$gitVersion, [string]$gitBranch, [string]$gitCommit, [string]$source) {
    Write-Output "ProductVersion=$productVersion"
    Write-Output "GitVersion=$gitVersion"
    Write-Output "GitBranch=$gitBranch"
    Write-Output "GitCommit=$gitCommit"
    Write-Output "VersionSource=$source"

    if ($OutputJson) {
        $obj = [ordered]@{
            productVersion = $productVersion
            gitVersion     = $gitVersion
            gitBranch      = $gitBranch
            gitCommit      = $gitCommit
            versionSource  = $source
        }
        $dir = Split-Path -Parent $OutputJson
        if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
        $obj | ConvertTo-Json -Depth 3 | Set-Content -Path $OutputJson -Encoding UTF8
    }
}

if ($Version) {
    $override = $Version.Trim()
    Assert-FourSegment $override
    $sha = $null
    try { $sha = (& git rev-parse --short HEAD) 2>$null } catch { $sha = $null }
    if (-not $sha) { $sha = 'unknown' }
    Write-Result $override $override '' $sha 'manual'
    exit 0
}

# —— 2) GitVersion 模式：必须在仓库根 + 完整历史（浅克隆会让提交数偏小、版本回退） ——
$repoRoot = $null
try { $repoRoot = (& git rev-parse --show-toplevel) 2>$null } catch { $repoRoot = $null }
if (-not $repoRoot) {
    Fail '当前目录不是 git 仓库（找不到 .git）——离线/无 git 环境请用 -Version "X.Y.Z.N" 显式指定'
}
$repoRoot = $repoRoot.Trim()

Push-Location $repoRoot
try {
    $shallow = (& git rev-parse --is-shallow-repository) 2>$null
    if ("$shallow".Trim() -eq 'true') {
        Fail '当前为浅克隆（shallow clone），GitVersion 需要完整历史与 tag——请改用完整克隆（CI 用 fetch-depth: 0 / fetch-tags: true）或用 -Version 显式指定'
    }

    # GitVersion.Tool 目标框架可能低于本机 SDK 运行时；放宽 roll-forward 以免工具无法启动。
    $env:DOTNET_ROLL_FORWARD = 'Major'

    $raw = (& dotnet gitversion /output json 2>&1 | Out-String)
    $exitCode = $LASTEXITCODE
    $start = $raw.IndexOf('{')
    $end = $raw.LastIndexOf('}')
    if ($exitCode -ne 0 -or $start -lt 0 -or $end -le $start) {
        $detail = ($raw -split "`r?`n" | Where-Object { $_ -and $_ -notmatch '^\s*(INFO|DEBUG|VERBOSE)\b' } | Select-Object -Last 5) -join ' | '
        Fail "GitVersion 执行失败（exit=$exitCode）。$detail`n提示：先执行 'dotnet tool restore'；离线/无 git 环境用 -Version 显式指定"
    }

    # GitVersion 把日志写进 stdout，JSON 从第一个 '{' 开始（末尾是 '}'）。
    $json = $raw.Substring($start, $end - $start + 1) | ConvertFrom-Json

    $major = [int]$json.Major
    $minor = [int]$json.Minor
    $patch = [int]$json.Patch
    $commits = [int]$json.CommitsSinceVersionSource
    $productVersion = "$major.$minor.$patch.$commits"
    Assert-FourSegment $productVersion

    $gitVersion = [string]$json.FullSemVer
    $gitBranch = [string]$json.BranchName
    $sha = [string]$json.Sha
    if ($sha -and $sha.Length -gt 7) { $sha = $sha.Substring(0, 7) }
    if (-not $sha) { $sha = 'unknown' }

    Write-Result $productVersion $gitVersion $gitBranch $sha 'gitversion'
    exit 0
}
finally {
    Pop-Location
}
