$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dotnetCmd = Get-Command dotnet.exe -ErrorAction SilentlyContinue
$dotnet = if ($dotnetCmd) { $dotnetCmd.Source } else {
    @("C:\Program Files\dotnet\dotnet.exe", "C:\Program Files (x86)\dotnet\dotnet.exe") |
        Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (-not $dotnet) { throw "未找到 dotnet.exe，请安装 .NET SDK 9 或把 dotnet 加入 PATH。" }
$env:NUGET_PACKAGES = Join-Path $root ".nuget"
$env:TMP = Join-Path $root ".tmp"
$env:TEMP = $env:TMP
New-Item -ItemType Directory -Force -Path $env:TMP | Out-Null

$version = "2.0.1"
$hostOut = Join-Path $root ".tmp\hostpub"
$stage = Join-Path $root "build\Unified"
$installerOut = Join-Path $root "build\installer"
$project = Join-Path $root "src\Eso.Studio\Eso.Studio.csproj"
$nugetConfig = Join-Path $root ".tmp\nuget.config"

Write-Host "[1/7] 发布宿主 Eso.Host ..."
Get-Process -Name "Eso.Studio" -ErrorAction SilentlyContinue | Stop-Process -Force
& $dotnet publish (Join-Path $root "src\Eso.Host\Eso.Host.csproj") -c Release -r win-x64 -o $hostOut -v q -p:NuGetAudit=false
if ($LASTEXITCODE -ne 0) { throw "宿主发布失败，退出码 $LASTEXITCODE" }

Write-Host "[2/7] 发布统一版客户端 ..."
if (Test-Path -LiteralPath $nugetConfig) {
    & $dotnet restore $project -r win-x64 --configfile $nugetConfig -p:NuGetAudit=false
} else {
    & $dotnet restore $project -r win-x64 -p:NuGetAudit=false
}
if ($LASTEXITCODE -ne 0) { throw "统一版依赖还原失败，退出码 $LASTEXITCODE" }
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null
& $dotnet publish $project -c Release -r win-x64 --self-contained true -o $stage --no-restore -v q -p:EsoEdition=Unified -p:NuGetAudit=false
if ($LASTEXITCODE -ne 0) { throw "统一版发布失败，退出码 $LASTEXITCODE" }

Write-Host "[3/7] 组装统一版目录 ..."
Copy-Item -LiteralPath (Join-Path $hostOut "Eso.Host.exe") -Destination $stage -Force
$branding = Join-Path $root "branding"
if (Test-Path -LiteralPath $branding) {
    $stageBranding = Join-Path $stage "branding"
    New-Item -ItemType Directory -Force -Path $stageBranding | Out-Null
    foreach ($iconName in @(
        "app.ico", "eso-file.ico", "eso2-file.ico", "eso3-file.ico",
        "esox-file.ico", "esokey.ico", "eso-driver-running.ico", "eso-driver-stopped.ico")) {
        $iconSource = Join-Path $branding $iconName
        if (Test-Path -LiteralPath $iconSource) {
            Copy-Item -LiteralPath $iconSource -Destination $stageBranding -Force
        }
    }
}
$stageDocs = Join-Path $stage "docs"
New-Item -ItemType Directory -Force -Path $stageDocs | Out-Null
Copy-Item -Path (Join-Path $root "docs\*") -Destination $stageDocs -Recurse -Force -ErrorAction SilentlyContinue
Copy-Item -LiteralPath (Join-Path $root "README.md") -Destination (Join-Path $stage "README.md") -Force -ErrorAction SilentlyContinue
Copy-Item -LiteralPath (Join-Path $root "README.zh-CN.md") -Destination (Join-Path $stage "README.zh-CN.md") -Force -ErrorAction SilentlyContinue
$stageTools = Join-Path $stage "tools"
New-Item -ItemType Directory -Force -Path $stageTools | Out-Null
foreach ($toolName in @("register-association.ps1", "persistent-mount.ps1")) {
    $toolSource = Join-Path $root "tools\$toolName"
    if (Test-Path -LiteralPath $toolSource) {
        Copy-Item -LiteralPath $toolSource -Destination $stageTools -Force
    }
}

# 第三方依赖统一放在 <安装目录>\redist：qemu-img 与 WinFsp MSI 同目录、随包安装且不删除。
$redistSource = Join-Path $root "installer\redist"
$stageRedist = Join-Path $stage "redist"
New-Item -ItemType Directory -Force -Path $stageRedist | Out-Null
$qemuSource = Join-Path $redistSource "qemu"
$qemuImg = Join-Path $qemuSource "qemu-img.exe"
if (-not (Test-Path -LiteralPath $qemuImg)) { throw "缺少内置 qemu-img：$qemuImg" }
Copy-Item -Path (Join-Path $qemuSource "*") -Destination $stageRedist -Force
$winFspMsi = Join-Path $redistSource "WinFsp-2.1.25156.msi"
if (-not (Test-Path -LiteralPath $winFspMsi)) { throw "缺少内置 WinFsp MSI：$winFspMsi" }
Copy-Item -LiteralPath $winFspMsi -Destination $stageRedist -Force
Copy-Item -LiteralPath (Join-Path $redistSource "README-WinFsp.md") -Destination $stageRedist -Force
$qemuVersion = & (Join-Path $stageRedist "qemu-img.exe") --version 2>&1 | Select-Object -First 1
if ($LASTEXITCODE -ne 0) { throw "内置 qemu-img 自检失败，退出码 $LASTEXITCODE" }
Write-Host "内置 qemu-img：$qemuVersion"
Write-Host "第三方运行时：$stageRedist"
$driverXts = Join-Path $root "driver\xts"
if (Test-Path -LiteralPath $driverXts) {
    Copy-Item -LiteralPath $driverXts -Destination (Join-Path $stage "driver\xts") -Recurse -Force
    foreach ($stagedJunk in @("signed", "obj-unsigned")) {
        $stagedPath = Join-Path $stage "driver\xts\$stagedJunk"
        if (Test-Path -LiteralPath $stagedPath) {
            Remove-Item -LiteralPath $stagedPath -Recurse -Force
        }
    }
}

# 不要把开发机上的 WebView2 运行时缓存打进安装包（体积大且可能含测试数据）。
$webviewCache = Join-Path $stage "Eso.Studio.exe.WebView2"
if (Test-Path -LiteralPath $webviewCache) { Remove-Item -LiteralPath $webviewCache -Recurse -Force }
Set-Content -LiteralPath (Join-Path $stage "language.txt") -Value "zh" -Encoding UTF8

Write-Host "[4/7] 定位 Inno Setup ..."
$isccCandidates = @(
    (Join-Path $root "tools\InnoSetup\ISCC.exe"),
    $(if ($env:INNO_SETUP_HOME) { Join-Path $env:INNO_SETUP_HOME "ISCC.exe" } else { $null }),
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe",
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
)
$iscc = $isccCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $iscc) {
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { $iscc = $cmd.Source }
}
if (-not $iscc) { throw "未找到 ISCC.exe，请先安装 Inno Setup 6。" }

