# ============================================================================
#  脚本：transcribe-legacy-panel.ps1
#  说明：一次性工具（**不接入构建**）。从老程序 Form1.Designer.cs 机械转录
#        「整机工位面板」模板 JSON（模块嵌入资源），供 AppFramework.Rendering 的
#        LegacyWinFormsPanelCompositor 用真实 WinForms 控件离屏复刻。
#
#        几何/字体/颜色、甚至控件类型（SunnyUI 的 UIButton/UITextBox/UIComboBox/UILabel）
#        全部来自 Designer 原文；只有「运行期才填充的动态文字/颜色」由本脚本替换成占位符
#        （{SerialNumber} / {Archive} / {Level} / {Result} / {ResultForeColor} …），
#        两张自绘表格的容器由脚本内的 $tableOverride 表标成 Detail / Archive。
#
#        截图口径：老程序是 <c>control.DrawToBitmap(panel_workstation_N)</c>，所以模板尺寸
#        = 单个工位面板（631×928），不是整排工位拼起来的宽度。
#
#  用法：
#    pwsh client/tools/transcribe-legacy-panel.ps1 `
#      -DesignerPath "<老工程>\View\Form1.Designer.cs" `
#      -OutputPath   "client/AppFramework.Module.TorqueTest/Case/Templates/torque-legacy-panel.json"
# ============================================================================
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string] $DesignerPath,
    [Parameter(Mandatory = $true)][string] $OutputPath,
    [string] $PanelName = 'panel_workstation_1'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

if (-not (Test-Path -LiteralPath $DesignerPath)) {
    throw "找不到 Designer 文件：$DesignerPath"
}

$text = Get-Content -LiteralPath $DesignerPath -Raw -Encoding Default

# ---- 控件类型：this.<name> = new <Type>(); --------------------------------
$types = @{}
foreach ($m in [regex]::Matches($text, 'this\.(\w+)\s*=\s*new\s+([\w\.]+)\(\);')) {
    $types[$m.Groups[1].Value] = $m.Groups[2].Value
}

function Get-ElementKind([string] $typeName) {
    if ([string]::IsNullOrWhiteSpace($typeName)) { return 'Panel' }
    if ($typeName -like '*ZedGraphControl*') { return 'Chart' }
    # SunnyUI 控件必须一一对应：圆角/填充色/边框色/下拉箭头都是控件自绘的，
    # 换成原生 WinForms 控件画出来就不是老程序那个样子了。
    if ($typeName -like '*UILabel') { return 'UILabel' }
    if ($typeName -like '*UIButton') { return 'UIButton' }
    if ($typeName -like '*UITextBox') { return 'UITextBox' }
    if ($typeName -like '*UIComboBox') { return 'UIComboBox' }
    if ($typeName -like '*PictureBox') { return 'PictureBox' }
    if ($typeName -like '*Label') { return 'Label' }
    if ($typeName -like '*TextBox') { return 'TextBox' }
    if ($typeName -like '*Button') { return 'Button' }
    return 'Panel'
}

function ConvertTo-HexColor([string] $expr) {
    if ([string]::IsNullOrWhiteSpace($expr)) { return $null }
    $expr = $expr.Trim()
    if ($expr -match '^System\.Drawing\.Color\.(\w+)$') {
        $name = $Matches[1]
        if ($name -eq 'Transparent') { return 'Transparent' }
        $color = [System.Drawing.Color]::FromName($name)
        # 注意：不能靠 ColorTranslator.ToHtml —— 已知色名会被它原样返回（"White"）而不是 #RRGGBB
        if ($color.IsKnownColor -or $color.IsNamedColor) {
            return ('#{0:X2}{1:X2}{2:X2}' -f $color.R, $color.G, $color.B)
        }
        return $null
    }

    $bytes = @([regex]::Matches($expr, '\(byte\)\((\d+)\)') | ForEach-Object { [int]$_.Groups[1].Value })
    if ($bytes.Count -eq 3) {
        return ('#{0:X2}{1:X2}{2:X2}' -f $bytes[0], $bytes[1], $bytes[2])
    }
    if ($bytes.Count -eq 4) {
        return ('#{0:X2}{1:X2}{2:X2}' -f $bytes[1], $bytes[2], $bytes[3])
    }
    return $null
}

