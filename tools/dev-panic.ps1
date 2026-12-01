# Dev-only: verify the panic hotkey (Alt+K) quits even while the fullscreen overlay is showing.
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class PanicKey {
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
  public static void AltK() {
    keybd_event(0x12, 0, 0, UIntPtr.Zero);   // Alt down
    keybd_event(0x4B, 0, 0, UIntPtr.Zero);   // K down
    keybd_event(0x4B, 0, 2, UIntPtr.Zero);   // K up
    keybd_event(0x12, 0, 2, UIntPtr.Zero);   // Alt up
  }
}
'@

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'dist\NoPlug.exe'
$log = Join-Path $root 'dist\data\log.txt'

Get-Process NoPlug -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
Remove-Item -Recurse -Force (Join-Path $root 'dist\data') -ErrorAction SilentlyContinue

# 让全屏提示显示出来（测试提示停留 30 秒），模拟“被全屏挡住”的状态
$p = Start-Process -FilePath $exe -ArgumentList '--test-storage', '--test-hold=30' -PassThru
Start-Sleep -Seconds 3
Write-Host "overlay up, process alive = $(-not $p.HasExited)"

[PanicKey]::AltK()
Start-Sleep -Seconds 2

$still = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
if ($still) { Write-Host 'FAIL: still running' } else { Write-Host 'PASS: exited after Alt+K' }
Write-Host '--- log tail ---'
Get-Content $log -Tail 8
