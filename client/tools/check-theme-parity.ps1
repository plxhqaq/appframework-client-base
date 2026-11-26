# ============================================================================
#  24 套主题皮肤静态一致性校验（执行计划 H3 的"无需 GUI"部分）
#  用法：powershell -ExecutionPolicy Bypass -File tools/check-theme-parity.ps1
#
#  为什么需要它（H3 的真实风险不在观感，在"键对不对得上"）：
#  全部画刷集中在 AppFramework.UI/Themes/AntBrushes.xaml，其色值一律
#  Color="{DynamicResource XxxColor}" 指向皮肤槽位（MergedDictionaries[0]）
#  的 Colors{Family}{Mode}.xaml。这套结构是"同名覆盖 HC 令牌"的机制，
#  一旦某套色板少一个键、或多一个没人消费的键，后果是：
#    · 缺键 → 该主题下画刷取到空值（控件无色/运行期找不到资源），
#      而且只在切到那一套主题时才暴露 —— 24 套 × 全控件的矩阵，人工点验必然漏。
#    · 死键 → 生成器与色板漂移，下次改色板时误以为还有人消费。
#  本脚本把这三件事变成编译期就能跑的确定性断言：
#    ① 结构对齐：ThemeTypes 成员 ↔ Skin*.xaml ↔ Colors*.xaml 三者一一对应（各 24）。
#    ② 键完备性：AntBrushes（及任何被扫描 xaml）DynamicResource 引用的 *Color 键，
#       必须在**每一套**色板里都有定义；顺带查出"只在浅色里定义"这类漏网。
#    ③ 集合一致：24 套色板的 Color 键集合必须完全相同（不多不少）。
#  报告级（不阻断，按 A9"先只报告"的约定）：
#    ④ 死键清单：色板里定义了但没有任何 xaml 引用的 Color 键。
#    ⑤ HC 内部键残留：BasedOn / Style= 指向"本仓库未定义"的键
#       —— 即仍耦合在 HandyControl 内部样式键上的位置（H3 待收敛面，报告级）。
#
#  退出码：0 = 阻断项全部通过；1 = 有阻断项失败（CI 里当失败处理）。
# ============================================================================
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot          # client/
$themesDir = Join-Path $root 'AppFramework.Resources\Themes\Basic'
$colorsDir = Join-Path $themesDir 'Colors'
$brushesFile = Join-Path $root 'AppFramework.UI\Themes\AntBrushes.xaml'
$themeTypesFile = Join-Path $root 'AppFramework.Core\Config\Model\Base\ThemeTypes.cs'
$appXaml = Join-Path $root 'AppFramework\App.xaml'

$fail = 0
function Fail([string]$message) {
    $script:fail++
    Write-Host "  [FAIL] $message"
}
function Info([string]$message) { Write-Host "  [ok]   $message" }

# 不由本仓库 xaml 消费、但被 HandyControl 自己的画刷消费的契约键
# （见 tools/hc-theme-contract.md：hc 原版 TitleBrush 为 LinearGradientBrush，其 GradientStop
#  动态引用 TitleColor / SecondaryTitleColor；本项目按 A7 决策保留 hc 原版渐变、不重定义，
#  故这两个键在“无本地引用”名单里属正常，不是死键）。
$hcSideConsumed = @('TitleColor', 'SecondaryTitleColor')

# ---------- 解析辅助（只看 xaml 文本，不加载程序集：避免锁住 bin/ 输出） ----------
function Read-Text([string]$path) { Get-Content -Path $path -Raw -Encoding UTF8 }

# 色板里的 Color 键（含 8 位 ARGB；ThemeContrastAudit 的正则只收 6 位，这里不收窄）
function Get-ColorKeys([string]$text) {
    $keys = New-Object System.Collections.Generic.HashSet[string]
    foreach ($m in [regex]::Matches($text, '<Color\s+x:Key="([^"]+)"')) { [void]$keys.Add($m.Groups[1].Value) }
    return $keys
}

# 引用 *Color 的 DynamicResource/StaticResource 键（消费端）
function Get-ColorRefs([string]$text) {
    $keys = New-Object System.Collections.Generic.HashSet[string]
    foreach ($m in [regex]::Matches($text, '\{(?:Dynamic|Static)Resource\s+([A-Za-z0-9_]*Color)\s*\}')) {
        [void]$keys.Add($m.Groups[1].Value)
    }
    return $keys
}

Write-Host '=== 主题皮肤一致性校验（H3） ==='

# ---------- ① 结构对齐 ----------
Write-Host '-- ① 结构对齐：ThemeTypes ↔ Skin ↔ Colors'
if (-not (Test-Path $themeTypesFile)) { Fail "找不到 $themeTypesFile" }
# 逐行匹配（不用 -Raw + Multiline：CRLF 文件里行尾的 `\r` 会让 $ 锚点失效，曾经整批误报）
$themeTypes = @((Get-Content -Path $themeTypesFile -Encoding UTF8) |
    ForEach-Object { if ($_ -match '^\s*([A-Za-z0-9]+)\s*=\s*\d+\s*,?\s*$') { $Matches[1] } })
