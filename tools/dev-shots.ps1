# Dev-only: capture the two overlays into docs/ for README previews.
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class Shot {
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  public static void DpiOn() { SetThreadDpiAwarenessContext(new IntPtr(-4)); }
}
'@
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'dist\NoPlug.exe'
$docs = Join-Path $root 'docs'
New-Item -ItemType Directory -Force -Path $docs | Out-Null

function Save-Shot([string]$name) {
    [Shot]::DpiOn()
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $g.Dispose()
    $crop = New-Object System.Drawing.Rectangle -ArgumentList 0, 0, $b.Width, ([int]($b.Height * 0.92))
    $cropBmp = $bmp.Clone($crop, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $t = New-Object System.Drawing.Bitmap 1100, 688
    $g2 = [System.Drawing.Graphics]::FromImage($t)
    $g2.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g2.DrawImage($cropBmp, 0, 0, 1100, 688)
    $g2.Dispose()
    $cropBmp.Dispose()
    $bmp.Dispose()
    $path = Join-Path $docs $name
    $t.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $t.Dispose()
    Write-Host "saved $path"
}

Get-Process NoPlug -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
$p = Start-Process -FilePath $exe -ArgumentList '--test-proxy', '--test-hold=6' -PassThru
Start-Sleep -Seconds 3
Save-Shot 'overlay-proxy.png'
Start-Sleep -Seconds 6
Get-Process NoPlug -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
$p2 = Start-Process -FilePath $exe -ArgumentList '--test-storage', '--test-hold=12' -PassThru
Start-Sleep -Seconds 3
Save-Shot 'overlay-storage.png'
Start-Sleep -Seconds 6
Get-Process NoPlug -ErrorAction SilentlyContinue | Stop-Process -Force
Remove-Item -Recurse -Force (Join-Path $root 'dist\data') -ErrorAction SilentlyContinue
Write-Host "done"
