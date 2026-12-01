# Dev-only verification helper: launch app, trigger quit hotkey, capture screenshots.
# Not part of the shipped app.
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class DevTools {
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  public static void QuitHotkey() {
    keybd_event(0x11, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 0, UIntPtr.Zero); keybd_event(0x10, 0, 0, UIntPtr.Zero);
    keybd_event(0x51, 0, 0, UIntPtr.Zero); keybd_event(0x51, 0, 2, UIntPtr.Zero);
    keybd_event(0x10, 0, 2, UIntPtr.Zero); keybd_event(0x12, 0, 2, UIntPtr.Zero); keybd_event(0x11, 0, 2, UIntPtr.Zero);
  }
  public static void DpiOn() { SetThreadDpiAwarenessContext(new IntPtr(-4)); }
}
'@
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'dist\NoPlug.exe'
$shotDir = Join-Path $root 'data-test'
New-Item -ItemType Directory -Force -Path $shotDir | Out-Null

function Save-Shot([string]$name) {
    [DevTools]::DpiOn()
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $g.Dispose()
    $t = New-Object System.Drawing.Bitmap 1280, 800
    $g2 = [System.Drawing.Graphics]::FromImage($t)
    $g2.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g2.DrawImage($bmp, 0, 0, 1280, 800)
    $g2.Dispose()
    $bmp.Dispose()
    $path = Join-Path $shotDir $name
    $t.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $t.Dispose()
    Write-Host "saved $path"
}

Get-Process NoPlug -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
$p = Start-Process -FilePath $exe -ArgumentList '--test-proxy', '--test-hold=60' -PassThru
Start-Sleep -Seconds 3
Save-Shot 'dev-overlay.png'
[DevTools]::QuitHotkey()
Start-Sleep -Seconds 2
Save-Shot 'dev-quit-dialog.png'
Write-Host "alive=$(-not $p.HasExited)"
