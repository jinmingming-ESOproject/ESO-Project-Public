param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$SigningDir = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root 'EsoDisk\EsoDisk.vcxproj'
$outDir = Join-Path $root "out\x64\$Configuration"
$logPath = Join-Path $root "out\build-driver-$Configuration.log"
$kitVersion = '10.0.26100.0'

if ([string]::IsNullOrWhiteSpace($SigningDir)) {
    $SigningDir = Join-Path $root '.tmp\driver-signing'
}
New-Item -ItemType Directory -Force -Path $outDir, $SigningDir | Out-Null

function Write-Step([string]$Text) {
    Write-Host "==> $Text"
}

function Find-VsInstall {
    $vswhere = 'C:\Program Files (x86)\Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $path = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if ($path) { return $path.Trim() }
    }
    foreach ($candidate in @(
        'C:\Program Files\Microsoft Visual Studio\2022\Community',
        'C:\Program Files\Microsoft Visual Studio\2022\Professional',
        'C:\Program Files\Microsoft Visual Studio\2022\Enterprise'
    )) {
        if (Test-Path -LiteralPath (Join-Path $candidate 'MSBuild\Current\Bin\MSBuild.exe')) {
            return $candidate
        }
    }
    throw 'Visual Studio C++ toolchain not found.'
}