# ---- 逐行收集 this.<name>.<Prop> = <value>; ------------------------------
$propNames = 'Location|Size|Text|Font|ForeColor|BackColor|TextAlign|TextAlignment|BorderStyle|Visible|SizeMode|FillColor|RectColor|RadiusSides|Padding'
$props = @{}
foreach ($line in ($text -split "`r?`n")) {
    $m = [regex]::Match($line, "^\s*this\.(\w+)\.($propNames)\s*=\s*(.+);\s*$")
    if (-not $m.Success) { continue }
    $name = $m.Groups[1].Value
    if (-not $props.ContainsKey($name)) { $props[$name] = @{} }
    $props[$name][$m.Groups[2].Value] = $m.Groups[3].Value.Trim()
}

# ---- 面板子控件（Designer 的 Controls.Add 顺序）--------------------------
$children = @([regex]::Matches($text, "this\.$PanelName\.Controls\.Add\(this\.(\w+)\);") |
    ForEach-Object { $_.Groups[1].Value })

if ($children.Count -eq 0) {
    throw "在 Designer 里没找到 $PanelName 的子控件，检查 -PanelName 是否正确。"
}

$panelSize = @{ Width = 0; Height = 0 }
if ($props.ContainsKey($PanelName) -and $props[$PanelName].ContainsKey('Size')) {
    $nums = @([regex]::Matches($props[$PanelName]['Size'], '\d+') | ForEach-Object { [int]$_.Value })
    if ($nums.Count -ge 2) { $panelSize.Width = $nums[0]; $panelSize.Height = $nums[1] }
}
if ($panelSize.Width -le 0) { throw "$PanelName 未声明 Size。" }

# ---- 运行期才填充的动态文字/颜色 → 占位符（其余保持 Designer 原文）------
# 下方的手动输入/扫码框（tb_setsncode_1）不显内容：老程序该框 ShowText=false，
# 截图里也不应该出现旧序列号（序列号只出现在 Detail 表的「产品序列号」列）。
$textOverride = @{
    'tb_setsncode_1'    = ''
    'cbx_testwork_1'    = '{Archive}'
    'la_level_1'        = '{Level}'
    'la_outcome_1'      = '{Result}'
    'pbx_qrcode_show_1' = $null     # 二维码留空（不搬运旧图，避免旧 SN 的码造成误导）
}

# 老程序 RefreshCalculate 在运行期改这两个标签的颜色：
#   la_outcome：OK 绿底白字 / NG 红底白字
#   la_level  ：命中分级的 LevelShowForeColor / LevelShowBackgroundColor
$colorOverride = @{
    'la_level_1'   = @{ ForeColorHex = '{LevelForeColor}'; BackColorHex = '{LevelBackColor}' }
    'la_outcome_1' = @{ ForeColorHex = '{ResultForeColor}'; BackColorHex = '{ResultBackColor}' }
}

# 两张自绘表格的容器：老程序 RedrawingPanelUtils 往这两个 Panel 里逐格画 UILabel
$tableOverride = @{
    'panel_detail_1'  = 'Detail'
    'panel_archive_1' = 'Archive'
}

# 工位右上角的图片框：老程序 RefreshQRCode 给「当前选中工位」贴
# Properties.Resources.image_select_success（绿色√），未选中的工位才画工位识别码二维码。
# 批量导出没有工位识别码，但截图里那格恒为绿色√ → 内嵌同一张原图。
$imageOverride = @{
    'pbx_qrcode_show_1' = 'image_select_success.png'
}

