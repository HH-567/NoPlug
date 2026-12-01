# Dev-only: launch app, trigger quit hotkey, verify overlay windows are gone and dialog is on top.
Add-Type @'
using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public class DevTools3 {
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  public struct RECT { public int Left, Top, Right, Bottom; }
  delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
  public static void DpiOn() { SetThreadDpiAwarenessContext(new IntPtr(-4)); }
  public static void QuitHotkey() {
    keybd_event(0x11, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 0, UIntPtr.Zero); keybd_event(0x10, 0, 0, UIntPtr.Zero);
    keybd_event(0x51, 0, 0, UIntPtr.Zero); keybd_event(0x51, 0, 2, UIntPtr.Zero);
    keybd_event(0x10, 0, 2, UIntPtr.Zero); keybd_event(0x12, 0, 2, UIntPtr.Zero); keybd_event(0x11, 0, 2, UIntPtr.Zero);
  }
  public static List<string> WindowsOf(uint pid) {
    var res = new List<string>();
    EnumWindows((h, l) => {
      uint p; GetWindowThreadProcessId(h, out p);
      if (p != pid) return true;
      var title = new StringBuilder(256); GetWindowTextW(h, title, 256);
      RECT r; GetWindowRect(h, out r);
      res.Add(string.Format("visible={0} title='{1}' size={2}x{3}", IsWindowVisible(h), title, r.Right - r.Left, r.Bottom - r.Top));
      return true;
    }, IntPtr.Zero);
    return res;
  }
}
'@
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'dist\NoPlug.exe'
$shotDir = Join-Path $root 'data-test'
New-Item -ItemType Directory -Force -Path $shotDir | Out-Null

Get-Process NoPlug -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
$p = Start-Process -FilePath $exe -ArgumentList '--test-proxy', '--test-hold=60' -PassThru
Start-Sleep -Seconds 3
Write-Host "=== before hotkey (pid=$($p.Id)) ==="
[DevTools3]::WindowsOf([uint32]$p.Id) | ForEach-Object { Write-Host $_ }

[DevTools3]::QuitHotkey()
Start-Sleep -Seconds 2
Write-Host "=== after hotkey ==="
[DevTools3]::WindowsOf([uint32]$p.Id) | ForEach-Object { Write-Host $_ }

[DevTools3]::DpiOn()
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
$t.Save((Join-Path $shotDir 'dev-dialog-clean.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$t.Dispose()
Write-Host "alive=$(-not $p.HasExited)"