function Find-KitsRoot {
    try {
        $registered = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots' -Name KitsRoot10 -ErrorAction Stop).KitsRoot10
        if ($registered -and (Test-Path -LiteralPath $registered)) {
            return $registered.TrimEnd('\')
        }
    } catch {
    }
    foreach ($candidate in @((Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10'), (Join-Path $env:ProgramFiles 'Windows Kits\10'), (Join-Path $env:SystemDrive 'Windows Kits\10'))) {
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    throw 'Windows Kits 10 root not found. Install the 10.0.26100.x SDK first.'
}

$kitsRoot = Find-KitsRoot

function Find-KitTool([string]$Name) {
    $candidates = @(
        (Join-Path $kitsRoot "bin\$kitVersion\x64\$Name"),
        (Join-Path $kitsRoot "bin\$kitVersion\x86\$Name")
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    $found = Get-ChildItem -LiteralPath (Join-Path $kitsRoot 'bin') -Recurse -Filter $Name -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1
    if ($found) { return $found.FullName }
    throw "$Name not found under $kitsRoot\bin. Install the 10.0.26100.x SDK first."
}

$vsInstall = Find-VsInstall
$msbuild = Join-Path $vsInstall 'MSBuild\Current\Bin\MSBuild.exe'
$signtool = Find-KitTool 'signtool.exe'
$inf2cat = Find-KitTool 'inf2cat.exe'

Write-Step "VS: $vsInstall"
Write-Step "Kits: $kitsRoot"
Write-Step "MSBuild: $msbuild"
Write-Step "signtool: $signtool"
Write-Step "inf2cat: $inf2cat"

Write-Step "Build $Configuration x64"
& $msbuild $project /m /nologo /v:minimal `
    /p:Configuration=$Configuration `
    /p:Platform=x64 `
    /p:WindowsTargetPlatformVersion=$kitVersion `
    /p:SignMode=Off 2>&1 | Tee-Object -FilePath $logPath
if ($LASTEXITCODE -ne 0) { throw "MSBuild failed with exit code $LASTEXITCODE. See $logPath" }

$sysPath = Join-Path $outDir 'EsoDisk.sys'
if (-not (Test-Path -LiteralPath $sysPath)) { throw "EsoDisk.sys not produced at $sysPath" }

Copy-Item -LiteralPath (Join-Path $root 'EsoDisk\EsoDisk.inf') -Destination $outDir -Force

Write-Step 'Create or load test signing certificate'
$pfxPath = Join-Path $SigningDir 'eso-test-driver.pfx'
$cerPath = Join-Path $SigningDir 'eso-test-driver.cer'
$passwordPath = Join-Path $SigningDir 'eso-test-driver-password.txt'
$subject = 'CN=ESO Test Driver'

if (Test-Path -LiteralPath $pfxPath) {
    if (-not (Test-Path -LiteralPath $passwordPath)) { throw "Missing $passwordPath for existing pfx." }
    $password = [IO.File]::ReadAllText($passwordPath)
    $secure = ConvertTo-SecureString $password -AsPlainText -Force
    $cert = Import-PfxCertificate -FilePath $pfxPath -CertStoreLocation 'Cert:\CurrentUser\My' -Password $secure -Exportable
} else {
    $password = -join ((48..57) + (65..90) + (97..122) | Get-Random -Count 24 | ForEach-Object { [char]$_ })
    [IO.File]::WriteAllText($passwordPath, $password)
    $cert = New-SelfSignedCertificate `
        -Subject $subject `
        -Type CodeSigningCert `
        -KeyUsage DigitalSignature `
        -KeyExportPolicy Exportable `
        -KeyLength 2048 `
        -HashAlgorithm SHA256 `
        -NotAfter (Get-Date).AddYears(5) `
        -CertStoreLocation 'Cert:\CurrentUser\My'
    $secure = ConvertTo-SecureString $password -AsPlainText -Force
    Export-PfxCertificate -Cert $cert -FilePath $pfxPath -Password $secure | Out-Null
    Export-Certificate -Cert $cert -FilePath $cerPath | Out-Null
}

$thumbprint = $cert.Thumbprint
Write-Step "Certificate thumbprint: $thumbprint"

Write-Step 'Generate catalog'
& $inf2cat /driver:$outDir /os:10_X64 2>&1 | Tee-Object -FilePath $logPath -Append
if ($LASTEXITCODE -ne 0) { throw "inf2cat failed with exit code $LASTEXITCODE." }
$catPath = Join-Path $outDir 'EsoDisk.cat'
if (-not (Test-Path -LiteralPath $catPath)) { throw "EsoDisk.cat not produced at $catPath" }

Write-Step 'Embed page-hash signature in EsoDisk.sys'
& $signtool sign /fd SHA256 /ph /sha1 $thumbprint /s My $sysPath 2>&1 | Tee-Object -FilePath $logPath -Append
if ($LASTEXITCODE -ne 0) { throw "signtool sign sys failed with exit code $LASTEXITCODE." }

Write-Step 'Sign catalog'
& $signtool sign /fd SHA256 /sha1 $thumbprint /s My $catPath 2>&1 | Tee-Object -FilePath $logPath -Append
if ($LASTEXITCODE -ne 0) { throw "signtool sign cat failed with exit code $LASTEXITCODE." }

Write-Step 'Verify signatures'
& $signtool verify /pa /v $sysPath 2>&1 | Tee-Object -FilePath $logPath -Append
if ($LASTEXITCODE -ne 0) {
    Write-Warning 'signtool verify sys failed before the test certificate is trusted; install-driver.ps1 imports it into LocalMachine Root/TrustedPublisher.'
}
& $signtool verify /pa /v $catPath 2>&1 | Tee-Object -FilePath $logPath -Append
if ($LASTEXITCODE -ne 0) {
    Write-Warning 'signtool verify cat failed before the test certificate is trusted; install-driver.ps1 imports it into LocalMachine Root/TrustedPublisher.'
}

$infoPath = Join-Path $outDir 'build-info.txt'
$lines = @(
    "built_at=$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')",
    "configuration=$Configuration",
    "platform=x64",
    "kit=$kitVersion",
    "cert_subject=$subject",
    "cert_thumbprint=$thumbprint",
    "sys_sha256=$((Get-FileHash -LiteralPath $sysPath -Algorithm SHA256).Hash)",
    "cat_sha256=$((Get-FileHash -LiteralPath $catPath -Algorithm SHA256).Hash)",
    "sys_size=$((Get-Item -LiteralPath $sysPath).Length)",
    "cat_size=$((Get-Item -LiteralPath $catPath).Length)"
)
[IO.File]::WriteAllLines($infoPath, $lines, (New-Object Text.UTF8Encoding $false))

Write-Step "Done: $sysPath"
Get-Content -LiteralPath $infoPath

# 分发目录：自签名版供安装器默认选择；unsigned 版留给需要自行处理签名的管理员。
$distRoot = Join-Path $root 'dist'
$signedDir = Join-Path $distRoot 'signed'
$unsignedDir = Join-Path $distRoot 'unsigned'
New-Item -ItemType Directory -Force -Path $signedDir, $unsignedDir | Out-Null
Copy-Item -LiteralPath $sysPath -Destination (Join-Path $signedDir 'EsoDisk.sys') -Force
Copy-Item -LiteralPath $catPath -Destination (Join-Path $signedDir 'EsoDisk.cat') -Force
Copy-Item -LiteralPath (Join-Path $root 'EsoDisk\EsoDisk.inf') -Destination (Join-Path $signedDir 'EsoDisk.inf') -Force
Copy-Item -LiteralPath (Join-Path $SigningDir 'eso-test-driver.cer') -Destination (Join-Path $signedDir 'eso-test-driver.cer') -Force
Copy-Item -LiteralPath $infoPath -Destination (Join-Path $signedDir 'build-info.txt') -Force

$unsignedSys = Join-Path $unsignedDir 'EsoDisk.unsigned.sys'
Copy-Item -LiteralPath $sysPath -Destination $unsignedSys -Force
& $signtool remove /s $unsignedSys 2>&1 | Tee-Object -FilePath $logPath -Append
if ($LASTEXITCODE -ne 0) { Write-Warning "signtool remove failed for unsigned copy: exit $LASTEXITCODE" }
Copy-Item -LiteralPath (Join-Path $root 'EsoDisk\EsoDisk.inf') -Destination (Join-Path $unsignedDir 'EsoDisk.inf') -Force
Copy-Item -LiteralPath $infoPath -Destination (Join-Path $unsignedDir 'build-info.txt') -Force

Write-Step "Distribution ready: $signedDir / $unsignedDir"

