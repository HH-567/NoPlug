# Dev-only: generate neutral placeholder posters (no official-looking text) for the public repo.
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot

function New-Poster {
    param(
        [string]$Path,
        [int]$Width,
        [int]$Height,
        [string]$Title,
        [string]$Subtitle
    )

    $bmp = New-Object System.Drawing.Bitmap $Width, $Height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit

    # 背景：深蓝渐变
    $rect = New-Object System.Drawing.Rectangle 0, 0, $Width, $Height
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $rect,
        [System.Drawing.Color]::FromArgb(255, 27, 111, 224),
        [System.Drawing.Color]::FromArgb(255, 10, 58, 140),
        [System.Drawing.Drawing2D.LinearGradientMode]::Vertical)
    $g.FillRectangle($brush, $rect)
    $brush.Dispose()

    $fmt = New-Object System.Drawing.StringFormat
    $fmt.Alignment = [System.Drawing.StringAlignment]::Center
    $fmt.LineAlignment = [System.Drawing.StringAlignment]::Center

    $titleSize = [int]($Height * 0.095)
    $subSize = [int]($Height * 0.05)

    $titleFont = New-Object System.Drawing.Font("Microsoft YaHei", $titleSize, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
    $subFont = New-Object System.Drawing.Font("Microsoft YaHei", $subSize, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
    $footerFont = New-Object System.Drawing.Font("Microsoft YaHei", [int]($Height * 0.022), [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 255, 255, 255))
    $soft = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(225, 226, 238, 255))

    $titleRect = New-Object System.Drawing.RectangleF 0, ($Height * 0.32), $Width, ($Height * 0.18)
    $g.DrawString($Title, $titleFont, $white, $titleRect, $fmt)

    $subRect = New-Object System.Drawing.RectangleF 0, ($Height * 0.52), $Width, ($Height * 0.12)
    $g.DrawString($Subtitle, $subFont, $soft, $subRect, $fmt)

    $footerRect = New-Object System.Drawing.RectangleF ($Width * 0.45), ($Height * 0.88), ($Width * 0.5), ($Height * 0.06)
    $footerFmt = New-Object System.Drawing.StringFormat
    $footerFmt.Alignment = [System.Drawing.StringAlignment]::Far
    $footerFmt.LineAlignment = [System.Drawing.StringAlignment]::Center
    $g.DrawString("NoPlug · 本地策略", $footerFont, $soft, $footerRect, $footerFmt)

    $g.Dispose()
    $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    $titleFont.Dispose(); $subFont.Dispose(); $footerFont.Dispose(); $white.Dispose(); $soft.Dispose()
    Write-Host "saved $Path"
}

New-Poster -Path (Join-Path $root '不给插入.png') -Width 1778 -Height 1000 `
    -Title "禁止插入存储设备" -Subtitle "请拔出 U 盘 / 移动硬盘后继续"

New-Poster -Path (Join-Path $root '不给起飞.png') -Width 2048 -Height 1152 `
    -Title "禁止使用代理 / 虚拟网卡" -Subtitle "请关闭代理或断开虚拟网卡后继续"
