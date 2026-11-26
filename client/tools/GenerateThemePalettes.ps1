# ============================================================================
# Ant Design 主题色板生成器（AppFramework）
# 用法：powershell -ExecutionPolicy Bypass -File tools/GenerateThemePalettes.ps1
# 输出：
#   AppFramework.Resources/Themes/Basic/Colors/Colors{Family}{Mode}.xaml  （24 套）
#   AppFramework.Resources/Themes/Basic/Skin{Family}{Mode}.xaml           （24 个皮肤包装）
# 规则（AntD 扁平化派生）：
#   Light 模式：hover 提亮 25%、active 压暗 20%、Strong 压暗 45%（浅底文字色）、
#               Bg 提亮 92%/BgHover 80%、Border 65%/BorderHover 50%
#   Dark/DeepDark 模式：基色提亮 10%（按对比度审计收敛，保证 OnPrimary 白字 ≥4.5），
#               hover +15%、active -15%、Strong +30%；Bg/Border 向容器色混合（85%/72%/55%/35%）
#   OnPrimaryTextColor：白字对比度 >= 4.5 用白字，否则种子迭代加深至达标（黄/橙/薄荷/青/部分紫红家族）
#   中性色按模式固定（Light/Dark/DeepDark 三套）
#   Bg 是壳层底色（标题栏/侧栏/底栏），Region 是内容浮层卡底色，两者必须拉开层级：
#   Light 用 #F5F5F5 / #FFFFFF；Dark 用 #0A0A0A / #1F1F1F；DeepDark 用 #000000 / #141414。
#   Region 不能抬高：页内（PageHeaderBorderStyle、各类面板）一律以 Region 为面底色，抬高会让页头与页内容异色
#   节点/分类语义色板（Node* 9 键）：GraphEditor 节点标题条 + DeviceHome 分类顶栏 + 输出排序徽标；
#   Light 深底白字、Dark/DeepDark 亮底深字，标题文字对比均 >= 4.5；
#   色相刻意避开状态灯四色（绿/红/黄/灰），保证 10px 状态灯在任意分区底色上只靠色相就能分辨，
#   不需要给灯加描边（描边会在灯与标题条之间留一圈间隙，观感差）
#   Overlay* 2 键：实底控件 hover 提亮 / 按下加深通用叠加层（三模式统一）
# 注：生成后可手工微调个别色值；结构与键名不要改动（键契约见 tools/hc-theme-contract.md）
# ============================================================================
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$colorsDir = Join-Path $root 'AppFramework.Resources\Themes\Basic\Colors'
$skinDir = Join-Path $root 'AppFramework.Resources\Themes\Basic'

function ToRgb([string]$hex) {
    $h = $hex.TrimStart('#')
    if ($h.Length -eq 8) { $h = $h.Substring(2) }
    return @([Convert]::ToInt32($h.Substring(0, 2), 16), [Convert]::ToInt32($h.Substring(2, 2), 16), [Convert]::ToInt32($h.Substring(4, 2), 16))
}
function ToHex([double]$r, [double]$g, [double]$b) {
    return ('#{0:X2}{1:X2}{2:X2}' -f [int][Math]::Round($r), [int][Math]::Round($g), [int][Math]::Round($b))
}
function Mix([string]$c1, [string]$c2, [double]$t) {
    $a = ToRgb $c1; $b = ToRgb $c2
    return ToHex ($a[0] * (1 - $t) + $b[0] * $t) ($a[1] * (1 - $t) + $b[1] * $t) ($a[2] * (1 - $t) + $b[2] * $t)
}
function Lum([string]$hex) {
    $rgb = ToRgb $hex
    $weights = @(0.2126, 0.7152, 0.0722)
    $sum = 0.0
    for ($i = 0; $i -lt 3; $i++) {
        $c = $rgb[$i] / 255.0
        if ($c -le 0.03928) { $c = $c / 12.92 } else { $c = [Math]::Pow(($c + 0.055) / 1.055, 2.4) }
        $sum += $weights[$i] * $c
    }
    return $sum
}
function Contrast([string]$c1, [string]$c2) {
    $l1 = Lum $c1; $l2 = Lum $c2
    if ($l1 -lt $l2) { $t = $l1; $l1 = $l2; $l2 = $t }
    return ($l1 + 0.05) / ($l2 + 0.05)
}
function Lighten([string]$c, [double]$t) { return Mix $c '#FFFFFF' $t }
function Darken([string]$c, [double]$t) { return Mix $c '#000000' $t }

