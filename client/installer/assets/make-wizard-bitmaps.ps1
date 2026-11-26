# ============================================================================
#  ST-16 向导位图生成（品牌化 T11）
#  用客户端 Ant Design 主蓝体系生成 Inno 向导图，输出到 assets\ 下：
#    Wizard.bmp    —— 欢迎/完成页左大图（尺寸 164:314 宽高比，取 240x459）
#    WizSmall.bmp  —— 页眉小图（55x55）
#  Inno 会按系统 DPI 自动缩放；如需多 DPI 精确匹配，可在 .iss 里逗号分隔多图（见官方文档）。
#  颜色取自 ColorsBlueLight.xaml：PrimaryColor #125FD8 → AccentColor #0C3E8C 竖向渐变。
#  依赖：System.Drawing（Windows PowerShell 5.1 自带）。生成失败仅告警，不阻断构建
#        （AppFramework.iss 对位图缺失有回退，采用 Inno 默认图）。
#  用法：powershell -NoProfile -ExecutionPolicy Bypass -File make-wizard-bitmaps.ps1
# ============================================================================
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Drawing

function New-GradientBitmap([int]$w, [int]$h, [string]$topHex, [string]$bottomHex) {
    $bmp = New-Object System.Drawing.Bitmap($w, $h, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $top = [System.Drawing.ColorTranslator]::FromHtml($topHex)
    $bottom = [System.Drawing.ColorTranslator]::FromHtml($bottomHex)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $rect = New-Object System.Drawing.Rectangle(0, 0, $w, $h)
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $rect, $top, $bottom, [System.Drawing.Drawing2D.LinearGradientMode]::Vertical)
    $g.FillRectangle($brush, $rect)
    $g.Dispose(); $brush.Dispose()
    return $bmp
}

$outDir = $PSScriptRoot
try {
    $Primary = '#125FD8'
    $Accent  = '#0C3E8C'

    # 单张大图（Inno 自适配缩放；宽高比 164:314）
    $map = @{
        'Wizard.bmp'   = @{ w = 240; h = 459 }
        'WizSmall.bmp' = @{ w = 55;  h = 55  }
    }
    foreach ($name in $map.Keys) {
        $d = $map[$name]
        $bmp = New-GradientBitmap $d.w $d.h $Primary $Accent
        $path = Join-Path $outDir $name
        $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Bmp)
        $bmp.Dispose()
        Write-Host "已生成 $path"
    }
    Write-Host '向导位图生成完成。'
}
catch {
    Write-Warning "向导位图生成失败（回退 Inno 默认图）：$($_.Exception.Message)"
}
