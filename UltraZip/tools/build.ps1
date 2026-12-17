# UltraZip 一键构建脚本（娱乐项目，独立于 ESO 主项目）
# 用法：pwsh -File tools\build.ps1   （或 Windows PowerShell: powershell -ExecutionPolicy Bypass -File tools\build.ps1）
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$env:NUGET_PACKAGES = Join-Path $root '.nuget'
$tmp = Join-Path $root '.tmp'
New-Item -ItemType Directory -Force -Path $tmp, "$root\build\stub", "$root\build\cli", "$root\build\studio" | Out-Null
$env:TMP = $tmp
$env:TEMP = $tmp

Write-Host '[1/4] 编译 专用解压器.exe 模板（.NET Framework 4.8 csc，C# 5 语法）...'
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $fw)) { throw "找不到 csc.exe：$fw" }
$stubOut = Join-Path $root 'build\stub\专用解压器.exe'
& $fw /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/out:$stubOut" `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
    (Join-Path $root 'src\UltraZip.Stub\Program.cs')
if ($LASTEXITCODE -ne 0) { throw 'stub 编译失败' }
Write-Host ("      模板大小 {0:N0} 字节" -f (Get-Item -LiteralPath $stubOut).Length)

Write-Host '[2/4] 构建 uzip 命令行...'
dotnet build (Join-Path $root 'src\UltraZip.Cli\UltraZip.Cli.csproj') -c Release -o (Join-Path $root 'build\cli') --nologo -v m
if ($LASTEXITCODE -ne 0) { throw 'CLI 构建失败' }

Write-Host '[3/4] 发布 UltraZip Studio（单文件自包含 win-x64，约 126 MB）...'
dotnet publish (Join-Path $root 'src\UltraZip.Studio\UltraZip.Studio.csproj') -c Release -p:Platform=x64 -r win-x64 `
    --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none -p:DebugSymbols=false -o (Join-Path $root 'build\studio') --nologo -v m
if ($LASTEXITCODE -ne 0) { throw 'Studio 发布失败' }

Write-Host '[4/4] 构建完成：'
foreach ($f in @("$root\build\stub\专用解压器.exe", "$root\build\cli\uzip.exe", "$root\build\studio\UltraZip.Studio.exe")) {
    if (Test-Path -LiteralPath $f) { Write-Host ("      {0}  ({1:N0} 字节)" -f $f, (Get-Item -LiteralPath $f).Length) }
}
Write-Host '目录布局：build\studio\UltraZip.Studio.exe 与 build\stub\专用解压器.exe 相邻即可自动配套；Studio 可独立拷走。'