# 主色种子表（对比度审计微调：Blue/Lavender/CoralRed 调深以保证白字 OnPrimary ≥4.5）
$families = [ordered]@{
    Blue        = '#125FD8'
    Violet      = '#722ED1'
    Lavender    = '#7A46B8'
    MintGreen   = '#31C48D'
    LemonYellow = '#F7CE00'
    CoralRed    = '#BB353A'
    Orange      = '#FA8C16'
    Cyan        = '#13C2C2'
}
$modes = @('Light', 'Dark', 'DeepDark')

# 状态色（Light 模式基准；Dark/DeepDark 由基色提亮生成）
$statusLight = [ordered]@{
    Success = @('#52C41A', '#F6FFED', '#237804')
    Warning = @('#FAAD14', '#FFFBE6', '#874D00')
    Danger  = @('#FF4D4F', '#FFF2F0', '#CF1322')
    Info    = @('#1677FF', '#E6F4FF', '#0958D9')
}
$statusTextDark = @{ Success = '#95DE64'; Warning = '#FFD666'; Danger = '#FFA39E'; Info = '#85A5FF' }

# 节点/分类语义色板（三模式字面值：Light / Dark / DeepDark）
# 用途：GraphEditor 节点标题条（Source/InputAdapter/Algorithm/Correction/Output/Persistence/默认）、
#        DeviceHome 设备分类顶栏、输出排序徽标（黄底深紫字胶囊，跨模式固定）
# 色相分配（全部避开状态灯四色）：中性=低饱和蓝灰 205°｜数据源=蓝 212°｜滤波=靓蓝 231°｜
#        算法=紫 274°｜校正=棕 24°｜输出=洋红 337°｜持久化=青 189°。
# 状态灯为 Success 绿 / Danger 红 / Warning 黄 / 三级文字灰，标题条不再使用任何一色，
# 因此灯无需描边（旧方案的白圈描边在灯与标题条之间留间隙，已弃用）。
$nodePalette = [ordered]@{
    NodeNeutralColor      = @('#4F5D68', '#8CA0AD', '#A3B5C0')
    NodeSourceColor       = @('#1565C0', '#5B9BD5', '#7FB3E0')
    NodeInputAdapterColor = @('#3D5AFE', '#7B93FF', '#9DAFFF')
    NodeAlgorithmColor    = @('#6A3FC4', '#9B72E8', '#B18FF0')
    NodeCorrectionColor   = @('#8A5A44', '#B98A73', '#CBA391')
    NodeOutputColor       = @('#B02A5B', '#D96A94', '#E68FAE')
    NodePersistenceColor  = @('#0B7A87', '#3BA8B8', '#5CBECC')
    NodeBadgeColor        = @('#FFC107', '#FFC107', '#FFC107')
    NodeBadgeTextColor    = @('#4A148C', '#4A148C', '#4A148C')
}