$skins = @(Get-ChildItem (Join-Path $themesDir 'Skin*.xaml') | ForEach-Object { $_.BaseName -replace '^Skin', '' })
$colorsFiles = @(Get-ChildItem (Join-Path $colorsDir 'Colors*.xaml') | ForEach-Object { $_.BaseName -replace '^Colors', '' })

Write-Host ("  ThemeTypes={0}  Skin={1}  Colors={2}" -f $themeTypes.Count, $skins.Count, $colorsFiles.Count)
if ($themeTypes.Count -ne 24) { Fail "ThemeTypes 应为 24 个成员，实得 $($themeTypes.Count)" }
if ($skins.Count -ne 24) { Fail "Skin*.xaml 应为 24 个，实得 $($skins.Count)" }
if ($colorsFiles.Count -ne 24) { Fail "Colors*.xaml 应为 24 个，实得 $($colorsFiles.Count)" }

foreach ($t in $themeTypes) {
    if ($skins -notcontains $t) { Fail "主题 $t 在 ThemeTypes 里声明，但缺 Skin$t.xaml" }
    if ($colorsFiles -notcontains $t) { Fail "主题 $t 在 ThemeTypes 里声明，但缺 Colors$t.xaml" }
}
foreach ($s in $skins) {
    if ($themeTypes -notcontains $s) { Fail "Skin$s.xaml 存在，但 ThemeTypes 里没有 $s（切不到、也永不清理）" }
}
foreach ($c in $colorsFiles) {
    if ($skins -notcontains $c) { Fail "Colors$c.xaml 存在但没有对应 Skin$c.xaml（色板成孤儿）" }
}
if ($fail -eq 0) { Info 'ThemeTypes / Skin / Colors 三者一一对应，各 24' }

# 每个 Skin 必须只合并同名 Colors（合并错对象 = 切到 A 主题显示 B 的色）
foreach ($s in $skins) {
    $text = Read-Text (Join-Path $themesDir "Skin$s.xaml")
    if ($text -notmatch "Colors$s\.xaml") { Fail "Skin$s.xaml 未合并 Colors$s.xaml（皮肤与色板错配）" }
    if ($text -match 'Colors(?!' + [regex]::Escape($s) + '\.xaml")[A-Za-z0-9]+\.xaml') {
        Fail "Skin$s.xaml 里出现了非 Colors$s.xaml 的色板引用"
    }
}

# App.xaml 的皮肤槽位不变式：MergedDictionaries[0] 必须是某个 Skin*.xaml
$appText = Read-Text $appXaml
$firstDict = [regex]::Match($appText, '<ResourceDictionary\s+Source="([^"]+)"').Groups[1].Value
if ($firstDict -notmatch '/Themes/Basic/Skin[A-Za-z0-9]+\.xaml') {
    Fail "App.xaml 第一个合并字典应是主题皮肤（Skin*.xaml），实得：$firstDict"
} else {
    Info "App.xaml 皮肤槽位为 $firstDict"
}

# ---------- ② 键完备性：消费端引用的每个 Color 键都要在每套色板里存在 ----------
Write-Host '-- ② 键完备性：被引用的 Color 键必须在 24 套色板中全部定义'
$palettes = @{}
foreach ($c in $colorsFiles) { $palettes[$c] = Get-ColorKeys (Read-Text (Join-Path $colorsDir "Colors$c.xaml")) }

# 消费端 = AntBrushes（唯一的画刷源）+ 全部自研样式/视图中直接引用 *Color 的地方。
# 排除：皮肤/色板自身（被检查对象）与 installer/ 下的 bootstrapper 应用——
# 它是独立 WPF 程序、自带 Brand.xaml 品牌色板，不参与 24 套主题体系。
$clientXaml = @(Get-ChildItem -Path $root -Recurse -Filter *.xaml |
    Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and
                   $_.FullName -notmatch '\\Themes\\Basic\\' -and
                   $_.FullName -notmatch '\\installer\\' })
$consumed = New-Object System.Collections.Generic.HashSet[string]
$directColorUse = @()
foreach ($f in $clientXaml) {
    $refs = Get-ColorRefs (Read-Text $f.FullName)
    foreach ($k in $refs) {
        [void]$consumed.Add($k)
        # 规范：禁止视图/控件直接引用 Color 键构造画刷，一律走 AntBrushes 的语义画刷。
        # AntBrushes 自身与 hc-theme-contract 里列的桥接不算违规，这里只登记"谁在用"。
        if ($f.FullName -ne $brushesFile) {
            $directColorUse += [pscustomobject]@{ File = $f.FullName.Substring($root.Length + 1); Key = $k }
        }
    }
}
Write-Host ("  被引用的 Color 键 {0} 个（其中 AntBrushes 之外直接引用 {1} 处）" -f $consumed.Count, $directColorUse.Count)

