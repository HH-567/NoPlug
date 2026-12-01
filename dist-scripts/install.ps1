# 一键安装：开机自启 + 立即启动（当前用户，无需管理员）
# 用法：右键此文件 → 使用 PowerShell 运行，或在 PowerShell 里执行 .\install.ps1

$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $dir 'NoPlug.exe'

if (-not (Test-Path $exe)) {
    Write-Host "找不到 NoPlug.exe：$exe" -ForegroundColor Red
    Write-Host "请把 install.ps1 放在 NoPlug.exe 同一个目录里再运行。" -ForegroundColor Red
    exit 1
}

# 1) 关闭正在运行的旧实例
Get-Process NoPlug -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500

# 2) 写开机自启（HKCU\...\Run）
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
New-Item -Path $runKey -Force | Out-Null
Set-ItemProperty -Path $runKey -Name 'NoPlugGuard' -Value ('"' + $exe + '"') -Type String
Write-Host "已设置开机自启：$exe" -ForegroundColor Green

# 3) 启动
Start-Process -FilePath $exe
Write-Host "已启动，托盘里应该出现蓝色禁止图标。" -ForegroundColor Green
Write-Host ""
Write-Host "提示：" -ForegroundColor Yellow
Write-Host "  · 先点托盘菜单里的两个“测试”，确认两张图能全屏显示；"
Write-Host "  · 退出密码默认是 noPlug，可在 settings.json 的 QuitPassword 里改；"
Write-Host "  · 体检模式：.\NoPlug.exe --check"
