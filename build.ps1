# 编译 WorkBuddy 账号提取器（单文件 exe）
#
# 为什么用 csc.exe 而不是 dotnet publish：
#   * 本机没有 .NET SDK（只有运行时），dotnet publish 跑不了；
#   * 目标产物是「拷到任何 Windows 上双击就用」的单个小 exe，
#     .NET Framework 4.x 是 Windows 10/11 自带组件，用户无需安装任何东西
#     （.NET 8 自包含单文件要 34MB，还得附带 240MB 的 WinAppSDK 才能出 WinUI 界面）。
#   代价：只能用 .NET Framework 4.8 的 API（没有 AesGcm，所以走系统 CNG，见 Gcm.cs）。
#
# 用法： powershell -ExecutionPolicy Bypass -File build.ps1 [-Icon <png路径>]

param(
    [string]$Icon = "",
    [string]$Out  = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src  = Join-Path $root "src"
$bin  = Join-Path $root "bin"
$ast  = Join-Path $root "assets"
$ico  = Join-Path $ast "app.ico"

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { throw "找不到 csc.exe：$csc（需要 .NET Framework 4.x，Windows 自带）" }

New-Item -ItemType Directory -Path $bin -Force | Out-Null
New-Item -ItemType Directory -Path $ast -Force | Out-Null

# 图标源：优先用 -Icon 传进来的 png；否则用项目内 assets/app-source.png；
# 两者都没有时，只要 assets/app.ico 已存在就直接复用，不重新生成。
if ([string]::IsNullOrWhiteSpace($Icon)) {
    $local = Join-Path $ast "app-source.png"
    if (Test-Path $local) { $Icon = $local }
}

# 1) 图标：png -> 多尺寸 ico
if ($Icon -and (Test-Path $Icon)) {
    Write-Host "[1/2] 生成图标 $ico"
    $ib = Join-Path $root "tools\IconBuilder.exe"
    if (-not (Test-Path $ib)) {
        & $csc /nologo /target:exe /platform:anycpu /optimize+ /out:"$ib" `
            /r:System.dll /r:System.Drawing.dll (Join-Path $root "tools\IconBuilder.cs")
        if ($LASTEXITCODE -ne 0) { throw "IconBuilder 编译失败" }
    }
    & $ib $Icon $ico
    if ($LASTEXITCODE -ne 0) { throw "图标生成失败" }
} elseif (Test-Path $ico) {
    Write-Host "[1/2] 复用已有图标 $ico"
} else {
    Write-Host "[1/2] 没有图标，用默认图标编译"
    $ico = $null
}

# 2) 主程序
Write-Host "[2/2] 编译 exe"
$files = Get-ChildItem $src -Filter *.cs | ForEach-Object { $_.FullName }
$target = if ($Out) { $Out } else { Join-Path $bin "WbExtract.exe" }

$args = @(
    "/nologo", "/target:winexe", "/platform:anycpu", "/optimize+", "/nowarn:168,169",
    "/out:$target",
    "/r:System.dll", "/r:System.Core.dll", "/r:System.Web.Extensions.dll",
    "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll"
)
if ($ico) { $args += "/win32icon:$ico" }
$args += $files

& $csc @args
if ($LASTEXITCODE -ne 0) { throw "编译失败" }

$f = Get-Item $target
Write-Host ""
Write-Host "完成: $($f.FullName)"
Write-Host "      $([math]::Round($f.Length/1KB,1)) KB"
