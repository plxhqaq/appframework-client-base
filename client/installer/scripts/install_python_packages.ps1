# ============================================================================
#  ST-16 Python 离线包顺序安装脚本（安装器 [Run] 调用）
#  用法：powershell -NoProfile -ExecutionPolicy Bypass -File install_python_packages.ps1 `
#            -PackagesDir <whl 所在目录> [-StatusFile <状态输出文件>] `
#            [-MediaOrderFile <media/media-order.json> -MediaKey <媒体组件键>]
#  职责：在已安装的 Python 解释器上，按依赖顺序离线 pip 安装 whl，全部 --no-index，
#        逐包校验退出码，任一失败即中断（不留半装状态）；收尾以隔离模式 import 自检。
#        结果写入 -StatusFile（OK / FAIL:<原因>），供安装器读取告警。
#  顺序（依赖前置，§6）：joblib → narwhals → numpy → scipy → threadpoolctl → scikit_learn。
#        事实源为媒体顺序清单（af-media-order/1 的 packageOrder，打包时由 pack-media 从
#        包安装顺序.txt 固化进 af-media.json）；缺清单回退下方内置固定序。
# ============================================================================
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PackagesDir,
    [string]$StatusFile,
    [string]$MediaOrderFile,
    [string]$MediaKey
)

$ErrorActionPreference = 'Stop'

# 内置兜底顺序（无媒体顺序清单或清单未声明 packageOrder 时使用）
$DefaultOrder = @(
    'joblib',
    'narwhals',
    'numpy',
    'scipy',
    'threadpoolctl',
    'scikit_learn'
)

function Write-Status([string]$content) {
    if ($StatusFile) {
        try { Set-Content -Path $StatusFile -Value $content -Encoding UTF8 -NoNewline } catch { }
    }
}

function Resolve-Python {
    # 优先 PATH 中的 python（PrependPath=1 已生效），回退常见安装目录/注册表
    $cmd = Get-Command python.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $candidates = @(
        'C:\Python313\python.exe',
        "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe"
    )
    foreach ($c in $candidates) { if (Test-Path $c) { return (Resolve-Path $c).Path } }
    # 注册表 InstallPath（全用户安装写入）
    foreach ($hive in 'HKLM:\SOFTWARE\Python\PythonCore\3.13\InstallPath',
                      'HKLM:\SOFTWARE\WOW6432Node\Python\PythonCore\3.13\InstallPath') {
        try {
            $ip = (Get-ItemProperty -Path $hive -ErrorAction Stop).'(default)'
            if ($ip -and (Test-Path (Join-Path $ip 'python.exe'))) { return (Join-Path $ip 'python.exe') }
        } catch { }
    }
    throw '未找到可用的 python.exe（Python 运行环境可能未安装成功）'
}

function Get-PackageList {
    # 只信媒体顺序清单（af-media-order/1，安装器在合成完整包场景传入）：按 $MediaKey 找条目的 packageOrder 前缀序列。
    # 目录里的 包安装顺序.txt 已降级为人类备注（其内容在 pack-media 打包时被固化进 af-media.json 的 packageOrder）。
    if ($MediaOrderFile -and $MediaKey -and (Test-Path -LiteralPath $MediaOrderFile)) {
        try {
            $doc = Get-Content -LiteralPath $MediaOrderFile -Raw -Encoding UTF8 | ConvertFrom-Json
            $entry = @($doc.entries | Where-Object { $_.mediaKey -eq $MediaKey }) | Select-Object -First 1
            if ($entry) {
                $order = @($entry.packageOrder | Where-Object { $_ })
                if ($order.Count -gt 0) { return $order }
            }
        } catch {
            Write-Host "媒体顺序清单不可用（回退内置固定序）：$($_.Exception.Message)"
        }
    }
    return $DefaultOrder
}

function Install-OneWhl([string]$pythonExe, [string]$namePrefix) {
    # 在该前缀下挑选匹配当前解释器的 whl（cp313/win_amd64 优先，回退 py3-none-any / 任意）
    $whls = Get-ChildItem -Path $PackagesDir -Filter "$namePrefix*.whl" -ErrorAction SilentlyContinue
    if (-not $whls) {
        # scikit_learn 可能命名 sklearn*
        $whls = Get-ChildItem -Path $PackagesDir -Filter "*.whl" -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -match "^$($namePrefix -replace '_','[_-]?')" }
    }
    if (-not $whls) { throw "未找到 '$namePrefix' 对应的 whl 文件（目录：$PackagesDir）" }
    $whl = ($whls | Sort-Object Length -Descending | Select-Object -First 1).FullName
    Write-Host ">> pip install $([IO.Path]::GetFileName($whl))"
    & $pythonExe -m pip install --no-index --find-links="$PackagesDir" "$whl"
    if ($LASTEXITCODE -ne 0) { throw "pip 安装失败（exit=$LASTEXITCODE）：$([IO.Path]::GetFileName($whl))" }
}

$log = $null
try {
    if (-not (Test-Path $PackagesDir)) { throw "包目录不存在：$PackagesDir" }
    $pythonExe = Resolve-Python
    Write-Host "解释器：$pythonExe"
    & $pythonExe --version

    # 升级 pip 自身（离线：仅当本地有 pip wheel 才生效，失败不阻断）
    & $pythonExe -m pip install --no-index --find-links="$PackagesDir" --upgrade pip 2>$null

    foreach ($pkg in (Get-PackageList)) {
        Install-OneWhl $pythonExe $pkg
    }

    # 收尾自检：以 -E 模拟运行时调用（忽略 PYTHONPATH/PYTHONHOME），确保 numpy/sklearn 可导入。
    # 不能用 -I：-I 等价于 -E -s，-s 会屏蔽 user site-packages，而 pip --user 装的包正在那里，
    # 用 -I 自检会把“已装好”误报为失败（或与运行时口径不一致）。
    Write-Host '>> import 自检（-E）'
    & $pythonExe -E -c "import numpy, sklearn; print('numpy', numpy.__version__, 'sklearn', sklearn.__version__)"
    if ($LASTEXITCODE -ne 0) { throw "import 自检失败（exit=$LASTEXITCODE）" }

    Write-Host 'Python 离线包全部安装并自检通过'
    Write-Status 'OK'
    exit 0
}
catch {
    Write-Host "错误：$($_.Exception.Message)"
    Write-Status ("FAIL:" + $_.Exception.Message)
    exit 1
}
