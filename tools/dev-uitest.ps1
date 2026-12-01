# Dev-only: UI Automation test.
# 1) 用 UIAutomation 找到“自动弹出 U 盘”开关并切换，检查 settings.json 是否写回。
# 2) 打开系统代理，检查“自动关闭系统代理”是否真的把它关掉。
# 注意：settings.json 带 // 注释，PS 5.1 的 ConvertFrom-Json 不支持，这里用正则读单个键。
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'dist\NoPlug.exe'
$settingsPath = Join-Path $root 'dist\settings.json'
$logPath = Join-Path $root 'dist\data\log.txt'
$inetKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'

function Stop-App { Get-Process NoPlug -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep -Milliseconds 600 }

function Get-Bool([string]$key) {
    $text = [System.IO.File]::ReadAllText($settingsPath, [System.Text.Encoding]::UTF8)
    $m = [regex]::Match($text, '"' + [regex]::Escape($key) + '"\s*:\s*(true|false)')
    if ($m.Success) { return $m.Groups[1].Value -eq 'true' }
    return $null
}

Stop-App

# ---------- 1) 开关写回 ----------
$before = Get-Bool 'AutoEjectStorage'
Write-Host "AutoEjectStorage before = $before"

$p = Start-Process -FilePath $exe -ArgumentList '--ui' -PassThru
Start-Sleep -Seconds 5

$rootEl = [System.Windows.Automation.AutomationElement]::RootElement
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, '不给插入 · 不给起飞')
$win = $rootEl.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
if (-not $win) { Write-Host 'FAIL: window not found'; exit 1 }

$byId = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'AutoEjectSwitch')
$sw = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $byId)
if (-not $sw) { Write-Host 'FAIL: switch not found'; exit 1 }

$toggle = $sw.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
$toggle.Toggle()
Start-Sleep -Seconds 1
$after = Get-Bool 'AutoEjectStorage'
Write-Host "AutoEjectStorage after toggle = $after"
if ($after -eq $before) { Write-Host 'FAIL: settings.json not updated' } else { Write-Host 'PASS: settings.json updated by UI toggle' }

$toggle.Toggle()
Start-Sleep -Milliseconds 800
$restored = Get-Bool 'AutoEjectStorage'
Write-Host "AutoEjectStorage restored = $restored"
if ($restored -ne $before) { Write-Host 'WARN: did not restore original value' } else { Write-Host 'PASS: restored' }

Stop-App

# ---------- 2) 自动关闭代理 ----------
$autoDisable = Get-Bool 'AutoDisableProxy'
Write-Host "AutoDisableProxy = $autoDisable"
if (-not $autoDisable) { Write-Host 'SKIP: AutoDisableProxy=false'; exit 0 }

$orig = Get-ItemProperty -Path $inetKey
Write-Host "proxy before test: ProxyEnable=$($orig.ProxyEnable)"
Set-ItemProperty -Path $inetKey -Name ProxyEnable -Value 1 -Type DWord
Write-Host 'proxy enabled for test'

$p2 = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 8

$now = Get-ItemProperty -Path $inetKey
Write-Host "proxy after 8s: ProxyEnable=$($now.ProxyEnable)"
Write-Host '--- log tail ---'
Get-Content $logPath -Tail 12

if ($now.ProxyEnable -eq 0) { Write-Host 'PASS: proxy auto-disabled' } else { Write-Host 'FAIL: proxy still on' }