foreach ($k in ($consumed | Sort-Object)) {
    foreach ($c in $colorsFiles) {
        if (-not $palettes[$c].Contains($k)) { Fail "键 $k 被引用，但色板 Colors$c.xaml 里没有定义" }
    }
}

# ---------- ③ 集合一致：24 套色板的键集合必须完全相同 ----------
Write-Host '-- ③ 集合一致：24 套色板键集合两两相同'
$reference = $colorsFiles | Sort-Object | Select-Object -First 1
foreach ($c in $colorsFiles) {
    $missing = @($palettes[$reference] | Where-Object { -not $palettes[$c].Contains($_) })
    $extra = @($palettes[$c] | Where-Object { -not $palettes[$reference].Contains($_) })
    if ($missing.Count -gt 0) { Fail "Colors$c.xaml 相比 $reference 缺键：$($missing -join ', ')" }
    if ($extra.Count -gt 0) { Fail "Colors$c.xaml 相比 $reference 多键：$($extra -join ', ')" }
}
if ($fail -eq 0) { Info "24 套色板键集合一致（基准 Colors$reference.xaml，$($palettes[$reference].Count) 个 Color 键）" }

# ---------- ④ 报告：死键（定义了却无人引用） ----------
Write-Host '-- ④ 报告：无人消费的 Color 键（不阻断）'
$dead = @($palettes[$reference] | Where-Object { -not $consumed.Contains($_) -and $hcSideConsumed -notcontains $_ } | Sort-Object)
if ($dead.Count -eq 0) { Write-Host '  无死键（TitleColor/SecondaryTitleColor 由 hc 原版 TitleBrush 渐变消费，已按契约豁免）' }
else { Write-Host ("  死键 {0} 个：{1}" -f $dead.Count, ($dead -join ', ')) }

# ④-b 规范提醒：AntBrushes 之外直接引用 Color 键（应改成语义画刷）
if ($directColorUse.Count -gt 0) {
    Write-Host ("  [warn] AntBrushes 之外直接引用 Color 键 {0} 处（规范应一律走语义画刷）：" -f $directColorUse.Count)
    $directColorUse | Group-Object File | Sort-Object Count -Descending | ForEach-Object {
        Write-Host ("    {0}  ({1} 处)" -f $_.Name, $_.Count)
    }
}

# ---------- ⑤ 报告：HandyControl 内部样式键残留（H3 待收敛面） ----------
Write-Host '-- ⑤ 报告：本仓库未定义、因而耦合在 HC/系统键上的样式引用（不阻断）'
$localKeys = New-Object System.Collections.Generic.HashSet[string]
foreach ($f in $clientXaml) {
    foreach ($m in [regex]::Matches((Read-Text $f.FullName), 'x:Key="([^"]+)"')) { [void]$localKeys.Add($m.Groups[1].Value) }
}
$styleRefs = @()
foreach ($f in $clientXaml) {
    $text = Read-Text $f.FullName
    $rel = $f.FullName.Substring($root.Length + 1)
    # 两类耦合方式都要看：继承（BasedOn）与直接挂上（Style=）。
    # 只查 BasedOn 会漏掉一批——后者同样把本仓库样式的视觉基线交给 HC。
    foreach ($m in [regex]::Matches($text, 'BasedOn="\{(?:Static|Dynamic)Resource\s+([^}]+?)\s*\}"')) {
        $styleRefs += [pscustomobject]@{ File = $rel; Kind = 'BasedOn'; Key = $m.Groups[1].Value }
    }
    foreach ($m in [regex]::Matches($text, '\bStyle="\{(?:Static|Dynamic)Resource\s+([^}]+?)\s*\}"')) {
        $styleRefs += [pscustomobject]@{ File = $rel; Kind = 'Style'; Key = $m.Groups[1].Value }
    }
}
# 排除：本仓库已定义的键、Color/Brush 键（②/④ 已覆盖）、隐式类型键写法 {x:Type …}
$unresolved = @($styleRefs | Where-Object {
    -not $localKeys.Contains($_.Key) -and
    $_.Key -notmatch '\{x:Type' -and
    $_.Key -notmatch '(?:Color|Brush)$' } |
    Sort-Object Key, File)
if ($unresolved.Count -eq 0) { Write-Host '  样式引用全部指向本仓库自定义键（无 HC 内部键耦合）' }
else {
    Write-Host ("  仍指向外部（HC）样式键的引用 {0} 处，按键汇总：" -f $unresolved.Count)
    $unresolved | Group-Object Key | Sort-Object Count -Descending | ForEach-Object {
        $where = ($_.Group | ForEach-Object { "{0}({1})" -f $_.File, $_.Kind } | Sort-Object -Unique) -join '; '
        Write-Host ("    {0} ×{1}  ← {2}" -f $_.Name, $_.Count, $where)
    }
}

Write-Host ''
if ($fail -gt 0) {
    Write-Host "主题一致性校验失败：$fail 项（阻断）"
    exit 1
}
Write-Host '主题一致性校验通过'
exit 0