# 中性色（按模式）
$neutral = @{
    Light     = @{ Text = '#1F1F1F'; Text2 = '#595959'; Text3 = '#8C8C8C'; Text4 = '#BFBFBF'; Border = '#D0D0D0'; Border2 = '#E8E8E8';
        Bg = '#F5F5F5'; Region = '#FFFFFF'; Region2 = '#FAFAFA'; Region3 = '#FFFFFF'; Split = '#F0F0F0'; Elevated = '#FFFFFF';
        Default = '#FFFFFF'; Default2 = '#F5F5F5'; Mask = '#73000000'; Opacity = '#40000000'; Blur = '0x99FFFFFF';
        Fill2 = '#0F000000'; Fill3 = '#0A000000'; Fill4 = '#05000000'; Reverse = '#FFFFFF'; Container = '#FFFFFF'; Shadow = '#26000000' }
    Dark      = @{ Text = '#E6E6E6'; Text2 = '#A6A6A6'; Text3 = '#737373'; Text4 = '#4A4A4A'; Border = '#424242'; Border2 = '#333333';
        Bg = '#0A0A0A'; Region = '#1F1F1F'; Region2 = '#262626'; Region3 = '#2A2A2A'; Split = '#303030'; Elevated = '#262626';
        Default = '#1F1F1F'; Default2 = '#2A2A2A'; Mask = '#B3000000'; Opacity = '#66000000'; Blur = '0x99141414';
        Fill2 = '#14FFFFFF'; Fill3 = '#0FFFFFFF'; Fill4 = '#0AFFFFFF'; Reverse = '#1F1F1F'; Container = '#1F1F1F'; Shadow = '#40000000' }
    DeepDark  = @{ Text = '#EBEBEB'; Text2 = '#ADADAD'; Text3 = '#7A7A7A'; Text4 = '#474747'; Border = '#3A3A3A'; Border2 = '#2A2A2A';
        Bg = '#000000'; Region = '#141414'; Region2 = '#1A1A1A'; Region3 = '#1F1F1F'; Split = '#262626'; Elevated = '#1F1F1F';
        Default = '#141414'; Default2 = '#1F1F1F'; Mask = '#CC000000'; Opacity = '#73000000'; Blur = '0x990A0A0A';
        Fill2 = '#14FFFFFF'; Fill3 = '#0FFFFFFF'; Fill4 = '#0AFFFFFF'; Reverse = '#141414'; Container = '#141414'; Shadow = '#59000000' }
}

# 不写 BOM：与仓库「源文件统一 UTF-8 无 BOM」约定一致（.ps1/.sln/.iss 除外）。
# 若改回 $true，本脚本生成的 48 个 Colors*/Skin*.xaml 会重新带上 BOM。
$utf8 = New-Object System.Text.UTF8Encoding $false
$report = @()

