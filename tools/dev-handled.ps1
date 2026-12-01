# Dev-only: verify the overlay shows the "已被自动处置" note, then capture it.
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class DpiE { [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c); public static void On(){ SetThreadDpiAwarenessContext(new IntPtr(-4)); } }
'@
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'dist\NoPlug.exe'
$inetKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'

Get-Process NoPlug -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
Remove-Item -Recurse -Force (Join-Path $root 'dist\data') -ErrorAction SilentlyContinue

# 打开代理，让程序启动后立即判定 + 自动关闭，并在提示上显示“已自动关闭”
Set-ItemProperty -Path $inetKey -Name ProxyEnable -Value 1 -Type DWord
$p = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 2

[DpiE]::On()
$b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
$g.Dispose()
$t = New-Object System.Drawing.Bitmap 1066, 666
$g2 = [System.Drawing.Graphics]::FromImage($t)
$g2.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$g2.DrawImage($bmp, 0, 0, 1066, 666)
$g2.Dispose()
$bmp.Dispose()
$t.Save((Join-Path $root 'docs\overlay-auto-handled.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$t.Dispose()

Get-Content (Join-Path $root 'dist\data\log.txt') -Tail 6
Get-Process NoPlug -ErrorAction SilentlyContinue | Stop-Process -Force
Set-ItemProperty -Path $inetKey -Name ProxyEnable -Value 0 -Type DWord
Start-Sleep -Milliseconds 300
Remove-Item -Recurse -Force (Join-Path $root 'dist\data') -ErrorAction SilentlyContinue
Set-ItemProperty -Path $inetKey -Name ProxyEnable -Value 0 -Type DWord
Write-Host 'done'