$elements = @()
foreach ($name in $children) {
    $p = if ($props.ContainsKey($name)) { $props[$name] } else { @{} }
    $typeName = if ($types.ContainsKey($name)) { $types[$name] } else { '' }
    $kind = Get-ElementKind $typeName

    $x = 0; $y = 0; $w = 0; $h = 0
    if ($p.ContainsKey('Location')) {
        $nums = @([regex]::Matches($p['Location'], '-?\d+') | ForEach-Object { [int]$_.Value })
        if ($nums.Count -ge 2) { $x = $nums[0]; $y = $nums[1] }
    }
    if ($p.ContainsKey('Size')) {
        $nums = @([regex]::Matches($p['Size'], '\d+') | ForEach-Object { [int]$_.Value })
        if ($nums.Count -ge 2) { $w = $nums[0]; $h = $nums[1] }
    }

    $element = [ordered]@{
        Kind = $kind
        Name = $name
        X    = $x
        Y    = $y
        Width = $w
        Height = $h
    }

    if ($textOverride.ContainsKey($name)) {
        if ($null -ne $textOverride[$name]) { $element['Text'] = $textOverride[$name] }
    }
    elseif ($p.ContainsKey('Text')) {
        $element['Text'] = ($p['Text'].Trim().Trim('"') -replace '\\"', '"')
    }

    # 「N#测试档案」在老程序里是三个不同控件各自写死的字面量（uiLabel57/53/56），
    # 而模板只有一个 → 站号改成占位符，否则导出 2#/3# 工位时都写着「1#」。
    if ($element.Contains('Text') -and $element['Text'] -match '^\d+#测试档案$') {
        $element['Text'] = '{Station}#测试档案'
    }

    if ($p.ContainsKey('Font')) {
        $fontExpr = $p['Font']
        $fontName = [regex]::Match($fontExpr, '"([^"]+)"').Groups[1].Value
        $fontSize = [regex]::Match($fontExpr, ',\s*([\d.]+)F?\s*,').Groups[1].Value
        if ($fontName) { $element['FontFamily'] = $fontName }
        if ($fontSize) { $element['FontSize'] = [double]$fontSize }
        if ($fontExpr -match 'FontStyle\.Bold') { $element['Bold'] = $true }
    }

    if ($p.ContainsKey('ForeColor')) {
        $hex = ConvertTo-HexColor $p['ForeColor']
        if ($hex) { $element['ForeColorHex'] = $hex }
    }
    if ($p.ContainsKey('BackColor')) {
        $hex = ConvertTo-HexColor $p['BackColor']
        if ($hex) { $element['BackColorHex'] = $hex }
    }
    if ($colorOverride.ContainsKey($name)) {
        # 运行期改色的标签：Designer 里的颜色只是初始值，占位符才是真实取值
        foreach ($key in $colorOverride[$name].Keys) {
            $element[$key] = $colorOverride[$name][$key]
        }
    }
    # SunnyUI 的下拉框/输入框用 TextAlignment，UILabel 用 TextAlign，两者都是 ContentAlignment
    $alignExpr = $null
    if ($p.ContainsKey('TextAlign')) { $alignExpr = $p['TextAlign'] }
    elseif ($p.ContainsKey('TextAlignment')) { $alignExpr = $p['TextAlignment'] }

    if ($alignExpr -and $alignExpr -match 'ContentAlignment\.(\w+)') {
        $element['TextAlign'] = $Matches[1]
    }
    if ($p.ContainsKey('BorderStyle') -and $p['BorderStyle'] -match 'BorderStyle\.(\w+)') {
        $element['BorderStyle'] = $Matches[1]
    }
    if ($p.ContainsKey('FillColor')) {
        $hex = ConvertTo-HexColor $p['FillColor']
        if ($hex) { $element['FillColorHex'] = $hex }
    }
    if ($p.ContainsKey('RectColor')) {
        $hex = ConvertTo-HexColor $p['RectColor']
        if ($hex) { $element['RectColorHex'] = $hex }
    }
    if ($p.ContainsKey('RadiusSides') -and $p['RadiusSides'] -match 'UICornerRadiusSides\.(\w+)') {
        $element['RadiusSides'] = $Matches[1]
    }
    if ($p.ContainsKey('Padding')) {
        $nums = @([regex]::Matches($p['Padding'], '\d+') | ForEach-Object { [int]$_.Value })
        if ($nums.Count -eq 4) { $element['Padding'] = ($nums -join ',') }
        elseif ($nums.Count -eq 1) { $element['Padding'] = "$($nums[0])" }
    }
    if ($tableOverride.ContainsKey($name)) {
        $element['Table'] = $tableOverride[$name]
    }
    if ($imageOverride.ContainsKey($name)) {
        $element['ImageResource'] = $imageOverride[$name]
    }

    $elements += $element
}

$template = [ordered]@{
    Width        = $panelSize.Width
    Height       = $panelSize.Height
    # 老程序 Designer 没声明 panel_workstation 的 BackColor，但实际导出的 631×928 图像存档
    # （OK NG样品数据 下 12 张全一致）整幅是纯白，所以取白 —— 取 F0F0F0 会和现场截图差一档灰。
    BackColorHex = '#FFFFFF'
    FontFamily   = '宋体'   # 老程序工位页全部用宋体（Designer 逐个声明的也是宋体）
    Elements     = $elements
}

$json = $template | ConvertTo-Json -Depth 8
$directory = Split-Path -Parent $OutputPath
if ($directory -and -not (Test-Path -LiteralPath $directory)) {
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
}
Set-Content -LiteralPath $OutputPath -Value $json -Encoding utf8
Write-Host "已转录 $($elements.Count) 个元素 → $OutputPath ($($panelSize.Width)×$($panelSize.Height))"
