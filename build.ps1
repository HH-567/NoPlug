# 构建 / 发布脚本
# 用法：
#   .\build.ps1                       # 单文件、自带运行时（推荐，约 68MB）
#   .\build.ps1 -FrameworkDependent   # 单文件、依赖 .NET 8 桌面运行时（体积小）
param(
    [switch]$FrameworkDependent
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $root 'src\NoPlug\NoPlug.csproj'
$out = Join-Path $root 'dist'

Write-Host "==> 构建 NoPlug ..." -ForegroundColor Cyan
$argsList = @(
    'publish', $proj,
    '-c', 'Release',
    '-r', 'win-x64',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true',
    '-o', $out
)
if (-not $FrameworkDependent) {
    $argsList += '--self-contained', 'true'
} else {
    $argsList += '--self-contained', 'false'
}

& dotnet @argsList
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败（退出码 $LASTEXITCODE）" }

# 把配置和图片一起放到 dist，方便直接拷走
Copy-Item -Force (Join-Path $root 'src\NoPlug\settings.json') (Join-Path $out 'settings.json')
foreach ($img in '不给插入.png', '不给起飞.png') {
    # images-private\ 优先（本地私有海报），否则用仓库里的中性默认图
    $private = Join-Path $root (Join-Path 'images-private' $img)
    $src = if (Test-Path $private) { $private } else { Join-Path $root $img }
    if (Test-Path $src) { Copy-Item -Force $src (Join-Path $out $img) }
}
foreach ($script in 'install.ps1', 'uninstall.ps1') {
    $src = Join-Path $root "dist-scripts\$script"
    if (Test-Path $src) { Copy-Item -Force $src (Join-Path $out $script) }
}

Write-Host "==> 完成：$out\NoPlug.exe" -ForegroundColor Green
Get-ChildItem $out | Select-Object Length, Name | Format-Table -AutoSize