foreach ($family in $families.Keys) {
    $seed = $families[$family]
    foreach ($mode in $modes) {
        $n = $neutral[$mode]

        # ---- 主色 ramp ----
        if ($mode -eq 'Light') {
            $base = $seed
            $primaryHover = Lighten $seed 0.25
            $primaryActive = Darken $seed 0.20
            $primaryStrong = Darken $seed 0.45
            $primaryBg = Lighten $seed 0.92
            $primaryBgHover = Lighten $seed 0.80
            $primaryBorder = Lighten $seed 0.65
            $primaryBorderHover = Lighten $seed 0.50
            $lightPrimary = Lighten $seed 0.90
        }
        else {
            $base = if ($mode -eq 'Dark') { Lighten $seed 0.10 } else { Lighten $seed 0.10 }
            $primaryHover = Lighten $base 0.15
            $primaryActive = Darken $base 0.15
            $primaryStrong = Lighten $base 0.30
            $primaryBg = Mix $base $n.Container 0.85
            $primaryBgHover = Mix $base $n.Container 0.72
            $primaryBorder = Mix $base $n.Container 0.55
            $primaryBorderHover = Mix $base $n.Container 0.35
            $lightPrimary = $primaryBg
        }
        $darkPrimary = $primaryActive

        # ---- OnPrimary 文字（白字对比 >= 4.5 用白，否则种子迭代加深至达标）----
        $onPrimary = '#FFFFFF'
        if ((Contrast '#FFFFFF' $base) -lt 4.5) {
            for ($t = 0.72; $t -le 0.96; $t += 0.04) {
                $cand = Darken $seed $t
                if ((Contrast $cand $base) -ge 4.5) { $onPrimary = $cand; break }
            }
            if ($onPrimary -eq '#FFFFFF') { $onPrimary = Darken $seed 0.96 }
        }

        # ---- 状态色 ----
        if ($mode -eq 'Light') {
            $success = $statusLight.Success[0]; $successTint = $statusLight.Success[1]; $successText = $statusLight.Success[2]
            $warning = $statusLight.Warning[0]; $warningTint = $statusLight.Warning[1]; $warningText = $statusLight.Warning[2]
            $danger = $statusLight.Danger[0]; $dangerTint = $statusLight.Danger[1]; $dangerText = $statusLight.Danger[2]
            $info = $statusLight.Info[0]; $infoTint = $statusLight.Info[1]; $infoText = $statusLight.Info[2]
        }
        else {
            $success = if ($mode -eq 'Dark') { '#73D13D' } else { '#73D13D' }
            $warning = '#FFC53D'
            $danger = '#FF7875'
            $info = '#4096FF'
            $successTint = Mix $success $n.Container 0.85
            $warningTint = Mix $warning $n.Container 0.85
            $dangerTint = Mix $danger $n.Container 0.85
            $infoTint = Mix $info $n.Container 0.85
            $successText = $statusTextDark.Success; $warningText = $statusTextDark.Warning
            $dangerText = $statusTextDark.Danger; $infoText = $statusTextDark.Info
        }

        $accent = Darken $seed 0.35
        $accentDark = Darken $seed 0.50

        $vals = [ordered]@{
            LightPrimaryColor      = $lightPrimary
            PrimaryColor           = $base
            DarkPrimaryColor       = $darkPrimary
            PrimaryHoverColor      = $primaryHover
            PrimaryActiveColor     = $primaryActive
            PrimaryStrongColor     = $primaryStrong
            PrimaryBgColor         = $primaryBg
            PrimaryBgHoverColor    = $primaryBgHover
            PrimaryBorderColor     = $primaryBorder
            PrimaryBorderHoverColor = $primaryBorderHover
            LightDangerColor       = $dangerTint
            DangerColor            = $danger
            DarkDangerColor        = $dangerText
            ErrorBgColor           = $dangerTint
            LightWarningColor      = $warningTint
            WarningColor           = $warning
            DarkWarningColor       = $warningText
            WarningBgColor         = $warningTint
            LightInfoColor         = $infoTint
            InfoColor              = $info
            DarkInfoColor          = $infoText
            InfoBgColor            = $infoTint
            LightSuccessColor      = $successTint
            SuccessColor           = $success
            DarkSuccessColor       = $successText
            SuccessBgColor         = $successTint
            PrimaryTextColor       = $n.Text
            SecondaryTextColor     = $n.Text2
            ThirdlyTextColor       = $n.Text3
            TextQuaternaryColor    = $n.Text4
            ReverseTextColor       = $n.Reverse
            TextIconColor          = $onPrimary
            BorderColor            = $n.Border
            SecondaryBorderColor   = $n.Border2
            BackgroundColor        = $n.Bg
            RegionColor            = $n.Region
            SecondaryRegionColor   = $n.Region2
            ThirdlyRegionColor     = $n.Region3
            TitleColor             = $base
            SecondaryTitleColor    = $base
            DefaultColor           = $n.Default
            DarkDefaultColor       = $n.Default2
            AccentColor            = $accent
            DarkAccentColor        = $accentDark
            DarkMaskColor          = $n.Mask
            DarkOpacityColor       = $n.Opacity
            FillSecondaryColor     = $n.Fill2
            FillTertiaryColor      = $n.Fill3
            FillQuaternaryColor    = $n.Fill4
            SplitColor             = $n.Split
            ElevatedColor          = $n.Elevated
            OnPrimaryTextColor     = $onPrimary
            # 面内阴影颜色（EffectShadow/EffectShadowSoft）：浅色=黑影；暗色反转为白发光，否则深色背景上看不见投影
            ShadowColor            = if ($mode -eq 'Light') { $n.Shadow } elseif ($mode -eq 'Dark') { '#66FFFFFF' } else { '#80FFFFFF' }
            # 窗口外发光阴影颜色：与 ShadowColor 同口径（AntBrushes EffectShadowWindow）
            WindowShadowColor      = if ($mode -eq 'Light') { $n.Shadow } elseif ($mode -eq 'Dark') { '#66FFFFFF' } else { '#80FFFFFF' }
        }

        # ---- 节点/分类语义色板（按模式取字面值） ----
        $nodeIdx = switch ($mode) { 'Light' { 0 } 'Dark' { 1 } default { 2 } }
        foreach ($nk in $nodePalette.Keys) {
            $vals[$nk] = $nodePalette[$nk][$nodeIdx]
        }

        # ---- 通用叠加层（实底控件 hover 提亮 / 按下加深；作用于任意底色，三模式统一） ----
        $vals['OverlayLightColor'] = '#26FFFFFF'
        $vals['OverlayDarkColor'] = '#26000000'

        # ---- 写 Colors 文件 ----
        $sb = New-Object System.Text.StringBuilder
        [void]$sb.AppendLine('<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"')
        [void]$sb.AppendLine('                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"')
        [void]$sb.AppendLine('                    xmlns:system="clr-namespace:System;assembly=mscorlib">')
        [void]$sb.AppendLine('')
        [void]$sb.AppendLine("    <!-- Ant Design 色板：$family · $mode（生成器 tools/GenerateThemePalettes.ps1；键契约见 tools/hc-theme-contract.md） -->")
        [void]$sb.AppendLine('')
        foreach ($k in $vals.Keys) {
            [void]$sb.AppendLine("    <Color x:Key=""$k"">$($vals[$k])</Color>")
        }
        [void]$sb.AppendLine('')
        [void]$sb.AppendLine("    <system:UInt32 x:Key=""BlurGradientValue"">$($n.Blur)</system:UInt32>")
        [void]$sb.AppendLine('</ResourceDictionary>')
        [System.IO.File]::WriteAllText((Join-Path $colorsDir "Colors$family$mode.xaml"), $sb.ToString(), $utf8)

        # ---- 写 Skin 皮肤包装 ----
        $sb2 = New-Object System.Text.StringBuilder
        [void]$sb2.AppendLine('<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"')
        [void]$sb2.AppendLine('                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">')
        [void]$sb2.AppendLine("    <!-- 主题皮肤：$family · $mode（仅合并对应色板；全部画刷统一定义于 AppFramework.UI/Themes/AntBrushes.xaml） -->")
        [void]$sb2.AppendLine('    <ResourceDictionary.MergedDictionaries>')
        [void]$sb2.AppendLine("        <ResourceDictionary Source=""pack://application:,,,/AppFramework.Resources;component/Themes/Basic/Colors/Colors$family$mode.xaml""/>")
        [void]$sb2.AppendLine('    </ResourceDictionary.MergedDictionaries>')
        [void]$sb2.AppendLine('</ResourceDictionary>')
        [System.IO.File]::WriteAllText((Join-Path $skinDir "Skin$family$mode.xaml"), $sb2.ToString(), $utf8)

        # ---- 对比度报告 ----
        $report += [pscustomobject]@{
            Theme          = "$family$mode"
            '正文/容器'     = ('{0:N2}' -f (Contrast $n.Text $n.Region))
            '次要/容器'     = ('{0:N2}' -f (Contrast $n.Text2 $n.Region))
            '三级/容器'     = ('{0:N2}' -f (Contrast $n.Text3 $n.Region))
            'OnPrimary'     = ('{0:N2}' -f (Contrast $onPrimary $base))
            '边框/容器'     = ('{0:N2}' -f (Contrast $n.Border $n.Region))
            '状态文字/底色' = ('{0:N2}' -f ([Math]::Min([Math]::Min((Contrast $successText $successTint), (Contrast $warningText $warningTint)), [Math]::Min((Contrast $dangerText $dangerTint), (Contrast $infoText $infoTint)))))
        }
    }
}

Write-Host "已生成 24 套 Colors + 24 个 Skin 包装。对比度报告（阈值：正文/次要 ≥4.5，三级 ≥3.0，OnPrimary ≥4.5，边框 ≥1.5，状态文字/底色 ≥4.5）："
$report | Format-Table -AutoSize
