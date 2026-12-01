# 一键卸载：停止进程 + 移除开机自启（保留程序、配置和日志）
# 用法：右键此文件 → 使用 PowerShell 运行，或在 PowerShell 里执行 .\uninstall.ps1

$ErrorActionPreference = 'Continue'

Get-Process NoPlug -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500

$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if (Test-Path $runKey) {
    $existing = Get-ItemProperty -Path $runKey -Name 'NoPlugGuard' -ErrorAction SilentlyContinue
    if ($existing) {
        Remove-ItemProperty -Path $runKey -Name 'NoPlugGuard' -ErrorAction SilentlyContinue
        Write-Host "已移除开机自启。" -ForegroundColor Green
    } else {
        Write-Host "没有找到开机自启项，跳过。"
    }
}

Write-Host "已停止 NoPlug。" -ForegroundColor Green
Write-Host "程序文件、settings.json 和 data\ 日志都保留着，如需彻底删除请手动删除整个目录。"