Write-Host "[5/7] 编译单一多语言安装包 ..."
New-Item -ItemType Directory -Force -Path $installerOut | Out-Null
& $iscc (Join-Path $root "installer\EsoStudio.Unified.iss")
if ($LASTEXITCODE -ne 0) { throw "统一版安装包编译失败，退出码 $LASTEXITCODE" }

Write-Host "[6/7] 生成统一版 ZIP ..."
$zip = Join-Path $root "build\ESO-Studio-Unified-$version-20261126.zip"
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $zip -CompressionLevel Optimal

Write-Host "[7/7] 生成 SHA256SUMS.txt ..."
$setup = Join-Path $installerOut "ESO-Studio-Setup-$version.exe"
$hashFile = Join-Path $root "build\SHA256SUMS.txt"
$lines = @(
    ((Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash + "  installer/ESO-Studio-Setup-$version.exe"),
    ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash + "  ESO-Studio-Unified-$version-20261126.zip")
)
$helpEso = Join-Path $root "build\ESO-Studio-Help-$version.eso"
if (Test-Path -LiteralPath $helpEso) {
    $lines += ((Get-FileHash -LiteralPath $helpEso -Algorithm SHA256).Hash + "  ESO-Studio-Help-$version.eso")
}
[IO.File]::WriteAllLines($hashFile, $lines, (New-Object Text.UTF8Encoding($false)))

Write-Host "完成"
Get-ChildItem -LiteralPath $installerOut -Filter "ESO-Studio-Setup-$version.exe" |
    ForEach-Object { Write-Host "安装包：$($_.FullName)（$([math]::Round($_.Length / 1MB, 1)) MB）" }
Get-ChildItem -LiteralPath (Join-Path $root "build") -Filter "ESO-Studio-Unified-$version-*.zip" |
    Sort-Object Name |
    ForEach-Object { Write-Host "ZIP：$($_.FullName)（$([math]::Round($_.Length / 1MB, 1)) MB）" }
